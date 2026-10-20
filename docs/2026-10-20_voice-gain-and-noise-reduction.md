# Voice gain and noise reduction — 2026-10-20

- Free mutual-friend edge labels already use `PlayerIdentity.Name(owner)` directly. Removed the misleading `互关好友·` prefix from visual fixture nicknames only; actual player nicknames remain untouched.
- Settings / 音效 now has independent microphone-input and received-voice sliders, 0–200%, fresh default 150%. PlayerPrefs persist both values. Input gain is snapshotted before off-thread processing. Output gain updates active playback without replaying the clip.
- Input processing: 80 Hz high-pass, conservative 10 ms RMS soft expansion for quiet background, input gain and peak limiting. This is speech cleanup, not a voice/non-voice classifier.
- Android uses 16 kHz mono PCM `AudioRecord` with `VOICE_COMMUNICATION`. Optional session AEC and NS are enabled where available. No playback-capture permission, AudioManager global mode changes, service, disk recordings, or new server protocol.
- Local gameplay effect sources are muted during recording and restored on finish/cancel. Incoming voice playback already stops while recording. Desktop/iOS retain Unity microphone capture and share the input processing path.
- Existing deliberate click / OS permission / exclusive floor / maximum five foreground seconds / background cancellation rules remain in force.

## Validation

- `dotnet run --project server/tests/Ball.DomainChecks.csproj -c Release -- --match-voice`: passed signal processing, codec, client state, floor, team-scoped spectators and real room HTTP checks. Signal checks cover speech preservation, rumble attenuation, quiet noise, input/output gain, zero mute, peak bound and cancellation.
- `tools/build-unity.sh android`: passed IL2CPP and Java compilation, native recorder class present in Gradle release output. Subsequently included in published Android 1.0.50 / code 53.
- `tools/build-unity.sh mac`: passed.
- Actual Unity `-ballGameplayDisplaySmoke`: PASS, 287 checks, zero runtime errors, both 1600×900 and 2400×1080. Includes audio sliders and preference persistence, active AudioClip gain/mute, gameplay AudioSource suppression/restoration and screenshots. Evidence: `work/voice-settings-20261020/report.json`.
- No physical microphone capture or human listening comparison was automated. Actual phone noise rejection, loudness and headset behavior require user microphone consent and device listening checks; no claim of perfect human-only isolation.

## Platform references

- https://developer.android.com/reference/android/media/audiofx/AcousticEchoCanceler
- https://developer.android.com/reference/android/media/audiofx/NoiseSuppressor
- https://source.android.com/docs/core/audio/implement-pre-processing
