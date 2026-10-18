#!/bin/bash
set -euo pipefail
ball_root="$(cd "$(dirname "$0")" && pwd)"
ball_project="$ball_root/unity_ball"
ball_version="$(awk -F ': ' '/^m_EditorVersion:/{print $2; exit}' "$ball_project/ProjectSettings/ProjectVersion.txt")"
ball_editor="/Applications/Unity/Hub/Editor/$ball_version/Unity.app"
if [ ! -d "$ball_editor" ]; then
    echo "请在 Unity Hub 安装 Unity ${ball_version}。"
    read -r -p '按回车关闭。' ball_reply
    exit 1
fi
open -n -a "$ball_editor" --args -projectPath "$ball_project"
