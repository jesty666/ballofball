#!/usr/bin/env python3
"""Real Unity UI/API recovery when a committed mutation loses its success reply.

The local proxy only records paths/statuses and room IDs, never credentials or
tokens. Fresh fixture accounts use memory-only sessions inside the player.
"""
import argparse
from collections import Counter
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import subprocess
import threading
from urllib.error import HTTPError
from urllib.request import ProxyHandler, Request, build_opener


class RecoveryProxy(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, upstream):
        super().__init__(("127.0.0.1", 0), Handler)
        self.upstream = upstream.rstrip("/")
        self.opener = build_opener(ProxyHandler({}))
        self.events, self.faulted, self.failed_reads, self.failed_room_reads = [], set(), set(), set()
        self.revoked = False
        self.lock = threading.Lock()


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def do_GET(self):
        self.forward()

    def do_POST(self):
        self.forward()

    def do_DELETE(self):
        self.forward()

    def forward(self):
        parts = self.path.split("/", 3)
        if len(parts) != 4 or parts[1] != "case":
            self.send_error(404)
            return
        scenario, path = parts[2], "/" + parts[3]
        body = self.rfile.read(int(self.headers.get("Content-Length", "0")))
        headers = {key: value for key, value in self.headers.items()
                   if key.lower() in {"content-type", "authorization", "accept"}}
        target = (scenario in {"create", "room-read"} and path == "/v1/rooms" or
                  scenario == "ready" and path.endswith("/ready") or
                  scenario == "leave" and path.endswith("/leave") or
                  scenario == "cancel" and path.endswith("/cancel") or
                  scenario == "auth-expired" and path.endswith("/ready")) and self.command == "POST"
        server = self.server
        if scenario == "auth-expired" and target and not server.revoked:
            # Revoke only this fixture's real session before forwarding Ready;
            # both the protected request and its real refresh must then fail.
            revoke = Request(server.upstream + "/v1/auth/logout", b"{}", headers, method="POST")
            with server.opener.open(revoke, timeout=15) as response:
                if response.status != 204:
                    raise RuntimeError("Fixture session revocation failed")
            server.revoked = True
        forced_read = False
        with server.lock:
            if scenario == "create" and path == "/v1/me" and scenario in server.faulted and scenario not in server.failed_reads:
                server.failed_reads.add(scenario)
                forced_read = True
            if scenario == "room-read" and self.command == "GET" and path.startswith("/v1/rooms/") and scenario in server.faulted and scenario not in server.failed_room_reads:
                server.failed_room_reads.add(scenario)
                forced_read = True
        if forced_read:
            status, payload = 503, b'{"code":"fixture_read_unavailable"}'
            upstream_status = None
        else:
            request = Request(server.upstream + path, body if body else None, headers, method=self.command)
            try:
                with server.opener.open(request, timeout=15) as response:
                    status, payload = response.status, response.read()
            except HTTPError as error:
                status, payload = error.code, error.read()
            upstream_status = status
        room_id = None
        with server.lock:
            if target and 200 <= status < 300 and scenario not in server.faulted:
                if payload:
                    decoded = json.loads(payload)
                    room_id = decoded.get("id") if scenario in {"create", "room-read"} else None
                server.faulted.add(scenario)
                status, payload = 503, b'{"code":"lobby_persistence_unavailable"}'
            server.events.append({"scenario": scenario, "method": self.command, "path": path,
                                  "upstreamStatus": upstream_status, "returnedStatus": status,
                                  "target": target, "createdRoomId": room_id})
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(payload)))
        self.end_headers()
        self.wfile.write(payload)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--business-url", default="http://127.0.0.1:7080")
    parser.add_argument("--player", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=False)
    output = args.output.resolve()
    server = RecoveryProxy(args.business_url)
    worker = threading.Thread(target=server.serve_forever, daemon=True)
    worker.start()
    config = output / "config.json"
    report = output / "player-report.json"
    config.write_text(json.dumps({"endpoint": f"http://127.0.0.1:{server.server_port}", "reportPath": str(report)}))
    command = [str(args.player.resolve()), "-ballBusinessRecoverySmoke", str(config),
               "-screen-fullscreen", "0", "-screen-width", "1280", "-screen-height", "720",
               "-logFile", str(output / "player.log")]
    try:
        with (output / "console.log").open("wb") as log:
            result = subprocess.run(command, stdout=log, stderr=log, timeout=180, check=False)
    finally:
        server.shutdown()
        server.server_close()
        worker.join(5)
        (output / "proxy-events.json").write_text(json.dumps(server.events, indent=2))
    counts = Counter(event["scenario"] for event in server.events if event["target"])
    pending_intent_posts = sum(event["scenario"] == "pending-intent" and event["method"] == "POST" and
                               event["path"] == "/v1/matches" for event in server.events)
    player = json.loads(report.read_text()) if report.exists() else {"passed": False, "failure": "missing player report"}
    summary = {"passed": result.returncode == 0 and player.get("passed") is True and
               counts == Counter({"create": 1, "room-read": 1, "ready": 1, "leave": 1, "cancel": 1, "auth-expired": 1}) and
               server.faulted == {"create", "room-read", "ready", "leave", "cancel"} and server.failed_reads == {"create"} and
               server.failed_room_reads == {"room-read"} and server.revoked and pending_intent_posts == 1,
               "exitCode": result.returncode, "targetPostCounts": dict(counts),
               "faultsInjectedAfterSuccess": sorted(server.faulted), "player": player,
               "pendingIntentMatchPostCount": pending_intent_posts,
               "scope": "real Unity UI, real HTTP API; success-reply loss proxy; no disk-failure claim"}
    (output / "summary.json").write_text(json.dumps(summary, indent=2, ensure_ascii=False))
    print(json.dumps(summary, ensure_ascii=False))
    return 0 if summary["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
