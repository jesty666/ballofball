# Fixed virus/wheel visual radius

The training report exposed a client rendering error: `VirusMass` was passed to
`BodyVisualState.DisplayRadius`, so a wheel fed with 14-point spores was rendered
like a normal ball. A wheel would grow from the 100-point initial appearance up
to its feed-break threshold (>200) before splitting, visibly enlarging on every
shot.

The domain state remains unchanged: wheel score still accumulates, feed movement
and the >200 break threshold remain authoritative, and split mass/velocity are
unchanged. Rendering now uses the initial ordinary wheel visual radius
(`DisplayRadius(100) * 1.17`) for every wheel type currently represented by this
client. This keeps the wheel fixed while it is fed and after it splits. It does
not implement unconfirmed special giant-planet WType color/radius variants.

Validation:
- Mac Unity build PASS.
- GameplayDisplaySmoke PASS: 413 checks, zero runtime errors at 1600x900 and
  2400x1080. A new fixture renders wheel scores 100,114,198 and30000 and asserts
  identical mesh diameter.
- Existing domain wheel feed/break tests remain unchanged and preserve score,
  velocity, mass conservation and capacity behavior.

No Android package or server deployment was made for this fix.
