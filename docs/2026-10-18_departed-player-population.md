# Explicit departure and spectator population

The human population is the current authority roster, including temporarily
disconnected human seats, rather than the number of bodies visible to a client.
An explicit retirement changes the seat to AI.

`RoomActor.CurrentWorldSnapshot` caches the roster alongside physics by tick.
Retirement previously changed human control without invalidating that cache.
A spectator attachment processed before the next advancing tick could therefore
receive the previous human flag. This also persists when no physics tick advances.

Retirement now invalidates the cached snapshot when it changes the current seat.
The next capture regenerates both the player records and canonical encoding.
No protocol/client change is required; detached human seats keep their existing
reconnection rights and population behavior.

Validation:

- `--room-population-departure` failed before the fix with
  `Departed human remains in a fresh spectator baseline` and passes after it.
  It covers live late join (1→2), transport disconnect (still 2), explicit leave
  and fresh spectator/client (1), rejoin (2), repeated departure (1), and the
  same-tick cached-roster case using a held simulation tick.
- `--late-participation` passes: replacement capacity, durable admission,
  pinned watching, old departure retries, and restart/history behavior.
- `--gameplay-replication` passes for normal and compact deltas.

Evidence: `work/room-population-repro-20261018.log`,
`work/room-population-fixed-20261018.log`,
`work/population-late-participation-20261018.log`, and
`work/population-gameplay-replication-20261018.log`.
