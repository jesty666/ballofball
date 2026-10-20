# Cross-feed arrow stability

Fixed the directional presentation independently of feed controls:

- Shared MovementTargetRules.FromBounds extracts the existing Domain arithmetic
  unchanged, including its 1.1 multiplier. Rendering uses physical body radii
  rather than animated display radii to determine the target bounds.
- Preserve raw stick magnitude. Rotate each fragment's final arrow after target
  subtraction, rather than turning a unit control vector into a different
  target location during interpolation.
- Each fragment rotates with an exponential response and a 540 degrees/second
  default cap (scaled with the existing arrow-speed setting).
- A target within 0.05 world units enters a hold band, leaving it beyond 0.10.
  It keeps the last arrow axis instead of flickering off or reversing across
  tiny offsets. A fresh arrow can use saved velocity/control direction.
- Clear state on owner/reset changes and initialize fresh body generations or
  spawn versions immediately. Small-ball visibility cutoff remains in force.

Validation:
- Mac build PASS.
- Actual Unity GameplayDisplaySmoke PASS: 399 checks, no runtime errors,
  1600x900 and 2400x1080. Covers two600-point fragments, 37% stick at alternating
  +/-1 degree, target moving +/-0.02 around a fragment, bounded crossover
  rotation, fresh-life slot reuse, explicit clear and spectator exclusion.
  Evidence: work/arrow-cross-feed-20261020/report.json and screenshots.
- --held-feed-cadence PASS, including actual UDP 80/120ms and owned prediction.
- --dynamic-feed-capacity PASS (128 to10000, active1025, legacy1024).
- --native-feed-pulse does not pass: its NoBirth capacity assertion still
  assumes a filled initial pellet pool cannot grow. Rebuilding an isolated
  Domain with the exact previous inline CalculateMovementTarget reproduces
  the same NoBirth failure. This is not a regression introduced by extracting
  the target geometry. The existing test has not been rewritten in this fix.

Published in Android 1.0.51 / versionCode54, original signer and public APK hash verified; no phone verification.
