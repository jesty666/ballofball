# Automatic team AI strength from rank — 2026-10-17

This supersedes release 1.0.15's manual captain choice. The user confirmed that
**king itself is High** and mixed-rank parties use their **highest-ranked member**.

| Highest authoritative rank in the party | AI strength | Rank v2 total stars |
| --- | --- | --- |
| Bronze, silver, gold, platinum | Low | 0–19 |
| Diamond, master | Medium | 20–69 |
| King, supergod | High | 70+ |

The team-party page has no AI labels, Low/Medium/High controls or manual choice
callback. The application no longer sends the old choice request. The business
service reads persisted rank awards and applies the same legacy-award conversion
as the rank/profile pages. It aggregates each account separately before choosing
the maximum; teammates' stars are never summed. Missing rank identities or a
database error fail the operation rather than silently admitting an easier pool.

The chosen pool is frozen when the captain queues the party, persisted in its
match attempt and carried into the authority's RoomSpec. The pools remain separate.
Rank changes while queued/playing do not alter that match; cancel/requeue reads
the latest ranks. Legacy queued/active identities and checkpoints retain their
original snapshots. Previously saved manual party choices cannot override new
rank-derived matching. The authenticated old endpoint returns
`409 ai_difficulty_automatic`, so an old client cannot choose an easier strength.
New custom team rooms use their highest-ranked human member at explicit start;
the room roster is locked before asynchronous rank reads. Custom room creation
and matching remain separate flows. Free matches and AI mechanics are unchanged.

The behavior policy remains the previous release's rules: every human-containing
team uses farming/delivery helpers at all strengths; High pure-bot teams have
two fixed pairs and a roaming supplier. No model training or model deployment
has taken place during this correction.

## Validation

- 149 business tests pass, including every tier boundary, mixed-rank parties,
  maximum versus summed stars, legacy awards, absent accounts, ignored old manual
  choices, frozen queues, restart, cancel/requeue and leader promotion.
- Custom-room tests check highest-member selection and that rank updates cannot
  rewrite an already running room. HTTP tests reject manual writes and ignore
  forged difficulty/rank fields in matchmaking requests.
- A real C# room test obtains High from king rank, rejects manual override, waits
  a real 10 seconds, provisions 40 seats with strength 3, commits canonical
  baselines/deltas and executes input from the shared C# client.
- Mac and Android builds and Unity project/gameplay/network checks pass. The Mac
  UI fixture covers captain/member/matching states at 1600×900 and 2400×1080,
  confirms no manual strength controls and preserves the other party operations.
  Both party layouts were visually reviewed.
- The exact candidate Linux business image is tested in an isolated memory
  database, with no public ports and no production accounts. It checks 0/19/20/
  69/70/95-star assignments, old endpoint rejection, separate pool counts and a
  low-ranked captain grouping with a king.

The newly compiled candidate DLLs passed seven focused Linux checks, including
the AI scenarios, legacy fingerprint, checkpoints, actual actor replay and UDP
action recovery. Server C# source is unchanged from the behavior release; fresh
artifact hashes differed, so the exact new DLLs were tested rather than assumed
to be identical.

## Delivery

Backend **20261017T045237Z-064c57** is active on `ball.714217.xyz` ports
7080/7081/7082. The owned services were stopped for a cold backup, existing data
and keys preserved, and public room-host/history/lobby readiness all passed.
No production accounts were created or altered by verification.

Signed Android **1.0.16 / versionCode 18**, app **球**, package
`org.cellgarden.offline`, ARM64 IL2CPP, non-Development, reuses the existing key.
The APK is 54,874,529 bytes; SHA256:
`c8e5aa227a4452c7685cdf218fdd9eb708121c84d465c195b3e37530aa4270bb`.
The old manual request body/method/handler are absent in the formal IL2CPP
metadata. No phones appeared in ADB or mDNS during delivery, so it has not been
installed or evaluated on a phone in this change.

Artifact/source identity, exact Linux checks, public health and the cold-backup
receipt are recorded in `work/rank-ai-20261017/delivery-manifest.json`.
