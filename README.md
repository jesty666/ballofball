# Ball of Ball

Unity mobile game prototype with a self-hosted multiplayer backend and an earlier Godot prototype.

## Projects

- `unity_ball/`: current Unity client. Open with Unity 2022.3.62f3c1 and Android Build Support (ARM64 / IL2CPP).
- `server/`: Node.js account/lobby service, .NET 10 authoritative room service, shared protocol, and network checks. See [server setup](server/README.md).
- `docs/`: implementation notes and validation reports. References to local `work/` evidence require the original development workspace.

## Development

Install Node.js 24 LTS and .NET SDK 10.0.401. The existing Windows scripts expect Node.js in `D:/nodejs` and the .NET SDK in `tools/dotnet`; adapt those paths for another machine. Run `npm ci` in `server/business` before starting the services.

The Unity client includes the shared protocol plugin binaries. After changing `server/protocol/room.proto`, rebuild and synchronize them with `server/Sync-UnityProtocol.ps1`. Android build methods currently expect SDK, NDK r23b, and JDK installations under `tools/android`.

Generated builds, SDK installations, raw extracted bundles/binaries, validation project copies, local account databases, and service secrets are excluded from Git. `server/Start-LocalServers.ps1` generates fresh local secrets on first use. Set its `PublicHost` parameter and the client's server address to your computer's current LAN IPv4 for phone testing.
