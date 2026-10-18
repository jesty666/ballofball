#!/usr/bin/env python3
"""Validate retained feed frames and describe trajectories without crossing lifetimes.

The CSV has latest authority identity and delayed presentation identity in separate
columns. A rendered historical life can legitimately outlive latest authority;
this trace does not contain presentation death timestamps and cannot prove ghosts.
"""
from __future__ import annotations

import argparse
import csv
import json
import math
from pathlib import Path
import tempfile

FIELDS = ("frame", "elapsed_seconds", "phase", "slot", "authority_life", "render_life", "observed_count",
          "server_tick", "state", "authority_active", "rendered", "authority_x", "authority_y", "authority_vx",
          "authority_vy", "render_x", "render_y", "camera_x", "camera_y", "camera_size")
INTEGER_FIELDS = set(FIELDS[:1] + FIELDS[2:11])


def distribution(values):
    if not values:
        return {"samples": 0, "minimum": None, "p50": None, "p95": None, "p99": None, "maximum": None}
    ordered = sorted(values)
    return {"samples": len(values), "minimum": ordered[0], "p50": ordered[(len(ordered)-1)//2],
            "p95": ordered[int((len(ordered)-1)*.95)], "p99": ordered[int((len(ordered)-1)*.99)], "maximum": ordered[-1]}


def validate_feed_trace(path, report, minimum_authority_lives=0):
    """Return (failures, descriptive summary); never modify or filter the CSV."""
    failures, lives, frames = [], {}, {}
    row_count, rendered_rows, authority_rows, unmatched_rows = 0, 0, 0, 0
    speeds, moving_speeds, frame_gaps, render_gaps = [], [], [], []
    motion_pairs = frozen = long_pairs = skipped_visibility = 0
    camera_displacements = []

    def fail(reason):
        if reason not in failures and len(failures) < 30:
            failures.append(reason)

    def life(slot, generation):
        return lives.setdefault((slot, generation), {"slot": slot, "life": generation, "firstAuthorityFrame": None,
            "firstAuthoritySeconds": None, "firstRenderedFrame": None, "firstRenderedSeconds": None,
            "lastAuthoritySeconds": None, "lastRenderedSeconds": None, "authorityFrames": 0,
            "renderedFrames": 0, "visibleWithoutCurrentMatchingAuthorityFrames": 0,
            "consecutiveVisiblePairs": 0, "eligibleMovingPairs": 0, "frozenMovingFrames": 0,
            "longFrameGapPairs": 0, "notRenderedIntervals": 0, "notRenderedGapFrames": 0,
            "_previous": None, "_speeds": []})

    try:
        with Path(path).open(newline="", encoding="utf-8") as source:
            reader = csv.DictReader(source)
            if not set(FIELDS).issubset(reader.fieldnames or ()):
                return ["feed trace has missing columns"], {}
            for line, raw in enumerate(reader, 2):
                row_count += 1
                try:
                    row = {name: int(raw[name]) if name in INTEGER_FIELDS else float(raw[name]) for name in FIELDS}
                    if not all(math.isfinite(value) for value in row.values()):
                        raise ValueError("non-finite number")
                except (ValueError, TypeError, KeyError, OverflowError):
                    fail(f"feed trace has invalid or non-finite numeric data at line {line}")
                    continue
                frame, slot, elapsed = row["frame"], row["slot"], row["elapsed_seconds"]
                if frame < 0 or slot < -1 or row["authority_life"] < 0 or row["render_life"] < 0 or row["observed_count"] < 0:
                    fail("feed trace has an invalid frame/slot/lifetime/count")
                if row["authority_active"] not in (0, 1) or row["rendered"] not in (0, 1):
                    fail("feed trace has a non-boolean activity flag")
                if row["camera_size"] <= 0:
                    fail("feed trace has a non-positive camera size")
                identity = tuple(row[name] for name in ("elapsed_seconds", "phase", "observed_count", "server_tick", "state",
                                                       "camera_x", "camera_y", "camera_size"))
                current = frames.setdefault(frame, {"identity": identity, "slots": set(), "rows": 0, "placeholder": False})
                current["rows"] += 1
                if identity != current["identity"]:
                    fail("feed trace rows disagree about one frame's time/count/state/camera")
                if slot in current["slots"]:
                    fail("feed trace repeats a slot within one frame")
                current["slots"].add(slot)
                if slot == -1:
                    current["placeholder"] = True
                    if row["observed_count"] or row["authority_active"] or row["rendered"] or row["authority_life"] or row["render_life"]:
                        fail("feed trace empty-frame placeholder contains an active entity")
                    continue
                if not row["authority_active"] and not row["rendered"]:
                    fail("feed trace contains a slot with neither authority nor presentation")
                if row["authority_active"]:
                    authority_rows += 1
                    if row["authority_life"] <= 0:
                        fail("an authoritative feed lacks a positive lifetime")
                    tracked = life(slot, row["authority_life"])
                    if tracked["firstAuthorityFrame"] is None:
                        tracked["firstAuthorityFrame"], tracked["firstAuthoritySeconds"] = frame, elapsed
                    tracked["lastAuthoritySeconds"] = elapsed
                    tracked["authorityFrames"] += 1
                if not row["rendered"]:
                    continue
                rendered_rows += 1
                if row["render_life"] <= 0:
                    fail("a rendered feed lacks a positive presentation lifetime")
                tracked = life(slot, row["render_life"])
                if tracked["firstRenderedFrame"] is None:
                    tracked["firstRenderedFrame"], tracked["firstRenderedSeconds"] = frame, elapsed
                tracked["lastRenderedSeconds"] = elapsed
                tracked["renderedFrames"] += 1
                matched = bool(row["authority_active"] and row["authority_life"] == row["render_life"])
                if not matched:
                    unmatched_rows += 1
                    tracked["visibleWithoutCurrentMatchingAuthorityFrames"] += 1
                authority_speed = math.hypot(row["authority_vx"], row["authority_vy"]) if matched else None
                previous = tracked["_previous"]
                if previous is not None:
                    gap_frames, delta = frame - previous["frame"], elapsed - previous["time"]
                    if gap_frames <= 0 or delta <= 0:
                        fail("a presentation lifetime has non-increasing frame/time")
                    elif gap_frames > 1:
                        tracked["notRenderedIntervals"] += 1
                        tracked["notRenderedGapFrames"] += gap_frames - 1
                        skipped_visibility += 1; render_gaps.append(delta * 1000)
                    elif delta > .1:
                        tracked["longFrameGapPairs"] += 1
                        long_pairs += 1; frame_gaps.append(delta * 1000)
                    else:
                        distance = math.hypot(row["render_x"] - previous["x"], row["render_y"] - previous["y"])
                        speed = distance / delta
                        if not math.isfinite(speed):
                            fail("a presentation derivative is non-finite")
                        else:
                            tracked["consecutiveVisiblePairs"] += 1
                            tracked["_speeds"].append(speed); speeds.append(speed)
                            if matched and previous["authoritySpeed"] is not None and authority_speed > .1 and previous["authoritySpeed"] > .1:
                                motion_pairs += 1; tracked["eligibleMovingPairs"] += 1
                                moving_speeds.append(speed)
                                if distance <= .00001:
                                    frozen += 1; tracked["frozenMovingFrames"] += 1
                tracked["_previous"] = {"frame": frame, "time": elapsed, "x": row["render_x"], "y": row["render_y"],
                                        "authoritySpeed": authority_speed}
    except (OSError, UnicodeError, csv.Error) as error:
        return ["cannot read feed trace: " + str(error)], {}

    ordered_frames = sorted(frames)
    if not frames or ordered_frames != list(range(len(frames))):
        fail("feed trace is empty or has missing frame indices")
    previous_frame = None
    for frame in ordered_frames:
        current = frames[frame]
        real_slots = current["slots"] - {-1}
        count = current["identity"][2]
        if len(real_slots) != count or current["rows"] != (count or 1) or current["placeholder"] != (count == 0):
            fail("feed trace observed_count/placeholder does not match its frame rows")
        if previous_frame is not None:
            if current["identity"][0] <= previous_frame["identity"][0]:
                fail("feed trace frame time is not strictly increasing")
            camera_displacements.append(math.hypot(current["identity"][5] - previous_frame["identity"][5],
                                                    current["identity"][6] - previous_frame["identity"][6]))
        previous_frame = current
    if report.get("feedTraceFile") != "network-profile-feeds.csv":
        fail("application report does not identify the expected feed trace")
    if report.get("feedTraceRows") != row_count or report.get("feedTraceFrames") != len(frames):
        fail("feed trace row/frame totals differ from the application report")
    if report.get("feedTraceDroppedRows") != 0:
        fail("feed trace overflowed or did not report its dropped-row count")
    authority_lives = [value for value in lives.values() if value["authorityFrames"]]
    if len(authority_lives) < minimum_authority_lives:
        fail(f"fewer than {minimum_authority_lives} distinct authoritative feed lifetimes were observed")
    latencies, lifetimes = [], []
    for value in sorted(lives.values(), key=lambda item: (item["slot"], item["life"])):
        first_authority, first_rendered = value["firstAuthoritySeconds"], value["firstRenderedSeconds"]
        delay = None if first_authority is None or first_rendered is None else (first_rendered - first_authority) * 1000
        if delay is not None:
            latencies.append(delay)
        public = {name: item for name, item in value.items() if not name.startswith("_")}
        public.update({"firstObservedAuthorityToVisibleMillis": delay, "renderSpeedWorldUnitsPerSecond": distribution(value["_speeds"])})
        lifetimes.append(public)
    summary = {"rows": row_count, "frames": len(frames), "authorityActiveRows": authority_rows, "renderedRows": rendered_rows,
               "observedAuthorityLives": len(authority_lives), "observedRenderedLives": sum(bool(value["renderedFrames"]) for value in lives.values()),
               "authorityLivesFirstObservedAfterInitialFrame": sum(value["firstAuthorityFrame"] > 0 for value in authority_lives),
               "eligibleVisibleMovingPairs": motion_pairs, "frozenVisibleMovingFrames": frozen,
               "longFrameGapPairs": long_pairs, "notRenderedIntervals": skipped_visibility,
               "visibleWithoutCurrentMatchingAuthorityFrames": unmatched_rows,
               "firstObservedAuthorityToVisibleMillis": distribution(latencies),
               "renderSpeedWorldUnitsPerSecond": distribution(speeds),
               "matchedAuthorityMovingRenderSpeedWorldUnitsPerSecond": distribution(moving_speeds),
               "longConsecutiveFrameGapMillis": distribution(frame_gaps), "notRenderedGapMillis": distribution(render_gaps),
               "cameraFrameDisplacementWorldUnits": distribution(camera_displacements), "lifetimes": lifetimes,
               "scope": "Descriptive final-render world trajectories keyed by slot and render_life. All CSV rows are retained. Derivatives do not bridge absent-render frames, life changes, or >100ms frame gaps; those gaps are reported separately. Frozen-moving pairs require matching active authority life and >0.1 world-unit/s velocity in both frames; displacement <=0.00001 is frozen. Latest-authority velocity is not the historical presentation velocity. First-observed delay is not true birth-to-screen latency; AOI entry/capture clipping and missing birth/death timestamps prevent ghost or exact lifetime claims. A missing rendered interval does not distinguish culling, AOI, death or occlusion. FPS alone does not prove smoothness."}
    return failures, summary


def self_test():
    rows = []
    def row(frame, slot=-1, authority=0, rendered=0, active=0, visible=0, x=0):
        return dict(zip(FIELDS, (frame, frame * .02, 0, slot, authority, rendered, 0 if slot < 0 else 1,
                                frame, frame+1, active, visible, x, 0, 2, 0, x, 0, 0, 0, 16)))
    rows = [row(0), row(1, 0, 10, 10, 1, 1, 0), row(2, 0, 10, 10, 1, 1, .04),
            row(3, 0, 11, 10, 1, 1, .08), row(4, 0, 11, 11, 1, 1, 9), row(5)]
    report = {"feedTraceFile": "network-profile-feeds.csv", "feedTraceFrames": 6, "feedTraceRows": 6, "feedTraceDroppedRows": 0}
    with tempfile.TemporaryDirectory(prefix="ball-feed-trace-") as temporary:
        path = Path(temporary) / "network-profile-feeds.csv"
        def write(values):
            with path.open("w", newline="") as output:
                writer = csv.DictWriter(output, fieldnames=FIELDS); writer.writeheader(); writer.writerows(values)
        write(rows); failures, summary = validate_feed_trace(path, report, 2)
        assert not failures, failures
        assert summary["observedRenderedLives"] == 2 and summary["renderSpeedWorldUnitsPerSecond"]["maximum"] < 3
        assert summary["visibleWithoutCurrentMatchingAuthorityFrames"] == 1
        rejected = []
        for label, values in (("duplicate_slot", rows[:2] + [rows[1]] + rows[2:]),
                              ("nonfinite", [dict(value, render_x="nan") if index == 2 else value for index, value in enumerate(rows)]),
                              ("missing_frame", rows[:2] + rows[3:]),
                              ("wrong_observed_count", [dict(value, observed_count=2) if index == 2 else value for index, value in enumerate(rows)])):
            write(values); failures, _ = validate_feed_trace(path, report, 2)
            assert failures, label + " was accepted"
            rejected.append(label)
    print("FEED_TRACE_SELF_TEST PASS historical_life_and_slot_reuse_separated bad_fixtures_rejected=" + ",".join(rejected))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("csv", nargs="?", type=Path)
    parser.add_argument("--report", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--minimum-authority-lives", type=int, default=0)
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        self_test(); return 0
    if not args.csv or not args.report:
        parser.error("supply the CSV and --report, or use --self-test")
    report = json.loads(args.report.read_text(encoding="utf-8"))
    failures, summary = validate_feed_trace(args.csv, report, args.minimum_authority_lives)
    result = {"passed": not failures, "failures": failures, **summary}
    if args.output:
        args.output.write_text(json.dumps(result, indent=2, allow_nan=False), encoding="utf-8")
    print("FEED_TRACE " + ("PASS" if not failures else "FAIL: " + "; ".join(failures)))
    return 1 if failures else 0


if __name__ == "__main__":
    raise SystemExit(main())
