#!/bin/bash
set -euo pipefail
source "$(dirname "$0")/runtime.sh"
ball_dotnet

cd "$BALL_SERVER_ROOT"
"$BALL_DOTNET_BINARY" build protocol/Ball.Protocol.csproj -c Release --nologo
"$BALL_DOTNET_BINARY" restore client/Ball.NetworkClient.csproj --nologo
ball_nuget="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
ball_target="$BALL_PROJECT_ROOT/unity_ball/Assets/Ball/Network/Plugins"
ball_protocol="$BALL_SERVER_ROOT/protocol/bin/Release/netstandard2.1/Ball.Protocol.dll"
ball_protobuf="$ball_nuget/google.protobuf/3.33.5/lib/netstandard2.0/Google.Protobuf.dll"
ball_unsafe="$ball_nuget/system.runtime.compilerservices.unsafe/4.5.2/lib/netstandard2.0/System.Runtime.CompilerServices.Unsafe.dll"
ball_opus="$ball_nuget/concentus/2.2.2/lib/netstandard2.0/Concentus.dll"
for ball_source in "$ball_protocol" "$ball_protobuf" "$ball_unsafe" "$ball_opus"; do
    if [ ! -f "$ball_source" ]; then
        echo "Missing dependency: $ball_source" >&2
        exit 1
    fi
done
mkdir -p "$ball_target"
for ball_source in "$ball_protocol" "$ball_protobuf" "$ball_unsafe" "$ball_opus"; do
    cp "$ball_source" "$ball_target/"
done
shasum -a 256 "$ball_target/Ball.Protocol.dll" "$ball_target/Google.Protobuf.dll" "$ball_target/System.Runtime.CompilerServices.Unsafe.dll" "$ball_target/Concentus.dll"
