# Training Camp: add an edible 600-point ball

The top toolbar now has Reset Score, Clear Fragments and Add Ball. Each click
adds one stationary 600-point target near the learner, outside existing bodies.
Targets use the ordinary body rendering and cross-owner ingestion rules, so a
large enough learner actually receives the target's 600 points on consumption.
After the 1.0.51 adjustment they can eat smaller learner fragments using normal
collision rules and gain their points. They cannot eat food or viruses; they never move, decay, merge,
run AI or automatically respawn. Reset/clear still affect only owner zero.

The local-only TrainingTargets configuration reserves five empty owner groups
(80 target slots); it starts with one real learner and no targets. Consumed
slots are reused. A click that cannot find capacity or nearby space gives a
brief button message. Ordinary Practice and all competitive configurations
retain their existing behavior. No room protocol or backend deployment needed.

Validation:
- Domain `--training-camp`: PASS. Repeated 600 births, stationary/no AI/no decay,
  no merging, actual ingestion for exactly 600, no auto-respawn, slot reuse,
  (1.0.50: harmless; 1.0.51: normal ingestion against a smaller learner), independent reset/clear and guards
  against competitive usage.
- `tools/build-unity.sh mac`: PASS.
- Real Unity `-ballTrainingCampSmoke`: PASS, 31 checks, zero runtime errors at
  1600x900 and 2400x1080. Clicks the actual add button, checks its resulting
  target and actual ingestion, verifies offline entry and exit.
- Evidence: `work/training-target600-20261020/report.json` and
  `1600-training-target600.png`, `2400-training-target600.png`.

Published in Android 1.0.50 (versionCode 53). The original signer, anonymous APK download hash and active update JSON were verified by the GitCode release script. Not tested on a physical phone.

## 1.0.51 follow-up

Removed the one-way ingestion exemption at the user's request. Added training
balls can now consume smaller learner fragments and gain their score using the
normal mass ratio, overlap and spawn-protection checks. They remain stationary;
new births start at600, and equal-sized bodies cannot eat each other.

`--training-camp` passes both ingestion directions and the equal-mass gate.
Real Unity TrainingCampSmoke passes33 checks with no runtime errors at both
landscape ratios, including clicking Add Ball, consuming a target, then a
second target consuming the smaller learner. Evidence:
`work/training-target-eats-20261020/report.json`.

Published in Android1.0.51 / versionCode54; original signer, anonymous APK
download hash and active public update JSON verified.
