# Team AI difficulty and stable behavior — 2026-10-17

The manual selection described below records release 1.0.15. The later
[rank-based assignment change](2026-10-17_rank-based-team-ai.md) removes that UI
and derives difficulty from the highest-ranked party member. Behavior and old
validation evidence in this report retain their original meaning.

The idle party captain selects Low, Medium or High above the five own-team
seats. Medium is the default. The server persists the selection, checks captain
ownership and the expected party version, and refuses changes while matching or
playing. A promoted captain inherits the same setting. The selection applies to
every AI seat in the resulting match. Team queues and their population counts
are separated by difficulty; the existing 10-second minimum search and
20-second solo-party AI fallback remain. Custom rooms remain a separate flow.

| AI team composition | Low | Medium | High |
| --- | --- | --- | --- |
| Contains a human | Farm and deliver to a human | Same | Same; no pure-bot pair tactics |
| Pure bots | Independent roaming and food gathering | Also pursue nearby edible enemies and use safe split attacks | Two fixed pairs plus a roaming fifth; local cooperation, safe spike harvesting and resource delivery |

Human helpers drain resources to the ordinary split/feed limits, leave to farm,
and return once their largest cell reaches 180. They do not chase enemy players
in place of this support role. Threat avoidance still applies. Pair membership
comes from fixed team roster positions, so deaths do not reshuffle partners.
The roaming fifth supplies a pair at 180 rather than repeatedly following it
while undergrown. There are no artificial mass grants or modified collision rules.

The old support path passed small analog docking input through a heading
normalizer, making small corrections full speed. The new path preserves analog
magnitude and a small arrival dead zone. Forage waypoints and prey identities
have time bounds and hysteresis; edge steering uses stable turn sides, with a
progress timeout to recover from an obstruction. A potential enemy far away
does not permanently prevent safe local spike harvesting.

Difficulty and active owner/pair plans are saved in JSON checkpoints and a
versioned binary replay extension. Missing difficulty retains legacy policy 0;
it never silently upgrades a historical match. Old RoomSpec JSON omits the new
zero field, keeping canonical request identity. Existing protocol messages and
player movement/split/feed prediction rules are unchanged.

## Validation

Evidence lives in `work/ai-difficulty-20261017/` in the original workspace.

- Business: 146 tests, including captain authorization, optimistic concurrency,
  in-queue lock, restart/leader promotion, separate pool counts and 10/20-second
  assignment timing. HTTP validation rejects missing/invalid strengths.
- Domain scenarios cover Low versus hunting, all strengths donating then
  farming and returning at 180, analog docking, actual two-pair spike bursts
  and fifth-player delivery, stable edge steering, and exact checkpoint/replay
  continuation during harvest and delivery. Corrupt plan rejection is atomic.
- Evaluation: three seeds, four policies (legacy/Low/Medium/High), 40 pure bots
  each, full 720 simulated seconds, uniform 50-point starts, 3400 food and 18
  viruses. New policies reduced direction reversals in these scenarios. High
  completed 1/3/3 cooperative harvests and 81/106/70 resource actions. This is
  scenario evidence, not a win-rate comparison between levels.
- Authority Step P95 in these Mac .NET runs was about 0.074–0.090 ms for the new
  policies. Timings exclude rendering, transport and observer work; they are
  not Android frame-rate results or production capacity guarantees.
- The Mac UI fixture verifies default/selected colors, the actual choice
  callback, pending-update lock, noncaptain read-only state, and matching lock
  at 1600×900 and 2400×1080. Both layouts were visually reviewed.

The full C# regression suite and Unity Project/Gameplay/Network verification
passed. The frozen legacy split fingerprint also matches on Mac and the exact
staged Linux DLLs. The actual-service test additionally exercised two separate
High parties, a real 10-second search, C# admission with difficulty 3 and 40 seats,
canonical scene replication and successful shared-client input.

## Delivery

Backend `20261017T033053Z-330dc4` is active on `ball.714217.xyz` ports
7080/7081/7082. The staged DLLs passed seven focused checks in isolated Linux
containers before activation. Both owned services were stopped for a cold
backup, then updated; their existing data and secret identity were preserved.
Public room-host, history-sync and lobby-persistence health all passed, with
zero pending persistence writes. The new public AI endpoint also enforces
authentication. No test accounts were added to production. No retained live
rooms were present after this switch; historical checkpoint compatibility is
covered by the regression tests.

The signed Android release is **1.0.15 / versionCode 17**, app **球**, package
`org.cellgarden.offline`, ARM64 IL2CPP, non-Development. It reuses the existing
release signing identity and includes the difficulty UI. Actual APK size is
54,877,193 bytes (52.3 MiB); the Unity build receipt's `bytes` field is the
larger build-output summary and is not the compressed APK size. SHA256:
`3da144c4118fac0a31b056dcc09c6abb91a321db51351d6349517bee838d2262`.
ADB and mDNS inventory were empty during this delivery; phone installation and
subjective match feel were not verified. No Android FPS improvement is claimed.

Final source hashes, artifact metadata, deployment and test evidence are in
`work/ai-difficulty-20261017/delivery-manifest.json`.

## Next step: model training

The user chose behavior improvements first and actual model training next.
No ML package or learned weights have been installed or deployed in this work.
[Unity ML-Agents](https://github.com/Unity-Technologies/ml-agents) is a relevant
future tool; a later training task needs observations, actions, rewards, a
training environment, held-out evaluation and an inference path compatible
with the .NET room authority. These rules are not a trained human-level model.
