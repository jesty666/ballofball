# Layout Editor And Ordinary Wheels

The custom controls entry opens a separate full-screen editor. Controls appear
at runtime size, can be selected and dragged, and have a size slider. Save
persists the draft; Cancel keeps the previous values. The joystick remains
confined to the left half and action buttons to the right half.

Follow-up: resizing also constrains the entire control to the visible surface.
The unused miniature editor was removed. Additional regressions verify that
a newborn wheel cannot absorb feed during its birth traversal and that a burst
with one remaining fragment slot preserves mass and respects the 16-slot cap.
Builds/layout_wheel_followup.log confirms domain, gameplay, wheel and Android
build checks passed. The APK was installed on device 5c7c338b successfully;
the device was locked, so this follow-up did not verify touchscreen editing.

Ordinary wheels now use active slots, mass, previous position and velocity.
Feed absorption precedes player pellet ingestion. Above 200 mass a wheel
creates a child of equal half mass; feeding below that threshold imparts
motion. Player-wheel ingestion adds wheel mass before an independent radial
burst. The player remains limited to 16 fragments. Newly generated wheels
cannot absorb feed in their birth traversal.

GameplayRegression verifies feed threshold, wheel birth mass conservation,
launch velocity, stationary player burst and the full 16-fragment case.
The initial eight wheels and replenish target remain local tuning. Special
wheel types, random BeBreak3, map-specific feed regions and exact native
arithmetic are incomplete. This is not full original-client equivalence.

The supplied double qcore BeBreak at 0x1b4a7c divides 360 by the child
count using fdiv, rather than the old Q20 integer-degree table. At
0x1b4bd4-0x1b4c04 child merge deadlines use the mother's radius. The
Unity burst now uses fractional radial angles and a shared mother deadline;
regressions include seven children to expose angle truncation.

BallWheel::Break at 0x1b38bc-0x1b38cc computes (radius+7)*3.5 for the
new wheel impulse. Unity now follows this expression, rather than the older
Godot Q20 expression 3.5*radius+21. FeedMove at 0x1de2f0 uses radius+7.
The expanded offline symbol selection exports all BallWheel functions;
no exported BeBreak3 appeared in this disk symbol table. That absence
does not prove that no stripped or differently named random path exists.
