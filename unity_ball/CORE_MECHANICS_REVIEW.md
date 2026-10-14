# Core mechanics inspection, 2026-10-10

Scope: local original-game libraries provided in `../demo_godot`, and our offline Unity mechanics. Hot-update config/UI exports do not constitute recovered managed game source.

## Binary evidence

`../demo_godot/hot_cache/inspect_core.py` reads the disk ELF dynamic symbols and disassembles matching addresses from the ARM64 runtime dump with Capstone. Reproduce with `python demo_godot/hot_cache/inspect_core.py` from the workspace root. Output: `qcore_mechanics.asm`.

- `BallPlayer::Feed`, 0x1b579c: mass >32, current velocity required, default axis is player target (Player+0xa0) minus body position (Body+0x18); below length 0.01 it uses saved velocity (Body+0x98). Deducts 14, places projectile one post-deduction radius along that axis, launches at `(projectileRadius+7)*5`.
- `Player::UpdateView`, 0x1bee20: bounds over all owned bodies; width coefficient 0.375 and height coefficient 0.5. This confirms a group target rather than identical directions for every fragment.
- `BallMove::canEat`, 0x1beb2c: strict greater-than mass comparison using constant 1.3 at 0x96100, then the ingestion near test.
- `BallMove::isNear`, 0x1b4458: Manhattan early rejection; accepts squared distance <0.49 (0x960f8), otherwise squared distance < `(receiverRadius-consumedRadius*0.3)^2` (0x960d8).
- `Cell::EatByPlayer`, 0x1de46c: successful ingestion removes the consumed entry and adds mass during the traversal; no extra delayed eat timer in this function.
- `Player::render`, 0x1bdd84: same-team friendly-fire checks the candidate
  player's live ball-container count at 0x1be030 and skips only count==1 for
  equal positive team IDs; successful events remove the target ball, emit
  `MsgEat`, add receiver mass, then refresh view/score.

IDA opened the supplied binaries, but its installed processor backend failed to decode ARM64; the raw runtime files were initially detected as metapc. Addresses above are verified from ELF symbols and ARM64 instructions, not IDA's incorrect raw-file pseudocode. The disk and runtime libraries represent different code layouts from earlier Godot Q20 offset records, so constants alone do not establish version-wide equivalence.

## Changes and limitations

Wheel diameter increased from 150 to 200 reference pixels, knob from 55 to 74; drag travel scales with wheel size. Transparent body triangles now submit in ascending actual mass, making larger bodies cover smaller bodies independently of radius smoothing.

Unity now follows the native feed fallback: below the 0.01 direction band each fragment uses its own saved axis, preserving crossing feeds after a split; at or above the band the supplied wheel vector is shared. Added regression cases for neutral, 0.5%, 1%, 3% and 10% stick strength. Enemy ingestion now includes the near-center branch and strict mass threshold, with double comparison to avoid float rounding turning exactly 130/100 into greater-than.

The Unity scene boundary now has a separate `SceneEvent.Eat` path for the
native `RecvEventMsg`/`MsgEat` result. `SceneAuthorityAdapter` keeps numbered
events idempotent, validates both owners and team policy, and applies removal,
mass and authoritative ball-count updates atomically. `SetScore(ballid,score)`
is also accepted without an artificial owner because that is the official
`ExternDllManager` signature.

Our movement remains float rather than exact native arithmetic. Merge disappearance and radius smoothing are still simplified presentation; no claim that official merge animation has been reproduced. Further physical multi-touch and overlap screenshots are needed to assess the complete feel. A 25 Hz simulation can introduce up to 40 ms of action sampling; this is distinct from an ingestion timer.

### Follow-up findings

`BallPlayer::Break` at 0x1b4ee4 uses the target-minus-position action axis, checks mass >36 and nonzero current velocity, falls back below axis length 0.01, and launches at `(radius+7)*5`. `BallPlayer::Feed` is a separate path: its low-direction fallback reads the fragment's saved direction at `[0x98]`. The split-fraction parameter is capped at 1 before dividing mass. Our ordinary half split is one caller policy; arbitrary split fractions and the exact caller state have not been migrated.

The same-owner merge path is now kept separate from ingestion. `BallPlayer::Move` at 0x1b3d24-0x1b3d78 checks both native merge deadlines, requires receiver mass >= target mass, then calls `BallMove::isNear` at 0x1b4458; it does not use the enemy 1.3 mass ratio. `IngestionRules.CanMerge` mirrors that predicate. `Break` rewrites the mother's deadline at 0x1b5030-0x1b505c after the post-split radius change, so Unity also resets it per split instead of retaining an older deadline.

The supplied disk/runtime `libqcore` pair contains double arithmetic in the inspected paths. Earlier Godot references contain Q20 paths at different offsets. These require version identification before interpreting differences as bugs. The runtime Move function includes merge handling during the owned-body traversal; Unity now probes same-owner merges before movement, then applies the native-style overlap spring when a pair is not mergeable. Enemy/team ingestion remains a post-movement pass. Further work should compare event ordering, sibling cooldown fields and BeBreak/BeFeed before migrating them.

### Same-owner separation ordering

`BallPlayer::Move` checks both merge deadlines, mass ordering and `isNear` before integrating the body. When that candidate is not mergeable, the later movement block still applies `2 * (gap + 0.2) / radius` to the normalized sibling offset; the correction is not disabled when the deadline expires. Unity now follows that order. A separated fragment therefore remains a separate active body after the protection window, while an actually near pair merges before velocity can pull it apart. `GameplayRegression` covers both cases and rejects apparent self-ingestion.

### Display radius migration

`BodyVisualState.cs` now follows the existing recovered Godot ordinary DrawCircle formula and iterative radius response, independently of the domain radius. It resets on generation changes and retargets from the current displayed radius after each score change. Native LibCore handles rules, while this curve is from the managed presentation reference; it does not establish special skin or eaten-body animation fidelity.

`visual_android.log` and `visual_windows.log`: full replay and visual-state regressions passed. `visual_flow.log`: `BALL_SMOKE PASSED` across all three 900-second modes, pause/resume, result and home cleanup. This run used a hidden desktop window and proves lifecycle execution, not screenshot appearance. The newer APK installed successfully after USB reconnected. `device_visual_stress.log` confirms 16 local fragments and initial samples around 60.1 FPS with P95 16.65-16.69 ms. Benchmark input was disabled afterward.

## Validation

### Shared ordinary ingestion (2026-10-10)

`Domain/IngestionRules.cs` owns the ordinary qcore strict mass gate and near-center/overlap predicate. Enemy bodies and pellets now call the same rule. Previously pellet ingestion used `>= 1.3f` and center-inside-receiver geometry, which could recover spores earlier than the ordinary qcore overlap path. Own merge shares geometry but retains its cooldown gate.

`ingestion_shared.log` proves three 900-second deterministic replays, the outer-spore rejection and immediate near-spore mass-transfer scenarios, and the existing movement/merge/input regressions. The 640-body domain stress run measured P95 2.882 ms on this development host; this is not phone frame time. Android build succeeded. Exact double position/radius arithmetic, native cell fast paths, traversal ordering, virus feeding and both burst branches remain incomplete.

`crossfeed_android.log`: deterministic replays, crossing feed directions and strict ingestion threshold regressions passed (`BALL_VERIFY PASSED`), Android development build succeeded and was installed on USB device `5c7c338b`. `device_crossfeed.log` records PID 14410, 16 local fragments and sustained feed: initial windows 59.9-60.1 FPS, P95 16.64-16.68 ms, simulation 0.174-0.252 ms/frame, render CPU 0.426-0.603 ms/frame. This is a short stress measurement, not proof that every visual/input defect has been resolved. Automatic benchmark was disabled after capture.
