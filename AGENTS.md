# Backend deployment

The user requested that backend changes continue to be deployed to their Docker
host `root@ball.714217.xyz`. The public business endpoint is
`http://ball.714217.xyz:7080`; room WebSocket and UDP endpoints use the same
domain on ports 7081 and 7082. Keep this domain in the packaged Unity defaults.

The host is iStoreOS/OpenWrt x86_64 with Docker CLI and no Docker Compose.
Persistent game state is under `/mnt/sata2-4/ballofball/data`; secrets are in the
adjacent `secrets.env`. Only manage containers labelled
`ball.owner=xyz.714217.ball` (`ball-business`, `ball-room`). Preserve unrelated
containers and volumes. Never commit credentials or print tokens/keys.

Validate affected code before deployment. Use `tools/deploy-backend.py` to
publish Linux x64 .NET, build the business service, build versioned images on the
host and activate them. `--stage-only` uploads/builds without stopping services.
Normal SSH authentication and host verification apply; no password is stored in
the repository. Use an already authenticated SSH control connection when one is
available. See `server/deployment/README.md` for operations and verification.

Never open a running PGlite data directory in another process. Stop the business
container before making a physical database backup or doing offline maintenance.
Keep account/session data, room checkpoints, history and server keys across
updates. The old Mac authority was stopped after the verified initial migration;
do not start a second authority against a stale copy of those accounts.

Current rules: free mode 50 seats; teams 8 teams of 5; both 720 seconds. Late
joining only applies to running free matches and may replace the AI owner with
the smallest total mass only while there are more than 10 replaceable AI seats.
Disconnected assigned humans retain their seats. Spectating is pinned to an
account in signed tickets, including reconnects and UDP/WebSocket fallback.
Explicitly departed free players may join the same unfinished match again with
normal AI capacity checks. Persist a new admission epoch and require it in signed
player tickets; stale unused tickets from earlier stints cannot acquire control.
Keep first-departure personal history/rewards immutable. Final leaderboard seat
metadata is independent and may reflect a returning player's new slot/name.
Social watch/join notices are separately negotiated and sent only to the target
player; watch retries have a 30-second actor/target cooldown, join notices follow
actual attachment, and background delivery never replays stale banners.
Account avatars are server-persisted built-in texture IDs plus one (zero means
default); validate the actual noncontiguous catalog and keep round skins/names
independent. Feed rendering must retain the producer of its presented life, even
when the current authority slot has died or been reused.

Historical 60-seat/900-second checkpoints and captured performance evidence must
retain their original meaning.

New free and team rooms use a uniform 50-point initial and death-respawn score for
every seat. Each food adds one point. Preserve normal per-cell split/feed thresholds;
keep explicit historical room specs, checkpoint and replay masses unchanged.
The leaderboard shows human seats only; add a second spectator-count line only
while at least one committed live watch session is present. Negotiate this cosmetic
metadata separately, omit it for old clients, and never persist watcher counts.
Explicit retirement must invalidate the actor's cached world snapshot when it
changes a human seat to AI: roster mutations can precede the next physics tick,
and a fresh spectator baseline must immediately reflect the smaller human count.
Do not show idle microphone instructions or a successful voice-upload confirmation.

New team worlds use 3400 food and a target of 18 viruses: replenish at most 60
food each three ticks and six viruses each 25 ticks. New free worlds use 3000
food and 14 viruses, replenishing at most 36 food each three ticks and two
viruses each 25 ticks. Practice remains 2850/eight. Preserve explicit checkpoint/
replay density rules (missing population metadata means eight viruses).

During a live match, Android visible multi-window with lost input focus is still live: set
Application.runInBackground at runtime and do not pause, clear controls or dispose
the room on OnApplicationFocus(false). Real background uses the existing bounded
maintenance path; OnApplicationPause remains authoritative for that transition.
Android background maintenance is best effort and bounded
to 120 seconds on the normal UDP transport: neutralize controls, suppress presentation/audio/notifications,
use dedicated synchronous UDP RX/TX/ACK threads and an exclusive protocol worker
plus a shortService and timed partial wake
lock. Return to the latest authority state after synchronously stopping the
worker. Stop native resources on resume, departure, destroy and deadline; do not
extend background leases indefinitely or weaken room heartbeat/authentication.
Timeout/system rejection falls back to existing fresh-ticket seat recovery.
Android WebSocket fallback uses the existing suspend/reconnect path; do not claim
its async socket loops survive Unity runtime suspension. Avoid private engine
thread-pool resume calls or simulated foreground/focus.

Idle parties remove members whose lobby presence expires; promote the oldest
remaining member if the captain leaves. Cancel the entire queued party before
changing its durable roster. System cancellation must never renew an offline
captain's presence. Do not evict assigning/running members via lobby presence:
their match seats and reconnect rights remain. Only an idle party captain may
kick another member; enforce this on the server as well as the UI.

Respawns receive 3 seconds (75 authority ticks) of owner-wide protection. Existing
checkpoint deadlines remain absolute; reconnecting never renews protection.
Global ingestion banners announce enemy eliminations only (the victim's final
fragment), never partial fragments, own merges or teammate handoffs. Keep the
all-body history counters and enemy-fragment audio counters unchanged. Capture
the elimination at removal time before respawn. Notices use the negotiated
reliable feedback stream, including spectators/outside AOI, and must not block
movement/control.

New team matches prioritize nearby human teammates for AI support: feed small
recipients, split edible cells toward them, and continue to the ordinary action
mass/slot limits. Never donate to enemy/unassigned teams or confuse an AI leader
with a human. After draining to the legal action limits, leave the human to eat
food/pursue enemies; return for another donation once the largest cell reaches
180 mass. Farming does not follow/pool with a leader or re-eat its own feeds.
Keep route safety, owner-wide respawn protection and final friendly cell
protection. The growth cycle and its per-owner phase are explicit in checkpoints
and binary replay configuration; old/missing room metadata retains legacy policy.
New team matchmaking derives whole-match AI difficulty from the party's highest
authoritative rank: bronze through platinum low (1), diamond/master medium (2),
king/supergod high (3). The user explicitly confirmed king belongs to high.
Do not show strength labels/selectors or let a client/captain override ranks.
Retain the authenticated legacy choice endpoint as a rejected operation for old
clients. Freeze rank-derived strength when queuing; match only the same pool.
Cancel/requeue re-reads ranks, and existing queues/rooms keep frozen metadata.
New custom team rooms derive from the highest human member on explicit start,
after locking their roster; custom room admission remains distinct. All strengths retain
human-team farm/deliver behavior and return at largest-cell mass 180; never apply
pure-bot pair tactics to a team with an assigned human. Low pure-bot teams forage
independently; medium adds hunting and safe split attacks. High pure-bot teams
form stable roster pairs (0,1), (2,3), with the fifth farming and supplying a pair.
Pair tactics include bounded local attacks, safe spike harvesting and resource
delivery. Keep persistent targets, docking analog magnitude and recovery timers
to avoid rapid target reversals. Difficulty and per-owner/pair plans are explicit
in JSON checkpoints and binary replays; missing difficulty means legacy policy
(0), not medium. Retain legacy independentBotTeams/cooperation behavior and exact
legacy replay bytes. This remains the deployed rules policy. The user resumed
ML-Agents training on 2026-10-17. The isolated training/ project references the
same Domain simulator and trains a MA-POCA tactical selector for an externally
controlled five-member pure-bot team against seven High rule teams. Keep actual
physics, human-team helper behavior and rank-derived production pools unchanged.
Local PyTorch/ONNX checkpoints and held-out evaluation evidence are under
work/ml-training-20261017/; no trained model is deployed. Treat pilot checkpoints
as experimental until full-match comparisons and integration checks qualify them.
See training/README.md and docs/2026-10-17_team-ai-model-training.md.

Free-mode bots use the beginner-friendly deterministic policy updated on
2026-10-19: mostly wander in long arcs and avoid nearby edible humans. Three
rotating bot seats per 24 seconds get staggered five-second pursuit turns, at most
two active together. Pursue only nearby edible unprotected humans, drop targets
outside the local range or time window, and prioritize actual danger. Never
split-attack; retain occasional deterministic mistakes and rare human-eatable
offers (one selected bot per 45-second window, up to 4.5 seconds). Keep this scoped
to GameMode.Free; team rank-based
AI and human-team helper tactics are unchanged. Derive wandering from elapsed
simulation time, seed and owner so checkpoints/replays need no new bot state.
Accept existing free checkpoints with the previous attack policy's 5.2-second
cooldown; new free bots no longer schedule split attacks.

Team party invitation entry uses empty-seat plus
buttons only; omit the top-right Invite Friends and Party Invitations shortcuts.
AppearanceSettings.ShowPersonalTeamSkin defaults off and is a persisted local
cosmetic preference. In team matches only, an enabled client renders its own
controlled seat with PlayerIdentity's ordinary personal skin; teammates/enemies
retain the match team theme. Use ReplicatedScene.ControlledSlot rather than
ObservedSlot so spectators never override their watched target. Never send this
preference, alter roster/team-theme identities, or change names/physics. Free
and practice keep their ordinary skin selection. Keep both fallback body drawing
and textured atlas drawing on the same skin selector.

World rendering puts larger-mass bodies above smaller bodies, including skins,
names and attached effects. Keep enough depth separation for mobile 16-bit depth
and all decoration offsets. Merge viruses into the same mass order: a body is
above a virus only when its mass is strictly larger; equal or smaller bodies are
below it.

The network lobby has only Rooms and Online Players tabs, Refresh and Log Out,
and one centered Create Room button below. Keep free matching/team-party entry
on home and social relations on the Relations page; do not restore the lobby's
Friends, Team Invitations, Free Matching or Team Party shortcuts.

Home has a television-icon spectator browser with All, Free and Teams filters,
four real player cards per batch, profile navigation and pinned-account watching.
Recommend only committed live human sessions in running public spectator-enabled
rooms, intersected with current business membership and exact generation/request/slot.
Viewer counts belong to each pinned target, not the room total. Publish immutable
authority metadata, use a short shared cache, never invent demo players/counts,
and keep personal profile/history privacy. Empty/error/filter/back states must work.
Spectating has a bottom Exit Spectating button using the normal release/lobby
path; display it next to Join Game in eligible free matches and centered otherwise.

Matchmaking searches for at least 10 seconds. Thereafter it can assign real
opponents; a solo player or a single same-team party waits until 20 seconds for
AI fill. Teammates do not count as opposing teams. The offline/stalled queue
timeout is 120 seconds so it cannot race the 20-second fallback. Custom rooms
continue to start independently of matchmaking.

Team compass keeps legacy largest-body anchors for old clients. New clients
negotiate team_locations: hash and delta the whole-player bounding center for
alive positive-team allies only, never outside enemy locations or synthetic
physics bodies. Cache canonical rosters per team. The client validates and
copies metadata, then uses the shared remote presentation playhead and lifecycle.
Keep indicator ownership fixed across visibility changes. Project from the real
camera center onto the safe edge; never move pointers along the perimeter to
avoid HUD. The user explicitly prefers close labels and accepts overlap with
both HUD and other teammates. Do not avoid, stack or reorder names or arrows.
Hide when any presented fragment enters view/dead; clear on page changes.

Transient in-game network notices expire after four unscaled seconds and clear
when their own service recovers. Repeated background failures must not extend or
replay the same outage notice; reset that suppression on recovery/page changes.
Presence polling must not overwrite or clear an active match reconnect notice.
Keep real reconnect/final-confirmation progress visible until resolved.

Final team names use the same room/generation theme assignment as gameplay,
independently of the released renderer. Final rows may follow human accounts,
never self or AI. Explicit room_not_found 404/410 means departure is complete;
keep uncertain server errors in the existing reconciliation path. Store awarded
stars and before/after star totals atomically with new rank awards. Per-match
rank notices must use that immutable reward, not an account-wide cached delta;
never invent promotions for old rows lacking rank snapshots.

Rank v3 uses only the supplied package's pre-supergod star slots and node
boundaries: bronze 2, silver 3, gold I/II 3 each, platinum I/II 4 each,
diamond/master/king I/II/III 5 each. Full stars remain visible; one further earned
star promotes. Node starts are 0,3,7,11,15,20,25,31,37,43,49,55,61,67,73,79.
Keep our own one-star qualifying-finish settlement and placement limits, not the
source package's score-delta/negative-score or later title rules. No losses.
Supergod starts at 79: stages 1 through 9 hold 1..100 stars (initial stage 1 may
show 0), the next star becomes the next stage's 1; stage 10 has no gameplay star
cap. The latest reference-style request supersedes the earlier text-only rule:
render supergod as 超神N阶, one yellow star symbol, then the exact numeric count.
Do not create a slot per star or alter canonical server stage/label data. Relations
ranks use white text on sage rows, aligned to a shared left edge, complete emblems,
spaced Roman divisions and larger bright/dark star icons; keep source-appropriate
contrast on pale surfaces elsewhere. Render complete
uncropped source emblems, including the correct I/II/III variant, through shared
RankBadge on every existing rank surface. Preserve v1/v2 historical snapshots.
Migrate existing cumulative awards once into the first v3 season without
rewriting old awards or dropping an achieved major tier. Never re-run historical
backfill into a later season.

Seasons reset every 15th at 00:00 Asia/Shanghai (UTC+8). The user explicitly chose
all players returning to bronze 0 stars. Award star beans (星豆) by season peak,
retain wallet/spore ownership, and settle offline accounts idempotently. An
authenticated late result belongs to the season in which it ended; it may top
up that season's paid prize, never advance the new season. Store immutable match
rank snapshots, currency ledger entries and account balances transactionally;
serialize per account and retain exact-once keys across retries/restarts.
Finished matchmaking results after the economy cutover grant 60 completion beans
plus placement bonuses up to 160 total. Custom rooms, departures, unknown sources,
old outbox replays and duplicate results grant no currency. Show the confirmed
per-match amount on results and the balance on home and Magic House.

Magic House preserves its first 71 stable spore IDs: five free, 48 task items and
18 shop items with explicit server prices (800..3200). The user-authorized full
2D library appends 6,194 static skins as IDs 71..6264; total 6,265. Do not include
those PNGs in the APK. Fourteen immutable GitCode ZIPs (about 106 MiB) are indexed
by updates/spores.json and a SHA-256-verified append-only catalog. Keep completed
packs across retry. Installed collections reuse the 14 committed pack SHA markers
without scanning PNGs or waiting for a network request at launch. Check resource
versions asynchronously for the next launch; verify each image SHA on first use
per process, persist pack invalidation on read/decode failure, and repair only
that pack next time. Magic House resource management explicitly runs full
verification/repair. Reuse existing complete markers without a migration sweep, and
allow starting with built-ins if downloads are skipped. Never execute archive
content or accept paths/duplicate entries/oversized images. New shop prices are
600/1200/2400/4800/8000; sixty items have server-verified optional achievement
redemption. Old collection responses remain bounded to 71 items for compatibility;
new views use authenticated pagination, search/style/sort and at most 48 items
per response (12 per UI page). Keep UI texture LRU at 64 and the world atlas at
64 pinned-per-frame slots in 1024x1024; never load all skins or create 6,000 widgets.
Publish resource packs with scripts/publish-spore-resources.mjs; use a new version
for changed bytes, reject downgrades, and activate the public resource pointer only
after anonymous hash verification. Resource releases must not replace latest APK.
Do not revoke legacy grants or equipment. Keep existing grants/equipment
and materialize already-achieved former shop-item tasks during the one-time
migration. Future shop items unlock only through a server-authoritative purchase;
old permanent ownership is never revoked. Debit and grant together; retries of
an owned item never debit again. Never trust client balances, prices or rewards.

World nickname meshes share a dynamic font with UI. Request the complete visible
glyph batch every frame even for unchanged names, and rebuild UVs on font atlas
rebuild; unsubscribe on renderer disposal. Preserve proportional sizes for small
balls but cap nickname size at 42 reference pixels per 900 viewport pixels, using
the same camera-relative cap for normal rendering and atlas rebuilds. Only the
observed player's positive team prefix is green; other prefixes and all nicknames
are white, including when a spectator's observed team changes. Local movement
chevrons follow the stick's shared target using presented owned bodies, in one
bounded mesh with the same mass depth order. Use the user's broad blue arrow
silhouette with a smooth concave curved tail, rather than a narrow angular notch.
Virus/wheel score is gameplay state, not ordinary ball display mass: keep the
configured wheel visual radius fixed while feeding and splitting; do not call
BodyVisualState.DisplayRadius(VirusMass) for wheel rendering.
Reading presentation direction must
not consume split/feed edges. Hide chevrons on centered input, settings,
spectating and departure. The arrow body length has no fixed pixel ceiling; retain a
minimum touch-visible length while scaling with the rendered body diameter. The ingestion-banner preference is
local and persists in settings; disabling it must drain/drop notices, including
those received while hidden, rather than replaying them on re-enable.

Account pruning is an explicit one-off request, not a startup migration. Only
`bob123123` and `bob321321` are to remain after this cleanup. Test it on a cold
copy, require both accounts to exist, stop both services and back up data/keys
before applying. Preserve their credentials/sessions/personal data; archive stale
authority/history outboxes with deleted identities to prevent reimport. Future
verification must use isolated accounts/databases rather than adding test users
to production. Do not disable normal user registration.

New matches stop ejected feeds at world boundaries and retain tangent velocity
for sliding; feed birth clamping never reverses launch. Keep old native rebound
for explicitly legacy replay rules and old/missing checkpoint metadata. The wire
baseline identifies stopped-feed rules and owned codec v2 carries that flag;
v1 owned bytes and legacy replay recordings must remain readable and unchanged.

The first 71 spore IDs retain the original 48 supplied manifest entries and the
23 assets from bz2 as IDs 48 through 70. Expanded identities are append-only;
remove duplicate pixels and mask maps before adding new shop items. First 5 are
free; the original economy retains 48 task items and 18 shop items.
Task items use recorded, finished matchmaking results only. Grant ownership is
permanent and equipment is per account; never trust client progress. Custom,
departed and unknown-source matches do not award tasks. Historical all-owner body
ingestion/elimination counters include teammates/AI, exclude food/feed/self merge.
Feed producer slots are cosmetic checkpoint metadata; zero wire owner means
unknown, known feed producers use slot+1. Body owners remain zero-based. Do not
change physics/replay bytes or action prediction identities for appearance.

The bundled King rank reward spore (ID6152) uses a neutral lighting plate.
Colour it matcha green once at runtime while preserving speculars and alpha;
the UI sprite and world atlas must use that same cached readable texture.

Spore skins use static atlas textures: the user explicitly cancelled the added
flow/glow effects. New round nicknames are limited to 14 characters in home,
party editing and new business writes. Preserve previously persisted room/queue
labels under the former 24-character rule during recovery and assignment; never
rewrite an in-progress match identity or the full login/profile account name.

The standard `tools/build-unity.sh android` entry produces a signed non-Development
release for org.cellgarden.offline. Reuse the private Android signing identity at
~/.local/share/ballofball/android-signing (or BALL_ANDROID_SIGNING_CONFIG); never
replace a missing existing key with a new one. Increment Android versionCode for
future production updates. Keep the domain endpoint and its explicit HTTP policy
in release builds. Unity engine splash/logo are disabled through supported Player
Settings; the custom launch artwork must import as RGB Default, not SingleChannel.

Match voice records only after an intentional microphone-button click, for at
most five foreground seconds. Ask for microphone permission on that click;
never record in the background or grant permission through an automated fixture.
Cancel media/recording on focus loss, reconnect, departure and destruction.
Use managed Opus 16 kHz mono at 16 kbps; complete bounded recordings travel over
room HTTP, with only negotiated tiny announcements on the reliable game channel.
Keep per-live-peer voice credentials separate from admission/business tokens;
revoke on replacement/disconnect. Broadcast to current committed peers only,
excluding self echo. Free rooms use one room channel. Team rooms derive independent
channels from the authoritative positive team ID, never a client parameter;
members hear only their team and spectators listen only to their pinned target's
team, without speaking rights. Authorize clip reads against both the immutable
original peer audience and its current channel. Keep floor leases, upload budgets,
deduplication limits and the eight-clip cache independent per channel so teams do
not block or evict each other's voice. Cache audio in memory
for at most 30 seconds, never checkpoints/history/logs. Muting/background must
drop arrivals and playback queues rather than replaying them on return.
New voice-floor-capable clients acquire a short server-exclusive lease before
starting the microphone. Hold the floor through bounded playback; all other
microphone buttons in that same channel are disabled while it is busy. Preserve old wire negotiation,
cancel races and disconnect expiry. A remote floor lease is silent: do not show
a remote recording banner or a busy caption. Show a compact microphone-and-name
banner with rounded corners and its icon/name group centered, only while the
received clip is actually playing; clear it on playback
end, mute, background or departure. The large microphone is at the upper left,
below the score display, following the user's last reference layout: its center
is (75,-96) in the safe-area page, leaving 11 UI units below the score bar.
Attach its
status caption to the button's center so their horizontal axes remain aligned.
Own recording
uses a centered green microphone and caption under the clock; FPS, Wi-Fi and
latency are inline at the upper right beside the leaderboard. Targeted
watch/join notices use distinct bright colors and six seconds plus a one-second
fade, and still discard background/stale deliveries.

Graphics settings offer 60, 120 and 144 FPS, with 60 as the fresh-install default.
Retired 30/90 and invalid saved selections migrate to 60; retain saved 120/144.
Keep Android optimized frame pacing and bounded lifecycle Surface/display hints.
Request only real same-resolution display modes; a selected FPS is a request,
never evidence of measured FPS or of support on a lower-refresh screen.

Control size limits are shared by layout sliders, saved writes and runtime reads:
the wheel allows 100–300 reference UI units, split/feed buttons 60–240. Preserve
the default sizes (140/118/100), positions and existing saved choices. The settings
preview and layout editor omit captions below all three icons; keep the selected
control name in the toolbar. Constrain enlarged icons to the editor surface;
do not reserve extra space for removed captions, and keep the wheel's knob at 56%.
Action-button layout positions can use the full safe-area height, with only
their radius as the upper inset; never restore the former 0.65 normalized Y cap
in editor, saving or gameplay. Keep the joystick's existing region, horizontal
zones and default positions/sizes. Share size-aware viewport constraints between
editor and gameplay without rewriting saved positions for a different viewport.
The editor toolbox occupies two compact rows at the upper left, clear of the
right action-button region, so icons can still be picked up at the top edge.

Home also has a release-history icon beside the television/About/Settings icons.
Keep its player-facing entries newest first and available offline. Use a masked
vertical ScrollRect, with the title/close button outside the scrolling content;
size entries from their wrapped text rather than a fixed height. Append accurate
notes when shipping future versions. Do not present experimental models or
unverified frame-rate improvements as deployed fixes in these notes.

Home's avatar, login account and rank share one compact rounded card. Size it
from the text with a bounded width and retain the full authenticated username,
independent of the editable round nickname. Rank v2 uses its authoritative star
label without appending legacy score points; keep v1 display compatibility.
The rounded new-follower notice shares the card's left edge (86 reference units),
sizes to its count/View/Close content, and preserves the existing unread badge,
dismissal and fans-navigation behavior. Refit both on safe-area/aspect changes.
The relations numeric badge renders above its disc, rings and icon. Home's left
rail uses 联网大厅 instead of 聊天; remove the duplicate bottom lobby shortcut.
Relations columns are username, rank, recent activity and status. Derive recent
placements only from dated finished authority results, and last visits from
authenticated activity persisted at most once per 30 seconds (flush at logout).
Old unknown visits stay unknown. Show minutes/hours/days offline, and 好久没上线～
after 30 days. A genuine return after that absence records a comeback; display it
for up to 24 hours or until a newer finished result. Use server asOf plus elapsed
monotonic client time for relative labels; never fabricate match/visit dates.

Home server latency measures stateless UDP round trips on the real game listener.
Discover the configured public UDP endpoint through anonymous /v1/network and
cache it per business endpoint for 60 seconds; never guess a UDP port or use HTTP
request duration as a fallback sample. Probe packets are fixed at 24 bytes with
an unpredictable 16-byte nonce and distinct request/reply types, without room
creation/admission. Bound replies globally to 512 per second, never echo replies
or amplify. Measure with a monotonic clock on the socket worker, excluding DNS,
HTTP discovery and UI consumption. Probe only while home is visible and foreground;
cancel sockets on focus/pause/page/endpoint changes and destruction, and discard
stale results. No valid UDP reply means timeout/unreachable, not a synthetic RTT.
In-match heartbeat latency retains its existing session-scoped measurement.

Android release distribution uses the user's public GitCode repository
qq_40677486/balls, main branch, updates/android.json. This is an APK/update-config
repository plus the user-authorized static spore resource packs; do not push
this working tree, dumps or native binaries there.
Use scripts/publish-gitcode-release.mjs after validating a signed production APK.
Keep ProjectSettings version/code and release/android-notes.json in sync. The
script verifies package, original signer and public attachment hashes, promotes
the release with PATCH /releases/:tag (the current API has no release id), then
activates the version JSON last. It must refuse downgrades and same-code different
APKs and safely resume partial uploads. Preserve cloud-controlled required-update
settings intentionally; a normal new release defaults to optional, minimum code 0.
Never put .env.gitcode or its token into the client, source control or logs.

The client reads the public token-free JSON over HTTPS, automatically once per
production Android launch after reaching an idle home, or manually from About.
Defer notifications through account restore, matchmaking, other dialogs and live
play. An unreachable/invalid update service must not break gameplay. Required
updates block dismissal at home, never crash the app or quit without a user click.
Stream downloads into a private .part file, cancel/delete partials on background
or cancellation, verify size/SHA-256 off the main thread, then rename atomically.
Android installation additionally checks newer version, package and the installed
signer; use a non-exported read-only provider scoped to the update APK cache and
temporary URI grants. Ask for unknown-source install permission only after the
user taps Install; never auto-grant it. Keep fixture URLs/install simulation
methods and AppUpdateSmoke excluded from production builds. The initial 1.0.25
update-capable package must be installed manually by users of earlier clients.

Single-click feeding negotiates feed_clicks together with independent_controls.
Capture pointer-down as a reliable event (with its own direction), preserving short
released taps until consumed. Reuse the ordered action FIFO without treating a
click as a split/predicted held-feed emission. Match main SceneMgr FeedType(0):
strict now > next, advance next=now+60 before checking quota; after ten accepted
clicks reset count/window only when now-window >=1000. This is the original
counter window, not a rolling/token bucket guarantee. Use a per-connection relative
monotonic clock initialized with window zero on both ends; bound client clock
advancement by host elapsed time. Deduplicate reliable actions and sound results.
The physical click pulse bypasses the held policy and never changes
its cooldown. Held/split prediction and old negotiated fallbacks stay compatible.
Click births currently arrive from authority, without local speculative prediction.
Replay frames containing clicks use additive format 2; preserve exact format 1
bytes and physics/checkpoint revisions for commands without clicks. Do not claim
full official UI/held cadence alignment: live message526 values/caller mapping
remain unverified. See docs/2026-10-18_single-feed-click.md.

The user selected an 80ms held-feed policy on 2026-10-18; it is a chosen feel
parameter, not the recovered official live interval. New peers negotiate
held_feed_80 with independent_controls. Authority chooses FastHeldFeed on each
selected held command from that immutable capability, never from an arbitrary
client interval. Updated input starts sustained hold after80ms; explicit clicks
retain the strict60ms/counter policy. Full and Owned kernels share80ms versus
legacy120ms gates, and local prediction reads the negotiated scene policy.
Keep old peers/AI and commands without FastHeldFeed on120ms, preserving old
checkpoint/replay behavior; do not change all historical kernels globally.
Replay format3 records the new command flag, while formats1/2 remain exact.
This adds no persistent physics/checkpoint fields or speculative click births.

Control settings show draggable sliders for official joystick sensitivity and
joystick delay (0..100%), arrow turn speed (1..5) and merge animation (-10..10),
with numeric values and persisted preferences. Sensitivity maps to the official
40-to-1 screen-pixel drag threshold; delay maps to the official 80-to-10 ms
movement-send target, quantized by the native FixedUpdate's strict-greater-than
check. Keep direction changes paced by that cadence and retain a low-rate
control heartbeat for the server's three-second input lease. Do not show
low/medium/high checkbox choices for these controls. Keep their tracks clear of
titles and the custom layout button within the settings panel.

Feed visuals must retain their chosen authoritative/interpolated/predicted sample
coordinates, including birth frames and overlaps with any body. Do not add radial
position push-out for anti-clipping: it makes approaching players appear to push
spores. Use the existing depth-tested SporeBatch behind bodies for occlusion;
consumption follows lifecycle removal. Preserve producer skin identity and the
same-life authority/prediction handover bridges.

Home has a directly accessible offline Training Camp. Use one human-controlled local Practice
player at1500 initial/respawn points, normal food/viruses and split/feed/merge
physics, with no effective countdown. Do not require login, ticket acquisition,
matchmaking or downloaded skins; suppress online polling during this local
session. Reset Score keeps the fragment count and redistributes1500 total
points evenly. Clear Fragments retains one existing cell and collects current
score up to the normal30000 single-cell limit. Guard training mutations to active
local Training Camp or legacy solo Practice worlds, never Free/Teams. The TrainingTargets-only configuration reserves five non-AI owner groups for
stationary, initially 600-point target balls, initially empty and spawned only
through Add Ball. Targets use real cross-owner ingestion, do not move, merge,
decay, eat food/viruses or respawn automatically. They can eat smaller learner
fragments under the ordinary mass/overlap/protection rules and gain that score. Reset/clear affect only
the learner. Never enable target behavior in competitive or ordinary Practice
worlds. Provide compact reset/clear/add buttons
and direct exit, hide online leaderboard/latency/voice, and never award online
rank/currency/history for training. Returning home restores normal online entry.

Live online settings retain latched joystick steering in both prediction and every
submitted heartbeat; suppress only split/feed actions while the modal is open.
Closing/reapplying control layout must not clear steering. New raw-touch fallback
ownership requires the top EventSystem hit to belong to that VirtualStick; mic,
settings and other overlay touches must never become centered stop gestures.
Keep explicit centered-stick stops and background/focus/departure full clears.

Profile guestbooks use durable message/like/send-time tables, authenticated bounded
pagination, and server-checked author-or-profile-owner deletion. Keep the persisted
five-second sender cooldown independent of deleted messages and idempotent like
keys. Render user content with rich text disabled and wrap rows by measured height.
Pinned spectators may send short text only to their signed watch target via the
room /chat endpoint and current committed voice session token. Actor work checks
roles, target, session and cooldown; replies are scoped to the target's current
peer, bounded to 64 messages/30 seconds and deduplicated by sender peer/request ID.
Do not persist these messages in checkpoints. Poll only in foreground; reset the
cursor and cancel HTTP on background/reconnect/departure so stale banners do not
replay. The distinct purple text banner holds ten seconds and fades over two.

Authority runtime observation must grow its slot-history arrays with dynamic
entity pools, preserving old generations and initializing added slots to -1.
An optional authority-observation failure disables that observation and logs once;
it must not terminate valid physics/transport or hide physics exceptions. Actor
fault state is explicit: health becomes degraded, new watch/transport admission
is rejected, and closed-mailbox operations return service unavailable. Business
must never treat a faulted existing room as absent and discard its durable seats.

The user requested official ordinary 2D camera alignment on 2026-10-20.
Follow the owned view-bounds center directly, using presented positions and
ordinary target display radii rather than their animated visible scales.
For the user's feed/re-ingestion micro-jitter fix, small same-life radius changes
may use an independent0.10-second exponential framing response; never filter
presented positions or reuse the long visible-size animation. Reset on owner,
spawn, generation or fragment-count changes, and snap large radius changes
(over25% or0.12 world units, whichever is greater). Keep ordinary nonlinear
zoom, server ViewCoe and the100-unit target cap.
Keep the official nonlinear zoom and delta*5 Lerp, with no extra camera-position
damper, immediate containment clamp or override of the100-unit target cap.
This supersedes the earlier presentation guarantee that abrupt splits are
always fully on screen. Keep all owned bodies subscribed in server AOI.
RoomSpec.ViewCoe is absolute server camera metadata on every baseline/delta:
zero/missing means1x, otherwise hundredths, applied before the nonlinear target.
Publish only after scene validation; keep legacy canonical physics hashes and
old-server fallback. Retain the optional local respawn transition with a current
target. Run the actual Unity renderer camera check, not a standalone camera
damper test. See docs/2026-10-20_official-camera-alignment.md.

Spectators negotiate spectator_camera with independent_controls. They may send
only STOP controls with a validated camera rectangle at a bounded 10Hz; reject
all steering/feed intent. Apply these rectangles in the actor's metadata path,
never in player command selection, prediction acknowledgments or watch-target
selection. Bootstrap the watched view from the pinned player's reported camera
until the viewer provides its own. Old clients retain their original protocol.

Free-mode mutual-friend edge pointers use separately negotiated friend_locations.
Business signs a 30-second friend_locations grant scoped to account, room,
generation and request, using server-queried mutual follows; clients never choose
authority slots. Existing five-second room-social refresh renews/revokes grants.
Authority resolves each account's current active human seat and sends only alive
friend bounding centers as absolute cosmetic metadata on every baseline/delta.
No spectator/private enemy positions or non-AOI physics bodies are added. Validate
and copy metadata atomically after scene validation, reject duplicate/out-of-range/
unknown records, clear absent records, and interpolate on the existing remote
playhead. UI hides pointers for in-view friends/deaths and keeps labels at their
own green edge arrow; preserve existing team behavior and allow overlap.

Backend diagnostics log room start/attach/leave and rebaseline reasons, bounded
slow-loop warnings (80ms, at most once per 10 seconds), and 30-second room/UDP
summaries. Include physics/publish timings, tick rate, queue bytes, retries/RTT,
process allocation/CPU/GC context; never log tickets, signed grants, credentials,
voice payloads or chat content. Keep Docker's existing bounded log rotation.

Voice settings persist independent microphone input and received-voice playback
sliders (0–200%, default 150%). Snapshot input gain before worker encoding;
output gain changes apply to the active decoded clip without replay. Android
capture uses a bounded, memory-only VOICE_COMMUNICATION AudioRecord and optional
AEC/NS attached to its audio session. Never request playback-capture permission.
During recording mute local gameplay effect sources and restore them on every
finish/cancel path. Speech filtering attenuates low rumble and quiet noise; do
not describe it as guaranteed human-only isolation. Keep the existing click-only
permission, five-second foreground bound, channel floor and cancellation rules.
Mutual friend edge labels contain only the player's actual nickname; test
fixtures should use ordinary nicknames, not an added “互关好友” prefix.

Movement arrows derive the unsmoothed shared target through
MovementTargetRules.FromBounds, the same physical radii, stick magnitude and
1.1 coefficient as simulation. Apply rotation interpolation and angular speed
limits separately per fragment after target subtraction; never normalize the
shared control magnitude during a turning animation. Keep a small hysteresis
band around a fragment's target point and retain its previous direction there
instead of hiding or alternating across zero. Scope cached arrow orientation to
owner, body generation and spawn version, and clear it on explicit reset.
