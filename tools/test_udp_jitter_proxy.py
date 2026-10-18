#!/usr/bin/env python3
"""Low-volume IPv6 loopback checks; no phone or live room service is used."""
from __future__ import annotations

import json
from pathlib import Path
import socket
import struct
import sys
import time
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from udp_jitter_proxy import Schedule, UdpJitterProxy


ROOM = "LOOPBACK_FIXTURE_ONLY"
GENERATION = 7
NO_DELAY = Schedule((0,), burst_period_ms=0, burst_duration_ms=0, burst_delays_ms=(0,))


def varint(value):
    result = bytearray()
    while value >= 128:
        result.append((value & 127) | 128)
        value >>= 7
    result.append(value)
    return bytes(result)


def field(number, value):
    if isinstance(value, bytes):
        return varint(number << 3 | 2) + varint(len(value)) + value
    return varint(number << 3) + varint(value)


def checksum(data):
    # The fixture is independently encoded from the shared C# wire definition.
    result = 255
    for byte in data:
        result ^= byte
        for _ in range(8):
            result = (result >> 1) ^ (224 if result & 1 else 0)
    return result ^ 255


def packet(connection_id, body=b"", sequence=1, flags=1, version=3):
    header = struct.pack("!4sBBIHHIH", b"BALL", version, flags, connection_id, sequence, 0, 0, len(body))
    if version == 3:
        header += struct.pack("!QQ", 0x1020304050607080, 0x8070605040302010)
    encoded = header + body
    return encoded + bytes((checksum(encoded),))


def hello(connection_id, room=ROOM, generation=GENERATION, version=3):
    # An inert test marker, never a signed admission ticket.
    room_hello = field(1, b"opaque-loopback-marker") + field(2, 1) + field(4, 1)
    envelope = field(1, 1) + field(2, room.encode()) + field(3, generation) + field(10, room_hello)
    return packet(connection_id, envelope, sequence=0, flags=3, version=version)


class ScheduleChecks(unittest.TestCase):
    def test_cycle_drop_and_burst_decisions_are_explicit(self):
        schedule = Schedule((5, 70, 10), burst_period_ms=1000, burst_duration_ms=300,
                            burst_delays_ms=(100, 140), loss_every=3)
        self.assertEqual(schedule.decision(1, 0), (5, False, False))
        self.assertEqual(schedule.decision(2, .5), (70, False, False))
        self.assertEqual(schedule.decision(3, .6), (10, True, False))
        self.assertEqual(schedule.decision(1, .75), (100, False, True))
        self.assertEqual(schedule.decision(2, .99), (140, False, True))
        self.assertEqual(schedule.decision(3, .99), (100, True, True))
        self.assertEqual(schedule.decision(4, 1.01), (5, False, False))
        self.assertEqual(schedule.decision(1, 8.75), (100, False, True))
        self.assertEqual(schedule.report()["dropEveryPackets"], 3)

    def test_invalid_schedules_and_unbounded_socket_configuration_rejected(self):
        for configuration in ({"delays_ms": ()}, {"burst_delays_ms": ()},
                              {"delays_ms": (-1,)}, {"delays_ms": (2001,)},
                              {"burst_period_ms": 10, "burst_duration_ms": 11}, {"loss_every": -1}):
            with self.subTest(configuration=configuration), self.assertRaises(ValueError):
                Schedule(**configuration)
        valid = dict(bind_host="::1", upstream_host="::1", upstream_port=12345,
                     room_id=ROOM, room_generation=GENERATION, allowed_clients=["::1"])
        for configuration in ({"bind_host": "::"}, {"upstream_host": "::"},
                              {"max_clients": 3}, {"max_queue": 0}, {"allowed_clients": []}):
            with self.subTest(configuration=configuration), self.assertRaises(ValueError):
                UdpJitterProxy(**(valid | configuration))


class Ipv6LoopbackChecks(unittest.TestCase):
    def setUp(self):
        try:
            self.backend = self.new_socket()
        except OSError as error:
            self.skipTest(f"IPv6 loopback unavailable: {error}")
        self.backend.settimeout(1.5)
        self.addCleanup(self.backend.close)

    @staticmethod
    def new_socket():
        result = socket.socket(socket.AF_INET6, socket.SOCK_DGRAM)
        try:
            result.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
            result.bind(("::1", 0))
        except BaseException:
            result.close()
            raise
        return result

    def start_proxy(self, **configuration):
        self.proxy = UdpJitterProxy("::1", "::1", self.backend.getsockname()[1], ROOM, GENERATION,
                                    ["::1"], uplink=configuration.pop("uplink", NO_DELAY),
                                    downlink=configuration.pop("downlink", NO_DELAY), **configuration).start()
        self.addCleanup(self.proxy.stop)
        return self.proxy

    def client(self):
        result = self.new_socket()
        result.connect(("::1", self.proxy.listen_port))
        result.settimeout(1.5)
        self.addCleanup(result.close)
        return result

    def eventually(self, predicate, timeout=1.5):
        deadline = time.monotonic() + timeout
        while not predicate():
            self.proxy.check()
            if time.monotonic() >= deadline:
                self.fail("Timed out waiting for the loopback relay")
            time.sleep(.005)

    def assert_no_packet(self, source):
        previous = source.gettimeout()
        source.settimeout(.12)
        try:
            with self.assertRaises(socket.timeout):
                source.recvfrom(65535)
        finally:
            source.settimeout(previous)

    def accept(self, client, connection_id=101, version=3):
        opening = hello(connection_id, version=version)
        client.send(opening)
        received, endpoint = self.backend.recvfrom(65535)
        self.assertEqual(received, opening)
        return endpoint

    def test_two_clients_binary_bytes_and_fixed_reply_source(self):
        proxy = self.start_proxy()
        clients = [self.client(), self.client()]
        openings = [hello(101, version=2), hello(202, version=3)]
        for client, opening in zip(clients, openings):
            client.send(opening)
        routes = {}
        for _ in clients:
            received, endpoint = self.backend.recvfrom(65535)
            self.assertIn(received, openings)
            routes[openings.index(received)] = endpoint
            self.assertEqual(endpoint[0], "::1")
        self.assertEqual(len(routes), 2)
        self.assertNotEqual(routes[0][1], routes[1][1])
        for index, client in enumerate(clients):
            upstream = packet((index + 1) * 101, b"\0\xff\x80upstream:" + bytes((index,)), version=2 + index)
            client.send(upstream)
            received, endpoint = self.backend.recvfrom(65535)
            self.assertEqual(received, upstream)
            self.assertEqual(endpoint, routes[index])
            downstream = packet((index + 1) * 101, b"\xff\0\x80downstream:" + bytes((index,)))
            self.backend.sendto(downstream, endpoint)
            received, source = client.recvfrom(65535)
            self.assertEqual(received, downstream)
            self.assertEqual(source[:2], ("::1", proxy.listen_port))
            self.assert_no_packet(clients[1 - index])
        proxy.stop()
        proxy.check()
        report = proxy.report()
        self.assertEqual(report["peerCount"], 2)
        self.assertEqual(report["blockedPackets"], 0)
        self.assertEqual([peer["uplink"]["forwardedPackets"] for peer in report["peers"]], [2, 2])
        self.assertEqual([peer["downlink"]["forwardedPackets"] for peer in report["peers"]], [1, 1])
        self.assertNotIn("opaque-loopback-marker", json.dumps(report))

    def test_uplink_one_hundred_percent_drop(self):
        proxy = self.start_proxy(uplink=Schedule((0,), burst_period_ms=0, burst_duration_ms=0, loss_every=1))
        client = self.client()
        client.send(hello(101))
        self.eventually(lambda: len(proxy.peers) == 1 and next(iter(proxy.peers.values())).stats["uplink"].dropped == 1)
        self.assert_no_packet(self.backend)
        peer = next(iter(proxy.peers.values()))
        # The reverse path remains usable even though every uplink is dropped.
        response = packet(101, b"downlink-remains-independent")
        self.backend.sendto(response, peer.upstream.getsockname())
        self.assertEqual(client.recv(65535), response)
        proxy.stop()
        report = proxy.report()["peers"][0]
        self.assertEqual(report["uplink"]["intentionalDrops"], 1)
        self.assertEqual(report["uplink"]["forwardedPackets"], 0)
        self.assertEqual(report["downlink"]["forwardedPackets"], 1)

    def test_downlink_one_hundred_percent_drop(self):
        proxy = self.start_proxy(downlink=Schedule((0,), burst_period_ms=0, burst_duration_ms=0, loss_every=1))
        client = self.client()
        remote = self.accept(client)
        self.backend.sendto(packet(101, b"intentionally-dropped"), remote)
        self.eventually(lambda: next(iter(proxy.peers.values())).stats["downlink"].dropped == 1)
        self.assert_no_packet(client)
        followup = packet(101, b"uplink-remains-independent")
        client.send(followup)
        self.assertEqual(self.backend.recv(65535), followup)
        proxy.stop()
        report = proxy.report()["peers"][0]
        self.assertEqual(report["downlink"]["intentionalDrops"], 1)
        self.assertEqual(report["downlink"]["forwardedPackets"], 0)
        self.assertEqual(report["uplink"]["forwardedPackets"], 2)

    def test_delay_cycle_reorders_both_directions_without_changing_bytes(self):
        reorder = Schedule((0, 120, 0), burst_period_ms=0, burst_duration_ms=0)
        proxy = self.start_proxy(uplink=reorder, downlink=reorder)
        client = self.client()
        remote = self.accept(client)
        opening_reply = packet(101, b"opening-reply")
        self.backend.sendto(opening_reply, remote)
        self.assertEqual(client.recv(65535), opening_reply)
        packets = [packet(101, b"\0\xff-first", sequence=2), packet(101, b"\xff\0-second", sequence=3)]
        started = time.monotonic()
        for encoded in packets:
            client.send(encoded)
        self.assertEqual(self.backend.recv(65535), packets[1])
        self.assertEqual(self.backend.recv(65535), packets[0])
        self.assertGreaterEqual(time.monotonic() - started, .10)
        started = time.monotonic()
        for encoded in packets:
            self.backend.sendto(encoded, remote)
        self.assertEqual(client.recv(65535), packets[1])
        self.assertEqual(client.recv(65535), packets[0])
        self.assertGreaterEqual(time.monotonic() - started, .10)
        proxy.stop()
        for direction in ("uplink", "downlink"):
            stats = proxy.report()["peers"][0][direction]
            self.assertEqual(stats["forwardedPackets"], 3)
            self.assertEqual(stats["requestedDelayMillis"]["maximum"], 120)
            self.assertGreaterEqual(stats["actualDelayMillis"]["maximum"], 100)
            self.assertEqual(stats["intentionalDrops"], 0)

    def test_wrong_room_generation_and_changed_connection_are_blocked(self):
        proxy = self.start_proxy()
        client = self.client()
        invalid_openings = [hello(101, room="OTHER_FIXTURE"), hello(101, generation=GENERATION + 1),
                            hello(0), packet(101, b"not-a-handshake"), b"not-BALL\0\xff"]
        for encoded in invalid_openings:
            client.send(encoded)
        self.eventually(lambda: proxy.blocked == len(invalid_openings))
        self.assertEqual(len(proxy.peers), 0)
        self.assert_no_packet(self.backend)
        remote = self.accept(client)
        invalid_after_opening = [packet(202, b"changed-id"), hello(101, room="OTHER_FIXTURE"),
                                 hello(101, generation=GENERATION + 1)]
        for encoded in invalid_after_opening:
            client.send(encoded)
        valid_duplicate = hello(101)
        client.send(valid_duplicate)
        received, actual_remote = self.backend.recvfrom(65535)
        self.assertEqual(received, valid_duplicate)
        self.assertEqual(actual_remote, remote)
        self.eventually(lambda: proxy.blocked == len(invalid_openings) + len(invalid_after_opening))
        self.assert_no_packet(self.backend)
        self.assertEqual(len(proxy.peers), 1)

    def test_client_allowlist_and_maximum_clients_are_enforced(self):
        proxy = self.start_proxy()
        clients = [self.client(), self.client(), self.client()]
        for index in range(2):
            self.accept(clients[index], connection_id=101 + index)
        clients[2].send(hello(103))
        self.eventually(lambda: proxy.blocked == 1)
        self.assert_no_packet(self.backend)
        self.assertEqual(len(proxy.peers), 2)
        proxy.stop()
        denied = UdpJitterProxy("::1", "::1", self.backend.getsockname()[1], ROOM, GENERATION,
                                ["2001:db8::123"], uplink=NO_DELAY, downlink=NO_DELAY).start()
        self.addCleanup(denied.stop)
        clients[2].connect(("::1", denied.listen_port))
        clients[2].send(hello(103))
        deadline = time.monotonic() + 1.5
        while denied.blocked != 1 and time.monotonic() < deadline:
            denied.check()
            time.sleep(.005)
        self.assertEqual(denied.blocked, 1)
        self.assertEqual(len(denied.peers), 0)
        self.assert_no_packet(self.backend)

    def test_bounded_queue_shutdown_discards_pending_and_releases_ports(self):
        slow = Schedule((1000,), burst_period_ms=0, burst_duration_ms=0)
        proxy = self.start_proxy(uplink=slow, max_queue=2)
        client = self.client()
        client.send(hello(101))
        for index in range(5):
            client.send(packet(101, bytes((index,)), sequence=index + 1))
        self.eventually(lambda: len(proxy.peers) == 1 and next(iter(proxy.peers.values())).stats["uplink"].received == 6)
        ports = [proxy.listen_port, next(iter(proxy.peers.values())).upstream.getsockname()[1]]
        self.assertEqual(len(proxy.queue), 2)
        self.assertEqual(proxy.peak_queue, 2)
        with self.assertRaises(RuntimeError):
            proxy.report()
        proxy.stop()
        proxy.check()
        report = proxy.report()
        stats = report["peers"][0]["uplink"]
        self.assertEqual(report["queueCapacityPackets"], 2)
        self.assertEqual(stats["receivedPackets"], 6)
        self.assertEqual(stats["queueOverflowDrops"], 4)
        self.assertEqual(stats["forwardedPackets"], 0)
        self.assertEqual(stats["shutdownDiscardedPackets"], 2)
        self.assertFalse(proxy.thread.is_alive())
        self.assertEqual(proxy.queue, [])
        self.assertEqual(proxy.frontend.fileno(), -1)
        self.assertTrue(all(peer.upstream.fileno() == -1 for peer in proxy.peers.values()))
        for port in ports:
            with socket.socket(socket.AF_INET6, socket.SOCK_DGRAM) as released:
                released.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
                released.bind(("::1", port))
        self.assert_no_packet(self.backend)


if __name__ == "__main__":
    unittest.main(verbosity=2)
