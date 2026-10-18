#!/bin/bash
# Shared runtime discovery for macOS/Linux development commands.
set -euo pipefail

BALL_SERVER_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BALL_PROJECT_ROOT="$(cd "$BALL_SERVER_ROOT/.." && pwd)"

ball_node() {
    if [ -n "${BALL_NODE_BINARY:-}" ]; then
        BALL_NODE="$BALL_NODE_BINARY"
    elif [ -n "${BALL_NODE:-}" ]; then
        BALL_NODE="$BALL_NODE"
    elif [ -x "$HOME/.local/share/ballofball/node/bin/node" ]; then
        BALL_NODE="$HOME/.local/share/ballofball/node/bin/node"
    elif [ -x /opt/homebrew/opt/node@24/bin/node ]; then
        BALL_NODE=/opt/homebrew/opt/node@24/bin/node
    elif [ -x "$BALL_PROJECT_ROOT/tools/node/bin/node" ]; then
        BALL_NODE="$BALL_PROJECT_ROOT/tools/node/bin/node"
    else
        BALL_NODE="$(command -v node || true)"
    fi
    if [ -z "$BALL_NODE" ] || [ ! -x "$BALL_NODE" ]; then
        echo 'Node.js 24+ is required. Install it or set BALL_NODE_BINARY.' >&2
        exit 1
    fi
    export PATH="$(dirname "$BALL_NODE"):$PATH"
    "$BALL_NODE" -e 'if (Number(process.versions.node.split(".")[0]) < 24) { console.error("Node.js 24+ is required"); process.exit(1); }'
    BALL_NPM="${BALL_NPM_BINARY:-$(command -v npm || true)}"
    if [ -z "$BALL_NPM" ] || [ ! -x "$BALL_NPM" ]; then
        echo 'npm is required. Install Node.js with npm or set BALL_NPM_BINARY.' >&2
        exit 1
    fi
    export BALL_NODE_BINARY="$BALL_NODE"
}

ball_dotnet() {
    if [ -n "${BALL_DOTNET:-}" ]; then
        BALL_DOTNET_BINARY="$BALL_DOTNET"
    elif command -v dotnet >/dev/null 2>&1; then
        BALL_DOTNET_BINARY="$(command -v dotnet || true)"
    elif [ -x "$HOME/.dotnet/dotnet" ]; then
        BALL_DOTNET_BINARY="$HOME/.dotnet/dotnet"
    elif [ -x "$BALL_PROJECT_ROOT/tools/dotnet/dotnet" ]; then
        BALL_DOTNET_BINARY="$BALL_PROJECT_ROOT/tools/dotnet/dotnet"
    else
        BALL_DOTNET_BINARY=''
    fi
    if [ -z "$BALL_DOTNET_BINARY" ] || [ ! -x "$BALL_DOTNET_BINARY" ]; then
        echo '.NET SDK required by server/global.json is missing. Install it or set BALL_DOTNET.' >&2
        exit 1
    fi
    export BALL_DOTNET="$BALL_DOTNET_BINARY"
    export DOTNET_CLI_TELEMETRY_OPTOUT=1
    # The project-local installation also serves subprocesses that use dotnet on PATH.
    if [ "$BALL_DOTNET_BINARY" = "$BALL_PROJECT_ROOT/tools/dotnet/dotnet" ] ||
       [ "$BALL_DOTNET_BINARY" = "$HOME/.dotnet/dotnet" ]; then
        export DOTNET_ROOT="$(dirname "$BALL_DOTNET_BINARY")"
        export PATH="$DOTNET_ROOT:$PATH"
    fi
    (cd "$BALL_SERVER_ROOT" && "$BALL_DOTNET_BINARY" --version >/dev/null)
}

ball_dependencies() {
    if [ ! -d "$BALL_SERVER_ROOT/business/node_modules" ] ||
       [ "$BALL_SERVER_ROOT/business/package-lock.json" -nt "$BALL_SERVER_ROOT/business/node_modules/.package-lock.json" ]; then
        (cd "$BALL_SERVER_ROOT/business" && "$BALL_NPM" ci --no-audit --no-fund)
    fi
}
