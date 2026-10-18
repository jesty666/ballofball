#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
tools/build-unity.sh android
node scripts/publish-gitcode-release.mjs --apk ./unity_ball/Builds/Android/CellGardenNetwork.apk
