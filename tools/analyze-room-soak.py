#!/usr/bin/env python3
"""Independently check Ball.RoomSoak evidence; samples/events are streamed.

Exit 0: required gates for this scope passed. Exit 1: failed/missing coverage.
Exit 2: invalid input/CLI or output already exists. report.passed is ignored.
"""
import argparse
import datetime as dt
import hashlib
import json
import math
from pathlib import Path
import sys


class InputError(Exception):
    pass


def workload_contract(requested, manifest, scenario):
    """Keep old fifty-seat reports' original gates; new runs are explicit."""
    legacy = not any(k in requested or k in manifest for k in ("payload", "workload", "cameraAspect"))
    if legacy:
        mode, capacity, payload, workload = "free", 50, "legacy", "mixed"
        if manifest.get("mode", mode) != mode or manifest.get("capacityPlayers", capacity) != capacity:
            raise InputError("Unknown historical workload contract")
    else:
        for key in ("mode", "capacityPlayers", "payload", "workload", "cameraAspect"):
            if key not in requested or requested[key] != manifest.get(key):
                raise InputError("Manifest/report workload mismatch: " + key)
        mode, capacity, payload, workload = [requested[k] for k in ("mode", "capacityPlayers", "payload", "workload")]
        if not integer(capacity) or mode not in ("free", "teams") or (capacity != 40 if mode == "teams" else capacity not in (50, 60)):
            raise InputError("Invalid production capacity/mode")
        if payload not in ("normal", "legacy") or workload not in ("mixed", "movement"):
            raise InputError("Invalid payload/workload")
        if not finite(requested["cameraAspect"]) or not .25 <= requested["cameraAspect"] <= 8:
            raise InputError("Invalid camera aspect")
    if not integer(requested["clients"]) or not 2 <= requested["clients"] <= capacity:
        raise InputError("Client count exceeds selected capacity")
    if scenario == "dense-capacity" and requested["clients"] != capacity:
        raise InputError("Dense capacity requires every selected client")
    packing = None
    if "ownedPacking" in requested or "ownedPacking" in manifest:
        if "ownedPacking" not in requested or requested["ownedPacking"] != manifest.get("ownedPacking") or \
                requested["ownedPacking"] not in ("on", "off", "auto"):
            raise InputError("Manifest/report ownedPacking mismatch or invalid mode")
        packing = requested["ownedPacking"]
        if payload == "legacy" and packing != "off":
            raise InputError("Legacy payload requires ownedPacking off")
    rules_version = requested.get("rulesVersion", 1)
    if rules_version != manifest.get("rulesVersion", 1) or rules_version not in (1, 2):
        raise InputError("Unknown or mismatched rules version")
    if rules_version == 2:
        if requested.get("durationSeconds") != 720 or manifest.get("durationSeconds") != 720 or capacity != (40 if mode == "teams" else 50):
            raise InputError("Rules v2 requires free50/teams40 and 720s")
    production = 40 if mode == "teams" else 50 if rules_version == 2 else 60
    full = scenario == "ordinary" and (requested["clients"], requested["rounds"], requested["roundSeconds"]) == (capacity, 3, 600)
    full = full and (legacy or capacity == production and payload == "normal" and workload == "mixed")
    scope = "synthetic_dense_capacity_pilot" if scenario == "dense-capacity" else (
        "three_round_30_minute_host_soak" if full else "ordinary_movement_pressure" if workload == "movement" else
        "ordinary_legacy_payload_comparison" if not legacy and payload == "legacy" else
        "ordinary_free50_compatibility" if not legacy and capacity != production else "ordinary_short_pilot")
    return dict(legacy=legacy, mode=mode, capacity=capacity, payload=payload, workload=workload, full=full, scope=scope,
                owned_packing=packing,
                mixed=workload == "mixed", normal=not legacy and payload == "normal",
                requires_splits=workload == "mixed" or scenario == "dense-capacity",
                dense_seed=400 if legacy else capacity * 8, dense_target=600 if legacy else capacity * 16)


def packing_participant_valid(mode, participant):
    fields = ("packedOwnedPhysicsRequested", "packedOwnedPhysics", "packedOwnedPhysicsScene")
    if not all(type(participant.get(key)) is bool for key in fields):
        return False
    requested, connection, scene = [participant[key] for key in fields]
    return requested == (mode != "off") and connection == scene and \
        (connection if mode == "on" else not connection if mode == "off" else True)


def packing_payload_totals(room):
    """No absent counter is a fabricated zero; old all-missing schema is distinct."""
    if "scenePayloadSubmissions" not in room:
        return None, "missing"
    scene = room["scenePayloadSubmissions"]
    if not isinstance(scene, dict):
        return None, "invalid"
    totals, present = {}, 0
    valid = shape_valid = True
    for kind in ("baseline", "delta"):
        stages = scene.get(kind)
        for stage in ("attempted", "accepted", "notFullyAccepted"):
            value = stages.get(stage) if isinstance(stages, dict) else None
            if not isinstance(value, dict):
                valid = shape_valid = False
                continue
            keys = ("packedMessages", "packedPhysicsPayloadBytes")
            present += sum(key in value for key in keys)
            if not all(key in value and integer(value[key]) for key in keys):
                valid = False
                continue
            totals[kind + "." + stage] = {key: value[key] for key in keys}
    if present == 0:
        return None, "missing" if shape_valid else "invalid"
    return (totals, "present") if valid else (None, "invalid")


def packing_payload_valid(mode, room, negotiated):
    totals, status = packing_payload_totals(room)
    if status != "present":
        # A genuinely old server can omit all new counters only when auto
        # actually fell back. A partial/malformed new counter set never passes.
        return status == "missing" and mode == "auto" and not negotiated
    if mode == "off":
        return all(value["packedMessages"] == value["packedPhysicsPayloadBytes"] == 0 for value in totals.values())
    return True


def packing_active_delta_observed(start, end):
    before, before_status = packing_payload_totals(start)
    after, after_status = packing_payload_totals(end)
    return before_status == after_status == "present" and \
        after["delta.accepted"]["packedMessages"] > before["delta.accepted"]["packedMessages"]


def action_totals_match(contract, metrics, submitted, processed):
    value = metrics["splitRequested"]
    return ((value > 0) if contract["requires_splits"] else value == 0) and \
        value == metrics["splitSubmitted"] == metrics["splitProcessed"] == submitted == processed and \
        ((metrics["feedSubmitted"] > 0) if contract["mixed"] else metrics["feedSubmitted"] == 0)


def dense_evidence(contract, before, after, seconds):
    target = contract["dense_target"]
    left = [x for x in before["coverage"] if x["atLeastBodies"] == target]
    right = [x for x in after["coverage"] if x["atLeastBodies"] == target]
    births = after["transitions"]["bodyBorn"] - before["transitions"]["bodyBorn"]
    fraction = None
    if len(left) == len(right) == 1 and seconds > 0:
        fraction = (right[0]["wallMillis"] - left[0]["wallMillis"]) / (seconds * 1000)
    valid = before["current"]["bodies"] == contract["dense_seed"] and births >= contract["dense_seed"] and \
        finite(fraction) and .8 <= fraction <= 1.01
    return valid, dict(initial=before["current"]["bodies"], births=births, targetBodies=target, wallFraction=fraction)


def finite(v):
    return isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(v)


def integer(v):
    return isinstance(v, int) and not isinstance(v, bool) and v >= 0


def close(a, b):
    return finite(a) and finite(b) and math.isclose(a, b, rel_tol=1e-8, abs_tol=1e-6)


def reject_constant(v):
    raise InputError("Non-finite JSON number: " + v)


def parse_float(v):
    number = float(v)
    if not math.isfinite(number):
        raise InputError("Non-finite JSON number: " + v)
    return number


def decode(raw, label):
    try:
        v = json.loads(raw, parse_constant=reject_constant, parse_float=parse_float)
    except (ValueError, UnicodeError) as error:
        raise InputError(f"{label}: {error}") from error
    if not isinstance(v, dict):
        raise InputError(label + ": expected a JSON object")
    return v


def sha256_file(path):
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for chunk in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


class Gate:
    def __init__(self, name, required=True, scope=""):
        self.name, self.required, self.scope = name, required, scope
        self.checks = self.failures = 0
        self.examples = []

    def check(self, valid, detail):
        self.checks += 1
        if not valid:
            self.failures += 1
            if len(self.examples) < 12:
                self.examples.append(detail)

    def result(self):
        return dict(name=self.name, required=self.required, scope=self.scope,
                    status="fail" if self.failures else "pass" if self.checks else "not_covered",
                    checks=self.checks, failedChecks=self.failures, examples=self.examples)


class Analysis:
    def __init__(self, root):
        self.root, self.gates = root, {}
        self.report = decode((root / "report.json").read_bytes(), "report.json")
        self.manifest = decode((root / "manifest.json").read_bytes(), "manifest.json")
        self.scenario = self.manifest["scenario"]
        if self.scenario not in ("ordinary", "dense-capacity"):
            raise InputError("Unknown scenario")
        self.requested = self.report["requested"]
        self.clients, self.count, self.seconds = [self.requested[k] for k in ("clients", "rounds", "roundSeconds")]
        if not all(integer(v) and v > 0 for v in (self.clients, self.count, self.seconds)):
            raise InputError("Invalid requested clients/rounds/roundSeconds")
        self.contract = workload_contract(self.requested, self.manifest["requested"], self.scenario)
        self.full = self.contract["full"]
        self.pid = self.report["host"]["pid"]
        self.rounds, self.epochs, self.peers = {}, {}, {}
        self.lines_count, self.digests = {}, {}
        self.samples_count = self.histograms_count = 0
        self.last_wall = None
        self.process_first = self.process_last = None
        self.process_peaks = {}
        self.sessions, self.stops, self.submitted, self.processed = {}, {}, {}, {}
        self.recoveries, self.stalls = {}, {}
        self.host_starts = self.host_stops = 0
        self.status_starts, self.status_ends = {}, {}

    def gate(self, name, required=True, scope=""):
        if name not in self.gates:
            self.gates[name] = Gate(name, required, scope)
        return self.gates[name]

    def lines(self, name):
        digest, count = hashlib.sha256(), 0
        with (self.root / name).open("rb") as source:
            for count, raw in enumerate(source, 1):
                digest.update(raw)
                if not raw.strip():
                    raise InputError(f"{name}:{count}: blank evidence line")
                yield count, decode(raw, f"{name}:{count}")
        self.lines_count[name], self.digests[name] = count, digest.hexdigest()

    def histogram(self, h, label):
        g = self.gate("histogram_integrity", scope="All raw runtime/report histograms; nearest-rank bucket upper bounds")
        self.histograms_count += 1
        n, bounds, counts = h["samples"], h["upperBounds"], h["bucketCounts"]
        valid = integer(n) and isinstance(bounds, list) and isinstance(counts, list) and len(bounds) == len(counts) > 0
        valid = valid and all(finite(v) and v >= 0 and (i == 0 or v > bounds[i-1]) for i, v in enumerate(bounds))
        valid = valid and all(integer(v) for v in counts) and integer(h["overflow"]) and integer(h["invalidSamples"])
        g.check(valid, label + ": valid bucket schema")
        if not valid:
            return
        g.check(sum(counts) + h["overflow"] == n, label + ": count conservation")
        g.check(h["invalidSamples"] == 0, label + ": invalid observations")
        stats = ("minimum", "maximum", "mean", "p50UpperBound", "p95UpperBound", "p99UpperBound")
        if n == 0:
            g.check(all(h[k] is None for k in stats) and h["sum"] == 0, label + ": empty statistics must be null")
        else:
            valid = all(finite(h[k]) for k in stats) and finite(h["sum"])
            g.check(valid, label + ": finite statistics")
            if not valid:
                return
            g.check(0 <= h["minimum"] <= h["mean"] <= h["maximum"] and close(h["mean"], h["sum"] / n), label + ": range/mean")
            for name, fraction in (("p50UpperBound", .5), ("p95UpperBound", .95), ("p99UpperBound", .99)):
                expected, total = h["maximum"], 0
                for upper, count in zip(bounds, counts):
                    total += count
                    if total >= math.ceil(n * fraction):
                        expected = upper
                        break
                g.check(close(h[name], expected), label + ": " + name)
        previous = n
        for name, threshold in (("over12ms", 12000), ("over20ms", 20000), ("over40ms", 40000)):
            value = h[name]
            if h["unit"] != "microseconds":
                g.check(value is None, label + ": non-time " + name + " must be null")
                continue
            g.check(integer(value) and value <= previous, label + ": " + name)
            if integer(value):
                previous = value
            if threshold in bounds:
                expected = sum(c for b, c in zip(bounds, counts) if b > threshold) + h["overflow"]
                g.check(value == expected, label + ": exact strict threshold " + name)

    def histograms(self, value, label):
        if isinstance(value, dict):
            if {"upperBounds", "bucketCounts", "samples", "unit"}.issubset(value):
                self.histogram(value, label)
            else:
                for key, child in value.items():
                    self.histograms(child, label + "." + key)
        elif isinstance(value, list):
            for index, child in enumerate(value):
                self.histograms(child, f"{label}[{index}]")

    def entities(self, v, label):
        fields = ("bodies", "food", "feed", "viruses")
        self.gate("entity_counts").check(all(integer(v[k]) for k in fields) and v["total"] == sum(v[k] for k in fields),
                                         label + ": current entity sum")

    def room(self, room, label):
        identity = (room["roomId"], room["roomGeneration"])
        a, timing = room["authority"], room["timings"]
        advanced, samples = room["advancedTicks"], timing["simulation"]["samples"]
        g = self.gate("simulation_observation", scope="Per room id/generation; a concurrent Step may be one observation ahead")
        g.check(integer(advanced) and integer(samples) and abs(samples - advanced) <= 1 and abs(a["samples"] - advanced) <= 1,
                label + ": Step/authority/advanced count skew exceeds one")
        g.check(timing["actorWork"]["samples"] == advanced and a["bodyCount"]["samples"] == a["samples"],
                label + ": actor/body histogram samples")
        previous, current = self.epochs.get(identity), (room["sampleTick"], advanced, samples, a["samples"])
        if previous:
            self.gate("room_epoch_consistency").check(all(x >= y for x, y in zip(current, previous)),
                                                       label + ": cumulative room-epoch counters regressed")
        self.epochs[identity] = current
        self.entities(a["current"], label + ".authority")
        owners = a["perOwnerBodies"]
        self.gate("entity_counts").check(all(integer(v) for v in owners) and sum(owners) == a["current"]["bodies"] and
            sum(v > 0 for v in owners) == a["current"]["playersWithBodies"], label + ": per-owner totals")
        if not self.contract["legacy"]:
            self.gate("client_population").check(len(owners) == self.contract["capacity"] and all(v <= 16 for v in owners),
                label + ": authoritative selected capacity and fragment limit")

    @staticmethod
    def socket_conservation(socket, g, label):
        for suffix in ("Datagrams", "DatagramBytes"):
            queued = socket["txQueued" + suffix]
            removed = sum(socket["tx" + stage + suffix] for stage in ("SocketCompleted", "SocketFailed", "Abandoned"))
            g.check(queued == removed, label + ": final queued/completed/failed/abandoned " + suffix)

    def transport(self, runtime, label, final=False):
        t = runtime["transport"]
        self.gate("closed_peer_retention").check(t["closedPeersDropped"] == 0, label + ": ring dropped closed-peer evidence")
        for peer in t["activePeers"] + t["closedPeers"]:
            self.entities(peer["view"]["current"], label + ".peer." + peer["peerId"])
            previous = self.peers.get(peer["peerId"])
            if previous and previous["firstCommitted"]:
                keys = ("roomId", "roomGeneration", "sessionGeneration", "playerSlot", "transport", "role")
                self.gate("room_epoch_consistency").check(all(peer[k] == previous[k] for k in keys),
                                                          label + ": committed peer identity reused across epochs")
            self.peers[peer["peerId"]] = peer
        if not final:
            return
        g = self.gate("final_udp_conservation", scope="OS-completed encoded datagram bytes; queue-rejected entries were never queued")
        udp = t["totals"]["udp"]
        self.socket_conservation(udp, g, label + ".global")
        for group, expected in (("completedByReason", {"FirstReliable", "RetryRto", "RetryFast", "LatestState", "AckOnly", "HandshakeAck", "WebSocket"}),
                                ("completedByAppClass", {"Other", "Baseline", "Delta", "InputResult", "ControlResult", "Heartbeat", "Ended", "Error", "Hello"})):
            rows = udp[group]
            g.check(len(rows) == len(expected) and {r["kind"] for r in rows} == expected, label + ": unique " + group)
            g.check(sum(r["packets"] for r in rows) == udp["txSocketCompletedDatagrams"] and
                sum(r["bytes"] for r in rows) == udp["txSocketCompletedDatagramBytes"], label + ": completed " + group + " packet/byte sums")
        for peer in t["closedPeers"]:
            if peer["transport"] != "udp":
                continue
            socket, backlog, meter = peer["counters"]["socket"], peer["backlog"], peer["bandwidth"]
            self.socket_conservation(socket, g, label + ".peer." + peer["peerId"])
            g.check(backlog["outstandingMessagesOrDatagrams"] == backlog["outstandingBytes"] == backlog["sendInFlight"] == 0,
                    label + ": archived peer retains outstanding sends")
            g.check(meter["completeWindows"] == meter["all"]["samples"] == meter["baseline"]["samples"] and
                meter["all"]["sum"] + meter["partialWindowBytes"] == socket["txSocketCompletedDatagramBytes"],
                label + ": full plus partial bandwidth windows conserve completed bytes")

    def process(self, runtime, label):
        p = runtime["process"]
        if self.process_last:
            self.gate("process_counter_consistency", scope="Whole host process, memory is a gauge").check(
                p["cpuMillis"] >= self.process_last["cpuMillis"] and p["allocatedBytes"] >= self.process_last["allocatedBytes"] and
                all(a >= b for a, b in zip(p["gcCollections"], self.process_last["gcCollections"])), label + ": process counters regressed")
        self.process_first = self.process_first or p
        self.process_last = p
        for key in ("workingSetBytes", "managedHeapBytes"):
            self.process_peaks[key] = max(self.process_peaks.get(key, 0), p[key])

    def samples(self):
        active = {"active_start", "active", "active_end"}
        phases = active | {"joining", "draining", "deleted"}
        for line, s in self.lines("samples.jsonl"):
            label = f"sample:{line}"
            self.samples_count += 1
            self.gate("schema_identity").check(s["schemaVersion"] == 1 and s["kind"] == "sample" and s["phase"] in phases, label + ": schema/phase")
            self.gate("host_identity").check(s["hostPid"] == self.pid, label + ": PID changed")
            wall = s["wallSeconds"]
            self.gate("sample_cadence").check(finite(wall) and (self.last_wall is None or wall >= self.last_wall), label + ": wall clock regressed")
            self.last_wall = wall
            index, identity = s["roundIndex"], (s["roomId"], s["roomGeneration"])
            state = self.rounds.setdefault(index, {"identity": identity, "starts": 0, "ends": 0, "deleted": 0,
                                                  "players": {}, "observedTicks": {}, "splitMinutes": {}})
            self.gate("room_epoch_consistency").check(state["identity"] == identity and 1 <= index <= self.count, label + ": round changed epoch")
            runtime = s["server"]
            self.gate("schema_identity").check(runtime["schemaVersion"] == 1, label + ": runtime schema")
            self.histograms(runtime, label)
            self.transport(runtime, label)
            self.process(runtime, label)
            matches = [r for r in runtime["rooms"] if (r["roomId"], r["roomGeneration"]) == identity]
            self.gate("room_epoch_consistency").check(len(matches) == (0 if s["phase"] == "deleted" else 1), label + ": matching room presence")
            for room in runtime["rooms"]:
                self.room(room, label)
            if matches:
                ticks = state["observedTicks"].setdefault(matches[0]["sampleTick"], [wall, wall])
                ticks[0], ticks[1] = min(ticks[0], wall), max(ticks[1], wall)
                if self.contract["owned_packing"] is not None:
                    negotiated = state.get("packingEnabledObserved", False) or any(
                        p.get("ready") is True and p.get("packedOwnedPhysics") is True for p in s["participants"])
                    self.gate("owned_packing_payload", scope="First application handoff scene bytes; not socket completion or retransmission").check(
                        packing_payload_valid(self.contract["owned_packing"], matches[0], negotiated),
                        label + ": required new packed counters present/valid; off never emits packed payload; auto missing counters only on old-server fallback")
            if s["phase"] == "deleted":
                state["deleted"] += 1
            players = s["participants"]
            self.gate("client_population").check(len(players) == self.clients and {p["slot"] for p in players} == set(range(self.clients)) and
                s["clients"]["requested"] == self.clients, label + ": participant slots")
            for p in players:
                self.entities(p["view"], label + ".client." + str(p["slot"]))
                prior = state["players"].get(p["slot"])
                fields = ("controlSubmitted", "controlProcessed", "controlRejected", "splitRequested", "splitSubmitted", "splitProcessed",
                          "splitRejected", "stopSubmitted", "stopProcessed", "feedSubmitted")
                self.gate("continuous_workload").check(not p["failure"] and p["controlRejected"] == p["splitRejected"] == 0 and
                    p["controlProcessed"] <= p["controlSubmitted"] and (prior is None or all(p[k] >= prior[k] for k in fields)),
                    label + ": client cumulative control/split counters")
                if self.contract["normal"] and p["ready"]:
                    self.gate("normal_payload").check(all(p.get(k) is True for k in
                        ("ownedPrediction", "actionBirths", "ownedPhysicsPresent", "actionJournalPresent")),
                        label + ": ready client negotiated actual normal owned/action payload")
                if self.contract["owned_packing"] is not None and p["ready"]:
                    self.gate("owned_packing_negotiation", scope="Every ready participant explicitly reports requested, connection and scene capabilities").check(
                        packing_participant_valid(self.contract["owned_packing"], p),
                        label + ": ready packed capability missing or inconsistent with declared on/off/auto")
                    state["packingEnabledObserved"] = state.get("packingEnabledObserved", False) or p.get("packedOwnedPhysics") is True
                if not self.contract["legacy"] and p["ready"]:
                    self.gate("client_population").check(p.get("mode") == self.contract["mode"] and
                        p.get("playersCount") == self.contract["capacity"] and
                        p.get("ownTeam") == (p["slot"] // 5 + 1 if self.contract["mode"] == "teams" else 0),
                        label + ": actual baseline mode/capacity/team membership")
                if s["phase"] in active:
                    committed = any(peer["firstCommitted"] and peer["role"] == "player" and peer["playerSlot"] == p["slot"] and
                        peer["sessionGeneration"] == p["sessionGeneration"] and
                        (peer["roomId"], peer["roomGeneration"]) == identity for peer in runtime["transport"]["activePeers"])
                    negotiating_recovery = p["plannedRecovery"] and p["reconnecting"] and not p["ready"] and not committed
                    self.gate("client_population").check(p["independentControls"] or negotiating_recovery,
                        label + ": independent controls required for ready/committed sessions; only planned uncommitted reconnect may negotiate")
                state["players"][p["slot"]] = p
            if s["phase"] not in active or not matches:
                continue
            room, seconds = matches[0], s["roundSeconds"]
            if "lastActive" in state:
                gap = seconds - state["lastActive"]
                self.gate("sample_cadence").check(0 <= gap <= 2.5, label + f": active gap {gap:.6f}s")
            state["lastActive"] = seconds
            if s["phase"] == "active_start":
                state["starts"] += 1
                state["start"] = {"seconds": seconds, "wall": wall, "room": room,
                                  "unixSeconds": runtime["sampledAtUnixMs"] / 1000}
                state["window"] = {"seconds": seconds, "room": room, "players": players}
                self.gate("client_population").check(s["clients"]["ready"] == self.clients and all(p["ready"] for p in players), label + ": initial commit barrier")
            if "window" in state and seconds - state["window"]["seconds"] >= 60:
                self.window(state["window"], seconds, room, players, label)
                state["window"] = {"seconds": seconds, "room": room, "players": players}
            if s["phase"] == "active_end":
                state["ends"] += 1
                state["end"] = {"seconds": seconds, "wall": wall, "room": room}

    def window(self, start, seconds, room, players, label):
        span = seconds - start["seconds"]
        rate = (room["sampleTick"] - start["room"]["sampleTick"]) / span
        self.gate("tick_rate_60s", required=self.seconds >= 60, scope="Raw authority windows >=60s; all recovery intervals retained").check(
            rate >= 24, label + f": {span:.3f}s rate={rate:.4f}Hz")
        previous = {p["slot"]: p for p in start["players"]}
        for p in players:
            old = previous[p["slot"]]
            self.gate("continuous_workload").check(p["controlProcessed"] - old["controlProcessed"] >= span * 8 and
                all(p[k] > old[k] for k in (("controlSubmitted", "splitRequested", "feedSubmitted", "stopProcessed")
                    if self.contract["mixed"] else ("controlSubmitted", "stopProcessed"))),
                label + ": per-client 60s controls/split/feed/Stop")
        for field, budget in (("simulation", 12000), ("actorWork", 20000)):
            self.budget_delta(start["room"]["timings"][field], room["timings"][field], budget, label + ".60s." + field)

    def budget_delta(self, start, end, budget, label):
        counts = [a - b for a, b in zip(end["bucketCounts"], start["bucketCounts"])]
        n, overflow = end["samples"] - start["samples"], end["overflow"] - start["overflow"]
        g = self.gate("simulation_actor_budget", scope="Per-room cumulative and active/60s delta P99 bucket upper bounds, microseconds")
        g.check(end["unit"] == start["unit"] == "microseconds" and end["upperBounds"] == start["upperBounds"] and n > 0 and
                min(counts + [overflow]) >= 0 and sum(counts) + overflow == n, label + ": nonempty histogram delta")
        if n <= 0 or min(counts + [overflow]) < 0:
            return
        cumulative, upper = 0, end["maximum"]
        for boundary, count in zip(end["upperBounds"], counts):
            cumulative += count
            if cumulative >= math.ceil(n * .99):
                upper = boundary
                break
        g.check(finite(upper) and upper <= budget, label + f": P99 upper={upper}, budget={budget}")

    def events(self):
        active_round, previous_sequence = None, 0
        self.cleanup_rounds = set()
        for line, event in self.lines("events.jsonl"):
            label = f"event:{line}"
            self.gate("schema_identity").check(event["schemaVersion"] == 1 and event["sequence"] == previous_sequence + 1, label + ": event sequence")
            previous_sequence = event["sequence"]
            kind, d = event["kind"], event["detail"]
            if kind == "failure":
                self.gate("raw_failure_events").check(False, label + ": " + d["reason"])
            elif kind == "host_started":
                self.host_starts += 1
                self.gate("host_identity").check(d["pid"] == self.pid, label + ": started PID")
            elif kind == "host_stopped":
                self.host_stops += 1
                self.gate("host_exit").check(d["pid"] == self.pid and d["exited"] is True and d["requestedStop"] is True and
                    isinstance(d["exitCode"], int), label + ": owned child exited")
            elif kind == "round_provisioned":
                self.gate("room_epoch_consistency").check(active_round is None, label + ": overlapping event round segments")
                active_round = d["roundIndex"]
                self.gate("room_epoch_consistency").check(active_round in self.rounds and
                    self.rounds[active_round]["identity"] == (d["roomId"], d["roomGeneration"]), label + ": provision/sample epoch")
            elif kind == "round_cleanup":
                index, runtime = d["roundIndex"], d["runtime"]
                self.cleanup_rounds.add(index)
                rooms = [r for r in runtime["rooms"] if (r["roomId"], r["roomGeneration"]) == (d["roomId"], d["roomGeneration"])] if runtime else [None]
                peers = [p for p in runtime["transport"]["activePeers"] if (p["roomId"], p["roomGeneration"]) == (d["roomId"], d["roomGeneration"])] if runtime else [None]
                self.gate("exit_cleanup").check(active_round == index and d["deleted"] is True and not rooms and not peers, label + ": strict room/peer cleanup")
                active_round = None
            elif kind in ("split_attempt_start_status", "split_attempt_end_status"):
                index = d["roundIndex"]
                status = d["status"]
                identity = self.rounds[index]["identity"]
                self.gate("authority_split_attempts", scope="Independent raw /internal/rooms counters; selected native attempts, not physical child births").check(
                    active_round == index and (status["roomId"], status["roomGeneration"]) == identity and d["roomId"] == identity[0],
                    label + ": status room epoch")
                target = self.status_starts if kind == "split_attempt_start_status" else self.status_ends
                self.gate("authority_split_attempts").check(index not in target, label + ": unique status boundary")
                target[index] = status
            elif kind in ("split_submitted", "split_processed"):
                if active_round is None:
                    self.gate("reliable_split_exactly_once").check(False, label + ": split outside round")
                    continue
                key = (active_round, d["slot"], d["session"])
                state = self.sessions.setdefault(key, {"submitted": 0, "processed": 0})
                aggregate = (active_round, d["slot"])
                if kind == "split_submitted":
                    seq = d["inputSeq"]
                    self.gate("reliable_split_exactly_once").check(seq == d["splitSeq"] == state["submitted"] + 1, label + ": unique submitted FIFO sequence")
                    state["submitted"] = seq
                    self.submitted[aggregate] = self.submitted.get(aggregate, 0) + 1
                    # UTC events are anchored to the raw server timestamp at
                    # active_start. The six-second workload cadence is much
                    # wider than the phase-boundary HTTP recording overhead.
                    round_state = self.rounds[active_round]
                    if "start" in round_state:
                        event_time = dt.datetime.fromisoformat(event["utc"].replace("Z", "+00:00")).timestamp()
                        minute = math.floor((event_time - round_state["start"]["unixSeconds"]) / 60)
                        if 0 <= minute < self.seconds // 60:
                            bins = round_state["splitMinutes"].setdefault(d["slot"], [0] * (self.seconds // 60))
                            bins[minute] += 1
                else:
                    seq = d["sequence"]
                    self.gate("reliable_split_exactly_once").check(d["result"] == "processed" and seq == state["processed"] + 1 <= state["submitted"], label + ": exactly-once processed FIFO")
                    state["processed"] = seq
                    self.processed[aggregate] = self.processed.get(aggregate, 0) + 1
            elif kind in ("final_stop_begin", "final_stop_submitted", "final_stop_processed"):
                key = (active_round, d["slot"])
                g = self.gate("fresh_final_stop_ack", scope="Concrete Stop submitted after begin, exact sequence ACK, final counters/FIFO drain")
                if kind == "final_stop_begin":
                    g.check(active_round is not None and key not in self.stops, label + ": unique Stop begin")
                    self.stops[key] = {"session": d["session"], "after": d["afterControlSequence"], "submitted": set(), "processed": None}
                else:
                    state = self.stops.get(key)
                    g.check(state is not None and d["session"] == state["session"] and d["controlSequence"] > state["after"], label + ": fresh Stop epoch/sequence")
                    if state is None:
                        continue
                    if kind == "final_stop_submitted":
                        state["submitted"].add(d["controlSequence"])
                    else:
                        g.check(d["controlSequence"] in state["submitted"] and state["processed"] is None and d["result"] == "processed", label + ": exact submitted Stop ACK")
                        state["processed"] = d["controlSequence"]
            elif kind == "reconnect_begin":
                self.recoveries[(active_round, d["slot"])] = d
            elif kind == "reconnect_complete":
                prior = self.recoveries.pop((active_round, d["slot"]), None)
                self.gate("recovery_coverage", required=self.full).check(prior is not None and d["oldGeneration"] == prior["generation"] and
                    d["newGeneration"] > d["oldGeneration"] and 0 <= d["seconds"] <= 5, label + ": reconnect generation/5s recovery")
                self.freshness(active_round, d, label)
            elif kind == "stall_begin":
                self.stalls[(active_round, d["slot"])] = d
            elif kind == "stall_recovered":
                prior = self.stalls.pop((active_round, d["slot"]), None)
                self.gate("recovery_coverage", required=self.full).check(prior is not None and 0 <= d["seconds"] <= 5 and
                    (not d["longStall"] or d["baselineAfter"] > d["baselineBefore"]), label + ": stalled freshness/5s recovery")
                self.freshness(active_round, d, label)
        self.gate("raw_failure_events").check(self.report["failureCount"] == 0, "Failure counter also zero; report.passed ignored")
        self.gate("host_identity").check(self.host_starts == self.host_stops == 1 and self.report["host"]["restarts"] == 0 and
            self.report["host"]["bootId"] == f"{self.report['runId']}:{self.pid}", "One host identity/start/exit")
        if self.recoveries or self.stalls:
            self.gate("recovery_coverage", required=self.full).check(False, "Unfinished recovery events")

    def freshness(self, index, event, label):
        g = self.gate("recovery_coverage", required=self.full)
        tick, scene = event["serverSampleTick"], event["sceneTick"]
        received = event["serverSampleReceivedAtSeconds"]
        raw = self.rounds[index]["observedTicks"].get(tick)
        g.check(integer(tick) and integer(scene) and max(0, tick - scene) == event["observedLagTicks"] <= 8 and
                event["serverSampleOrdinal"] > 0 and finite(received), label + ": fresh authority scene lag <=8 ticks")
        g.check(raw is not None and raw[0] - .25 <= received <= raw[1] + .25, label + ": received authority tick/time exists in raw active samples")

    def finish(self):
        self.gate("schema_identity").check(self.report["schemaVersion"] == self.manifest["schemaVersion"] == 1 and
            self.report["runId"] == self.manifest["runId"] and self.report["scenario"] == self.scenario and
            all(self.manifest["requested"][k] == self.requested[k] for k in ("clients", "rounds", "roundSeconds")) and
            self.report["samples"] == self.samples_count > 0, "Manifest/report identity/settings/raw sample count")
        self.histograms(self.report.get("rounds", []), "report.rounds")
        runtime = self.report.get("finalRuntime")
        self.gate("exit_cleanup").check(runtime is not None and not runtime["rooms"] and not runtime["transport"]["activePeers"],
                                        "Final fresh runtime has no rooms/active peers")
        if runtime:
            self.histograms(runtime, "finalRuntime")
            self.transport(runtime, "finalRuntime", final=True)
            self.gate("exit_cleanup").check(all(runtime["checkpoint"][k] == 0 for k in ("pendingRooms", "inFlight", "waiterCount", "knownFailedRooms")),
                                            "Final checkpoint writer drained without unresolved errors")
        identities, requests, duration = set(), set(), 0.0
        summaries = {r["roundIndex"]: r for r in self.report["rounds"]}
        self.gate("active_duration").check(set(self.rounds) == set(summaries) == set(range(1, self.count + 1)), "All requested rounds present")
        for index, state in self.rounds.items():
            label = f"round:{index}"
            self.gate("active_duration").check(state["starts"] == state["ends"] == 1 and "start" in state and "end" in state, label + ": unique active boundaries")
            self.gate("exit_cleanup").check(index in self.cleanup_rounds and state["deleted"] >= 1, label + ": raw deletion/cleanup")
            if "start" not in state or "end" not in state or index not in summaries:
                continue
            start, end, summary = state["start"], state["end"], summaries[index]
            if self.contract["owned_packing"] == "on":
                self.gate("owned_packing_payload").check(packing_active_delta_observed(start["room"], end["room"]),
                    label + ": on requires actual accepted packed Delta messages during the active window, not capability alone")
            span = end["seconds"] - start["seconds"]
            duration += span
            self.gate("active_duration").check(span >= self.seconds and close(span, summary["activeSeconds"]) and
                abs((end["wall"] - start["wall"]) - span) <= .25, label + ": raw duration/report")
            identity = state["identity"]
            self.gate("room_epoch_consistency").check(identity not in identities and summary["requestId"] not in requests and
                identity == (summary["roomId"], summary["generation"]), label + ": unique epoch/request")
            identities.add(identity); requests.add(summary["requestId"])
            rate = (end["room"]["sampleTick"] - start["room"]["sampleTick"]) / span if span > 0 else 0
            self.gate("tick_rate_round", scope="Raw tick delta/active time including recovery").check(
                rate >= 24 and close(rate, summary["tickRate"]), label + f": rate={rate:.4f}Hz")
            for field, budget in (("simulation", 12000), ("actorWork", 20000)):
                h = end["room"]["timings"][field]
                self.gate("simulation_actor_budget").check(h["unit"] == "microseconds" and h["samples"] > 0 and finite(h["p99UpperBound"]) and
                    h["p99UpperBound"] <= budget, label + f": cumulative {field} P99={h['p99UpperBound']} budget={budget}")
                self.budget_delta(start["room"]["timings"][field], h, budget, label + ".active." + field)
            per_client = {p["slot"]: p for p in summary["perClient"]}
            self.gate("client_population").check(set(per_client) == set(range(self.clients)), label + ": final client report coverage")
            for slot in range(self.clients):
                p, s = state["players"].get(slot), per_client.get(slot)
                if not p or not s:
                    self.gate("continuous_workload").check(False, label + f": missing slot {slot}")
                    continue
                m = s["metrics"]
                self.gate("continuous_workload").check(m["controlProcessed"] >= self.seconds * 8 and m["missingControlTimings"] == 0 and
                    m["controlRejected"] == m["splitRejected"] == 0 and m["stopProcessed"] > 0,
                    label + f": slot {slot} continuous controls/timing/feed/Stop")
                fields = ("controlSubmitted", "controlProcessed", "controlRejected", "splitRequested", "splitSubmitted", "splitProcessed",
                          "splitRejected", "stopSubmitted", "stopProcessed", "feedSubmitted")
                self.gate("continuous_workload").check(all(m[k] == p[k] for k in fields), label + f": slot {slot} raw/report counters")
                self.gate("reliable_split_exactly_once").check(action_totals_match(self.contract, m,
                    self.submitted.get((index, slot), 0), self.processed.get((index, slot), 0)),
                    label + f": slot {slot} declared workload and all split/feed totals/events")
                if self.contract["normal"]:
                    self.gate("normal_payload").check(integer(m.get("cameraControls")) and m["cameraControls"] > 0 and
                        m["cameraControls"] == p.get("cameraControls"), label + ": actual submitted camera metadata")
                stop = self.stops.get((index, slot))
                self.gate("fresh_final_stop_ack").check(stop is not None and stop["processed"] is not None and
                    stop["processed"] == s["finalStopSequence"] == p["finalStopSequence"] and
                    p["inFlightSplits"] == p["pendingSplits"] == 0, label + f": slot {slot} fresh Stop ACK/FIFO drain")
                self.gate("continuous_workload").check(m["controlExecutionMicros"]["samples"] == m["controlProcessed"] - m["missingControlTimings"] and
                    m["splitExecutionMicros"]["samples"] == m["splitProcessed"], label + f": slot {slot} timing samples")
                if self.seconds >= 60 and self.contract["mixed"]:
                    bins = state["splitMinutes"].get(slot, [0] * (self.seconds // 60))
                    self.gate("split_event_time_coverage", scope="Each client's raw split_submitted events in every complete UTC-anchored active minute").check(
                        len(bins) == self.seconds // 60 and all(v > 0 for v in bins), label + f": slot {slot} per-minute split events={bins}")
            before_status, after_status = self.status_starts.get(index), self.status_ends.get(index)
            attempts = self.gate("authority_split_attempts")
            attempts.check(before_status is not None and after_status is not None and "splitAttemptEvidence" in summary,
                           label + ": raw status boundaries and report evidence present")
            if before_status is not None and after_status is not None and "splitAttemptEvidence" in summary:
                delta = after_status["splitActions"] - before_status["splitActions"]
                submitted = sum(v for (r, _), v in self.submitted.items() if r == index)
                evidence = summary["splitAttemptEvidence"]
                attempts.check(delta == submitted and (submitted > 0 if self.contract["requires_splits"] else submitted == 0) and
                    evidence["startStatus"]["splitActions"] == before_status["splitActions"] and
                    evidence["endStatus"]["splitActions"] == after_status["splitActions"] and evidence["selectedSplitAttempts"] == delta and
                    evidence["submittedSplitAttempts"] == submitted, label + f": selected native attempts={delta}, concrete submissions={submitted}")
            if self.scenario == "dense-capacity":
                a, b = start["room"]["authority"], end["room"]["authority"]
                valid, detail = dense_evidence(self.contract, a, b, span)
                self.gate("dense_authority_coverage", scope="Authority postStep transitions and consecutive qualifying time; excludes seeded mothers/AOI appearances").check(
                    valid, label + ": " + json.dumps(detail, sort_keys=True))
        for key, session in self.sessions.items():
            self.gate("reliable_split_exactly_once").check(session["submitted"] == session["processed"], f"session {key}: all reliable results drained")
        self.gate("active_duration").check(close(duration, self.report["duration"]["activeMeasurementSeconds"]), "Raw durations sum to report active duration")
        qualification = self.gate("full_thirty_minute_qualification", required=self.full,
            scope=f"{self.contract['capacity']} selected clients, three >=600s rounds, >=1800 active seconds on one PID; historical50 retains original qualification only")
        if self.full:
            qualification.check(duration >= 1800 and len(identities) == 3 and self.report["completed"] is True and
                self.report["host"]["wallSeconds"] >= duration, f"Observed active seconds={duration:.6f}")
        elif self.report.get("fullThirtyMinuteSoakQualified") is True:
            qualification.check(False, "Short/dense run incorrectly claims full qualification")
        self.gate("tick_rate_60s", required=self.seconds >= 60, scope="Raw sample windows >=60 seconds")
        self.gate("split_event_time_coverage", required=self.seconds >= 60 and self.contract["mixed"],
            scope="Mixed workload: every complete active minute has concrete split submissions per client; movement has no recurring action requirement")
        self.gate("recovery_coverage", required=self.full, scope="Concrete reconnect/stall recovery within five seconds")
        self.gate("dense_authority_coverage", required=self.scenario == "dense-capacity", scope="Dense scenario only")
        bandwidth = self.gate("ordinary_aoi_bandwidth", required=self.scenario == "ordinary",
            scope="Each committed UDP player session's own steady 1s P95 upper <=65536 encoded bytes/s; dense excluded")
        maximum, eligible = None, 0
        if self.scenario == "ordinary":
            for peer in self.peers.values():
                if peer["transport"] != "udp" or peer["role"] != "player" or not peer["firstCommitted"]:
                    continue
                h = peer["bandwidth"]["steady"]
                eligible += 1
                value = h["p95UpperBound"]
                bandwidth.check(h["unit"] == "bytes_per_second" and h["samples"] > 0 and finite(value) and value <= 65536,
                    "peer " + peer["peerId"] + f": steady samples={h['samples']}, P95={value}")
                if finite(value):
                    maximum = max(maximum or 0, value)
            bandwidth.check(eligible >= self.clients * self.count, "Enough independently measured sessions across rounds")
        artifacts = self.gate("artifact_identity", scope="Manifest hashes of private host/harness files still on disk")
        for artifact in self.manifest["artifacts"]:
            path = Path(artifact["path"])
            artifacts.check(path.is_file() and path.stat().st_size == artifact["bytes"] and sha256_file(path) == artifact["sha256"],
                            artifact["role"] + ": SHA256/bytes")
        self.bandwidth_summary = dict(committedPlayerSessions=eligible, maximumPerSessionSteadyP95UpperBytesPerSecond=maximum)
        self.observed_duration = duration
        for name in ("histogram_integrity", "simulation_observation", "entity_counts", "host_exit", "final_udp_conservation",
                     "closed_peer_retention", "simulation_actor_budget", "authority_split_attempts", "fresh_final_stop_ack"):
            self.gate(name)
        if self.contract["normal"]:
            self.gate("normal_payload", scope="Every ready client has owned/action snapshots plus actual camera controls")
        if self.contract["owned_packing"] is not None:
            self.gate("owned_packing_negotiation")
            self.gate("owned_packing_payload")

    def run(self):
        self.samples()
        self.events()
        self.finish()
        results = [g.result() for g in self.gates.values()]
        passed = all(g["status"] != "fail" and (not g["required"] or g["status"] == "pass") for g in results)
        for name in ("manifest.json", "report.json"):
            self.digests[name] = sha256_file(self.root / name)
        return dict(schemaVersion=1, analyzerVersion=3, analyzedAtUtc=dt.datetime.now(dt.timezone.utc).isoformat(),
            runId=self.report["runId"], scenario=self.scenario, passed=passed,
            scope=self.contract["scope"], workloadContract=self.contract,
            requested=self.requested, observed=dict(samples=self.samples_count, histograms=self.histograms_count, hostPid=self.pid,
                roomEpochs=len(self.epochs), activeMeasurementSeconds=self.observed_duration, peerIdentities=len(self.peers),
                bandwidth=self.bandwidth_summary, processFirst=self.process_first, processLast=self.process_last, processObservedPeaks=self.process_peaks),
            evidence=dict(directory=str(self.root), lineCounts=self.lines_count, sha256=self.digests, analyzerSha256=sha256_file(Path(__file__))),
            gates=results, limitations=[
                "No Unity/Android frame-time, WAN, encryption or concurrent multi-room qualification.",
                "Snapshots are not cross-thread transactions; instantaneous totals need not conserve until final drain.",
                "Control totals use raw cumulative participant observations; split and final Stop also have concrete sequence events.",
                "Process exit is observed by the owning harness; PID/boot identity is not OS attestation.",
                "Percentiles are bucket upper bounds; births observe adjacent postStep slot/life transitions.",
                "JSONL streams are not retained; bounded per-room/per-peer state and bounded report/manifest are retained."])


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("run_directory", type=Path, help="Completed Ball.RoomSoak evidence directory")
    parser.add_argument("--output", type=Path, help="Default RUN/independent-analysis.json; never overwritten")
    args = parser.parse_args()
    root = args.run_directory.expanduser().resolve()
    output = args.output.expanduser().resolve() if args.output else root / "independent-analysis.json"
    try:
        if output.exists():
            raise InputError("Output already exists; evidence is never overwritten: " + str(output))
        for name in ("manifest.json", "report.json", "samples.jsonl", "events.jsonl"):
            if not (root / name).is_file():
                raise InputError("Missing evidence: " + str(root / name))
        analysis = Analysis(root).run()
        with output.open("x", encoding="utf-8") as destination:
            json.dump(analysis, destination, ensure_ascii=False, indent=2, allow_nan=False)
            destination.write("\n")
        failed = [g["name"] for g in analysis["gates"] if g["status"] == "fail" or (g["required"] and g["status"] != "pass")]
        print("INDEPENDENT_ROOM_SOAK " + ("PASS" if analysis["passed"] else "FAIL") + " scope=" + analysis["scope"] + " output=" + str(output))
        if failed:
            print("Failed/missing gates: " + ", ".join(failed))
        return 0 if analysis["passed"] else 1
    except (InputError, OSError, KeyError, TypeError, ValueError, StopIteration, ZeroDivisionError) as error:
        print("Invalid soak evidence: " + str(error), file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
