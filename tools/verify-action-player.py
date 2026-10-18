#!/usr/bin/env python3
"""Run one real Mac or Android renderer through all network action phases.

The fresh room has two human members on one team, no AI, and only one actual
client. This is a single-client action/camera test, never dual-device evidence.
"""
from __future__ import annotations

import argparse
import base64
import hashlib
import hmac
import importlib.util
import ipaddress
import json
from pathlib import Path
import re
import secrets
import subprocess
import sys
import time
from datetime import datetime, timezone
from urllib.parse import urlparse
import uuid
from feed_trace import validate_feed_trace
from split_trace import analyze_split_trace

ROOT = Path(__file__).resolve().parent.parent
_spec = importlib.util.spec_from_file_location("ball_dual_android", Path(__file__).with_name("verify-dual-android.py"))
dual = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(dual)


def direct_room_admission(ticket_key, room_id, generation, account_id, slot, host, udp_port, room_port):
    """Sign only a fresh internal fixture admission; never emit its credential."""
    expires_at = int(time.time()) + 30
    claims = {"roomId": room_id, "roomGeneration": generation, "accountId": account_id,
              "playerSlot": slot, "role": "player", "expiresAt": expires_at, "ticketId": uuid.uuid4().hex}
    encode = lambda value: base64.urlsafe_b64encode(value).rstrip(b"=").decode("ascii")
    payload = encode(json.dumps(claims, separators=(",", ":")).encode("utf-8"))
    signature = encode(hmac.new(ticket_key.encode("utf-8"), payload.encode("ascii"), hashlib.sha256).digest())
    return {"roomId": room_id, "roomGeneration": generation, "playerSlot": slot, "role": "player",
            "protocolVersion": 1, "expiresAt": expires_at, "ticket": payload + "." + signature,
            "endpoint": f"ws://[{host}]:{room_port}/rooms/{room_id}",
            "udpEndpoint": f"udp://[{host}]:{udp_port}"}


def validate_report(report, status, slot, presentation, scenario="dual-actions", trace_feeds=False,
                    require_independent_controls=True):
    expected = {"straight", "split_spam", "feed_to_mass_limit", "invalid_split_spam", "center_stop",
                "turn_90", "turn_180", "feed_held", "straight_end"}
    checks = [(report.get("passed") is True, "application profile failed"),
              (report.get("controlledSlot") == slot, "unexpected controlled slot"),
              (report.get("scenario") == scenario, "unexpected scenario"),
              (report.get("smoothPresentation") is (presentation == "buffered"), "presentation selection was not applied"),
              (report.get("usesUdp") is True, "actual UDP was not negotiated"),
              (not require_independent_controls or report.get("independentControls") is True,
               "independent controls were not negotiated; historical comparison needs explicit opt-out"),
              ((report.get("processedControls", 0) if report.get("independentControls") else report.get("processedInputs", 0)) >= 100, "too few processed control samples"),
              (report.get("rejectedInputs", 0) == 0, "an input was rejected"),
              (report.get("rejectedControls", 0) == 0, "a control sample was rejected"),
              (status is not None, "the fixture disappeared")]
    if scenario == "dual-actions":
        checks += [(report.get("actionTraceDroppedFrames", 1) == 0, "raw trace overflowed"),
              (report.get("actionTraceFrames", 0) >= 450, "too few unfiltered frames"),
              (expected.issubset(set(report.get("actionPhasesVisited") or [])), "not every action phase ran"),
              (report.get("requestedSplitsBelowMassThreshold", 0) > 0, "no below-mass split request was observed"),
              (report.get("observedOwnBirths", 0) > 0, "no real fragment birth was observed"),
              (report.get("submittedFeedInputs", 0) > 0, "no held-feed inputs were submitted"),
              (report.get("submittedStopInputs", 0) > 0, "no centered-stop inputs were submitted")]
    if scenario == "split-flight":
        checks += [(report.get("actionTraceDroppedFrames", 1) == 0, "raw split trace overflowed"),
                   (report.get("actionTraceFrames", 0) >= 450, "too few retained split frames"),
                   ({"straight", "split_births", "coast"}.issubset(report.get("actionPhasesVisited") or []), "split-flight did not finish its phases"),
                   (report.get("requestedSplitActions", 0) == 4, "split-flight did not submit four split requests"),
                   (report.get("observedOwnBirths", 0) >= 7, "split-flight observed too few real fragment births"),
                   (report.get("submittedFeedInputs", 0) == 0, "split-flight unexpectedly held feed")]
    if trace_feeds:
        checks += [(report.get("feedTraceDroppedRows", 1) == 0, "feed trace overflowed"),
                   (report.get("feedTraceFrames", 0) >= 450, "too few retained feed frames")]
    if scenario == "feed-flight":
        checks += [(report.get("requestedSplitActions", 0) == 0, "feed-flight submitted a split request")]
    if status:
        checks += [(status.get("feedActions", 0) == 0 if scenario == "split-flight" else status.get("feedActions", 0) > 0, "room host feed count does not match the selected scenario"),
                   (status.get("rejectedInputs", 0) == 0, "room host rejected an input")]
        checks += [(status.get("splitActions", 0) >= 4 if scenario == "split-flight" else status.get("splitActions", 0) > 0, "room host did not execute real splits")] if scenario in ("dual-actions", "split-flight") else [
                   (status.get("splitActions", 0) == 0, "feed-flight authority executed an unexpected split")]
    return [reason for passed, reason in checks if not passed]


def launch_mac(args, configuration, output):
    path = output / "network-profile-config.json"
    path.write_text(json.dumps(configuration), encoding="utf-8")
    path.chmod(0o600)
    return subprocess.Popen([str(args.player), "-ballNetworkProfile", str(path),
                             "-ballNetworkProfileOutput", str(output), "-logFile", str(output / "player.log")],
                            cwd=ROOT, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)


def run(args):
    state_path = ROOT / "server/data/local-processes.json"
    state = json.loads(state_path.read_text(encoding="utf-8")) if state_path.exists() else {}
    local = json.loads(args.internal_config.read_text(encoding="utf-8"))
    endpoint = args.business_url or state.get("businessUrl")
    if not endpoint:
        raise dual.VerificationError("Start the managed services or supply --business-url")
    host = ipaddress.ip_address(urlparse(endpoint).hostname)
    if host.version != 6 or not host.is_global:
        raise dual.VerificationError("Use the Mac's global IPv6 endpoint")
    api = dual.Api(endpoint, args.room_url or f"http://[::1]:{state.get('roomPort',7081)}", local["internalKey"])
    if api.request("GET", "/health").get("roomHostReady") is not True:
        raise dual.VerificationError("The room host is not ready")
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    output = (args.output or ROOT / "work" / f"action-{args.platform}-{stamp}").resolve()
    output.mkdir(parents=True, exist_ok=True)
    if any((output / name).exists() for name in ("network-profile-report.json", "network-profile-actions.csv", "network-profile-feeds.csv", "summary.json")):
        raise dual.VerificationError("Use a fresh output directory so existing evidence is preserved")
    adb, devices = None, []
    if args.platform == "android":
        if not args.serial:
            raise dual.VerificationError("Android requires --serial")
        if args.package == dual.ORIGINAL_PACKAGE:
            raise dual.VerificationError("Use the separate debug package")
        adb = dual.Adb(args.adb, args.package)
        devices = dual.preflight(adb, [args.serial], api)
        adb.prepare(args.serial)
    elif not args.player.is_file():
        raise dual.VerificationError(f"Build the Mac development player first: {args.player}")

    sessions, room_id, generation, process, proxy = [], None, None, None, None
    server_samples, report = [], None
    summary = {"passed": False, "platform": args.platform, "presentation": args.presentation,
               "directRoomFixture": args.direct_room_fixture,
               "requireIndependentControls": not args.allow_legacy_input,
               "scenario": args.scenario, "actualClients": 1, "players": 2, "aiPlayers": 0,
               "seed": 4364, "initialMass": args.start_mass, "traceFeeds": args.trace_feeds, "devices": devices, "businessEndpoint": endpoint,
               "scope": "One actual renderer and socket client in a unique two-member same-team room. The second member does not connect or submit input. Raw frames include all action transients. This is not dual-device, WAN or capacity validation."}
    if args.direct_room_fixture:
        summary["scope"] += " Internal room fixture and signed admission bypass business room creation/membership/matching; private business accounts and presence still use HTTP."
    try:
        suffix = secrets.token_hex(5)
        for index in range(2):
            username, password = f"action_{suffix}_{index}", secrets.token_urlsafe(20)
            api.request("POST", "/v1/auth/register", {"username": username, "password": password,
                                                   "nickname": f"动作验证{suffix[:4]}-{index+1}"})
            sessions.append(api.request("POST", "/v1/auth/login", {"username": username, "password": password}))
        token = lambda index: sessions[index]["accessToken"]
        if args.direct_room_fixture:
            # Freeze the desired spec before its first provisioning. Deleting
            # and recreating the same identity with another spec conflicts
            # with immutable player history and can retire the tested seats.
            room_id, generation, slots = "ACTION-" + uuid.uuid4().hex.upper(), 1, [0, 1]
            specification = {"requestId": str(uuid.uuid4()), "roomId": room_id, "roomGeneration": generation,
                             "mode": "teams", "players": 2, "foodCount": 2850, "seed": 4364,
                             "playerStartMass": args.start_mass, "allowSpectators": True,
                             "members": [{"accountId": session["account"]["id"], "playerSlot": index,
                                          "nickname": session["account"]["nickname"]}
                                         for index, session in enumerate(sessions)]}
            api.provision(specification)
            room_health = api.request("GET", "/health", internal=True)
            if ipaddress.ip_address(room_health["udpBindHost"]) != host:
                raise dual.VerificationError("The fixture room host does not bind the selected public IPv6")
            admission = direct_room_admission(local["ticketKey"], room_id, generation,
                                             sessions[0]["account"]["id"], slots[0], host,
                                             room_health["udpPort"], urlparse(api.room_url).port)
        else:
            # Legacy fixture path: modern immutable history rejects changing
            # a started room's spec. Prefer --direct-room-fixture on an
            # explicitly selected private verification service.
            room = api.request("POST", "/v1/rooms", {"mode": "teams", "name": f"单机动作{suffix}", "allowSpectators": True}, token(0))
            room_id, generation = room["id"], room["generation"]
            room = api.request("POST", f"/v1/rooms/{room_id}/join", {"team": 1}, token(1))
            for index in range(2):
                room = api.request("POST", f"/v1/rooms/{room_id}/ready", {"ready": True, "team": 1}, token(index))
            room = api.request("POST", f"/v1/rooms/{room_id}/start", token=token(0))
            generation = room["generation"]
            slots = [next(member["playerSlot"] for member in room["members"] if member["accountId"] == session["account"]["id"])
                     for session in sessions]
            if sorted(slots) != [0, 1] or any(member["team"] != 1 for member in room["members"]):
                raise dual.VerificationError("The fresh members did not receive the expected same-team slots")
            existing = api.room(room_id)
            if not existing or existing.get("roomGeneration") != generation:
                raise dual.VerificationError("Cannot identify this run's isolated fixture")
            specification = dict(existing["spec"])
            if sorted(m["accountId"] for m in specification["members"]) != sorted(s["account"]["id"] for s in sessions):
                raise dual.VerificationError("Unexpected members; the host was left untouched")
            api.request("DELETE", f"/internal/rooms/{room_id}/{generation}", internal=True)
            specification.update({"players": 2, "seed": 4364, "playerStartMass": args.start_mass})
            api.provision(specification)
            admission = api.request("POST", f"/v1/rooms/{room_id}/ticket", {"role": "player"}, token(0))
        summary.update({"roomId": room_id, "roomGeneration": generation, "controlledSlot": slots[0],
                        "inactiveMemberSlot": slots[1], "sameTeam": 1,
                        "testAccountIds": [s["account"]["id"] for s in sessions]})
        upstream = urlparse(admission.get("udpEndpoint", ""))
        if upstream.scheme != "udp" or ipaddress.ip_address(upstream.hostname) != host:
            raise dual.VerificationError("The admission did not publish the selected global IPv6 UDP endpoint")
        if args.udp_jitter == "mild":
            allowed = {str(host)} if args.platform == "mac" else {
                str(ipaddress.IPv6Address(value)) for value in re.findall(r"\binet6\s+([0-9A-Fa-f:]+)/", devices[0]["globalIPv6"])
                if ipaddress.IPv6Address(value).is_global}
            proxy = dual.UdpJitterProxy(str(host), upstream.hostname, upstream.port, room_id, generation, allowed,
                                       max_clients=1, uplink=dual.Schedule((5,20,5,35)),
                                       downlink=dual.Schedule((5,70,10,45))).start()
            admission["udpEndpoint"] = proxy.endpoint
        configuration = {"admission": admission, "scenario": args.scenario, "traceFeeds": args.trace_feeds, "peerOwnerSlot": slots[1],
                         "warmupSeconds": args.warmup_seconds, "measurementSeconds": 30,
                         "smoothPresentation": args.presentation == "buffered", "wifiLowLatency": True,
                         "ownedMovementPrediction": args.owned_movement_prediction == "on",
                         "ownedActionPrediction": args.owned_action_prediction == "on",
                         "compactDeltas": True, "timedDatagrams": True, "gapReports": False, "udpTrafficClass": 0}
        if args.platform == "mac":
            process = launch_mac(args, configuration, output)
        else:
            adb.start_profile(args.serial, configuration)
        started = time.monotonic()
        deadline, next_heartbeat, next_sample = started + args.warmup_seconds + 75, started, started
        print(f"Started one {args.platform} action renderer in room {room_id}; slot={slots[0]}; jitter={args.udp_jitter}", flush=True)
        while time.monotonic() < deadline and report is None:
            now = time.monotonic()
            if proxy:
                proxy.check()
            if now >= next_heartbeat:
                for index in range(2):
                    api.request("POST", "/v1/presence/heartbeat", token=token(index))
                next_heartbeat = now + 5
            if now >= next_sample:
                status = api.room(room_id)
                if not status:
                    raise dual.VerificationError("This run's room disappeared")
                server_samples.append({"elapsedSeconds": now-started, "room": status})
                print(f"  {now-started:.0f}s tick={status['tick']} connected={status['connected']} split={status.get('splitActions',0)} feed={status.get('feedActions',0)}", flush=True)
                if args.platform == "android":
                    power = adb.text(args.serial,"shell","dumpsys power")
                    policy = adb.text(args.serial,"shell","dumpsys window policy")
                    if "mWakefulness=Awake" not in power or re.search(r"^\s*showing=true\s*$",policy,re.MULTILINE):
                        raise dual.VerificationError("The selected device locked or slept during the trace")
                next_sample = now + 5
            if args.platform == "mac":
                path = output / "network-profile-report.json"
                if path.exists():
                    try: report = json.loads(path.read_text())
                    except (ValueError,UnicodeDecodeError): pass
                elif process.poll() is not None:
                    raise dual.VerificationError(f"The Mac player exited without a profile report: {process.returncode}")
            else:
                result = adb.own_read(args.serial,"network-profile-report.json",required=False)
                if result.returncode == 0:
                    try: report = json.loads(result.stdout)
                    except (ValueError,UnicodeDecodeError): pass
                    if report is not None:
                        dual.atomic_json(output/"network-profile-report.json",report)
            time.sleep(.5)
        if report is None:
            raise dual.VerificationError("Timed out waiting for the action profile")
        if args.platform == "mac":
            process.wait(timeout=15)
        else:
            time.sleep(1)
            names = ["network-profile.png"]
            if args.scenario in ("dual-actions", "split-flight"): names.append("network-profile-actions.csv")
            if args.trace_feeds: names.append("network-profile-feeds.csv")
            for name in names:
                content = adb.own_read(args.serial,name)
                (output/name).write_bytes(content.stdout)
            adb.capture_logs(args.serial,output/"player.log")
        final = api.room(room_id)
        if final: server_samples.append({"elapsedSeconds":time.monotonic()-started,"room":final})
        failures = validate_report(report,final,slots[0],args.presentation,args.scenario,args.trace_feeds,not args.allow_legacy_input)
        expect_owned = args.owned_movement_prediction == "on"
        if report.get("ownedMovementPrediction") is not expect_owned:
            failures.append("owned movement negotiation did not match the selected comparison")
        if expect_owned and args.presentation == "buffered" and report.get("ownedMovementPredictionFrames", 0) < .95 * report.get("samples", 1):
            failures.append("owned movement sampling was inactive for more than 5 percent of measured frames")
        if report.get("ownedActionPrediction") is not (args.owned_action_prediction == "on"):
            raise dual.VerificationError("Action birth prediction capability did not match the requested mode")
        summary["ownedActionPrediction"] = report.get("ownedActionPrediction")
        summary["claimedActionVisuals"] = report.get("claimedActionVisuals")
        summary["ownedMovementPrediction"] = report.get("ownedMovementPrediction")
        summary["ownedMovementPredictionFrames"] = report.get("ownedMovementPredictionFrames", 0)
        summary["inputResultScope"] = report.get("inputResultScope") or (
            "reliable_split_actions_only" if report.get("independentControls") else "legacy_combined_movement_feed_split")
        summary["controlTimingSamples"] = report.get("controlSamples", 0)
        summary["missingControlTimingSamples"] = report.get("missingControlTimingSamples", 0)
        if process is not None and process.returncode != 0:
            failures.append(f"The Mac player exited with code {process.returncode}")
        if report.get("roomId") != room_id: failures.append("The report belongs to another room")
        if not any(sample["room"].get("connected") == 1 for sample in server_samples):
            failures.append("The room host never observed the selected single actual client")
        if args.scenario in ("dual-actions", "split-flight"):
            trace_failures, trace_summary = dual.validate_action_trace(output/"network-profile-actions.csv",report,slots[0],args.scenario=="dual-actions")
            failures += trace_failures
            summary["actionTrace"] = trace_summary
            split_failures, split_summary = analyze_split_trace(output/"network-profile-actions.csv",report,owners=[slots[0]])
            failures += split_failures
            summary["splitTrace"] = split_summary
            dual.atomic_json(output/"split-trace-summary.json", {"validCapture":not split_failures,"failures":split_failures,**split_summary})
            if args.scenario == "split-flight":
                if split_summary.get("observedLifeAppearanceSegments",0)<7: failures.append("split-flight did not capture enough new rendered life appearances")
                if split_summary.get("birthInitialHighSpeedAnchorFreezePairs",-1)!=0: failures.append("a newly rendered split still paused at its birth anchor")
        if args.trace_feeds:
            trace_failures, trace_summary = validate_feed_trace(output/"network-profile-feeds.csv",report,
                                                              11 if args.scenario == "feed-flight" else 0)
            failures += trace_failures
            if args.scenario == "feed-flight" and trace_summary.get("eligibleVisibleMovingPairs", 0) <= 10:
                failures.append("feed-flight did not retain enough visible moving feed pairs")
            summary["feedTrace"] = trace_summary
            dual.atomic_json(output/"feed-trace-summary.json", {"passed":not trace_failures,"failures":trace_failures,**trace_summary})
        if proxy:
            proxy.stop()
            impairment = proxy.report()
            dual.atomic_json(output/"udp-impairment.json",impairment)
            summary["networkImpairment"] = impairment
            if impairment["peerCount"] != 1 or impairment["error"]:
                failures.append("The fixture relay did not maintain exactly one healthy client path")
            for peer in impairment["peers"]:
                for direction in (peer["uplink"],peer["downlink"]):
                    if direction["queueOverflowDrops"] or direction["sendErrors"]:
                        failures.append("The relay introduced an unrequested queue/socket drop")
        summary.update({"passed":not failures,"failures":failures,"serverSamples":server_samples})
        print("ACTION_PLAYER_VERIFY "+("PASS" if not failures else "FAIL "+"; ".join(failures)),flush=True)
        return 0 if not failures else 1
    except Exception as error:
        summary.update({"failure":str(error),"serverSamples":server_samples})
        raise
    finally:
        if process and process.poll() is None:
            process.terminate()
            try: process.wait(timeout=5)
            except subprocess.TimeoutExpired: process.kill(); process.wait(timeout=5)
        config_path = output/"network-profile-config.json"
        if config_path.exists(): config_path.unlink()
        if proxy:
            proxy.stop()
            summary["networkImpairment"] = proxy.report()
            dual.atomic_json(output/"udp-impairment.json",summary["networkImpairment"])
        if adb:
            try:
                adb.capture_logs(args.serial,output/"player.log")
                adb.run(args.serial,"shell","am","force-stop",args.package,required=False)
                adb.run(args.serial,"shell","am","start","-n",f"{args.package}/com.unity3d.player.UnityPlayerActivity",
                        "--ez","ballNetworkSmoke","false","--ez","ballNetworkProfile","false",
                        "--ez","ballSessionSmoke","false","--ez","ballCameraSmoke","false","--es","unity","''",required=False)
            except Exception as error: summary.setdefault("cleanupFailures",[]).append(str(error))
        for session in reversed(sessions):
            if room_id and not args.direct_room_fixture:
                try: api.request("POST",f"/v1/rooms/{room_id}/leave",token=session["accessToken"])
                except Exception as error: summary.setdefault("cleanupFailures",[]).append(str(error))
            try: api.request("POST","/v1/auth/logout",token=session["accessToken"])
            except Exception as error: summary.setdefault("cleanupFailures",[]).append(str(error))
        if room_id and generation:
            try:
                if api.room(room_id): api.request("DELETE",f"/internal/rooms/{room_id}/{generation}",internal=True)
            except Exception as error: summary.setdefault("cleanupFailures",[]).append(str(error))
        dual.atomic_json(output/"summary.json",summary)
        print(f"Reports: {output}",flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--platform",choices=("mac","android"),required=True)
    parser.add_argument("--serial")
    parser.add_argument("--scenario",choices=("dual-actions","feed-flight","split-flight"),default="dual-actions")
    parser.add_argument("--trace-feeds",action="store_true")
    parser.add_argument("--start-mass",type=float,
                        help="Explicit fixture mass; direct dual-actions defaults to 140 so four fragments remain feed-eligible (>32) while repeated split reaches <=36")
    parser.add_argument("--udp-jitter",choices=("none","mild"),default="none")
    parser.add_argument("--presentation",choices=("legacy","buffered"),default="buffered")
    parser.add_argument("--owned-movement-prediction", choices=("on", "off"), default="on",
                        help="Negotiate owned physics movement, or retain buffered authority for a same-build comparison")
    parser.add_argument("--owned-action-prediction", choices=("on", "off"), default="off",
                        help="Private opt-in: predict split/feed births and claim their scoped server receipts")
    parser.add_argument("--allow-legacy-input",action="store_true",
                        help="Explicit historical comparison: allow reports without independent-control negotiation")
    parser.add_argument("--direct-room-fixture",action="store_true",
                        help="Private test only: provision a fresh immutable two-member room and sign admission with the selected internal config; bypasses business room/matching validation")
    parser.add_argument("--output",type=Path)
    parser.add_argument("--warmup-seconds",type=float,default=15)
    parser.add_argument("--business-url")
    parser.add_argument("--room-url")
    parser.add_argument("--player",type=Path,default=ROOT/"unity_ball/Builds/NetworkMac/CellGarden.app/Contents/MacOS/Cell Garden")
    parser.add_argument("--adb",type=Path,default=Path.home()/"Library/Android/sdk/platform-tools/adb")
    parser.add_argument("--package",default="org.cellgarden.macdebug")
    parser.add_argument("--internal-config",type=Path,default=ROOT/"server/data/local-config.json")
    args=parser.parse_args()
    if args.direct_room_fixture and (not args.business_url or not args.room_url):
        parser.error("direct room fixtures require explicit --business-url and --room-url verification endpoints")
    args.trace_feeds = args.trace_feeds or args.scenario == "feed-flight"
    if args.start_mass is None:
        # With the real merge clock and same-frame feed ingestion, mass400
        # can fall below36 only during the no-split feed phase, then regain
        # mass before the invalid-split phase. The explicit direct fixture
        # starts near35*4 so it exercises both gates without mutating physics.
        args.start_mass = 4000 if args.scenario == "feed-flight" else 800 if args.scenario == "split-flight" else 140 if args.direct_room_fixture else 400
    if not 36 < args.start_mass <= 30000: parser.error("start mass must be greater than 36 and at most 30000")
    if not 1<=args.warmup_seconds<=30: parser.error("warmup must be 1..30 seconds")
    try: return run(args)
    except Exception as error:
        print(f"ACTION_PLAYER_VERIFY FAILED: {error}",file=sys.stderr)
        return 1


if __name__=="__main__":
    raise SystemExit(main())
