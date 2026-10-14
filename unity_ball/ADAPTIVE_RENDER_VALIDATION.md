# Adaptive Circle Rendering

2026-10-10, USB device 5c7c338b, Android development player, 2D appearance.
The ballBenchmark intent uses the same seed, automatic splits, continuous
feed and mass refresh for both runs. It reached 16 local fragments.

| Simulation tick | Before render CPU ms/frame | After render CPU ms/frame |
| --- | ---: | ---: |
| 250 | 2.404 | 0.843 |
| 375 | 2.675 | 0.871 |
| 500 | 2.484 | 0.859 |
| 625 | 2.268 | 0.915 |
| 750 | 2.982 | 1.069 |

Both runs reported about 60.1 FPS. After change, P95 frame intervals in
these windows were 16.63-16.67 ms. The renderer selects 16/32/64/128
segments based on projected radius, instead of giving every small spore
128 segments. The rule geometry remains unchanged. The screenshot
Builds/Android/adaptive.png shows rendered fragments, spores and wheels.

Raw process-specific logs: Builds/Android/wheel_stress_before.log and
wheel_stress_after.log. Build/regression log: Builds/adaptive_circles.log.
This is a short paired run, not a full-duration thermal test, a comparison
on multiple phones, or proof of multiplayer performance. Periodic GC0
collections still appear and need separate allocation profiling.
