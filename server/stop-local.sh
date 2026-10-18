#!/bin/bash
set -euo pipefail
source "$(dirname "$0")/runtime.sh"
ball_node
exec "$BALL_NODE" "$BALL_SERVER_ROOT/local-services.mjs" stop "$@"
