#!/bin/bash
set -euo pipefail
source "$(dirname "$0")/runtime.sh"
ball_node
ball_dotnet
ball_dependencies

cd "$BALL_SERVER_ROOT"
"$BALL_DOTNET_BINARY" build room/Ball.RoomServer.csproj -c Release --nologo
"$BALL_DOTNET_BINARY" build client-smoke/Ball.ClientSmoke.csproj -c Release --nologo
"$BALL_DOTNET_BINARY" run --project tests/Ball.DomainChecks.csproj -c Release
(cd business && "$BALL_NPM" run build && "$BALL_NPM" test)
echo 'BALL_NETWORK_SERVER_VERIFY PASS'
