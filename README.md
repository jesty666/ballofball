# Ball of Ball

Unity mobile game prototype with a self-hosted multiplayer backend and an earlier Godot prototype.

Current backend: `http://ball.714217.xyz:7080` on the user's Docker host. New matches use free50 / teams8×5 and a 12-minute duration. See [deployment and late participation](docs/2026-10-16_remote-backend-and-late-join.md) for the migrated accounts, pinned spectating, mid-match admission rules, validation and network scope. Earlier reports below retain their original versions and capacities.

Team AI strength now follows the party's highest server-recorded rank, with no manual strength UI: bronze–platinum low, diamond/master medium, king/supergod high. Matching stays within the derived pool. Human teams always use farming/delivery helpers; High pure-bot teams use two fixed pairs and a roaming supplier. See [rank-based AI assignment](docs/2026-10-17_rank-based-team-ai.md); [the previous behavior release](docs/2026-10-17_team-ai-difficulty.md) records the rules and compatibility baseline.

Experimental local MA-POCA training now runs against the same authoritative C# simulator, with isolated Python dependencies, resumable checkpoints and held-out comparisons. The first models have not qualified to replace the deployed rule AI. See [training setup](training/README.md) and [pilot results](docs/2026-10-17_team-ai-model-training.md).

Client 1.0.17 shows incoming voice banners only during actual playback, caps giant-ball nickname size, adds local movement chevrons, and colors only friendly team prefixes green. Mac rendering and two-client voice checks passed; the signed Android package is ready, with physical-device verification pending. See [gameplay display and voice](docs/2026-10-17_gameplay-display-and-voice.md).

Client 1.0.18 centers the microphone caption, rounds and centers voice banners, and gives movement arrows a broader curved silhouette. The 1.0.19 follow-up moves the microphone closer below the score bar. See [the visual polish](docs/2026-10-17_gameplay-style-polish.md).

Client 1.0.20 increases the wheel size limit to 300 and split/feed limits to 240, and removes redundant action captions from settings previews. Version 1.0.21 also removes the wheel's below-icon caption. See [control sizing](docs/2026-10-17_control-size-and-captions.md).

Client 1.0.22 adds a bottom Exit Spectating button. Team voice uses independent authoritative team channels, including listen-only spectators of that team; free voice remains global. See [team voice and spectator exit](docs/2026-10-17_team-voice-and-spectator-exit.md).

Client 1.0.23 adds a home release-history icon and an offline, vertically scrollable dialog for the latest 11 versions. The header and close button stay fixed while the notes scroll. See [release history](docs/2026-10-17_update-history.md).

Client 1.0.24 combines the home portrait, account and rank into a compact rounded card. The follower notice fits its text, uses capsule corners and aligns farther left with the card. See [home profile polish](docs/2026-10-17_home-profile-polish.md).

Client 1.0.29 restores complete rank emblems and uses the supplied pre-supergod star slots. Monthly seasons, match-earned star beans and a Magic House spore shop are now server-authoritative. See [seasons and star beans](docs/2026-10-17_seasons-star-beans-and-shop.md).

Client 1.0.27 lets split/feed controls reach the top safe-area edge in the layout editor, preserves those positions on save and in gameplay, and compacts the toolbox at the upper left. See [layout boundaries](docs/2026-10-17_control-layout-top-edge.md).

Client 1.0.26 fixes the foreground follower badge, moves the lobby to the left rail, allows 14-character round names, and displays authoritative recent placements/last visits in Relations. See [activity and validation](docs/2026-10-17_relations-activity.md).

Client 1.0.25 adds GitCode update checks, release notes, download progress and verified Android installation. The signed APK and public version JSON are published in [qq_40677486/balls](https://gitcode.com/qq_40677486/balls/releases). Earlier clients need this first update-capable APK installed manually. See [publishing commands](release/README.md) and [implementation/validation](docs/2026-10-17_gitcode-app-updates.md).

## Projects

- `unity_ball/`: current Unity client. Open with Unity 6.3 LTS **6000.3.26f1** and Android Build Support (ARM64 / IL2CPP).
- `server/`: Node.js account/lobby service, .NET 10 authoritative room service, shared protocol, and network checks. See [server setup](server/README.md).
- `docs/`: implementation notes and validation reports. References to local `work/` evidence require the original development workspace.

Current networking requirements, evidence and next work: [networking index](docs/README.md). The [recovery and fencing report](docs/2026-10-15_network-recovery-fencing.md) records the local Mac backend upgrade, 50 passing Node tests, full C# checks, seven native Mac HTTP recovery cases and the complete application smoke test. Both new Android APKs have built but have not been installed or tested on a phone. UI work is continuing; final artifact hashes will be recorded in the final manifest. Historical action and projectile results apply to their recorded player versions.

2026-10-16 native/transport follow-up: main-library evidence and the rooted-phone capture are recorded in [the call-chain audit](unity_ball/QCORE_CALL_CHAIN.md). The new opt-in owned predictor follows local self-merge and uses parent/action/feed-stream receipts to claim provisional births. Full C# checks, actual Unity Mono rendering, and separate Mac/Android 13 IL2CPP IPv6 UDP action runs passed; their retained raw traces and limits are in `work/action-birth-20261016/`. These are one-client same-Wi-Fi impairment tests. Normal application defaults remain off, with the new path explicitly enabled in the verification/manual session. Extra allocations and mixed camera statistics still require optimization; the historical packet/AI/whole-world replay limits remain in force.

## Development

For development on macOS, see [the Mac setup guide](MAC_SETUP.md). Double-click `Open Unity.command` to open the client, `server/start.command` for LAN services, and `Build Android.command` / `Build Mac.command` to build. VS Code workspace: `Ball of Ball.code-workspace`.

Install Node.js 24 LTS and .NET SDK 10.0.401. The existing Windows scripts expect Node.js in `D:/nodejs` and the .NET SDK in `tools/dotnet`; adapt those paths for another machine. Run `npm ci` in `server/business` before starting the services.

The Unity client includes the shared protocol plugin binaries. After changing `server/protocol/room.proto`, rebuild and synchronize them with `server/sync-unity-protocol.sh` on macOS or `server/Sync-UnityProtocol.ps1` on Windows. Android builds use the shared Android Studio SDK and the NDK/OpenJDK bundled with the active Unity Editor; optional overrides are `BALL_ANDROID_SDK`, `BALL_ANDROID_NDK`, and `BALL_ANDROID_JDK`.

Generated builds, SDK installations, raw extracted bundles/binaries, validation project copies, local account databases, and service secrets are excluded from Git. `server/Start-LocalServers.ps1` generates fresh local secrets on first use. Set its `PublicHost` parameter and the client's server address to your computer's current LAN IPv4 for phone testing.
