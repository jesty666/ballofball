# Qcore Call Chain Evidence

## Current evidence priority (2026-10-15)

This document includes historical double-precision `qcore` findings. They
must not be treated as the active main `FixedScene` implementation. The
current supplied pack is `/Users/orange/Downloads/ball`; its recovered main
image is `hot_cache/analysis_libscene_user.so`, SHA256
`9296df84e00317fcdd953aa1c08c3e4eca8779ce66f2f5d123c62d3cb4a5160e`.
It is a raw memory image whose offsets are RVAs, not a loadable ELF. The
symbol wrapper in `work/native-ingame-audit-20261015/domain/` is for static
inspection only. Current independent AArch64 execution evidence, function
hashes and explicitly stubbed boundaries are in that work directory's
`evidence/README.md`. The original instructions run in an emulator, without
loading the supplied libraries into a game or contacting official services.

Current main-path evidence supersedes conflicting historical claims below:
`Scene::Update` (`0x9e2c0`) writes `frame*40` milliseconds; `ExecSyncMsg`
(`0xa4688`) applies direction, Break and Feed before calling Update.
Ordinary `ResetTogetherTime` (`0xb2700`) uses Q20 radius times 14000 at
TogetherCoeff=1. Main Break calls it separately for mother and child.
Neither recovered method declarations nor old documentation prove missing
BobScript method bodies, special Together flags, or an entire game replay.

## Main Network Frame Is Events Plus Operations

`ExecSyncMsg` at `0xa4688` accepts consecutive frame numbers and first
dispatches the frame's message bytes (`0xa472c..0xa4bfc`). Observed branches
include `104 RetAddBalls -> AddBalls 0xa1ca0`, `105 RetRemoveBalls ->
RemoveBalls 0xa1dac`, `107 RetSetBallScores -> SetBallScores 0xa2d60`, and
`109 RetSetPlayerAttrs -> Player::UpdateAttrs 0xaa284`. It then decodes the
operation bytes with `DecodeUseOpt 0xa4ffc`, applies direction at `0xa4d08`,
Break at `0xa4d7c`, Feed at `0xa4d90`, and calls `Scene::Update` at `0xa4c20`.
The branch handlers prove accepted message types and ordering, not the
frequency with which an official server sends them. Bounded original-byte
disassembly and hashes are in `evidence/native-authority-flow.json`.

This is not evidence for an inputs-only full server replica on the client.
In the executed main Feed/Player/Cell chain, a feed can be removed while the
client player mass stays 86. `SetBallScores` at `0xa2ee8..0xa2f18` separately
adds a received change to the current score through SetScore. Our authoritative
server must therefore retain its own consumption/mass settlement. Copying a
client-side omission into server rules would lose mass. These paths do not
establish a complete original client AI planner either: the current C# bots
remain server policy, rather than a recovered official AI implementation.

The current network keeps authoritative AOI snapshots, input acknowledgements,
entity lives, and buffered presentation. Complete C# confirmed-frame replay
is an opt-in diagnostic, not an active client transport. The actual .NET-to-Unity
Mono check diverged on the first AI child's launch velocity by one float ULP;
the baseline matched. Its recorded failure must not be represented as a
cross-runtime replay PASS. The new owned-motion path is explicitly enabled by the diagnostic profile;
normal client defaults remain off while camera/recovery and action births are
validated. It carries a
bounded complete post-tick owner image and processed control/split watermarks
in the same canonical hash. These are execution watermarks, not ingress ACKs.
The client rewinds its own shared Domain movement for at most 240ms, with
quantized pending controls; it does not run AI or world collisions. The earlier
all-owner topology fence was removed after rechecking main `Move -> EatSelfBall`:
`0xaa550..0xaa584` immediately removes the sibling and sums the receiver's Q20
mass, before an optional eat log. Fresh original-byte ARM64 replay reproduces
both the coincident merge and a merge on the second halfstep without any 107
message. The existing receiver continues moving. The display hypothesis now
follows that shared self-merge trajectory; a later authoritative state can
reverse it. This is our bounded ahead-of-server policy: original bytes prove
local merging on confirmed frames, not that the original app predicts ahead.
The evidence is in `work/native-selfmerge-recheck-20261016/`.

The additional `action_births` capability is also opt-in and defaults off.
Its cumulative, hash-committed journal identifies split births by action and
parent life, and feed births by held stream, emission ordinal and parent life.
Receipts include zero-birth attempts and same-frame deaths. Actual Domain birth
hooks preserve the physical state; the owned kernel uses the same hooks. The
client ledger supports provisional parent ancestry and claims canonical IDs
without slot or global-generation guesses. Current integration adds local
split/feed replay and rendered identity continuity. The separate C# action,
Unity Mono renderer, and single Android 13 IL2CPP UDP checks passed; the private
on/off traces remain in `work/action-birth-20261016/`. They do not establish
two-device/WAN performance or a complete original-client replica. Extra
allocation and mixed camera results remain measured limitations. `post_step_alive`
describes the birth frame only and cannot resurrect an absent/reused entity.
Death by other players, hydration and respawn still require authority.
Server consumption, mass, merging, elimination and respawn remain authoritative;
whole-world AI replay is not required by the native frame evidence above.

## Actual Root-Phone Capture (2026-10-15/16)

The user played the official app while a bounded, passive capture selected its
UID-owned sockets. Package `com.ztgame.bob` is version 19.7.3/code1973/arm64.
Reading `lib/arm64-v8a/libscene.so` from its installed APK produced SHA256
`aabf93a06cf082eb3a6235658ef2e31da039f498e92cdb845539d2ab81406496`,
identical to the supplied disk library. This establishes the installed library
identity; the restored runtime image remains a distinct artifact.

The successful capture is
`work/official-capture-20261015/session02-app10339.pcap`, SHA256
`4c2d433a31694a7b5744d1fccfe83430948a6ee4135c7398fc62457c25008e35`.
It contains 27452 selected records over 179.494423 seconds, with no truncated
pcap/IP/transport records. Tcpdump reported zero kernel drops; that does not
prove zero network loss or complete UID attribution. A short-lived socket can
be missed by the bounded sampler. Its in-memory backfill caused 11 timestamp
inversions in file order, so offline analysis sorts by timestamp and original
record index before interpreting sequence or timing.

The battle flow is IPv4 UDP. SDK TCP traffic is present in the same game UID;
its existence does not make it the battle transport. The original byte-level
paths corroborate a 16-byte upstream envelope and a separately handled
10-byte downstream message prefix, reliable sequence/ACK processing, fragments,
and Zstd. Their two checksums differ. Some captures contain multiple individually
valid eight-byte ACK units; their aggregation layer is not inferred. Unknown
CRC/framing/schema cases stay unknown. The first capture had Magisk PTY ONLCR
corruption and is excluded entirely from protocol conclusions; the successful
run passed a known-binary preflight after fixing only its temporary terminal.

Actual feed traffic uses a second path: `FeedType 0xc0ac0` calls
`SceneMgr::sendFeedCmd 0xc55ec`, which sends message 47 at `0xc58b8`.
`MsgFeed::Marshal 0x6c320` emits field1/tag08 plus a varint. The successful
sample includes 826 such packets, 813 distinct reliable commands under the
verified sequence/message/body deduplication rule. Values 1 and 2 both occur.
An absent Feed bit in upstream message100 therefore does not mean the player
did not feed. The user explicitly confirmed movement, feeding and splitting.
Type0 has a 60-ms client eligibility gate and additional batch/count conditions;
type1 uses decoded dynamic intervals. Neither raw packet rate nor the mean
message47 rate establishes a universal server feed interval. Our current 120-ms
held-feed limiter is self-hosted policy, not a proven native constant.

A further original-instruction replay (`work/held-feed-native-recheck-20261016/`)
calls main `Player::Feed` (`0xab6c8`) twice at the same scene millisecond:
both execute, taking mother mass400→386→372 and creating two spores. The
following calls at1040/1080/1120ms also execute. Main message526 supplies
dynamic input intervals through `handleFeedUpdate` and `simple_encode_set`;
its actual server formula and hot-update UI caller remain unknown. Neither
the60ms eligibility gate nor the127 fallback should replace our held policy
by guesswork. The C# implementation now separates `TrySelectHeldFeedPulse`
from `ExecuteFeedPulse`; the existing control/AI path keeps its explicit
120ms compatibility policy. A480-frame before/after full-state, owner-image
and action-trace comparison is byte-identical. There is no new pulse wire
command in this increment, so original held-input timing is still unfinished.

The captured scene-frame numbers and timestamps corroborate the native 40-ms
simulation clock. ACKs, retransmissions and multiple packet types must be
excluded before discussing input rate; the roughly 76 upstream packets/sec is
not 76 simulation frames/sec. Frame messages carry operations and authority
events together, agreeing with ExecSyncMsg's order above. Not every packet or
scene frame has been fully decoded; counts from a validated subset are not
network-loss estimates or a full-world replay.

An independently pinned subset of 3596 complete frames contains 3661 message107
events and 51123 player-score changes. Original Unmarshal/SetBallScores code
establishes signed zigzag deltas, applied as `oldRawScore + delta*1048` in Q20.
All 6202 negative changes occur on one frame phase modulo25, supporting periodic
server mass reduction. This does not establish the local `.0023/.0025/6500`
decay formula or justify shifting our tick trigger to that observed phase.
The capture began mid-session and lacks a complete prior mass/birth baseline.
Separate source hashes, aggregate-only analysis and schema evidence are retained
in `work/official-capture-20261015/score-evidence/`.

`work/native-mass-decay-20261016/` independently executes main Move for100ticks
at five masses, UpdateScore, zero-refill TimeAction and the107 apply block.
These bounded client paths do not implement our passive reduction formula;
they do not reveal the official server's formula. SyncPlayer field13 is
decoded, but varying it produces identical Player constructor bytes in the
tested empty-attribute path. No decay coefficient or tick phase was changed.
The30-case SetScore boundary replay also corrects a tempting inference:
positive raw scores below10Q20 are preserved, including raw1 and9.977099;
only raw<1 takes the10Q20 fallback. An unconditional minimum mass10 would
therefore contradict the supplied main instructions.

The offline decoder now resolves AArch64 PLT stubs through captured GOT
pointers. The disk ELF has a reconstructed section table without a normal
.plt/.rela.plt pair, so conventional section-based lookup was insufficient.

The runtime base 0x78424b3000 is supported by 1691 distinct pointer/export
offset matches; the next candidate has 34 matches. Targets are annotated
only when their base-relative offsets match this disk ELF's dynamic symbols.
Unmatched pointers remain explicitly unresolved.

Reproduce from the workspace root:

```powershell
python demo_godot/hot_cache/inspect_core.py
```

Cell::EatByPlayer ordinary wheel traversal:

1. 0x1de700: canEat predicate.
2. 0x1de728: remove wheel from cell container.
3. 0x1de754: Scene::RemoveWheel.
4. 0x1de760-0x1de77c: add consumed mass through the body's score setter.
5. 0x1de790: BallPlayer::BeBreak.
6. 0x1de7a4: Player::EatWheel.
7. 0x1de7c4: consumed wheel destruction.

Player::EatWheel at 0x1bfce4 is a conditional event notification path;
it does not implement the mass gain or burst. Unity's remove/add/burst
ordering agrees at this coarse level, but traversal order and callbacks
are not fully reproduced.

Scene::Update calls Cell::render at 0x1dfc0c, then Scene::render at
0x1dfc28. Their complete internal scheduling must be inspected before
changing Unity's tick stages. No runtime game process was attached for
this analysis; all evidence comes from the supplied local dumps.

The extracted managed battle declarations expose `NewScene(ownerid, roomsize,
foodnum, wheelnum, istrain)` and `AddPlayer(id, ballnum, teamid, x, y, score)`.
`teamid` is an explicit scene input in the official contract. Unity therefore
stores resolved team ownership in `MatchConfig` and keeps collision/ranking
logic in `Domain/TeamRules.cs` rather than deriving it in the UI; a future room
snapshot can replace the local balanced roster directly.

The native scene bridge also separates player and ball creation: `AddPlayer`
accepts `id, ballnum, teamid, x, y, score`, then `AddBall` accepts
`userid, x, y, score`. This is evidence for a future snapshot/roster boundary,
not evidence that the local simulation should create one Unity object per ball;
the current Unity arrays preserve that identity data without introducing
mobile-side GameObjects.

Unity's scene adapter now keeps the same boundary. `SceneRoster` owns the
defensive snapshot and preserves the external player/team IDs; `MatchConfig`
maps arbitrary official team IDs to compact local slots without losing the
original IDs. `MatchSimulation.ApplySceneDelta(AddPlayer)` validates the
external team ID before restoring a player's base ball, while `AddBall`,
`MoveBall`, `RemoveBall` and `Score` continue to address the player/ball
identity separately. The adapter also accepts native `AddFeed` and `AddWheel`
events into the projectile and wheel arrays, preserving their position and
score without creating Unity objects. Team collision policy is centralized in
`TeamRules.CanConsume`, so presentation and transport code cannot accidentally
turn a team ID into an ingestion rule.

Disk SHA256: F363829385A67CDAB4B99BCCEEE750359870FD712CB603E4B727F8FBB52B460A

Runtime SHA256: 6CAD5095E180332082934684BB542365A25CD513DF90AFDF0A193F7448A02946

## Deferred Wheel Breaks

Cell::render 0x1ddcf8-0x1ddd14 adds feed mass before the threshold check.
At 0x1ddd34-0x1ddd48 mass is compared with 200. Above the threshold,
0x1ddd50-0x1ddd7c appends a wheel/direction pair to the cell's container
at offset 0xb0. The feed loop continues at 0x1dddc0. After the wheel loop,
0x1dddc8-0x1dde48 traverses these pairs and calls BallWheel::Break at
0x1dde38; 0x1dde54 clears the pending container. This is per-feed queuing,
not one deduplicated request per wheel.

Unity now defers its break requests until its existing wheel/feed traversal
ends, using preallocated arrays bounded by its 1024 feed slots. Regression:
198 + 14 + 14 = 226, followed by two queued breaks produces 113, 56.5 and
56.5 mass. Native queues are per-cell; Unity still uses a global wheel pass,
so cross-cell migration/order is not established by this regression. The local
64-wheel capacity also remains a separate policy from native AddWheel.

Expanded decoder coverage includes Player::render at 0x1bdd84. Player::Update
0x1bf31c delegates to it. The per-body traversal applies score loss at
0x1bdee8, calls the virtual movement/update method at 0x1bdf0c, then invokes
RangeAreaCells at 0x1bdf7c before examining other visible players. This confirms
that Unity's all-bodies movement followed by global ingestion is still only a
local approximation; callback internals and player/container order remain to
be decoded before replacing that scheduling.

Verification/build: Builds/queued_wheel_breaks.log. Source evidence is the
reproducible offline Capstone export, not successful IDA decompilation.

## Score Cap And Cell Traversal

BallMove::SetScore at 0x1b5c48 delegates to BallFood::SetScore. The latter
loads a global through GOT 0x26c3b8 at 0x1b6228-0x1b624c, clamps score,
then recalculates radius at 0x1b6250-0x1b6274. The captured GOT pointer is
0x7842724860, image-relative 0x271860; the exported symbol at that offset
is BallFood::maxBallScore and its captured double value is 30000.0.
Unity food, spore and enemy ingestion now obey this same cap, as wheel and
self-merge ingestion already did. Objects are still consumed when at cap.
Builds/native_mass_cap.log verifies saturated food/spore and enemy cases.

Cell::EatByPlayer walks food (offset 8), feed (0x20), then wheel (0x38),
with score updates after each accepted object. RangeAreaCells at 0x1be744
uses floor(x/16) and floor(y/8), clamps to scene dimensions, and traverses
y outside x (row index y*width+x at 0x1be900-0x1be914). Unity's 5x5
spatial grid is an acceleration structure, not a replica of these native
containers. Global ordering remains unaligned; changing just the cell size
would not reproduce insertion order, deferred per-cell events or migration.

## Border And Ballistic Motion

BallMove::BorderCheck at 0x1b3120 uses half the radius as the wall margin.
It uses the scene rectangle when non-empty; each crossed axis is clamped
and its velocity negated and multiplied by the coefficient argument.
BallMove::Move at 0x1b3334 scales velocity by the field at offset 0x68,
integrates position, then calls BorderCheck with runtime constant 0x960e0
(0.1). It stops moving below the constant at 0x960d0 (0.001 magnitude).
BallMove construction at 0x1b5eb0-0x1b5ec0 stores double 0.93 at offset
0x68. BallWheel and BallFeed constructors both call this base constructor
and do not override damping. Captured vtables, reached through GOT entries
0x26c390 and 0x26c3a0, both resolve slot 0x28 to BallMove::Move. This
supports using 0.93 for these types, not the old Unity/Godot trial 0.865.

Unity projectiles now use 0.93 damping, half-radius wall margins, per-axis
0.1 reflection and a velocity stop. VerifyProjectileBorders covers both wall
signs, tangential velocity and half-radius placement. Player steering is a
separate path and is unchanged. Non-empty scene border regions and migration
between native cells remain unimplemented. Native stops through a movement
flag while retaining its tiny velocity; Unity zeros that velocity to stop,
so exact sub-threshold arithmetic is still an approximation.

## Feed Integration Interval

`Scene::Update` passes runtime double 0.02 at `0x1dfc04-0x1dfc0c` into
`Cell::render`, while `BallMove::Move` multiplies velocity by that same delta
at `0x1b3390-0x1b33a8` before BorderCheck. The Unity fixed rule tick is 0.04,
but projectiles and viruses must integrate at half a tick. Their damping stays
0.93 per simulation update; only the position delta changes to 0.02. This
removes the doubled travel distance observed in the Unity build.
`GameplayRegression.VerifyProjectileDistance` compares displacement against
`velocity * (Step*0.5)`.

## Ordinary Split Launch And Action Gate

Runtime SHA256 remains 6CAD5095E180332082934684BB542365A25CD513DF90AFDF0A193F7448A02946.
Evidence: hot_cache/qcore_mechanics.asm, BallPlayer::Break 0x1b4ee4,
BallPlayer::Feed 0x1b579c. The existing inspect_core.py export resolves these
symbols and their runtime calls; this finding does not depend on successful
IDA decompilation. IDA start script reused its server, but open.ps1 failed
to resolve an installed IDADIR in this session.

The earlier statement that Feed only gates on mass was incomplete. Both
action entry paths need their complete velocity gates inspected. In the
active main library, original Break (`0xb3a00`) and Feed (`0xb3eb4`)
execution confirms that either current or saved velocity can satisfy the
Q20 magnitude gate; both zero reject the action. The smallest positive raw
axis accepted by the squared-magnitude calculation is 1024, while 1023
rejects. A saved vector can therefore permit an action when current speed
is zero. The native gates are strictly mass>36 for Break and mass>32 for
Feed. Float Mass storage cannot represent every single Q20 LSB at those
thresholds; this remains a fidelity boundary of the managed model.

Break 0x1b5180-0x1b51b4 loads the new child's radius at 0x28, adds 7,
multiplies by 5, scales the normalized action axis and writes velocity 0x30.
There is no 0.85 factor in this chain. Unity Split removed that extra factor.
The constructor's position uses the mother's post-split radius at
0x1b50a0-0x1b50c0, followed by BorderCheck with coefficient 1.

Callflow: input split -> Break current-speed gate -> axis normalization ->
ratio-clamped mother score update -> child construction at mother.radius ->
border check -> (child.radius+7)*5 velocity -> SetPowerByPos(child,
mother+0x40) -> child[0x50] = child.position + child.velocity -> ResetRect ->
addBall.
The normal button supplies ratio 0.5; the domain command keeps the ratio
explicit for server/skill variants. `SetPowerByPos` at 0x1b4eac copies the
parent's 16-byte `[0x40]` steering vector into the child and sets `[0x78]`
active; it does not add another positional impulse. Unity mirrors that copy
with `Body.Steering`. The parent radius used for construction is read after
the parent score update and `ResetRect`, so it is the post-split radius.
The `0x50` write is a native movement cache; Unity keeps `Body.Position` at
the constructed birth point and lets the normal `0.02` movement integration
advance it, rather than treating that cache as a teleport.
VerifyMovement checks the strict 36 threshold, target-derived per-fragment
axes, post-split spawn radius, forward launch and mass conservation.
Builds/native_split_android.log is the earlier build record; the current
source also contains the threshold and per-fragment regression cases.

## Name Rendering

The managed dump identifies the official name path as NGUI `UILabel` backed by
shared `UIFont`/`BMFont` and `UIAtlas` data (`dump.cs` TypeDefIndex 327/338).
`UILabel` keeps a static label list and NGUI collects widgets into shared
`UIDrawCall` batches; names are not implemented as one independent renderer
per ball. Text/owner changes rebuild the label glyphs, while movement only
updates the widget geometry. Unity's `WorldRenderer` now mirrors that boundary
with one `NameBatch` mesh and the extracted official `yuehei` TrueType atlas
material. The exported gameplay UILabel placeholder uses that same font with
`mFontSize=25`, centered alignment and `mSpacingX=0`; the renderer uses those
values as its world-size baseline, then applies the imported ascent/line-height
for vertical placement. Owner/name strings are cached, but all currently visible
glyphs are requested every frame because UI shares and may rebuild the font
atlas. Atlas rebuild callbacks refresh glyph UVs and use the same bounded sizing
as the normal render path. Each frame rewrites only the bounded visible glyph
quads. This removes the per-fragment `TextMesh` GameObjects and their
renderer submissions from split-heavy scenes while retaining the official
Chinese glyph data.

The 2026-10-17 local dump inspection exposes `UILabel.mFontSize`, overflow and
maximum line dimensions, but does not recover the game's large-ball nickname
cap. Our presentation preserves proportional small-ball text and caps nominal
size at 42 reference pixels per 900 viewport pixels. This is a local UI choice,
not a claimed official constant; it changes neither physical radius nor score.

## Team Friendly-Fire Gate

`Cell::EatByPlayer` removes the consumed ball and calls `Player::EatBall` only
after the native `canEat`/near test. In `Player::render` at
`0x1be030-0x1be070`, the candidate player's ball-container size is compared
with one before the candidate reaches `BallMove::canEat` at `0x1be090`. A
positive matching team ID skips the candidate when its count is exactly one;
counts above one follow the normal ingestion path. This is the official "eat
down to the last ball" rule. Unity evaluates the gate after choosing the large
receiver and small target and keeps a per-pass count so a same-team collision
consumes at most the initial count minus one, leaving the final fragment alive.
The authoritative network count remains separate from that local collision
budget. Regression covers same-team two-fragment, same-team last-fragment,
authoritative count, and cross-team cases.

The native render path makes the event order explicit. At `0x1be030`,
`BallPlayer::getBallCount` is queried for the candidate player's current ball
container. A matching positive team ID is skipped only when that count is
exactly one (`0x1be03c-0x1be06c`); otherwise `BallMove::canEat` is called at
`0x1be090`. On success, `Player::removeBall` runs first (`0x1be108-0x1be11c`),
then `MsgEat` is constructed from the two ball IDs (`0x1be134-0x1be14c`), the
receiver score is increased (`0x1be15c-0x1be178`), and `Player::EatBall` is
invoked (`0x1be17c-0x1be190`). `UpdateView` and `UpdateScore` follow after the
cell traversal. Unity's `SceneEvent.Eat` and `SceneAuthorityAdapter` preserve
that atomic boundary and deduplicate explicitly numbered event messages.

## Low-Speed Direction Memory

BallMove::SetScore 0x1b5c50-0x1b5cb0 computes speed as
min(9, 1+13/(radius+1)) times the speed multiplier at 0x70. The Unity
curve was corrected on 2026-10-13 from `1+min(9,13/(radius+1))` to
`min(9,1+13/(radius+1))`; the previous statement that it already matched
was incorrect for tiny fragments. Main-scene `FixedScene::BallPlayer::SetMaxSpeed`
at 0xb1758 independently caps the ratio at 8, then adds 1. Original ARM64
speed and movement replay is saved in `work/speed_native_replay_20261013.json`.
The old double qcore path at 0x1b4200-0x1b4278 tests speed 0.001 and
steering 0.01. That is not the current main rule. Full original main Move
execution (including SetScore, SetMaxSpeed, RawSqrt and BorderCheck, without
callee stubs) confirms that the saved-velocity write at 0xb22b0 requires
speed >=1. Low analog motion can change current velocity while keeping the
last substantial saved direction. The managed path now uses
this main threshold; using qcore's lower thresholds here changes subsequent
near-center Feed and Break fallback directions. Evidence and eight original
single-ball trajectories are in `domain/native-single-move.json` under the
current native audit directory. The shared float motion calculation still
differs from Q20 by small arithmetic errors; these trajectories do not prove
full multi-ball scheduling or collision equivalence.

Break 0x1b4fa8-0x1b4fcc substitutes X=1 if the normalized action axis remains
below 0.01. Unity ActionAxis includes this positive-X fallback after its
current-speed gate and saved-direction fallback. V2's normalization tolerance
and the local scheduling remain separate approximations.
The old `slow_direction_android.log` records the former qcore behavior. It
must not be used as acceptance evidence for the newly selected main rule.

## Protected Sibling Spring In Main Move

Original main Move prefix execution at 0xb17b0..0xb1ea4 confirms
`(2*gap - 0.4)/radius`, along the normalized vector toward the sibling,
while the gap is at most 0.2 and merge protection has not expired.
At zero gap and radius 1, main produces approximately -0.3999996:
the balls repel. The former managed qcore expression `2*gap + 0.4`
produces +0.4 at the same contact and attracts the pair instead.
The managed spring now uses the main sign. Eight original-prefix force
cases cover gap -0.5 through 0.21; only allocator/copy/free boundaries are
stubbed and the prefix stops before integration. A separate managed Step
check verifies that a touching protected pair actually separates. Float
normalization and radius remain approximations, rather than a claim of
bit-exact full main movement.

## Ordinary Feed Launch And Distance

The active main path is `BallPlayer::Feed` at `0xb3eb4`. Its current-or-saved
velocity gate is covered above. The complete ordinary birth path confirms
the 14-score subtraction, placement at the parent's post-subtraction radius,
and launch velocity `axis * (feed.radius + 7) * 5`, followed by BorderCheck
and AddFeed. This agrees structurally with the historical qcore launch path
at `0x1b579c`; it does not make their later movement schedules equivalent.

Full original main Feed -> UpdateFeedWheel -> BallMove::Move execution
confirms one full-tick dt of Q20 41943 (about 40ms), with damping Q20 907018
(about 0.865). The old managed combination of 20ms and 0.93 came from
double qcore. Ordinary type-0 viruses use the same main full-tick advance.
The domain and presentation now use this schedule together: raw feed/virus
velocity already represents world units per second, and the old presentation
multiplier 0.5 has been removed. Player balls still receive two half steps;
they must not inherit the projectile schedule. Evidence, guest-service
boundaries and ordinary-type limits are in `domain/native-feed-birth.json`.

## Split Protection And Same-Owner Movement

The old double-immediate decoding and clock conversion in this section were
wrong. The qcore instructions assemble `0x41cdcd6500000000` (1e9), not
`0x41cd650000000000` (986316800). The previous managed multiplier
`1.38084352` seconds per radius is not supported by that instruction chain.

The active main library establishes the clock directly. Its ordinary
`ResetTogetherTime` (`0xb2700`) computes
`nowMs + floorQ20(radiusRaw * 14000 * TogetherCoeff)`; the ordinary
coefficient is 1. `Scene::Update` stores integer `frame*40` milliseconds.
Main Break (`0xb3a00`) resets mother and child separately using each one's
post-score-update radius. The old qcore asymmetric store must not substitute
for this main-library child behavior. Main Move allows a pair at the exact
deadline, provided both deadlines have arrived; there is no extra epsilon
or strict one-tick wait. Human actions dispatched before Scene::Update use
the previous confirmed frame clock; actions reached during Update use the
current frame clock.

After EatSelfBall, the main instruction loop renews the receiver by radius
times 8000 milliseconds and other owned siblings by radius times 2000.
The assignment is `min(oldDeadline + increment, now + radius*8000)`,
with native Q20 truncation. It can lower a distant old deadline to that cap;
the earlier claim that it never lowers an existing deadline was wrong.
Independent original-instruction tests cover normal ResetTogetherTime,
deadline equality, the post-merge vector loop, and dispatch order. They do
not prove special Together flags or the complete collision traversal.

Radius must also come from the native mass path: SetScore uses Q20
constants 44040 and 157286, followed by RawSqrt. Rounding a float display
radius back to Q20 is insufficient: mass 690 produced 75561 ms in the
managed formula versus 75560 ms in the original instructions, delaying the
first eligible 40-ms tick. The compiled merge-clock implementation matches all
30030 original mass-to-deadline cases. The Q20 ingestion predicates also match
1405 original geometry cases. Body position integration and render radius remain
the bounded float model; this does not establish complete native scheduling.

The old blanket birth-tick ingestion exclusion was also unsupported.
Original main Feed followed by Cell::EatByPlayer can remove the new feed in
the same frame when geometry overlaps, including a deliberately overlapping
producer. A real ordinary virus UpdateFeedWheel consumes a new feed in that
frame as well. There is no producer/birth-tick immunity in these tested paths.
`SpawnTick` remains identity/history data; it must not delay physics just to
guarantee a visible projectile. Short-lived birth/death rendering requires
its own event/lifetime handling. Main UpdateFeedWheel runs before
UpdatePlayer; the custom AI stage and complete per-player collision traversal
remain separately identified implementation boundaries.

The touch input path is restricted to the left half and snaps the visual
joystick to zero inside `0.12`. Releasing the active pointer leaves its last
non-zero steering vector in the input state, matching the native movement
controller's saved steering behavior; a later touch replaces it. In
`BallPlayer::Feed` at `0x1b579c`, a null direction first becomes
`playerTarget[0xa0] - fragment[0x18]`; only when that target-relative vector is
below the native `0.01` threshold does it fall back to the fragment's saved
direction at `[0x98]`. Unity now keeps touch feeds on this nullable path for
the complete drag, so small drags cross from the shared target geometry and
larger drags become parallel only when that geometry reaches both fragments.
Direct explicit commands remain available for keyboard/server actions. No
official `0.56` or `0.72` UI cutoff was found in the supplied SO or managed
dump, so those guessed ratios are not used. `GameplayRegression.VerifyMovement`
covers rapid split protection and `VerifyCrossFeed` covers target-relative
touch drags plus explicit-axis trajectories.

### Additional caller/config evidence (October16)

The bounded `work/native-feed-input-caller-20261016/` review finds no executable held-input caller that selects native FeedType0 versus1. CustomKeyConfig lines504–538 explicitly separate macro hold `duration` from click `intervaltime`; its60ms feed item is a technique-room macro, while its120ms item is split. GamePlaySettingConfig lines3481–3539 describes8–30 feeds/second for LootEscape, a separate game mode. Neither establishes normal free/team held behavior or the server message526 formula. Four SpitButton prefabs have UI/transform/collider components without a serialized gameplay callback; dynamic binding remains unknown. Do not turn these text/config matches into ordinary-mode server rules.
