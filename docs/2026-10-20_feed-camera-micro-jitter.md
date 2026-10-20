# Feed / re-ingestion camera micro-jitter

Historical refinement: E033 removes this extra radius filter from ordinary 2D
camera framing to match the recovered non-ZoomScale target-radius path. The user
clarified that the goal is comparison with the official game, without assuming a
jitter defect. Sixteen actual authority feed/re-ingestion timelines now match the
reference camera center and zoom with zero measured error. Historical 3D keeps
the previous radius state. See the alignment report section17; the measurements
below retain their original synthetic-fixture and release context.

Reproduced a rendering-level cause without moving the balls: a 14-point feed /
re-ingestion pulse changes the target display radius, causing the enclosing
bounds midpoint to shift and the zoom target to oscillate. With two600-point
cells and a900-pixel-high reference image, the old camera center jumped up to
0.51393 pixels in one60Hz frame. A stationary single-cell background reference
moved up to0.21154 pixels per frame through zoom alone.

CameraViewRadiusState now gives small same-life radius changes a separate
0.10-second exponential response. It does not change physics, score, collision,
body positions, joystick controls, movement arrows or the longer body-size
animation. Camera translation still follows the presented bounds directly.
Observer, spawn, body identity and fragment-count changes reset this framing
state. A large radius change (over25% of the prior target or0.12 units, whichever
is greater) also snaps its contribution, preserving large growth and topology
framing. The ordinary nonlinear view formula, ViewCoe,100 cap, delta*5 zoom and
respawn behavior remain in place.

This is a deliberate presentation refinement beyond the previous direct target
radius implementation, not a claim of a newly recovered official algorithm.

Validation: tools/build-unity.sh camera-verify PASS, including existing official
camera checks and server-wire fixtures. New actual Unity renderer fixtures
cover14-point alternating score pulses at30/60/120/144Hz, stationary single/two
cell scenes and direct translation after settling, with no added movement lag.

At60Hz:
- Split center peak step:0.51393 ->0.07888 pixels (about85% reduction).
- Single background peak step:0.21154 ->0.07969 pixels.

Evidence: work/official-camera-20261020/feed-camera-baseline.json and
feed-camera-fixed.json; unity_ball/Logs/mac-camera-verify-build.log.

These are controlled score-pulse renderer fixtures, not a physical-phone capture
or an exhaustive explanation of every possible network/physics shake. Published in Android1.0.52 / versionCode55. Original signer, anonymous APK
download hash and public update JSON verified; physical-phone effect remains
unverified.
