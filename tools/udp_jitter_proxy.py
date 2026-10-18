#!/usr/bin/env python3
"""Deterministic, fixture-scoped IPv6 UDP impairment relay.

The harness imports UdpJitterProxy directly. For standalone use, supply one
fresh test room ID/generation and the phones' allowed IPv6 addresses. Both
socket sides bind the advertised stable IPv6 address: binding :: can select a
temporary reply source that a connected Android UDP socket will reject.
Datagrams stay byte-for-byte intact; no payloads or admission data are logged.
"""
from __future__ import annotations

import argparse
from collections import Counter
from dataclasses import dataclass
import heapq
import ipaddress
import json
from pathlib import Path
import selectors
import signal
import socket
import struct
import threading
import time
from urllib.parse import urlparse


def delays(value):
    try:
        values = tuple(float(part) for part in value.split(","))
    except ValueError:
        raise argparse.ArgumentTypeError("Use comma-separated delay milliseconds") from None
    if not values or any(not 0 <= value <= 2000 for value in values):
        raise argparse.ArgumentTypeError("Each delay must be within 0..2000 ms")
    return values


@dataclass(frozen=True)
class Schedule:
    delays_ms: tuple[float, ...] = (5, 70, 10, 45)
    burst_period_ms: float = 8000
    burst_duration_ms: float = 350
    burst_delays_ms: tuple[float, ...] = (100, 140)
    loss_every: int = 0

    def __post_init__(self):
        if not self.delays_ms or not self.burst_delays_ms:
            raise ValueError("A schedule must contain at least one delay")
        if any(not 0 <= delay <= 2000 for delay in self.delays_ms + self.burst_delays_ms):
            raise ValueError("Delay must be within 0..2000 ms")
        if not 0 <= self.burst_duration_ms <= self.burst_period_ms or self.loss_every < 0:
            raise ValueError("Invalid burst period/duration or loss interval")

    def decision(self, index, elapsed):
        """Each direction/peer has its own one-based packet index and epoch.

        A lower-delay later packet may overtake an earlier packet. Burst delay
        replaces the normal cycle, and starts at the end of each period.
        """
        drop = self.loss_every > 0 and index % self.loss_every == 0
        in_burst = (self.burst_duration_ms > 0 and self.burst_period_ms > 0 and
                    elapsed * 1000 % self.burst_period_ms >= self.burst_period_ms - self.burst_duration_ms)
        cycle = self.burst_delays_ms if in_burst else self.delays_ms
        return cycle[(index - 1) % len(cycle)], drop, in_burst

    def report(self):
        return {"delayCycleMillis": self.delays_ms, "burstPeriodMillis": self.burst_period_ms,
                "burstDurationMillis": self.burst_duration_ms, "burstDelayCycleMillis": self.burst_delays_ms,
                "dropEveryPackets": self.loss_every,
                "ordering": "Deadline order; delay variation can reorder datagrams without rewriting them"}


class Distribution:
    """Bounded one-millisecond histogram, sufficient to verify injected delay."""
    def __init__(self):
        self.buckets = Counter()
        self.count = 0
        self.total = self.maximum = 0.0

    def add(self, value):
        self.buckets[min(10000, int(max(0, value)))] += 1
        self.count += 1
        self.total += value
        self.maximum = max(self.maximum, value)

    def report(self):
        result = {"samples": self.count, "mean": self.total / self.count if self.count else 0,
                  "maximum": self.maximum, "quantileResolutionMillis": 1}
        for name, fraction in (("p50", .5), ("p95", .95), ("p99", .99)):
            cumulative, target = 0, int((self.count - 1) * fraction) + 1
            result[name] = 0
            for value, count in sorted(self.buckets.items()):
                cumulative += count
                if cumulative >= target:
                    result[name] = value
                    break
        return result


class DirectionStats:
    def __init__(self):
        self.received = self.received_bytes = self.forwarded = self.forwarded_bytes = 0
        self.dropped = self.burst_packets = self.overflow = self.send_errors = self.shutdown_discarded = 0
        self.requested_delay = Distribution()
        self.actual_delay = Distribution()
        self.overshoot = Distribution()

    def report(self):
        return {"receivedPackets": self.received, "receivedBytes": self.received_bytes,
                "forwardedPackets": self.forwarded, "forwardedBytes": self.forwarded_bytes,
                "intentionalDrops": self.dropped, "burstPackets": self.burst_packets,
                "queueOverflowDrops": self.overflow, "sendErrors": self.send_errors,
                "shutdownDiscardedPackets": self.shutdown_discarded,
                "requestedDelayMillis": self.requested_delay.report(),
                "actualDelayMillis": self.actual_delay.report(), "schedulerOvershootMillis": self.overshoot.report()}


def _varint(data, offset):
    value = 0
    for shift in range(0, 70, 7):
        if offset >= len(data):
            raise ValueError("Truncated protobuf")
        byte = data[offset]
        offset += 1
        value |= (byte & 127) << shift
        if byte < 128:
            return value, offset
    raise ValueError("Oversized protobuf varint")


def _protobuf_fields(data):
    offset = 0
    while offset < len(data):
        key, offset = _varint(data, offset)
        field, wire = key >> 3, key & 7
        if field == 0:
            raise ValueError("Invalid protobuf field")
        if wire == 0:
            value, offset = _varint(data, offset)
        elif wire in (1, 5):
            size = 8 if wire == 1 else 4
            value, offset = data[offset:offset + size], offset + size
        elif wire == 2:
            size, offset = _varint(data, offset)
            value, offset = data[offset:offset + size], offset + size
            if len(value) != size:
                raise ValueError("Truncated protobuf field")
        else:
            raise ValueError("Unsupported protobuf wire type")
        if offset > len(data):
            raise ValueError("Truncated protobuf field")
        yield field, wire, value


def _header(data):
    if len(data) < 21 or data[:4] != b"BALL" or data[4] not in (2, 3):
        return None
    header_size = 36 if data[4] == 3 else 20
    payload_size = struct.unpack_from("!H", data, 18)[0]
    if payload_size > 1200 or len(data) != header_size + payload_size + 1:
        return None
    return struct.unpack_from("!I", data, 6)[0], data[5], header_size


def _fixture_handshake(data, room_id, room_generation):
    """Inspect only routing fields, never decode/log the RoomHello ticket.

    This is a fixture guard, not authentication. The real host still verifies
    datagram CRC and signed admission. Subsequent packets must use the exact
    endpoint and connection ID accepted by this first handshake.
    """
    header = _header(data)
    if header is None or header[1] & 3 != 3 or header[1] & (4 | 8 | 16 | 64):
        return None
    if struct.unpack_from("!H", data, 10)[0] != 0:
        return None
    try:
        fields = list(_protobuf_fields(data[header[2]:-1]))
    except ValueError:
        return None
    versions = [value for field, wire, value in fields if field == 1 and wire == 0]
    rooms = [value for field, wire, value in fields if field == 2 and wire == 2]
    generations = [value for field, wire, value in fields if field == 3 and wire == 0]
    payloads = [field for field, _, _ in fields if 10 <= field <= 22]
    if (header[0] == 0 or versions != [1] or rooms != [room_id.encode("utf-8")] or generations != [room_generation] or
            payloads != [10]):
        return None
    return header[0]


class Peer:
    def __init__(self, endpoint, connection_id, upstream, now):
        self.endpoint, self.connection_id, self.upstream, self.epoch = endpoint, connection_id, upstream, now
        self.stats = {"uplink": DirectionStats(), "downlink": DirectionStats()}


class UdpJitterProxy:
    def __init__(self, bind_host, upstream_host, upstream_port, room_id, room_generation,
                 allowed_clients, listen_port=0, uplink=None, downlink=None, max_clients=2, max_queue=8192):
        self.bind_host = str(ipaddress.IPv6Address(bind_host))
        self.upstream_host = str(ipaddress.IPv6Address(upstream_host))
        if ipaddress.IPv6Address(self.bind_host).is_unspecified or ipaddress.IPv6Address(self.upstream_host).is_unspecified:
            raise ValueError("Use an explicit stable IPv6 address, not ::")
        if not 1 <= upstream_port <= 65535 or not 0 <= listen_port <= 65535:
            raise ValueError("Invalid UDP port")
        if not room_id or room_generation < 1 or not 1 <= max_clients <= 2 or not 1 <= max_queue <= 65536:
            raise ValueError("A fresh test room and at most two clients are required")
        self.allowed_clients = frozenset(str(ipaddress.IPv6Address(host)) for host in allowed_clients)
        if not self.allowed_clients:
            raise ValueError("Specify the test phones' allowed IPv6 addresses")
        self.upstream_port, self.listen_port = upstream_port, listen_port
        self.room_id, self.room_generation = room_id, room_generation
        self.max_clients, self.max_queue = max_clients, max_queue
        self.schedules = {"uplink": uplink or Schedule((5, 20, 5, 35)), "downlink": downlink or Schedule()}
        self.peers, self.queue = {}, []
        self.counter = self.peak_queue = self.blocked = 0
        self.error = None
        self.stopping = threading.Event()
        self.thread = self.frontend = self.selector = None
        self.started = self.stopped = None

    @property
    def endpoint(self):
        if self.frontend is None:
            raise RuntimeError("Start the relay first")
        return f"udp://[{self.bind_host}]:{self.listen_port}"

    def start(self):
        if self.thread is not None:
            raise RuntimeError("A relay instance can only be started once")
        self.frontend = socket.socket(socket.AF_INET6, socket.SOCK_DGRAM)
        try:
            self.frontend.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
            self.frontend.bind((self.bind_host, self.listen_port))
            self.listen_port = self.frontend.getsockname()[1]
            if self.upstream_host == self.bind_host and self.listen_port == self.upstream_port:
                raise ValueError("The relay must use a distinct port from the room host")
            self.frontend.setblocking(False)
            self.selector = selectors.DefaultSelector()
            self.selector.register(self.frontend, selectors.EVENT_READ, None)
            self.started = time.monotonic()
            self.thread = threading.Thread(target=self._run, name="fixture-udp-jitter", daemon=True)
            self.thread.start()
        except Exception:
            self.frontend.close()
            if self.selector:
                self.selector.close()
            raise
        return self

    def stop(self):
        self.stopping.set()
        if self.thread is not None:
            self.thread.join(timeout=2)
            if self.thread.is_alive():
                raise RuntimeError("The relay did not stop")

    def check(self):
        if self.error is not None:
            raise RuntimeError("UDP impairment relay failed: " + self.error)

    def _accept(self, data, endpoint, now):
        key = (str(ipaddress.IPv6Address(endpoint[0])), endpoint[1], endpoint[3])
        peer = self.peers.get(key)
        if peer is not None:
            header = _header(data)
            if (header is None or header[0] != peer.connection_id or
                    (header[1] & 2 and _fixture_handshake(data, self.room_id, self.room_generation) != peer.connection_id)):
                self.blocked += 1
                return None
            return peer
        connection_id = _fixture_handshake(data, self.room_id, self.room_generation)
        if key[0] not in self.allowed_clients or len(self.peers) >= self.max_clients or connection_id is None:
            self.blocked += 1
            return None
        upstream = socket.socket(socket.AF_INET6, socket.SOCK_DGRAM)
        try:
            upstream.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
            upstream.bind((self.bind_host, 0))
            upstream.connect((self.upstream_host, self.upstream_port))
            upstream.setblocking(False)
            peer = Peer(endpoint, connection_id, upstream, now)
            self.selector.register(upstream, selectors.EVENT_READ, peer)
            self.peers[key] = peer
        except Exception:
            upstream.close()
            raise
        return peer

    def _enqueue(self, peer, direction, data, now):
        stats = peer.stats[direction]
        stats.received += 1
        stats.received_bytes += len(data)
        delay, drop, burst = self.schedules[direction].decision(stats.received, now - peer.epoch)
        stats.burst_packets += int(burst)
        if drop:
            stats.dropped += 1
            return
        if len(self.queue) >= self.max_queue:
            stats.overflow += 1
            return
        stats.requested_delay.add(delay)
        self.counter += 1
        heapq.heappush(self.queue, (now + delay / 1000, self.counter, peer, direction, data, now))
        self.peak_queue = max(self.peak_queue, len(self.queue))

    def _run(self):
        try:
            while not self.stopping.is_set():
                now = time.monotonic()
                while self.queue and self.queue[0][0] <= now:
                    due, _, peer, direction, data, received = heapq.heappop(self.queue)
                    stats = peer.stats[direction]
                    try:
                        sent = (peer.upstream.send(data) if direction == "uplink" else
                                self.frontend.sendto(data, peer.endpoint))
                        if sent != len(data):
                            raise OSError("Partial UDP send")
                        stats.forwarded += 1
                        stats.forwarded_bytes += len(data)
                        stats.actual_delay.add((now - received) * 1000)
                        stats.overshoot.add((now - due) * 1000)
                    except OSError:
                        stats.send_errors += 1
                    now = time.monotonic()
                timeout = max(0, min(.05, self.queue[0][0] - now)) if self.queue else .05
                for key, _ in self.selector.select(timeout):
                    try:
                        data, endpoint = key.fileobj.recvfrom(65535)
                    except BlockingIOError:
                        continue
                    now = time.monotonic()
                    if key.data is None:
                        peer = self._accept(data, endpoint, now)
                        if peer is not None:
                            self._enqueue(peer, "uplink", data, now)
                    else:
                        self._enqueue(key.data, "downlink", data, now)
        except Exception as error:
            # Socket/type errors are useful; never include datagram bytes.
            self.error = type(error).__name__ + ": " + str(error)
        finally:
            for _, _, peer, direction, _, _ in self.queue:
                peer.stats[direction].shutdown_discarded += 1
            self.queue.clear()
            for peer in self.peers.values():
                peer.upstream.close()
            self.frontend.close()
            self.selector.close()
            self.stopped = time.monotonic()

    def report(self):
        if self.thread is not None and self.thread.is_alive():
            raise RuntimeError("Stop the relay before collecting final aggregate statistics")
        return {"kind": "deterministic-ipv6-udp-jitter", "frontendEndpoint": self.endpoint,
                "upstreamEndpoint": f"udp://[{self.upstream_host}]:{self.upstream_port}",
                "roomId": self.room_id, "roomGeneration": self.room_generation,
                "durationSeconds": (self.stopped or time.monotonic()) - self.started if self.started else 0,
                "schedules": {name: value.report() for name, value in self.schedules.items()},
                "peerCount": len(self.peers), "blockedPackets": self.blocked, "peakQueuePackets": self.peak_queue,
                "queueCapacityPackets": self.max_queue, "error": self.error,
                "peers": [{"index": index, **{name: stats.report() for name, stats in peer.stats.items()}}
                          for index, peer in enumerate(self.peers.values(), 1)],
                "scope": "Only the selected fixture handshake and allowed client addresses are forwarded. "
                         "Per-client upstream sockets preserve room host endpoint identity. Payloads are unchanged and never recorded. "
                         "Delay decisions repeat by per-direction packet index; exact app packet timing is not a replay."}


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--bind-host", required=True, help="Explicit Mac stable global IPv6 address")
    parser.add_argument("--listen-port", type=int, default=17082)
    parser.add_argument("--upstream", required=True, help="udp://[stable IPv6]:room UDP port")
    parser.add_argument("--room-id", required=True)
    parser.add_argument("--room-generation", type=int, required=True)
    parser.add_argument("--allow-client", action="append", required=True, help="Allowed phone IPv6; repeat for temporary addresses")
    parser.add_argument("--uplink-delays-ms", type=delays, default=(5, 20, 5, 35))
    parser.add_argument("--downlink-delays-ms", type=delays, default=(5, 70, 10, 45))
    parser.add_argument("--burst-period-ms", type=float, default=8000)
    parser.add_argument("--burst-duration-ms", type=float, default=350)
    parser.add_argument("--burst-delays-ms", type=delays, default=(100, 140))
    parser.add_argument("--loss-every", type=int, default=0, help="Drop every Nth packet separately in each direction/peer; 0 disables")
    parser.add_argument("--duration", type=float, default=90, help="Maximum lifetime in seconds")
    parser.add_argument("--report", type=Path, required=True)
    args = parser.parse_args()
    if not 0 < args.duration <= 3600:
        parser.error("duration must be within 0..3600 seconds")
    endpoint = urlparse(args.upstream)
    if endpoint.scheme != "udp" or not endpoint.hostname or not endpoint.port:
        parser.error("Use udp://[IPv6]:port for upstream")
    if not ipaddress.IPv6Address(args.bind_host).is_global:
        parser.error("The standalone relay requires an explicit stable global IPv6 bind address")
    common = dict(burst_period_ms=args.burst_period_ms, burst_duration_ms=args.burst_duration_ms,
                  burst_delays_ms=args.burst_delays_ms, loss_every=args.loss_every)
    proxy = UdpJitterProxy(args.bind_host, endpoint.hostname, endpoint.port, args.room_id, args.room_generation,
                           args.allow_client, args.listen_port,
                           Schedule(args.uplink_delays_ms, **common), Schedule(args.downlink_delays_ms, **common))
    interrupted = threading.Event()
    for signum in (signal.SIGINT, signal.SIGTERM):
        signal.signal(signum, lambda *_: interrupted.set())
    try:
        proxy.start()
        print("UDP_JITTER_READY " + proxy.endpoint, flush=True)
        deadline = time.monotonic() + args.duration
        while time.monotonic() < deadline and not interrupted.wait(.1):
            proxy.check()
    finally:
        proxy.stop()
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(json.dumps(proxy.report(), indent=2) + "\n", encoding="utf-8")
    proxy.check()


if __name__ == "__main__":
    main()
