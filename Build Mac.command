#!/bin/bash
cd "$(dirname "$0")" || exit 1
./tools/build-unity.sh mac
ball_result=$?
if [ "$ball_result" -eq 0 ]; then open -R unity_ball/Builds/NetworkMac/CellGarden.app; fi
echo
read -r -p '按回车关闭。' ball_reply
exit "$ball_result"
