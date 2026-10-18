#!/bin/bash
set -euo pipefail
source "$(dirname "$0")/runtime.sh"
ball_node
ball_dotnet
ball_dependencies

cd "$BALL_SERVER_ROOT"
"$BALL_DOTNET_BINARY" build room/Ball.RoomServer.csproj -c Release --nologo
(cd business && "$BALL_NPM" run build)
exec "$BALL_NODE" "$BALL_SERVER_ROOT/local-services.mjs" start "$@"
