#!/bin/bash
set -euo pipefail
ball_root="$(cd "$(dirname "$0")" && pwd)"
"$ball_root/tools/build-unity.sh" android-debug
open -R "$ball_root/unity_ball/Builds/Android/CellGardenNetworkDebug.apk"
read -r -p '按回车关闭。' ball_reply
