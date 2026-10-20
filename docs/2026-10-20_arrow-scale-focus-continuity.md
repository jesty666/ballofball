# Arrow scale and visible multi-window continuity

## Findings

- The arrow tail length was calculated from the ball's screen diameter but
  clamped to a fixed 34 reference pixels. As a ball grew, the body continued to
  grow while the arrow stopped, making it look too small. The minimum touch
  visibility remains, but the upper pixel clamp is removed, so the tail and gap
  scale with each rendered body.
- `OnApplicationFocus(false)` treated any lost input focus as a full pause: it
  cleared steering, toggled the local match to paused, and made the user
  perceive a dead network. Android visible multi-window is specifically a case
  where Unity can continue with `Application.runInBackground`; the official
  Unity documentation distinguishes that from a real background transition.

## Changes

- Arrow length is `max(screenDiameter * 0.18, minimumTouchLength)` in world
  units, with no fixed maximum. Rotation, hysteresis, per-fragment identity and
  target geometry remain unchanged.
- Android release runtime sets `Application.runInBackground=true`. Focus loss
  now only stops microphone/chat overlays and home probes. It does not pause the
  live match, clear steering, dispose UDP or trigger reconnect. `OnApplicationPause`
  remains authoritative for real background/stop transitions and keeps the
  existing bounded Android maintenance service.
- Added player-facing update-history entry 1.0.53.

## Validation

- `tools/build-unity.sh mac`: PASS.
- Existing camera verification and controlled arrow renderer checks remain
  green. A physical Android multi-window run is still required to confirm the
  exact Xiaomi/Android13 window-manager callback sequence.

Reference: [Unity Application.runInBackground](https://docs.unity.com/en-us/engine/6000.0/script-reference/unityengine/application/runinbackground).
