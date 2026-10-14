# Movement and device validation: 2026-10-10

## Changes

- Owner movement targets use the bounds of all owned circles and a size-dependent extent, replacing the temporary mass-center plus 12-unit target.
- Movement integrates steering twice per 40 ms tick with a 0.1 velocity gain each half-step. Analog strength follows `min(strength, 0.7) + 0.3` and slows inside the target radius.
- Same-owner separation steers velocity during merge cooldown, replacing direct position pushes.
- Split launch uses the native `35 + 5 * radius` impulse; the child starts one post-split radius from the mother. Feed aims at each body's movement target, deducts 14, and launches at `35 + 5 * pelletRadius`. The earlier `* 0.85` note was a local feel experiment and is not present in the recovered `libscene.so` `BallPlayer::Break` path.
- Floating stick starts at the press location on the left half of the screen. Travel is 90 units per 160-unit wheel; release retains direction. Feed and split own separate fingers.
- Normal development gameplay starts at mass 1000; release gameplay remains at 100. Benchmark intent starts at 16000 and replenishes debug mass periodically while splitting and feeding.

## Evidence

`movement_android.log`: Android build and existing deterministic 900-second replays passed. The desktop 640-body stress reached all slots, with simulation P50 2.119 ms and P95 2.857 ms.

`movement_verify.log`: additional mass-dependent steady speed, analog strength, turn continuity, floating-stick origin and full travel checks passed, together with the existing gameplay regressions.

`device_split_feed.log`: device `5c7c338b`, PID 7402, development benchmark confirmed 16 player fragments. Initial 35-second samples were 59.7-60.1 FPS, frame P95 16.64-16.65 ms, simulation 0.141-0.255 ms/frame and render CPU 0.342-0.946 ms/frame. Startup maximum was 49.90 ms. These are app frame timings and CPU measurements, not GPU timestamps.

The complete captured run contains 35 five-second windows (about 175 seconds): 59.5-60.1 FPS, frame P95 16.64-16.65 ms, maximum single frame 66.56 ms, simulation 0.141-0.402 ms/frame and render CPU 0.208-1.175 ms/frame. The player can be eaten and respawn during this live match; 16 fragments were confirmed repeatedly, not maintained throughout every window. Automatic benchmark input was disabled after capture.

`Builds/Android/ball_stress.png` shows the rendered split/feed state; `Builds/Android/ball_split_feed.mp4` records continued execution. The screenshot has no blank meshes or obvious layer corruption; it cannot rule out intermittent flicker.

## Original game cache

Source: `/storage/emulated/0/Android/data/com.ztgame.bob/files/vercache2022/android/`, resource version `83001137`.

Local copy: `../demo_godot/hot_cache/`. Config bundle MD5 `817119e10e0512dd9d52188e6ae92e17`; UI prefab bundle MD5 `b58b15c0bafb5add5b508da45ff3662a`. Both match `ver.xml`.

UnityPy inspection script `inspect_assets.py` exported 849 config objects and indexed 143267 UI bundle objects with no reported decode errors. Relevant UI names include TouchControl, Stick, SpitButton and DevideButton. Config text includes GameSettingConfig with movefocus mode mappings. These assets establish resource provenance; they have not independently proven the movement equations. Equations in this change come from the existing analyzed Godot implementation.

## Remaining differences

Unity uses float integration rather than the reference Q20 arithmetic. Exact input quantization and virus behavior still need further alignment. Phone benchmarking stresses the local player's 16 fragments with other AI players, not 640 concurrent phone fragments. Simultaneous physical multitouch feel and intermittent flicker still require additional device validation.

## Follow-up alignment

The next pass corrected movement-target displacement to retain analog strength, recorded action direction after movement, rejected stationary split/feed without current or saved velocity, changed body borders to half-radius margin with 0.1 reflected velocity, and applied the recovered merge overlap and larger-receiver behavior. Same-owner merge deadlines now extend each sibling with the recovered capped rule. `boundary_android.log` contains a successful Android build and full core replay verification. Additional boundary and merge regressions are included in `GameplayRegression.cs`.

`device_boundary_stress.log` captures 18 subsequent five-second device windows: 57.7-60.1 FPS, P95 16.63-16.68 ms. A single maximum frame of 196.23 ms remains visible in the run, so P95 stability does not establish the absence of all hitches. Automatic test input was disabled afterward. `flow_final_build.log` confirms the additional boundary and merge regressions passed.
