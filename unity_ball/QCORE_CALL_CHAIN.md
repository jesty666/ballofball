# Qcore Call Chain Evidence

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

Break 0x1b4f30-0x1b4f48 requires the magnitude of current velocity at 0x30
to be strictly above zero. Feed 0x1b57f4-0x1b5814 instead gates on the
fragment mass at 0x10; a stationary fragment can still feed when it has
enough mass. Saved direction at 0x98 is an axis fallback after Feed's vector
threshold, while ActionAxis keeps the separate Break velocity gate.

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
for vertical placement. Owner/name strings are cached, glyphs are requested
only after an owner change, and each frame rewrites only the bounded visible
glyph quads. This removes the per-fragment `TextMesh` GameObjects and their
renderer submissions from split-heavy scenes while retaining the official
Chinese glyph data.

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
BallPlayer::Move 0x1b4200-0x1b4278 compares current speed against runtime
double 0.001 (0x960d0), then steering magnitude at 0x40 against double
0.01 (0x96098). Only when both are below these limits does it stop;
otherwise velocity 0x30 is copied into saved direction 0x98.
Unity previously required speed >=1 for this copy. It now uses the native
combined condition, preserving direction even for gentle analog movement.

Break 0x1b4fa8-0x1b4fcc substitutes X=1 if the normalized action axis remains
below 0.01. Unity ActionAxis includes this positive-X fallback after its
current-speed gate and saved-direction fallback. V2's normalization tolerance
and the local scheduling remain separate approximations.
VerifyMovement exercises mass 30000, analog strength 0.03, neutral feeding,
and low-speed reversal. All domain regressions pass in slow_direction_android.log.

## Ordinary Feed Launch And Distance

The native ordinary feed path is `BallPlayer::Feed` at `0x1b579c` (the
multi-feed helper `BeFeed` at `0x1b5294` is a separate path). Feed first
requires current velocity magnitude above zero, then normalizes the supplied
action vector, falls back to the saved direction when the input is below
`0.01`, and finally uses `(+1,0)` when no direction can be normalized.
After subtracting 14 score, it reads the parent's updated radius and creates
the feed at `parent.position + axis * parent.radius`; there is no feed-radius
or extra gap term in the spawn position. After constructing `BallFeed`, the
launch code reads the new feed object's radius at `[0x28]` and sets velocity
to `axis * (feed.radius + 7) * 5`; it then calls `BorderCheck(scene, 1.0)` and
`AddFeed`.

Unity now follows this path. `MoveSpores` applies the native `0.93` damping
and `MatchConfig.Step * 0.5` (`0.02`) integration afterward, so the first
observed velocity is the launch velocity times `0.93` and the first position
delta is that damped velocity times `0.02`. The prior fixed `0.10` launch
multiplier and `radius + feedRadius + 0.2` spawn offset were removed.

## Split Protection And Same-Owner Movement

`BallPlayer::Break` writes the post-break ingestion deadline into the ball's
`[0x88]` timestamp field. Both the ordinary path (`0x1b5038-0x1b505c`) and
the wheel-break path (`0x1b5140-0x1b516c`) add `radius * 14 * 986316800`,
where `986316800` is the captured double at `0x41cd650000000000`. The move
loop at `0x1b3d24-0x1b3d48` compares each candidate's deadline against the
current player time and skips the candidate while either timestamp is still
in the future. This is a native clock value, not a short fixed 0.5-second
merge grace.

Unity converts the captured `1e10`-tick-per-second value to elapsed seconds
and uses `radius * 1.38084352`. The mother and newly constructed child each
receive a deadline from its own post-update radius, matching the two native
stores at `0x1b5038-0x1b505c` and `0x1b5140-0x1b516c`. The existing
`radius * 1.4` behavior was the rounded form of this native value; the new
constant keeps the exact captured multiplier. Unity also treats the deadline
as a strict boundary with a small float tolerance so a rounded fixed tick
cannot merge a newborn early.
Same-owner ingestion now follows the native predicate directly: after both
deadlines expire, the larger fragment is selected and `isNear` alone decides
whether the candidate is merged. The earlier managed relative-velocity veto
was removed because `BallPlayer::Move` does not apply that condition to an
already-near pair. After a successful merge, the native loop at
`0x1b3e74-0x1b3ef0` advances the merge timestamp of each other owned fragment
by its radius-scaled same-owner delay and clamps it upward to the current time
plus that delay. Unity mirrors this post-merge sibling cooldown without
lowering an existing split or scene deadline. This prevents a parent from
cascading through the remaining newborn fragments in the same traversal.
Wheel bursts use the same per-child deadline rule after `BeBreak`, so a large
mother cannot shorten or extend a smaller child's protection window.

Feed birth is kept out of the current fixed-step ingestion pass. Native
`BallPlayer::Feed` adds the projectile after the command boundary; Unity records
`Pellet.SpawnTick` and begins food/wheel collision from the next step. This
keeps a same-tick Break plus centered Feed visible while the new fragments are
still separating.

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
