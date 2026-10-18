# Private full-capacity room soak

This harness starts one explicitly selected RoomServer artifact on private loopback ports with temporary keys/checkpoints. It does not build, touch 708x, restart the user's services, use Unity/ADB, or overwrite evidence. Builds and measurements are separate root-controlled operations. It owns and cleans only its own child process and storage. This covers the room service; it bypasses business registration/matchmaking and does not prove Android FPS, WAN or multi-room capacity.

## Configuration and compatibility

All options use `--option value` pairs.

| Option | Default / contract |
|---|---|
| `--mode free\|teams` | `free`; production free=60 seats, teams=40 seats in eight teams of five |
| `--players` | 60 for free, 40 for teams; free `--players 50` is explicit historical compatibility. Other sizes are rejected |
| `--clients` | Every selected seat; partial clients retain the full room size and leave remaining seats AI, never count as a full-client result |
| `--scenario ordinary\|dense-capacity` | ordinary |
| `--payload normal\|legacy` | normal: UDP independent controls, compact/timed datagrams, OwnedPrediction + ActionBirths, camera_view. Legacy disables owned/action/camera only; it is not the old combined input lane |
| `--workload mixed\|movement` | mixed: direction changes, stops, held feed and recurring reliable split attempts. Movement: controls/stops only, except one real split wave in dense mode |
| `--camera-aspect` | 2712/1220; explicit finite 0.25..8. The headless camera uses canonical owner bounds, the renderer's steady display-radius/zoom formula and the real SetCameraView clipping/quantization. It does not simulate Unity radius animation, easing, prediction or actual screen sampling |
| `--rounds` / `--round-seconds` | ordinary: 3×600; dense: 1×60 (10..120 seconds) |
| `--start-mass` | ordinary100; dense requires8192 |
| `--host-dll`, `--output` | explicit host DLL required; output must not already exist |

**Changed default:** old commands without mode/players formerly selected a 50-seat free room. They now select 60. Preserve the old scope explicitly with `--mode free --players 50 --payload legacy`; old reports stay untouched and the analyzer detects their original contract. Full thirty-minute production qualification requires normal/mixed, all 60 or 40 clients, three complete600-second rounds on one child host PID. Three actors are used; this is not one actor for30minutes. Partial, legacy, movement and short probes cannot claim that qualification.

## Commands (not executed by this documentation change)

Use the already-built private bundle selected by root. Example SDK artifact layout:

```bash
# Build only in an isolated artifacts root when root schedules it.
dotnet build server/soak/Ball.RoomSoak.csproj -c Release --artifacts-path work/normal-play-performance-20261016/build
# Pure parser/coverage-shape checks: no server child, socket or simulation Step.
dotnet work/normal-play-performance-20261016/build/bin/Ball.RoomSoak/release/Ball.RoomSoak.dll --check-configuration
```

Ordinary full-client functional pilots (30 seconds is not sustained-capacity qualification):

```bash
dotnet work/normal-play-performance-20261016/build/bin/Ball.RoomSoak/release/Ball.RoomSoak.dll \
  --host-dll /absolute/verified-private-bundle/Ball.RoomServer.dll \
  --output /absolute/new-free60-pilot --mode free --clients 60 --rounds 1 --round-seconds 30
dotnet work/normal-play-performance-20261016/build/bin/Ball.RoomSoak/release/Ball.RoomSoak.dll \
  --host-dll /absolute/verified-private-bundle/Ball.RoomServer.dll \
  --output /absolute/new-teams40-pilot --mode teams --clients 40 --rounds 1 --round-seconds 30
```

After pilots and resource budgets are acceptable, independently run each mode with `--rounds 3 --round-seconds 600`, normal/mixed unchanged, in fresh output directories. Keep recovery/stall/slow phases in the raw record. Do not run both concurrently if the goal is one-room capacity; a separate multi-room test must name that scope.

Dense diagnostics, each in a fresh directory:

```bash
dotnet /absolute/private/Ball.RoomSoak.dll --host-dll /absolute/private/Ball.RoomServer.dll \
  --output /absolute/new-free60-dense-movement --mode free --scenario dense-capacity --workload movement --round-seconds 30
dotnet /absolute/private/Ball.RoomSoak.dll --host-dll /absolute/private/Ball.RoomServer.dll \
  --output /absolute/new-teams40-dense-mixed --mode teams --scenario dense-capacity --workload mixed --round-seconds 30
```

Both modes default to the full normal payload. Repeat dense diagnostics at60/120seconds as scheduled; a short failed density fixture is retained as failure, not upgraded to a capacity pass.

## Dense scope and strict density gate

Three actual native splits produce eight1024-mass mothers from8192. Their velocities, generations and actual merge deadlines are copied into a format2 checkpoint. Only the initial layout is synthetic: eight capacity-sized in-world regions; hazards begin at the edge. No runtime mass replenishment, collision override, merge-deadline extension or post-start entity injection occurs. All clients first commit their baselines, then a real reliable split wave must create at least another eight bodies per owner.

The **full16-per-owner target** is960 for free60,640 for teams40,800 for explicit free50. New authoritative coverage thresholds at players×8/×16 are added alongside historical400/600/720/800 without changing sampling/meaning. The dense gate requires the selected full target for at least80% of measured wall time between consecutive qualifying postStep samples, and enough actual new postStep births. A peak, a 1Hz inferred span or the historical800 threshold cannot substitute for960/640. Missing authoritative target coverage fails. Native ingestion/merge that reduces density is a real `fixture_insufficient` result; no physical rule is weakened to sustain the fixture. Movement pressure still has one initial split wave; mixed adds recurring split/feed. Their workload labels remain distinct.

## Workload, recovery and evidence

Controls are submitted every40ms, turn every3seconds and include a short Stop per12-second cycle. Mixed holds feed for two0.5-second pulses per cycle and requests split every6seconds. Fresh-session reconnects rotate every30seconds; separate clients pause Pump/Submit for1.5/3.1seconds every120seconds. Recovery intervals remain in measured active time. Every final Stop is newly submitted and ACKed by its own concrete control sequence. Split FIFO totals/results must match exactly, including zero ordinary-movement splits; rejected controls/actions are failures.

Artifacts keep exact manifest mode/capacity/payload/workload/aspect, all assembly hashes, all1Hz raw runtime observations, phase boundaries, per-client negotiated normal payload flags/camera control counts, independent control/action timings, original counters/histograms, density and cleanup. Histogram windows and per-peer bandwidth are not pooled away. The host ticks must remain≥24Hz per complete60-second window and round; independent analysis also applies original simulation P99 bucket≤12ms /actorWork≤20ms budgets, per-session ordinary steady P95≤65536encodedB/s, conservation and cleanup gates. These are project acceptance budgets, not official game specifications. `report.passed` alone is not the independent capacity result.

```bash
python3 -m unittest tools/test_analyze_room_soak.py
python3 tools/analyze-room-soak.py /absolute/completed-run --output /absolute/new-analysis.json
```

The analyzer preserves historical50-seat evidence semantics (including old dense600-body80% gate); new explicit manifests require960/640/full selected target. Historical failures cannot be made passing by renaming scope. It separately checks actual decoded baseline mode/player/team membership and normal owned/action flags/camera submissions. Movement does not manufacture recurring feed/split events to satisfy mixed gates. No claims about original-client cadence, Unity handfeel or backend matchmaking follow from this server harness.
