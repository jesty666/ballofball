#!/usr/bin/env python3
"""Pure contract fixtures; no processes, sockets or synthetic capacity pass."""
import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location("room_soak_analyzer", Path(__file__).with_name("analyze-room-soak.py"))
analyzer = importlib.util.module_from_spec(spec)
spec.loader.exec_module(analyzer)


def contract(mode="free", workload="mixed", payload="normal", players=None, scenario="ordinary"):
    players = players or (40 if mode == "teams" else 60)
    requested = dict(mode=mode, capacityPlayers=players, workload=workload, payload=payload, cameraAspect=2712 / 1220,
                     clients=players, rounds=3, roundSeconds=600)
    return analyzer.workload_contract(requested, dict(requested), scenario)


def authority(bodies, target, coverage, births):
    return dict(current=dict(bodies=bodies), coverage=[dict(atLeastBodies=target, wallMillis=coverage)],
                transitions=dict(bodyBorn=births))


def packing_room(delta_messages=0, delta_bytes=0, baseline_messages=0, baseline_bytes=0):
    def counters(messages, size):
        return dict(packedMessages=messages, packedPhysicsPayloadBytes=size)
    return dict(scenePayloadSubmissions={
        kind: dict(attempted=counters(messages, size), accepted=counters(messages, size),
                   notFullyAccepted=counters(0, 0))
        for kind, messages, size in (("baseline", baseline_messages, baseline_bytes),
                                     ("delta", delta_messages, delta_bytes))})


class WorkloadContracts(unittest.TestCase):
    def test_rules_v2_fifty_seats_twelve_minutes_preserves_v1_evidence(self):
        requested = dict(mode="free", capacityPlayers=50, workload="mixed", payload="normal", cameraAspect=2.2,
                         clients=50, rounds=3, roundSeconds=600, rulesVersion=2, durationSeconds=720)
        current = analyzer.workload_contract(requested, dict(requested), "ordinary")
        self.assertTrue(current["full"])
        self.assertEqual(current["dense_target"], 800)
        self.assertFalse(contract(players=50)["full"])
        for change in (dict(capacityPlayers=60, clients=60), dict(durationSeconds=900)):
            invalid = dict(requested, **change)
            with self.assertRaises(analyzer.InputError):
                analyzer.workload_contract(invalid, dict(invalid), "ordinary")

    def test_real_production_capacities(self):
        for mode, players in (("free", 60), ("teams", 40)):
            value = contract(mode)
            self.assertTrue(value["full"])
            self.assertEqual(value["capacity"], players)
            self.assertEqual(value["dense_target"], players * 16)
            self.assertEqual(value["dense_seed"], players * 8)
            self.assertTrue(value["normal"])
        self.assertFalse(contract(players=50)["full"])
        self.assertFalse(contract(workload="movement")["full"])
        self.assertFalse(contract(payload="legacy")["full"])

    def test_dense_requires_full_target_not_eight_hundred_peak(self):
        for mode, players in (("free", 60), ("teams", 40)):
            value = contract(mode, scenario="dense-capacity")
            before = authority(players * 8, players * 16, 0, 100)
            after = authority(players * 16, players * 16, 9000, 100 + players * 8)
            ok, detail = analyzer.dense_evidence(value, before, after, 10)
            self.assertTrue(ok)
            self.assertEqual(detail["wallFraction"], .9)
            after["coverage"][0]["wallMillis"] = 7900
            self.assertFalse(analyzer.dense_evidence(value, before, after, 10)[0])
            after["coverage"][0]["atLeastBodies"] = 800
            self.assertFalse(analyzer.dense_evidence(value, before, after, 10)[0])
            after["coverage"][0]["atLeastBodies"] = players * 16
            after["coverage"][0]["wallMillis"] = 9000
            after["transitions"]["bodyBorn"] -= 1
            self.assertFalse(analyzer.dense_evidence(value, before, after, 10)[0])

    def test_movement_and_mixed_action_expectations_are_distinct(self):
        metrics = dict(splitRequested=0, splitSubmitted=0, splitProcessed=0, feedSubmitted=0)
        self.assertTrue(analyzer.action_totals_match(contract(workload="movement"), metrics, 0, 0))
        self.assertFalse(analyzer.action_totals_match(contract(), metrics, 0, 0))
        metrics.update(splitRequested=1, splitSubmitted=1, splitProcessed=1)
        self.assertTrue(analyzer.action_totals_match(contract(workload="movement", scenario="dense-capacity"), metrics, 1, 1))
        self.assertFalse(analyzer.action_totals_match(contract(workload="movement"), metrics, 1, 1))
        metrics["feedSubmitted"] = 1
        self.assertTrue(analyzer.action_totals_match(contract(), metrics, 1, 1))
        self.assertFalse(analyzer.action_totals_match(contract(), metrics, 1, 0))

    def test_old_dense_failure_is_not_reinterpreted_as_new_capacity(self):
        # Frozen aggregates of the retained 20261015 dense pilot. This pure
        # fixture does not depend on a gitignored work directory being present.
        requested = dict(clients=50, rounds=1, roundSeconds=60)
        value = analyzer.workload_contract(requested, dict(requested, mode="free", capacityPlayers=50), "dense-capacity")
        self.assertTrue(value["legacy"])
        self.assertEqual(value["dense_target"], 600)
        before = authority(400, 600, 0, 0)
        after = authority(400, 600, 6855.774800000001, 1630)
        ok, detail = analyzer.dense_evidence(value, before, after, 60.0123497)
        self.assertFalse(ok)
        self.assertAlmostEqual(detail["wallFraction"], .1142393996281069)

    def test_malformed_or_mismatched_metadata_rejects(self):
        valid = dict(mode="teams", capacityPlayers=40, workload="mixed", payload="normal", cameraAspect=2.2,
                     clients=40, rounds=3, roundSeconds=600)
        for change in (dict(capacityPlayers=50), dict(clients=41), dict(cameraAspect=float("nan")),
                       dict(workload="unknown"), dict(mode="unknown"), dict(capacityPlayers=40.0)):
            request = dict(valid, **change)
            with self.assertRaises(analyzer.InputError):
                analyzer.workload_contract(request, dict(request), "ordinary")
        with self.assertRaises(analyzer.InputError):
            analyzer.workload_contract(valid, dict(valid, payload="legacy"), "ordinary")
        partial = dict(valid, clients=2)
        with self.assertRaises(analyzer.InputError):
            analyzer.workload_contract(partial, dict(partial), "dense-capacity")


class PackingContracts(unittest.TestCase):
    def test_explicit_metadata_is_strict_but_old_reports_keep_original_gates(self):
        valid = dict(mode="free", capacityPlayers=60, workload="mixed", payload="normal", cameraAspect=2.2,
                     clients=60, rounds=1, roundSeconds=30)
        old = analyzer.workload_contract(valid, dict(valid), "ordinary")
        self.assertIsNone(old["owned_packing"])
        for mode in ("on", "off", "auto"):
            requested = dict(valid, ownedPacking=mode)
            self.assertEqual(analyzer.workload_contract(requested, dict(requested), "ordinary")["owned_packing"], mode)
        for left, right in ((dict(valid, ownedPacking="on"), valid), (valid, dict(valid, ownedPacking="off")),
                            (dict(valid, ownedPacking="on"), dict(valid, ownedPacking="off")),
                            (dict(valid, ownedPacking=None), dict(valid, ownedPacking=None)),
                            (dict(valid, ownedPacking="bad"), dict(valid, ownedPacking="bad"))):
            with self.assertRaises(analyzer.InputError):
                analyzer.workload_contract(left, right, "ordinary")
        historical = dict(clients=50, rounds=1, roundSeconds=60)
        self.assertIsNone(analyzer.workload_contract(historical, dict(historical), "ordinary")["owned_packing"])
        legacy = dict(valid, payload="legacy", ownedPacking="on")
        with self.assertRaises(analyzer.InputError):
            analyzer.workload_contract(legacy, dict(legacy), "ordinary")

    def test_ready_flags_cannot_be_missing_numeric_or_mismatched(self):
        on = dict(packedOwnedPhysicsRequested=True, packedOwnedPhysics=True, packedOwnedPhysicsScene=True)
        off = {key: False for key in on}
        fallback = dict(on, packedOwnedPhysics=False, packedOwnedPhysicsScene=False)
        self.assertTrue(analyzer.packing_participant_valid("on", on))
        self.assertTrue(analyzer.packing_participant_valid("off", off))
        self.assertTrue(analyzer.packing_participant_valid("auto", on))
        self.assertTrue(analyzer.packing_participant_valid("auto", fallback))
        self.assertFalse(analyzer.packing_participant_valid("on", fallback))
        self.assertFalse(analyzer.packing_participant_valid("off", on))
        self.assertFalse(analyzer.packing_participant_valid("auto", off))
        for key in on:
            missing = dict(on); del missing[key]
            self.assertFalse(analyzer.packing_participant_valid("on", missing))
            self.assertFalse(analyzer.packing_participant_valid("on", dict(on, **{key: 1})))
        self.assertFalse(analyzer.packing_participant_valid("auto", dict(on, packedOwnedPhysicsScene=False)))

    def test_on_needs_actual_new_accepted_delta_not_only_negotiation_or_baseline(self):
        start = packing_room(delta_messages=3, delta_bytes=400)
        self.assertFalse(analyzer.packing_active_delta_observed(start, start))
        self.assertFalse(analyzer.packing_active_delta_observed(start,
            packing_room(delta_messages=3, delta_bytes=400, baseline_messages=99, baseline_bytes=999)))
        self.assertTrue(analyzer.packing_active_delta_observed(start, packing_room(delta_messages=4, delta_bytes=500)))
        self.assertFalse(analyzer.packing_active_delta_observed(start, packing_room(delta_messages=2, delta_bytes=300)))
        self.assertFalse(analyzer.packing_active_delta_observed({}, packing_room(delta_messages=4, delta_bytes=500)))
        attempt_only = packing_room(delta_messages=3, delta_bytes=400)
        attempt_only["scenePayloadSubmissions"]["delta"]["attempted"].update(packedMessages=4, packedPhysicsPayloadBytes=500)
        self.assertFalse(analyzer.packing_active_delta_observed(start, attempt_only))

    def test_off_requires_explicit_zero_for_all_baseline_delta_outcomes(self):
        self.assertTrue(analyzer.packing_payload_valid("off", packing_room(), False))
        self.assertFalse(analyzer.packing_payload_valid("off", {}, False))
        for kind in ("baseline", "delta"):
            for stage in ("attempted", "accepted", "notFullyAccepted"):
                for key in ("packedMessages", "packedPhysicsPayloadBytes"):
                    nonzero = packing_room(); nonzero["scenePayloadSubmissions"][kind][stage][key] = 1
                    self.assertFalse(analyzer.packing_payload_valid("off", nonzero, False))
                    missing = packing_room(); del missing["scenePayloadSubmissions"][kind][stage][key]
                    self.assertFalse(analyzer.packing_payload_valid("off", missing, False))

    def test_auto_old_server_fallback_only_and_partial_new_schema_rejects(self):
        self.assertTrue(analyzer.packing_payload_valid("auto", {}, False))
        self.assertFalse(analyzer.packing_payload_valid("auto", {}, True))
        old_raw = dict(scenePayloadSubmissions={kind: {stage: dict(messages=0)
            for stage in ("attempted", "accepted", "notFullyAccepted")} for kind in ("baseline", "delta")})
        self.assertTrue(analyzer.packing_payload_valid("auto", old_raw, False))
        self.assertFalse(analyzer.packing_payload_valid("auto", old_raw, True))
        self.assertTrue(analyzer.packing_payload_valid("auto", packing_room(), True))  # legitimate per-image raw fallback
        partial = packing_room(); del partial["scenePayloadSubmissions"]["delta"]["accepted"]["packedMessages"]
        self.assertFalse(analyzer.packing_payload_valid("auto", partial, False))
        malformed = packing_room(); malformed["scenePayloadSubmissions"]["delta"]["accepted"]["packedMessages"] = True
        self.assertFalse(analyzer.packing_payload_valid("auto", malformed, False))
        self.assertFalse(analyzer.packing_payload_valid("auto", dict(scenePayloadSubmissions={}), False))


if __name__ == "__main__":
    unittest.main()
