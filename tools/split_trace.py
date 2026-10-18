#!/usr/bin/env python3
"""Describe split-body birth/render continuity from the unfiltered action CSV.

This is trajectory evidence, not a pass/fail smoothness score. First observed
authority, first rendered sample and first observed render movement are distinct
events. No request marker is treated as an acknowledged split/birth timestamp.
"""
from __future__ import annotations

import argparse
import csv
import hashlib
import json
import math
from pathlib import Path
import tempfile


FIELDS = ("frame", "elapsed_seconds", "measurement_seconds", "delta_seconds", "phase",
          "event_flags_1_phase_enter_2_split_request", "split_request_serial", "command_x", "command_y",
          "centered", "feed", "server_tick", "state", "baseline", "own_count", "peer_count",
          "largest_own_slot", "largest_peer_slot", "owner", "body_slot", "life", "presentation_epoch",
          "active", "rendered", "authority_x", "authority_y", "authority_vx", "authority_vy", "mass",
          "radius", "render_x", "render_y", "camera_x", "camera_y", "camera_size", "buffer_ms", "own_lead_ms")
INTEGERS = {"frame", "event_flags_1_phase_enter_2_split_request", "split_request_serial", "centered", "feed",
            "server_tick", "state", "baseline", "own_count", "peer_count", "largest_own_slot", "largest_peer_slot",
            "owner", "body_slot", "life", "presentation_epoch", "active", "rendered", "render_life",
            "render_epoch", "render_presentation_epoch"}
FRAME_FIELDS = FIELDS[:18] + FIELDS[32:]
SAMPLE_FIELDS = ("frame", "elapsed_seconds", "measurement_seconds", "delta_seconds", "phase", "active", "rendered",
                 "life", "presentation_epoch", "authority_x", "authority_y", "authority_vx", "authority_vy",
                 "render_x", "render_y", "camera_x", "camera_y", "camera_size", "server_tick", "state", "baseline")
RENDER_FIELDS = ("render_mass", "render_radius", "render_spawn_version", "render_time_seconds", "render_born_at")


def distribution(values):
    if not values:
        return {"samples": 0, "minimum": None, "p50": None, "p95": None, "p99": None, "maximum": None}
    values = sorted(values)
    return {"samples": len(values), "minimum": values[0], "p50": values[(len(values)-1)//2],
            "p95": values[int((len(values)-1)*.95)], "p99": values[int((len(values)-1)*.99)], "maximum": values[-1]}


def analyze_split_trace(path, report=None, owners=None, minimum_authority_speed=1.0,
                        stationary_epsilon=.00001, long_frame_millis=100.0, include_samples=False):
    """Read every input row; return structural failures plus descriptive evidence.

    Derivatives never join different slot/life/epoch identities or an absent
    render interval. Long capture intervals stay in the analysis and are flagged,
    since two stationary endpoints cannot prove what happened between samples.
    """
    path, report, owners = Path(path), report or {}, set(owners or ())
    failures, frames, tracks, slot_history, authority_lives = [], {}, {}, {}, {}
    raw_count, optional_epoch = 0, None
    row_columns, first_frame = [], None

    def fail(message):
        if message not in failures and len(failures) < 30:
            failures.append(message)

    def key(row, rendered=False):
        return (row["body_slot"], row["render_life"] if rendered and optional_epoch else row["life"],
                row[optional_epoch] if rendered and optional_epoch else row["presentation_epoch"])

    def matching_fast(row, identity):
        return (bool(row["active"]) and (row["body_slot"], row["life"], row["presentation_epoch"]) == identity
                and math.hypot(row["authority_vx"], row["authority_vy"]) >= minimum_authority_speed)

    def sample(row):
        names = SAMPLE_FIELDS + (("render_life", optional_epoch) if optional_epoch else ()) + tuple(
            name for name in RENDER_FIELDS if name in row)
        return {name: row[name] for name in names}

    def track(identity, row):
        if identity not in tracks:
            tracks[identity] = {"bodySlot": identity[0], "life": identity[1], "presentationEpoch": identity[2],
                "owner": row["owner"], "firstAuthorityFrame": None, "firstAuthoritySeconds": None,
                "firstRenderedFrame": None, "firstRenderedSeconds": None, "firstMovementFrame": None,
                "firstMovementSeconds": None, "authorityActiveSamples": 0, "renderedSamples": 0,
                "initialStationaryPairs": 0, "initialStationaryObservedMillis": 0.0,
                "initialHighSpeedAnchorFreezePairs": 0, "initialHighSpeedAnchorFreezeObservedMillis": 0.0,
                "eligibleHighSpeedPairs": 0, "frozenHighSpeedPairs": 0, "notRenderedIntervals": 0,
                "longCaptureIntervals": 0, "visibleWithoutMatchingAuthoritySamples": 0,
                "beforeFirstAuthoritySamples": [], "firstRenderedEvidence": None, "firstMovementEvidence": None,
                "firstMovementIntervalMillis": None, "firstMovementAfterVisibilityGap": None,
                "freezeRuns": [], "_previous": None, "_anchor": None, "_initialOpen": True,
                "_initialFastOpen": True, "_speed": [], "_capture": [], "_camera": [], "_samples": []}
        return tracks[identity]

    try:
        with path.open(newline="", encoding="utf-8") as source:
            reader = csv.DictReader(source)
            row_columns = reader.fieldnames or []
            if not set(FIELDS).issubset(row_columns):
                return ["action trace has missing columns"], {}
            optional_epoch = next((name for name in ("render_epoch", "render_presentation_epoch") if name in row_columns), None)
            if ("render_life" in row_columns) != bool(optional_epoch):
                return ["historical rendering requires both render_life and render_epoch/render_presentation_epoch"], {}
            if any(name in row_columns for name in RENDER_FIELDS) and not optional_epoch:
                return ["actual render metadata requires explicit render_life and render epoch identity"], {}
            for line, raw in enumerate(reader, 2):
                raw_count += 1
                try:
                    row = {name: raw[name] if name == "phase" else int(raw[name]) if name in INTEGERS else float(raw[name])
                           for name in row_columns}
                    if not all(math.isfinite(value) for name, value in row.items() if name != "phase"):
                        raise ValueError("non-finite number")
                except (ValueError, TypeError, KeyError, OverflowError):
                    fail(f"invalid/non-finite action data at line {line}")
                    continue
                frame, slot, elapsed = row["frame"], row["body_slot"], row["elapsed_seconds"]
                if first_frame is None:
                    first_frame = frame
                if frame < 0 or slot < 0 or row["life"] < 0 or row["presentation_epoch"] < 0:
                    fail("invalid frame/slot/life/epoch")
                if any(row[name] not in (0, 1) for name in ("active", "rendered", "centered", "feed")):
                    fail("non-boolean action/activity flag")
                if row["delta_seconds"] < 0 or row["camera_size"] <= 0:
                    fail("invalid capture duration/camera size")
                if row["active"] and row["life"] <= 0:
                    fail("active authority lacks a positive life")
                if row["rendered"] and key(row, True)[1] <= 0:
                    fail("rendered body lacks a positive life")
                if optional_epoch:
                    if row["rendered"]:
                        if row[optional_epoch] <= 0:
                            fail("buffered rendered body lacks a positive presentation epoch")
                        if any(row[name] <= 0 for name in ("render_mass", "render_radius") if name in row):
                            fail("rendered body has non-positive actual mass/radius")
                        if "render_time_seconds" in row and "render_born_at" in row and row["render_time_seconds"] < row["render_born_at"]:
                            fail("rendered body appears before its verified presentation epoch birth")
                    else:
                        if any(row[name] != 0 for name in ("render_life", optional_epoch, "render_mass", "render_radius", "render_spawn_version") if name in row):
                            fail("unrendered body retains actual render entity identity/mass/radius/spawn metadata")
                        if "render_born_at" in row and row["render_born_at"] not in (0, -1):
                            fail("unrendered body retains a presentation epoch birth timestamp")
                identity = tuple(row[name] for name in FRAME_FIELDS)
                entry = frames.setdefault(frame, {"identity": identity, "row": row, "slots": set(), "rows": 0})
                entry["rows"] += 1
                if entry["identity"] != identity:
                    fail("rows disagree about a frame's capture/input/state/camera data")
                if slot in entry["slots"]:
                    fail("a frame repeats a body slot")
                entry["slots"].add(slot)
                previous_rows = slot_history.setdefault(slot, [])
                if previous_rows and previous_rows[-1]["frame"] >= frame:
                    fail("body slot frames are not strictly increasing")
                if owners and row["owner"] not in owners:
                    previous_rows[:] = (previous_rows + [row])[-2:]
                    continue
                if row["active"]:
                    authority_lives.setdefault((slot, row["life"]), (frame, elapsed))
                    value = track(key(row), row)
                    value["authorityActiveSamples"] += 1
                    if value["firstAuthorityFrame"] is None:
                        value["firstAuthorityFrame"], value["firstAuthoritySeconds"] = frame, elapsed
                        value["beforeFirstAuthoritySamples"] = [sample(item) for item in previous_rows]
                    if include_samples:
                        value["_samples"].append(sample(row))
                if row["rendered"]:
                    render_key = key(row, True)
                    value = track(render_key, row)
                    if include_samples and (not row["active"] or render_key != key(row)):
                        value["_samples"].append(sample(row))
                    value["renderedSamples"] += 1
                    if not matching_fast(row, render_key):
                        if not row["active"] or key(row) != render_key:
                            value["visibleWithoutMatchingAuthoritySamples"] += 1
                    if value["firstRenderedFrame"] is None:
                        value["firstRenderedFrame"], value["firstRenderedSeconds"] = frame, elapsed
                        value["firstRenderedEvidence"] = sample(row)
                        value["_anchor"] = (row["render_x"], row["render_y"])
                        value["_initialFastOpen"] = matching_fast(row, render_key)
                    previous = value["_previous"]
                    anchor_distance = math.hypot(row["render_x"]-value["_anchor"][0], row["render_y"]-value["_anchor"][1])
                    if previous is not None:
                        delta, gap = elapsed-previous["elapsed_seconds"], frame-previous["frame"]
                        if delta <= 0 or gap <= 0:
                            fail("a presentation segment has non-increasing capture time")
                        else:
                            adjacent = gap == 1
                            distance = math.hypot(row["render_x"]-previous["render_x"], row["render_y"]-previous["render_y"])
                            camera = math.hypot(row["camera_x"]-previous["camera_x"], row["camera_y"]-previous["camera_y"])
                            if value["firstMovementFrame"] is None and anchor_distance > stationary_epsilon:
                                value["firstMovementFrame"], value["firstMovementSeconds"] = frame, elapsed
                                value["firstMovementIntervalMillis"] = delta*1000
                                value["firstMovementAfterVisibilityGap"] = not adjacent or value["notRenderedIntervals"] > 0
                                value["firstMovementEvidence"] = {"previous": sample(previous), "current": sample(row)}
                            if not adjacent:
                                value["notRenderedIntervals"] += 1
                                value["_initialOpen"] = value["_initialFastOpen"] = False
                            else:
                                value["_capture"].append(delta*1000); value["_camera"].append(camera)
                                value["_speed"].append(distance/delta)
                                long_gap = delta*1000 > long_frame_millis
                                value["longCaptureIntervals"] += int(long_gap)
                                fast = matching_fast(previous, render_key) and matching_fast(row, render_key)
                                stationary = distance <= stationary_epsilon
                                value["eligibleHighSpeedPairs"] += int(fast)
                                value["frozenHighSpeedPairs"] += int(fast and stationary)
                                if value["_initialOpen"] and anchor_distance <= stationary_epsilon:
                                    value["initialStationaryPairs"] += 1
                                    value["initialStationaryObservedMillis"] += delta*1000
                                else:
                                    value["_initialOpen"] = False
                                if value["_initialFastOpen"] and value["_initialOpen"] and fast:
                                    value["initialHighSpeedAnchorFreezePairs"] += 1
                                    value["initialHighSpeedAnchorFreezeObservedMillis"] += delta*1000
                                else:
                                    value["_initialFastOpen"] = False
                                if fast and stationary:
                                    runs = value["freezeRuns"]
                                    if not runs or runs[-1]["endFrame"] != previous["frame"]:
                                        runs.append({"startFrame": previous["frame"], "endFrame": previous["frame"],
                                            "startSeconds": previous["elapsed_seconds"], "endSeconds": previous["elapsed_seconds"],
                                            "capturedIntervals": 0, "observedStationaryMillis": 0.0,
                                            "maximumCaptureIntervalMillis": 0.0, "longCaptureIntervals": 0,
                                            "cameraPathWorldUnits": 0.0, "cameraSizeAbsoluteChange": 0.0})
                                    run = runs[-1]
                                    run.update(endFrame=frame, endSeconds=elapsed)
                                    run["capturedIntervals"] += 1; run["observedStationaryMillis"] += delta*1000
                                    run["maximumCaptureIntervalMillis"] = max(run["maximumCaptureIntervalMillis"], delta*1000)
                                    run["longCaptureIntervals"] += int(long_gap)
                                    run["cameraPathWorldUnits"] += camera
                                    run["cameraSizeAbsoluteChange"] += abs(row["camera_size"]-previous["camera_size"])
                    value["_previous"] = row
                previous_rows[:] = (previous_rows + [row])[-2:]
    except (OSError, UnicodeError, csv.Error) as error:
        return ["cannot read action trace: " + str(error)], {}

    ordered_frames, capture, camera_steps = sorted(frames), [], []
    if not ordered_frames or ordered_frames != list(range(len(frames))):
        fail("action trace is empty or has missing frame indices")
    expected_slots, previous = frames[ordered_frames[0]]["slots"] if frames else set(), None
    for frame in ordered_frames:
        entry, row = frames[frame], frames[frame]["row"]
        if entry["slots"] != expected_slots or entry["rows"] != len(expected_slots):
            fail("a capture frame does not retain the same complete selected-owner slot set")
        if previous is not None:
            delta = row["elapsed_seconds"]-previous["elapsed_seconds"]
            if delta <= 0:
                fail("capture frame time is not strictly increasing")
            if abs(delta-row["delta_seconds"]) > .000001:
                fail("delta_seconds disagrees with consecutive capture timestamps")
            capture.append(delta*1000)
            camera_steps.append(math.hypot(row["camera_x"]-previous["camera_x"], row["camera_y"]-previous["camera_y"]))
        previous = row
    if report:
        if report.get("actionTraceFrames") != len(frames) or report.get("actionTraceRows") != raw_count:
            fail("action trace totals differ from the application report")
        if report.get("actionTraceDroppedFrames") != 0:
            fail("action trace overflowed or dropped-frame count was not reported")

    segments = []
    for identity, value in sorted(tracks.items()):
        first_authority, first_rendered, first_move = (value[name] for name in
            ("firstAuthoritySeconds", "firstRenderedSeconds", "firstMovementSeconds"))
        life_first = authority_lives.get(identity[:2])
        value["firstObservedLifeFrame"] = life_first[0] if life_first else None
        value["segmentKind"] = ("render_only_identity" if first_authority is None else
            "epoch_change" if life_first and value["firstAuthorityFrame"] != life_first[0] else
            "initial_capture_clipped" if value["firstAuthorityFrame"] == first_frame else "observed_life_appearance")
        value["firstObservedAuthorityToFirstRenderedMillis"] = None if first_authority is None or first_rendered is None else (first_rendered-first_authority)*1000
        value["firstRenderedToFirstObservedMovementMillis"] = None if first_rendered is None or first_move is None else (first_move-first_rendered)*1000
        value["firstObservedAuthorityToFirstObservedMovementMillis"] = None if first_authority is None or first_move is None else (first_move-first_authority)*1000
        value["renderSpeedWorldUnitsPerSecond"] = distribution(value["_speed"])
        value["consecutiveRenderedCaptureIntervalMillis"] = distribution(value["_capture"])
        value["consecutiveRenderedCameraDisplacementWorldUnits"] = distribution(value["_camera"])
        if include_samples:
            value["samples"] = value["_samples"]
        segments.append({name: item for name, item in value.items() if not name.startswith("_")})
    birth_segments = [value for value in segments if value["segmentKind"] == "observed_life_appearance"]
    measured_births = [value for value in birth_segments if value["firstRenderedEvidence"] is not None
                       and value["firstRenderedEvidence"]["measurement_seconds"] >= 0]
    measured_summary = {"selection": "Observed life-appearance segments whose first rendered sample has measurement_seconds >= 0; all other segments and original birth summaries remain retained. Selection alone does not prove split causality.",
        "segments": len(measured_births),
        "segmentIdentities": [{name: value[name] for name in ("owner", "bodySlot", "life", "presentationEpoch")} for value in measured_births],
        "initialHighSpeedAnchorFreezePairs": sum(value["initialHighSpeedAnchorFreezePairs"] for value in measured_births),
        "initialHighSpeedAnchorFreezeObservedMillis": distribution(
            [value["initialHighSpeedAnchorFreezeObservedMillis"] for value in measured_births]),
        "firstObservedAuthorityToFirstRenderedMillis": distribution(
            [value["firstObservedAuthorityToFirstRenderedMillis"] for value in measured_births if value["firstRenderedFrame"] is not None]),
        "firstRenderedToFirstObservedMovementMillis": distribution(
            [value["firstRenderedToFirstObservedMovementMillis"] for value in measured_births if value["firstMovementFrame"] is not None]),
        "longCaptureIntervals": sum(value["longCaptureIntervals"] for value in measured_births)}
    return failures, {"rawSource": {"path": str(path.resolve()), "sha256": hashlib.sha256(path.read_bytes()).hexdigest(),
            "rows": raw_count, "frames": len(frames), "allRowsRead": True, "postBirthWindowFilter": "none"},
        "applicationReportChecked": bool(report),
        "ownersSelected": sorted(owners) if owners else "all captured owners", "segments": segments,
        "renderIdentity": "explicit render_life and " + optional_epoch if optional_epoch else
            "legacy authority life/presentation_epoch labels; actual renderer identity is not independently captured",
        "minimumAuthoritySpeedWorldUnitsPerSecond": minimum_authority_speed, "stationaryEpsilonWorldUnits": stationary_epsilon,
        "longCaptureThresholdMillis": long_frame_millis,
        "captureFrameIntervalMillis": distribution(capture), "cameraFrameDisplacementWorldUnits": distribution(camera_steps),
        "longCaptureIntervals": sum(value > long_frame_millis for value in capture),
        "observedLifeAppearanceSegments": len(birth_segments),
        "birthInitialHighSpeedAnchorFreezePairs": sum(value["initialHighSpeedAnchorFreezePairs"] for value in birth_segments),
        "birthInitialHighSpeedAnchorFreezeObservedMillis": distribution(
            [value["initialHighSpeedAnchorFreezeObservedMillis"] for value in birth_segments]),
        "birthFirstRenderedToFirstObservedMovementMillis": distribution(
            [value["firstRenderedToFirstObservedMovementMillis"] for value in birth_segments if value["firstMovementFrame"] is not None]),
        "measuredBirthSummary": measured_summary,
        "scope": ["All raw CSV rows are read and the source remains unchanged; no 0.6-second birth exclusion is applied.",
            "Stationary intervals begin with a rendered sample, never an unrendered first authority sample. Eligible frozen pairs require consecutive capture frames and matching active authority life+epoch above the velocity threshold in BOTH endpoints.",
            "Slot, life and epoch changes always split trajectories. Missing rendered frames break stationary runs and derivatives; first observed movement after a visibility gap is separately flagged.",
            "Long capture intervals remain included and flagged. A long pair of identical endpoints does not prove continuous freeze between samples. Camera displacement/zoom may change the screen position of a world-stationary body.",
            "First authority observation is not exact simulation birth (AOI, baseline or clipping may introduce it). A first appearance after frame zero is a candidate, not proof of a successful split. Epoch changes are not births.",
            "For buffered canonical bodies, render_born_at is the first verified epoch observation; for local predicted actions, current players report the shared kernel's action execution clock. Check the player report's version/scope for historical captures. Physical birth before joining/AOI entry remains unknown. render_time_seconds is the owner's playback clock and remains valid when no entity is rendered.",
            "Input-to-authoritative action latency is NOT measured: split request markers are not server acknowledgements and cannot reliably identify which body resulted.",
            "rendered means the renderer exposes a position, not that a body is unoccluded on the physical display. This is CPU capture evidence, not GPU or touch-to-photon timing.",
            "Legacy CSV lacks independent render identity. If delayed historical bodies are rendered, add actual renderer render_life AND render_epoch; old authority labels must not be used to infer historical lifetimes."]}


def self_test():
    def row(frame, life=1, epoch=1, active=1, rendered=1, x=0):
        values = {name: 0 for name in FIELDS}
        values.update(frame=frame, elapsed_seconds=frame*.02, measurement_seconds=frame*.02-.01,
            delta_seconds=.02 if frame else 0, phase="split_spam", own_count=active, largest_own_slot=0,
            largest_peer_slot=-1, owner=0, body_slot=0, life=life, presentation_epoch=epoch, active=active,
            rendered=rendered, authority_x=frame*.2, authority_vx=10, mass=100, radius=1, render_x=x,
            camera_x=frame*.03, camera_size=16)
        return values
    rows = [row(0, rendered=0), row(1), row(2), row(3), row(4, x=.2), row(5, life=2, x=100),
            row(6, life=2, epoch=2, x=110), row(7, life=2, epoch=2, active=0, rendered=0)]
    with tempfile.TemporaryDirectory(prefix="ball-split-trace-") as temporary:
        path = Path(temporary)/"network-profile-actions.csv"
        def write(values, extra=()):
            with path.open("w", newline="", encoding="utf-8") as output:
                writer = csv.DictWriter(output, fieldnames=FIELDS+extra); writer.writeheader(); writer.writerows(values)
        write(rows)
        failures, result = analyze_split_trace(path)
        assert not failures, failures
        first = result["segments"][0]
        assert first["initialHighSpeedAnchorFreezePairs"] == 2, first
        assert abs(first["initialHighSpeedAnchorFreezeObservedMillis"]-40) < .00001
        assert abs(first["firstObservedAuthorityToFirstRenderedMillis"]-20) < .00001
        assert abs(first["firstRenderedToFirstObservedMovementMillis"]-60) < .00001
        assert abs(first["freezeRuns"][0]["cameraPathWorldUnits"]-.06) < .00001
        assert len(result["segments"]) == 3 and result["segments"][2]["segmentKind"] == "epoch_change"
        assert first["renderSpeedWorldUnitsPerSecond"]["maximum"] < 11, "Crossed a reused slot/life"
        invisible = [dict(value, rendered=0) if index == 2 else value for index, value in enumerate(rows)]
        write(invisible); failures, result = analyze_split_trace(path)
        assert not failures and result["segments"][0]["initialHighSpeedAnchorFreezePairs"] == 0
        historical = [dict(value, render_life=value["life"] if value["rendered"] else 0,
            render_epoch=value["presentation_epoch"] if value["rendered"] else 0) for value in rows]
        historical[5].update(render_life=1, render_epoch=1, render_x=.2)
        write(historical, ("render_life", "render_epoch")); failures, result = analyze_split_trace(path)
        assert not failures and result["segments"][0]["visibleWithoutMatchingAuthoritySamples"] == 1
        assert result["segments"][0]["frozenHighSpeedPairs"] == 2, "Used a different authority life's velocity"
        assert result["segments"][0]["renderSpeedWorldUnitsPerSecond"]["maximum"] < 11
        assert result["measuredBirthSummary"]["segments"] == 0, "Counted an epoch change as a new child"
        current_render = [dict(value, render_life=value["life"] if value["rendered"] else 0,
            render_epoch=value["presentation_epoch"] if value["rendered"] else 0) for value in rows]
        verified = [dict(value, render_mass=100 if value["rendered"] else 0,
            render_radius=1 if value["rendered"] else 0, render_spawn_version=1.0 if value["rendered"] else 0.0,
            render_time_seconds=2+value["elapsed_seconds"], render_born_at=2 if value["rendered"] else -1) for value in current_render]
        full_columns = ("render_life", "render_epoch")+RENDER_FIELDS
        write(verified, full_columns); failures, result = analyze_split_trace(path)
        assert not failures, failures
        assert result["segments"][0]["firstRenderedEvidence"]["render_mass"] == 100
        assert result["measuredBirthSummary"]["segments"] == 1
        # A positive playback clock with no displayed entity is retained evidence.
        assert verified[0]["rendered"] == 0 and verified[0]["render_time_seconds"] > 0
        warmup = [dict(value, measurement_seconds=-.1) if index == 5 else value for index, value in enumerate(verified)]
        write(warmup, full_columns); failures, result = analyze_split_trace(path)
        assert not failures and len(result["segments"]) == 3
        assert result["observedLifeAppearanceSegments"] == 1 and result["measuredBirthSummary"]["segments"] == 0
        long_gap = [dict(value, elapsed_seconds=value["elapsed_seconds"]+.2,
            delta_seconds=value["delta_seconds"]+(.2 if index == 2 else 0)) if index >= 2 else value
            for index, value in enumerate(rows)]
        write(long_gap); failures, result = analyze_split_trace(path)
        assert not failures and result["segments"][0]["initialHighSpeedAnchorFreezePairs"] == 2
        assert result["segments"][0]["freezeRuns"][0]["longCaptureIntervals"] == 1, "Discarded a long capture interval"
        rejected = []
        for name, bad in (("duplicate_slot", rows[:2]+[rows[1]]+rows[2:]),
                          ("nonfinite", [dict(value, render_x="nan") if index == 2 else value for index, value in enumerate(rows)]),
                          ("missing_frame", rows[:2]+rows[3:]),
                          ("wrong_capture_delta", [dict(value, delta_seconds=.2) if index == 2 else value for index, value in enumerate(rows)])):
            write(bad); failures, _ = analyze_split_trace(path)
            assert failures, name+" was accepted"
            rejected.append(name)
        for name, index, change in (("nonpositive_render_mass", 2, {"render_mass": 0}),
                                    ("nonpositive_render_radius", 2, {"render_radius": 0}),
                                    ("before_verified_epoch_birth", 2, {"render_time_seconds": 1}),
                                    ("rendered_zero_epoch", 2, {"render_epoch": 0}),
                                    ("unrendered_life", 0, {"render_life": 1}),
                                    ("unrendered_epoch", 0, {"render_epoch": 1}),
                                    ("unrendered_mass", 0, {"render_mass": 1}),
                                    ("unrendered_radius", 0, {"render_radius": 1}),
                                    ("unrendered_spawn", 0, {"render_spawn_version": 1}),
                                    ("unrendered_birth", 0, {"render_born_at": 1})):
            bad = [dict(value, **change) if position == index else value for position, value in enumerate(verified)]
            write(bad, full_columns); failures, _ = analyze_split_trace(path)
            assert failures, name+" was accepted"
            rejected.append(name)
    print("SPLIT_TRACE_SELF_TEST PASS unrendered_first_frame_excluded lifetimes_epochs_separated historical_identity_supported bad_fixtures_rejected="+",".join(rejected))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("csv", nargs="?", type=Path)
    parser.add_argument("--report", type=Path, help="application report; defaults to the CSV's sibling when present")
    parser.add_argument("--output", type=Path, help="write descriptive JSON; raw source CSV is never modified")
    parser.add_argument("--owner", action="append", type=int, help="analyze this owner (repeatable); still validate every raw row")
    parser.add_argument("--minimum-authority-speed", type=float, default=1.0)
    parser.add_argument("--stationary-epsilon", type=float, default=.00001)
    parser.add_argument("--long-frame-millis", type=float, default=100)
    parser.add_argument("--include-samples", action="store_true", help="also include every tracked active/rendered sample in the JSON")
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        self_test(); return 0
    if not args.csv:
        parser.error("supply an action CSV or --self-test")
    if not all(math.isfinite(value) for value in (args.minimum_authority_speed, args.stationary_epsilon, args.long_frame_millis)) or args.minimum_authority_speed <= 0 or args.stationary_epsilon < 0 or args.long_frame_millis <= 0:
        parser.error("use finite positive velocity/frame thresholds and a nonnegative stationary epsilon")
    report_path = args.report or args.csv.with_name("network-profile-report.json")
    try:
        report = json.loads(report_path.read_text(encoding="utf-8")) if report_path.exists() else None
        if args.report and report is None:
            parser.error("the explicitly supplied report does not exist")
        failures, summary = analyze_split_trace(args.csv, report, args.owner, args.minimum_authority_speed,
            args.stationary_epsilon, args.long_frame_millis, args.include_samples)
        result = {"validCapture": not failures, "failures": failures, **summary}
        if args.output:
            args.output.write_text(json.dumps(result, ensure_ascii=False, indent=2, allow_nan=False), encoding="utf-8")
    except (OSError, ValueError, TypeError) as error:
        print("SPLIT_TRACE FAIL: "+str(error)); return 1
    print("SPLIT_TRACE "+("VALID_CAPTURE" if not failures else "INVALID: "+"; ".join(failures))+
          f" frames={summary.get('rawSource', {}).get('frames', 0)} segments={len(summary.get('segments', []))}"+
          f" birth_anchor_freeze_pairs={summary.get('birthInitialHighSpeedAnchorFreezePairs', 0)}")
    return 1 if failures else 0


if __name__ == "__main__":
    raise SystemExit(main())
