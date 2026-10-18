#!/usr/bin/env python3
"""Exercise two real Android clients in one IPv6 room without touching the old app.

Example:
  python3 tools/verify-dual-android.py --serial 'first adb serial' --serial 'second adb serial'
Use --preflight for read-only device and service checks. Install the newly built
CellGardenNetworkDebug.apk separately before running the actual scenario.
Reports omit passwords, room tickets, session tokens, and internal keys.
"""
from __future__ import annotations

import argparse
import csv
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
import json
import ipaddress
import hashlib
from pathlib import Path
import re
import secrets
import shlex
import subprocess
import sys
import time
from urllib.error import HTTPError
from urllib.parse import urlparse
from urllib.request import Request, ProxyHandler, build_opener

from udp_jitter_proxy import Schedule, UdpJitterProxy


ROOT = Path(__file__).resolve().parent.parent
ORIGINAL_PACKAGE = "org.cellgarden.offline"


class VerificationError(RuntimeError):
    pass


def atomic_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    temporary.replace(path)


class Adb:
    def __init__(self, executable, package):
        self.executable, self.package = str(executable), package
        self.directory = f"/storage/emulated/0/Android/data/{package}/files"
        self.run_as_storage = {}
        self.profile_pids = {}

    def run(self, serial, *arguments, data=None, required=True, timeout=20):
        result = subprocess.run([self.executable, "-s", serial, *arguments], input=data,
                                capture_output=True, timeout=timeout)
        if required and result.returncode:
            detail = result.stderr.decode("utf-8", "replace").strip()
            raise VerificationError(f"ADB operation failed on {serial}: {detail[:250]}")
        return result

    def text(self, serial, *arguments, **kwargs):
        return self.run(serial, *arguments, **kwargs).stdout.decode("utf-8", "replace").strip()

    def own_shell(self, serial, command, **kwargs):
        prefix = f"run-as {shlex.quote(self.package)} " if self.run_as_storage.get(serial, True) else ""
        remote = f"{prefix}sh -c {shlex.quote(command)}"
        return self.run(serial, "shell", remote, **kwargs)

    def own_read(self, serial, name, required=True):
        command = ("run-as", self.package, "cat") if self.run_as_storage.get(serial, True) else ("cat",)
        return self.run(serial, "exec-out", *command, f"{self.directory}/{name}", required=required)

    def prepare(self, serial):
        # Only the separate debug application is initialized/stopped.
        self.run(serial, "shell", "am", "force-stop", self.package)
        self.run(serial, "shell", "am", "start", "-n",
                 f"{self.package}/com.unity3d.player.UnityPlayerActivity",
                 "--ez", "ballNetworkSmoke", "false", "--ez", "ballNetworkProfile", "false",
                 "--ez", "ballSessionSmoke", "false", "--ez", "ballCameraSmoke", "false",
                 "--ez", "ballNetworkBackgroundSmoke", "false", "--ez", "ballBenchmark", "false",
                 "--es", "unity", "''")
        time.sleep(2)
        self.run(serial, "shell", "am", "force-stop", self.package)
        self.own_shell(serial, f"mkdir -p {shlex.quote(self.directory)}")
        paths = " ".join(shlex.quote(f"{self.directory}/{name}") for name in
                         ("network-profile-report.json", "network-profile.png", "network-profile-actions.csv"))
        self.own_shell(serial, f"rm -f {paths}")

    def start_profile(self, serial, configuration):
        self.own_shell(serial, f"cat > {shlex.quote(self.directory + '/network-profile-config.json')}",
                       data=json.dumps(configuration).encode("utf-8"))
        self.run(serial, "shell", "am", "start", "-n",
                 f"{self.package}/com.unity3d.player.UnityPlayerActivity",
                 "--ez", "ballNetworkSmoke", "false", "--ez", "ballNetworkProfile", "true",
                 "--ez", "ballSessionSmoke", "false", "--ez", "ballCameraSmoke", "false",
                 "--ez", "ballNetworkBackgroundSmoke", "false", "--ez", "ballBenchmark", "false",
                 "--es", "unity", "''")
        # Remember the selected process before the fixture can quit on failure.
        # Its post-exit log can still be collected with an exact PID filter.
        for _ in range(10):
            pid = self.text(serial, "shell", "pidof", self.package, required=False).split()
            if pid:
                self.profile_pids[serial] = pid[0]
                break
            time.sleep(.1)

    def capture_logs(self, serial, path):
        recorded = self.profile_pids.get(serial)
        pid = [recorded] if recorded else self.text(serial, "shell", "pidof", self.package, required=False).split()
        if not pid:
            return
        log = self.run(serial, "logcat", "-d", "--pid=" + pid[0], "-v", "threadtime", "-s", "Unity", required=False)
        path.write_bytes(log.stdout)


class Api:
    def __init__(self, business_url, room_url, internal_key):
        self.business_url, self.room_url, self.internal_key = business_url.rstrip("/"), room_url.rstrip("/"), internal_key
        self.opener = build_opener(ProxyHandler({}))

    def request(self, method, path, body=None, token=None, internal=False):
        headers = {"Accept": "application/json"}
        if token:
            headers["Authorization"] = "Bearer " + token
        if internal:
            headers["X-Ball-Internal-Key"] = self.internal_key
        data = None if body is None else json.dumps(body).encode("utf-8")
        if method == "POST" and data is None:
            data = b"{}"
        if data is not None:
            headers["Content-Type"] = "application/json"
        base = self.room_url if internal else self.business_url
        try:
            with self.opener.open(Request(base + path, data=data, method=method, headers=headers), timeout=10) as response:
                payload = response.read()
                return json.loads(payload) if payload else None
        except HTTPError as error:
            try:
                code = json.loads(error.read()).get("code", "request_failed")
            except (ValueError, AttributeError):
                code = "request_failed"
            raise VerificationError(f"{method} {path} failed: HTTP {error.code} {code}") from None

    def room(self, room_id):
        return next((room for room in self.request("GET", "/internal/rooms", internal=True)
                     if room.get("roomId") == room_id), None)

    def provision(self, spec):
        prepared = self.request("POST", "/internal/rooms/prepare", spec, internal=True)
        permit = prepared.get("permit") if isinstance(prepared, dict) else None
        if not permit:
            raise VerificationError("Room host did not issue a creation permit")
        return self.request("POST", "/internal/rooms", {"spec": spec, "permit": permit}, internal=True)


def preflight(adb, serials, api,expected_apk=None):
    health = api.request("GET", "/health")
    if health.get("roomHostReady") is not True:
        raise VerificationError("Business service is not ready with a room host")
    devices = []
    for serial in serials:
        if adb.text(serial, "get-state") != "device":
            raise VerificationError(f"Device is not authorized: {serial}")
        package_path = adb.text(serial, "shell", "pm", "path", adb.package)
        if not package_path.startswith("package:"):
            raise VerificationError(f"Install the newly built debug APK on {serial} first")
        apk_path = package_path.splitlines()[0].removeprefix("package:")
        installed_hash = adb.text(serial, "shell", "sha256sum " + shlex.quote(apk_path)).split()[0]
        candidate_apk=expected_apk or ROOT / "unity_ball/Builds/Android/CellGardenNetworkDebug.apk"
        if expected_apk is not None and not candidate_apk.is_file():raise VerificationError("Explicit APK is missing")
        if candidate_apk.exists() and installed_hash != hashlib.sha256(candidate_apk.read_bytes()).hexdigest():
            raise VerificationError(f"The installed debug APK on {serial} does not match the current built artifact")
        power = adb.text(serial, "shell", "dumpsys", "power")
        policy = adb.text(serial, "shell", "dumpsys", "window", "policy")
        awake = "mWakefulness=Awake" in power
        locked = re.search(r"^\s*showing=true\s*$", policy, re.MULTILINE) is not None
        if not awake or locked:
            raise VerificationError(f"Unlock {serial} and keep its screen awake before starting the profile")
        # run-as confirms the selected application is debuggable without
        # reading its preferences or interacting with any other application.
        adb.text(serial, "shell", "run-as", adb.package, "pwd")
        probe = f"run-as {shlex.quote(adb.package)} sh -c 'test -r /storage/emulated/0'"
        adb.run_as_storage[serial] = adb.run(serial, "shell", probe, required=False).returncode == 0
        # Some Android builds give run-as no emulated-storage mount, while the
        # authorized ADB shell has ext_data_rw. Both paths stay in this app's
        # own Android/data directory; no other application's files are read.
        device = {"serial": serial, "model": adb.text(serial, "shell", "getprop", "ro.product.model"),
                  "androidVersion": adb.text(serial, "shell", "getprop", "ro.build.version.release"),
                  "apiLevel": adb.text(serial, "shell", "getprop", "ro.build.version.sdk"),
                  "ipv4": adb.text(serial, "shell", "ip", "-o", "-4", "addr", "show", "wlan0"),
                  "globalIPv6": adb.text(serial, "shell", "ip", "-6", "addr", "show", "scope", "global"),
                  "screenAwakeAtStart": awake, "keyguardShowingAtStart": locked,
                  "installedApkSha256": installed_hash,
                  "appDataAccess": "run-as" if adb.run_as_storage[serial] else "adb-own-directory"}
        server_host = urlparse(api.business_url).hostname
        try:
            address = ipaddress.ip_address(server_host)
            device["routeToServer"] = adb.text(serial, "shell", "ip", "-6" if address.version == 6 else "-4",
                                              "route", "get", server_host, required=False)
        except ValueError:
            pass
        print(f"Ready: {device['model']} / Android {device['androidVersion']} / {serial}", flush=True)
        devices.append(device)
    return devices


def confirmation_p95(report, distribution, samples):
    values = report.get(distribution)
    count = report.get(samples, 0)
    if not isinstance(count, int) or count <= 0 or not isinstance(values, dict):
        return None
    value = values.get("p95")
    return value if isinstance(value, (int, float)) else None


def confirmation_text(report, distribution, samples):
    value = confirmation_p95(report, distribution, samples)
    return "unavailable" if value is None else f"{value:.2f}ms"


def validate(reports, server_samples, room_id, slots, transport, seconds, scenario="dual-movement", presentation=None,
             require_independent_controls=True):
    failures, performance = [], []
    for index, report in enumerate(reports):
        name = f"device-{index + 1}"
        checks = [(report.get("passed") is True, "profile failed"),
                  (report.get("roomId") == room_id, "different room"),
                  (report.get("controlledSlot") == slots[index], "wrong controlled slot"),
                  (report.get("peerOwnerSlot") == slots[1 - index], "wrong peer slot"),
                  (report.get("usesUdp") is (transport == "udp"), "unexpected transport"),
                  (report.get("peerVisibleFrames", 0) >= 30, "peer was not visible for enough frames"),
                  (report.get("peerMotionCommits", 0) >= 3, "no sustained peer movement received"),
                  (not require_independent_controls or report.get("independentControls") is True,
                   "independent controls were not negotiated; historical comparison needs explicit opt-out"),
                  ((report.get("processedControls", 0) if report.get("independentControls") else report.get("processedInputs", 0)) >= 100,
                   "too few processed continuous controls"),
                  (report.get("rejectedInputs", 0) == 0, "input was rejected"),
                  (report.get("rejectedControls", 0) == 0, "continuous control was rejected"),
                  (report.get("sceneCommits", 0) >= seconds * 10, "too few committed scenes")]
        if scenario == "dual-movement":
            checks.append((report.get("requestedSplitActions", 0) >= 1, "split phase was not reached"))
        elif scenario == "dual-jitter":
            checks += [(report.get("scenario") == scenario, "unexpected profile scenario"),
                       ((report.get("ownMotion") or {}).get("samples", 0) >= seconds * 15, "too few actual own render motion samples"),
                       ((report.get("peerMotion") or {}).get("samples", 0) >= seconds * 15, "too few actual peer render motion samples")]
        elif scenario == "dual-actions":
            expected = {"straight", "split_spam", "feed_to_mass_limit", "invalid_split_spam", "center_stop",
                        "turn_90", "turn_180", "feed_held", "straight_end"}
            checks += [(report.get("scenario") == scenario, "unexpected profile scenario"),
                       (expected.issubset(set(report.get("actionPhasesVisited") or [])), "not all action phases were executed"),
                       (report.get("actionTraceFrames", 0) >= seconds * 15, "too few unfiltered action trace frames"),
                       (report.get("actionTraceDroppedFrames", 1) == 0, "raw action trace overflowed"),
                       (report.get("requestedSplitsBelowMassThreshold", 0) > 0, "no split request was observed below the mass threshold"),
                       (report.get("observedOwnBirths", 0) > 0, "no authoritative fragment birth was observed"),
                       (report.get("submittedFeedInputs", 0) > 0, "feed input phase was not submitted"),
                       (report.get("submittedStopInputs", 0) > 0, "center-stop input phase was not submitted")]
        if presentation is not None:
            checks.append((report.get("smoothPresentation") is (presentation == "buffered"), "requested presentation mode was not applied"))
        if transport == "udp":
            checks += [(report.get("latestStatesReceived", 0) > 0, "no latest-state packets"),
                       (report.get("udpTimingEnabled") is True, "timed datagrams not negotiated")]
        failures += [f"{name}: {message}" for passed, message in checks if not passed]
        if report.get("framesPerSecond", 0) < 50:
            performance.append(f"{name}: frame rate below 50 FPS")
        if report.get("independentControls"):
            control_p95 = confirmation_p95(report, "controlResultMillis", "controlSamples")
            split_p95 = confirmation_p95(report, "inputResultMillis", "inputSamples")
            if control_p95 is None:
                performance.append(f"{name}: continuous control timing unavailable")
            elif control_p95 > 200:
                performance.append(f"{name}: continuous control confirmation P95 above 200 ms")
            if split_p95 is not None and split_p95 > 200:
                performance.append(f"{name}: reliable split confirmation P95 above 200 ms")
        else:
            legacy_p95 = confirmation_p95(report, "inputResultMillis", "inputSamples")
            if legacy_p95 is None:
                performance.append(f"{name}: legacy input timing unavailable")
            elif legacy_p95 > 200:
                performance.append(f"{name}: legacy combined input confirmation P95 above 200 ms")
        if report.get("sceneCommitGapMillis", {}).get("p95", 0) > 100:
            performance.append(f"{name}: scene commit gap P95 above 100 ms")
    if not server_samples or max(sample["room"].get("connected", 0) for sample in server_samples) != 2:
        failures.append("Room host did not observe two simultaneous real clients")
    if server_samples:
        final = server_samples[-1]["room"]
        if final.get("rejectedInputs", 0):
            failures.append("Room host rejected inputs")
        if final.get("rejectedControls", 0):
            failures.append("Room host rejected continuous controls")
        if scenario in ("dual-movement", "dual-actions") and (final.get("splitActions", 0) < 2 or final.get("feedActions", 0) < 2):
            failures.append("Room host did not execute both split and feed phases")
    overlap = min(report.get("lastTick", 0) for report in reports) - max(report.get("firstTick", 0) for report in reports)
    if overlap < seconds * 15:
        failures.append("The clients' measured authoritative tick windows did not overlap sufficiently")
    return failures, performance, overlap


def validate_action_trace(path, report, controlled_slot, require_below_mass=True):
    """Validate execution evidence; smoothness is assessed from the retained curves.

    Every frame, including stops/turns and frames above 100 ms, remains in the
    CSV. Life and epoch identify which derivatives may describe one trajectory.
    """
    failures, rows, frames, phases, split_events = [], 0, set(), set(), set()
    below_mass_events = set()
    required = {"frame", "measurement_seconds", "delta_seconds", "phase", "body_slot", "life", "presentation_epoch",
                "render_x", "render_y", "authority_vx", "authority_vy", "mass", "camera_x", "camera_y", "camera_size",
                "owner", "active", "rendered", "event_flags_1_phase_enter_2_split_request"}
    event_field = "event_flags_1_phase_enter_2_split_request"
    with path.open(newline="", encoding="utf-8") as source:
        reader = csv.DictReader(source)
        if not required.issubset(set(reader.fieldnames or [])):
            return ["raw action trace has missing columns"], {}
        historical = {"render_life", "render_epoch", "render_mass", "render_time_seconds", "render_born_at"}.issubset(reader.fieldnames or [])
        own_mass_at_events = {}
        for row in reader:
            rows += 1
            frame = int(row["frame"])
            frames.add(frame)
            if float(row["measurement_seconds"]) >= 0:
                phases.add(row["phase"])
            if int(row[event_field]) & 2:
                split_events.add(frame)
                if int(row["owner"]) == controlled_slot and int(row["active"]):
                    own_mass_at_events[frame] = max(own_mass_at_events.get(frame, 0), float(row["mass"]))
            if historical and int(row["rendered"]):
                if int(row["render_life"]) <= 0 or float(row["render_mass"]) <= 0:
                    if "a rendered historical body lacks its own life/mass" not in failures:
                        failures.append("a rendered historical body lacks its own life/mass")
                if report.get("smoothPresentation") and (int(row["render_epoch"]) <= 0 or float(row["render_time_seconds"])+1e-8 < float(row["render_born_at"])):
                    if "a buffered body was rendered before its verified epoch birth" not in failures:
                        failures.append("a buffered body was rendered before its verified epoch birth")
            if not historical and float(row["measurement_seconds"]) >= 0 and int(row["active"]) and (not int(row["rendered"]) or int(row["life"]) <= 0):
                if "an active body lacks a rendered position/life" not in failures:
                    failures.append("an active body lacks a rendered position/life")
        below_mass_events = {frame for frame, mass in own_mass_at_events.items() if mass <= 36}
    if rows != report.get("actionTraceRows") or len(frames) != report.get("actionTraceFrames"):
        failures.append("raw action trace length differs from the application report")
    if frames and (min(frames) != 0 or max(frames) + 1 != len(frames)):
        failures.append("raw action trace has missing frame indices")
    if len(split_events) != report.get("requestedSplitActions"):
        failures.append("raw action trace does not retain every split request event")
    if require_below_mass and not below_mass_events:
        failures.append("raw action trace never observed a split event with all owned masses <=36")
    return failures, {"rows": rows, "frames": len(frames), "phases": sorted(phases),
                      "splitRequestFrames": len(split_events), "belowMassSplitRequestFrames": len(below_mass_events),
                      "scope": "Execution completeness only. Raw action and camera curves include every recorded frame; no smoothness claim follows from FPS or this validation alone."}


def run(args):
    serials = args.serial
    if len(serials) != 2 or len(set(serials)) != 2:
        raise VerificationError("Supply exactly two distinct --serial values")
    if args.package == ORIGINAL_PACKAGE or not re.fullmatch(r"[A-Za-z][A-Za-z0-9_.]+", args.package):
        raise VerificationError("Use the separate debug package; the original package is excluded")
    if args.udp_jitter != "none" and (args.transport != "udp" or args.fixture != "isolated"):
        raise VerificationError("The impairment relay requires UDP and this run's isolated two-player fixture")
    if args.udp_loss_every and args.udp_jitter == "none":
        raise VerificationError("Choose --udp-jitter mild or baseline when setting --udp-loss-every")
    if args.start_mass is not None and args.fixture != "isolated":
        raise VerificationError("--start-mass is scoped to this run's isolated fixture")
    state_path = ROOT / "server/data/local-processes.json"
    state = json.loads(state_path.read_text(encoding="utf-8")) if state_path.exists() else {}
    if args.public_host:
        if args.business_url:
            raise VerificationError("Use --public-host or --business-url, not both")
        address = ipaddress.ip_address(args.public_host.strip("[]"))
        formatted = f"[{address.compressed}]" if address.version == 6 else address.compressed
        args.business_url = f"http://{formatted}:{args.business_port}"
    if not args.business_url:
        args.business_url = state.get("businessUrl")
    if not args.business_url:
        raise VerificationError("Supply --business-url or --public-host, or start the managed IPv6 services")
    host = urlparse(args.business_url).hostname
    try:
        address = ipaddress.ip_address(host)
    except ValueError:
        raise VerificationError("Use the explicit Mac IPv6 address, bracketed in a URL") from None
    if address.version != 6 or not address.is_global:
        raise VerificationError("This scenario requires the Mac global IPv6 business endpoint")
    if not args.room_url:
        args.room_url = f"http://[::1]:{state.get('roomPort', 7081)}"
    configuration = json.loads(args.internal_config.read_text(encoding="utf-8"))
    api = Api(args.business_url, args.room_url, configuration["internalKey"])
    adb = Adb(args.adb, args.package)
    devices = preflight(adb, serials, api,args.apk)
    if args.preflight:
        print("Read-only preflight passed; no app was launched or stopped.")
        return 0

    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    output = args.output or ROOT / "work" / ("dual-android-" + stamp + "-" + args.transport)
    output.mkdir(parents=True, exist_ok=True)
    sessions, room_id, reports, server_samples = [], None, [None, None], []
    proxy = None
    summary = {"passed": False, "package": args.package, "transport": args.transport,
               "requireIndependentControls": not args.allow_legacy_input,
               "scenario": args.scenario, "presentation": args.presentation,
               "addressFamily": "IPv6", "fixture": args.fixture,
               "businessEndpoint": args.business_url, "devices": devices,
               "serviceAddresses": {key: state.get(key) for key in
                                    ("businessUrl", "publicHost", "bindHost", "udpBindHost", "businessPort", "roomPort", "udpPort")},
               "scope": "Two real Android clients using the Mac global IPv6 address and one authoritative room; fresh test accounts. "
                        "Same-prefix Wi-Fi routes remain local delivery, not independent carrier/WAN validation. "
                        "Peer counters prove authoritative AOI visibility, not touch-to-photon latency."}
    try:
        with ThreadPoolExecutor(max_workers=2) as pool:
            list(pool.map(adb.prepare, serials))
        suffix = secrets.token_hex(5)
        for index in range(2):
            username, password = f"dual_{suffix}_{index}", secrets.token_urlsafe(20)
            api.request("POST", "/v1/auth/register", {"username": username, "nickname": f"双机测试 {suffix[:4]}-{index + 1}", "password": password})
            sessions.append(api.request("POST", "/v1/auth/login", {"username": username, "password": password}))
        token = lambda index: sessions[index]["accessToken"]
        room = api.request("POST", "/v1/rooms", {"mode": "teams", "name": f"双机验证 {suffix}", "allowSpectators": True}, token(0))
        room_id = room["id"]
        room = api.request("POST", f"/v1/rooms/{room_id}/join", {"team": 1}, token(1))
        for index in range(2):
            room = api.request("POST", f"/v1/rooms/{room_id}/ready", {"ready": True}, token(index))
        room = api.request("POST", f"/v1/rooms/{room_id}/start", token=token(0))
        slots = [next(member["playerSlot"] for member in room["members"] if member["accountId"] == session["account"]["id"])
                 for session in sessions]
        summary.update({"roomId": room_id, "roomGeneration": room["generation"], "humanPlayerSlots": slots,
                        "testAccounts": [{"id": session["account"]["id"], "username": session["account"]["username"]} for session in sessions]})
        if args.fixture == "isolated":
            # Only this run's unique test room is replaced. Business membership
            # and real admission claims stay intact; the test-only host has no
            # AI and a known close-spawn seed so both action phases are reached.
            original = api.room(room_id)
            if original is None or original.get("roomGeneration") != room["generation"]:
                raise VerificationError("Cannot locate this run's room specification")
            spec = dict(original["spec"])
            if sorted(member["accountId"] for member in spec["members"]) != sorted(session["account"]["id"] for session in sessions):
                raise VerificationError("The selected fixture has unexpected members; left it untouched")
            if sorted(slots) != [0, 1]:
                raise VerificationError("The two-player fixture requires the actually assigned slots 0 and 1")
            api.request("DELETE", f"/internal/rooms/{room_id}/{room['generation']}", internal=True)
            start_mass = args.start_mass if args.start_mass is not None else (400 if args.scenario == "dual-actions" else 1000)
            spec.update({"players": 2, "seed": 4364, "playerStartMass": start_mass})
            api.provision(spec)
            summary.update({"players": 2, "aiPlayers": 0, "seed": 4364, "initialMass": start_mass,
                            "fixtureScope": "An isolated diagnostic host for two real clients. This does not claim standard room allocation or 50-player capacity."})
        else:
            summary.update({"players": room["capacity"], "aiPlayers": room["capacity"] - 2,
                            "fixtureScope": "Standard business allocation with two real clients and remaining AI slots."})
        profile_configurations, upstream_endpoint = [], None
        for index in range(2):
            admission = api.request("POST", f"/v1/rooms/{room_id}/ticket", {"role": "player"}, token(index))
            if (ipaddress.ip_address(urlparse(admission["endpoint"]).hostname) != address or
                ipaddress.ip_address(urlparse(admission.get("udpEndpoint", "")).hostname) != address):
                raise VerificationError("Room tickets do not publish the requested Mac global IPv6 address")
            if args.transport == "ws":
                admission["udpEndpoint"] = ""
            elif args.udp_jitter != "none":
                current_upstream = admission["udpEndpoint"]
                if upstream_endpoint is not None and current_upstream != upstream_endpoint:
                    raise VerificationError("Both fresh room tickets must use the same UDP room host")
                upstream_endpoint = current_upstream
            profile_configurations.append({"admission": admission, "scenario": args.scenario,
                                           "targetFrameRate":args.target_frame_rate,
                                           "smoothPresentation": args.presentation == "buffered",
                                           "peerOwnerSlot": slots[1 - index], "warmupSeconds": args.warmup_seconds,
                                           "measurementSeconds": args.measurement_seconds,
                                           "wifiLowLatency": True, "compactDeltas": True,
                                           "timedDatagrams": True, "gapReports": False, "udpTrafficClass": 0})
        if upstream_endpoint is not None:
            upstream = urlparse(upstream_endpoint)
            if upstream.scheme != "udp" or upstream.hostname != str(address) or not upstream.port:
                raise VerificationError("The impairment relay must forward to the selected actual IPv6 room host")
            allowed_clients = set()
            for device in devices:
                for text in re.findall(r"\binet6\s+([0-9A-Fa-f:]+)/", device["globalIPv6"]):
                    client_address = ipaddress.IPv6Address(text)
                    if client_address.is_global:
                        allowed_clients.add(str(client_address))
            if not allowed_clients:
                raise VerificationError("No allowed phone global IPv6 addresses found for the fixture relay")
            baseline = args.udp_jitter == "baseline"
            common = {"burst_duration_ms": 0 if baseline else 350, "loss_every": args.udp_loss_every}
            proxy = UdpJitterProxy(str(address), upstream.hostname, upstream.port, room_id, room["generation"],
                                   allowed_clients, listen_port=args.jitter_port,
                                   uplink=Schedule((0,) if baseline else (5, 20, 5, 35), **common),
                                   downlink=Schedule((0,) if baseline else (5, 70, 10, 45), **common)).start()
            for profile in profile_configurations:
                # Only the transport address changes. Signed real business
                # admissions remain in memory and never enter aggregate logs.
                profile["admission"]["udpEndpoint"] = proxy.endpoint
            summary["impairmentPreset"] = args.udp_jitter
            print(f"Fixture-scoped UDP relay ready at {proxy.endpoint}; preset={args.udp_jitter}", flush=True)
        with ThreadPoolExecutor(max_workers=2) as pool:
            launches = [pool.submit(adb.start_profile, serial, config) for serial, config in zip(serials, profile_configurations)]
            for launch in launches:
                launch.result()
        started = time.monotonic()
        next_heartbeat = next_sample = started
        deadline = started + args.warmup_seconds + args.measurement_seconds + 35
        print(f"Started {args.transport} dual-client scenario in room {room_id}; slots={slots}", flush=True)
        while time.monotonic() < deadline and any(report is None for report in reports):
            now = time.monotonic()
            if proxy is not None:
                proxy.check()
            if now >= next_heartbeat:
                for index in range(2):
                    api.request("POST", "/v1/presence/heartbeat", token=token(index))
                next_heartbeat = now + 5
            if now >= next_sample:
                for index, serial in enumerate(serials):
                    if reports[index] is not None:
                        continue
                    wakefulness = adb.text(serial, "shell", "dumpsys power | grep 'mWakefulness='")
                    keyguard = adb.text(serial, "shell", "dumpsys window policy | grep -E '^[[:space:]]*showing='", required=False)
                    if "mWakefulness=Awake" not in wakefulness or "showing=true" in keyguard:
                        raise VerificationError(f"Device-{index + 1} locked or stopped being awake during sampling; this run is invalid")
                status = api.room(room_id)
                if status is None:
                    raise VerificationError("The authoritative room disappeared during the profile")
                server_samples.append({"elapsedSeconds": now - started, "room": status})
                print(f"  {now - started:.0f}s: tick={status['tick']} connected={status['connected']} "
                      f"processed inputs/actions={status['processedInputs']} rejected inputs/actions={status['rejectedInputs']}", flush=True)
                next_sample = now + 5
            for index, serial in enumerate(serials):
                if reports[index] is not None:
                    continue
                result = adb.own_read(serial, "network-profile-report.json", required=False)
                if result.returncode == 0:
                    try:
                        reports[index] = json.loads(result.stdout)
                    except (ValueError, UnicodeDecodeError):
                        continue
                    atomic_json(output / f"device-{index + 1}.json", reports[index])
                    print(f"  device-{index + 1} profile finished", flush=True)
            time.sleep(1)
        if any(report is None for report in reports):
            raise VerificationError("Timed out waiting for both device profile reports")
        time.sleep(1)  # Report JSON is written just before its screenshot.
        for index, serial in enumerate(serials):
            image = adb.own_read(serial, "network-profile.png", required=False)
            if image.returncode == 0:
                (output / f"device-{index + 1}.png").write_bytes(image.stdout)
            adb.capture_logs(serial, output / f"device-{index + 1}.log")
            if args.scenario == "dual-actions":
                trace = adb.own_read(serial, "network-profile-actions.csv")
                (output / f"device-{index + 1}-actions.csv").write_bytes(trace.stdout)
        final = api.room(room_id)
        if final is not None:
            server_samples.append({"elapsedSeconds": time.monotonic() - started, "room": final})
        failures, performance, overlap = validate(reports, server_samples, room_id, slots, args.transport,
                                                  args.measurement_seconds, args.scenario, args.presentation, not args.allow_legacy_input)
        if args.scenario == "dual-actions":
            summary["actionTraces"] = []
            for index, report in enumerate(reports):
                trace_path = output / f"device-{index + 1}-actions.csv"
                trace_failures, trace_summary = validate_action_trace(trace_path, report, slots[index])
                failures += [f"device-{index + 1}: {failure}" for failure in trace_failures]
                summary["actionTraces"].append({"file": trace_path.name, **trace_summary})
        if proxy is not None:
            proxy.stop()
            impairment = proxy.report()
            atomic_json(output / "udp-impairment.json", impairment)
            summary["networkImpairment"] = impairment
            if impairment["error"] or impairment["peerCount"] != 2:
                failures.append("The fixture relay did not maintain two healthy distinct client paths")
            if any(direction["queueOverflowDrops"] or direction["sendErrors"]
                   for peer in impairment["peers"] for direction in (peer["uplink"], peer["downlink"])):
                failures.append("The fixture relay introduced unrequested queue overflow or socket errors")
            if any(direction["schedulerOvershootMillis"]["p95"] > 10
                   for peer in impairment["peers"] for direction in (peer["uplink"], peer["downlink"])):
                performance.append("The impairment relay's scheduler overshoot P95 exceeded 10 ms; compare rendering results with caution")
        connected_samples = [sample for sample in server_samples if sample["room"]["connected"] == 2]
        tick_rate = None
        if len(connected_samples) >= 2:
            first, last = connected_samples[0], connected_samples[-1]
            tick_rate = (last["room"]["tick"] - first["room"]["tick"]) / (last["elapsedSeconds"] - first["elapsedSeconds"])
        summary.update({"passed": not failures, "failures": failures, "performanceFindings": performance,
                        "inputResultScopes": ["reliable_split_actions_only" if report.get("independentControls")
                                              else "legacy_combined_movement_feed_split" for report in reports],
                        "overlappingAuthorityTicks": overlap, "authorityTickRate": tick_rate, "serverSamples": server_samples})
        for index, report in enumerate(reports):
            confirmation = (
                f"control P95={confirmation_text(report, 'controlResultMillis', 'controlSamples')}, "
                f"split P95={confirmation_text(report, 'inputResultMillis', 'inputSamples')}"
                if report.get("independentControls") else
                f"legacy input P95={confirmation_text(report, 'inputResultMillis', 'inputSamples')}")
            print(f"device-{index + 1}: FPS={report.get('framesPerSecond', 0):.2f}, "
                  f"{confirmation}, "
                  f"scene gap P95={report.get('sceneCommitGapMillis', {}).get('p95', 0):.2f}ms, "
                  f"peer frames={report.get('peerVisibleFrames', 0)}", flush=True)
            if args.scenario == "dual-jitter":
                for subject in ("ownMotion", "peerMotion"):
                    motion = report.get(subject) or {}
                    print(f"  {subject}: samples={motion.get('samples', 0)}, "
                          f"speed ratio P95={(motion.get('speedRatio') or {}).get('p95', 0):.3f}, "
                          f"acceleration P95={(motion.get('acceleration') or {}).get('p95', 0):.3f}, "
                          f"frozen moving frames={motion.get('frozenMovingFrames', 0)}", flush=True)
            if args.scenario == "dual-actions":
                print(f"  unfiltered action frames={report.get('actionTraceFrames', 0)}, "
                      f"split requests={report.get('requestedSplitActions', 0)}, "
                      f"below-mass requests={report.get('requestedSplitsBelowMassThreshold', 0)}, "
                      f"authority births={report.get('observedOwnBirths', 0)}; inspect raw CSV for action/camera continuity", flush=True)
        print("DUAL_ANDROID_VERIFY " + ("PASS" if summary["passed"] else "FAIL"), flush=True)
        return 0 if summary["passed"] else 1
    except Exception as error:
        summary.update({"failure": str(error), "serverSamples": server_samples})
        for index, serial in enumerate(serials):
            try:
                adb.capture_logs(serial, output / f"device-{index + 1}.log")
            except Exception:
                pass
        raise
    finally:
        if proxy is not None:
            proxy.stop()
            summary["networkImpairment"] = proxy.report()
            atomic_json(output / "udp-impairment.json", summary["networkImpairment"])
        cleanup_failures = []
        for index in reversed(range(len(sessions))):
            if room_id:
                try:
                    api.request("POST", f"/v1/rooms/{room_id}/leave", token=sessions[index]["accessToken"])
                except Exception as error:
                    cleanup_failures.append(str(error))
            try:
                api.request("POST", "/v1/auth/logout", token=sessions[index]["accessToken"])
            except Exception as error:
                cleanup_failures.append(str(error))
        if cleanup_failures:
            summary["cleanupFailures"] = cleanup_failures
        if room_id:
            try:
                # A failed leave must not strand this isolated fixture. DELETE
                # is scoped to the unique room ID/generation created above.
                existing = api.room(room_id)
                if existing is not None:
                    api.request("DELETE", f"/internal/rooms/{room_id}/{summary['roomGeneration']}", internal=True)
            except Exception as error:
                summary.setdefault("cleanupFailures", []).append(str(error))
        atomic_json(output / "summary.json", summary)
        print(f"Reports: {output}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--serial", action="append", required=True, help="Repeat exactly twice; complete ADB serial")
    parser.add_argument("--package", default="org.cellgarden.macdebug")
    parser.add_argument("--apk",type=Path,help="Exact candidate APK to verify before a device comparison")
    parser.add_argument("--adb", type=Path, default=Path.home() / "Library/Android/sdk/platform-tools/adb")
    parser.add_argument("--business-url", help="Explicit http://[global IPv6]:port URL; default uses managed service state")
    parser.add_argument("--public-host", help="Bare Mac global IPv6 address; builds a bracketed business URL")
    parser.add_argument("--business-port", type=int, default=7080)
    parser.add_argument("--room-url", help="IPv6 internal room URL; default http://[::1]:managed room port")
    parser.add_argument("--internal-config", type=Path, default=ROOT / "server/data/local-config.json")
    parser.add_argument("--transport", choices=("udp", "ws"), default="udp")
    parser.add_argument("--allow-legacy-input", action="store_true",
                        help="Explicit historical comparison: allow reports without independent-control negotiation")
    parser.add_argument("--fixture", choices=("isolated", "standard"), default="isolated")
    parser.add_argument("--scenario", choices=("dual-movement", "dual-jitter", "dual-actions"), default="dual-movement",
                        help="Movement covers split/feed; jitter measures steady movement; actions retains unfiltered per-frame action/camera traces")
    parser.add_argument("--start-mass", type=float,
                        help="Isolated diagnostic fixture only; default 400 for dual-actions and 1000 for other scenarios")
    parser.add_argument("--presentation", choices=("legacy", "buffered"), default="buffered",
                        help="Same-APK presentation A/B selection, passed to the development profile configuration")
    parser.add_argument("--udp-jitter", choices=("none", "baseline", "mild"), default="none",
                        help="Optional fixture-only IPv6 relay: baseline adds 0ms; mild adds cyclic 5..70ms delays and 100..140ms bursts")
    parser.add_argument("--udp-loss-every", type=int, default=0,
                        help="With a relay, drop every Nth packet independently per direction/client; 0 disables")
    parser.add_argument("--jitter-port", type=int, default=0, help="Relay UDP port; 0 selects an unused independent port")
    parser.add_argument("--warmup-seconds", type=float, default=15)
    parser.add_argument("--measurement-seconds", type=float, default=30)
    parser.add_argument("--target-frame-rate",type=int,choices=(60,120,144),default=60,
                        help="Temporarily request this render rate in both debug clients; restore each original preference afterwards")
    parser.add_argument("--output", type=Path)
    parser.add_argument("--preflight", action="store_true")
    args = parser.parse_args()
    if not 1 <= args.warmup_seconds <= 30 or not 5 <= args.measurement_seconds <= 30:
        parser.error("warmup must be 1..30 seconds; measurement must be 5..30 seconds")
    if args.udp_loss_every < 0 or not 0 <= args.jitter_port <= 65535:
        parser.error("loss interval must be nonnegative and jitter port must be 0..65535")
    if args.start_mass is not None and not 1 <= args.start_mass <= 30000:
        parser.error("start mass must be 1..30000")
    if args.scenario == "dual-actions" and args.measurement_seconds < 28:
        parser.error("dual-actions requires at least 28 measurement seconds to include every action phase")
    try:
        return run(args)
    except Exception as error:
        print(f"DUAL_ANDROID_VERIFY FAILED: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
