#!/bin/bash
set -euo pipefail

ball_root="$(cd "$(dirname "$0")/.." && pwd)"
ball_source="$ball_root/unity_ball"
ball_target="${1:-android}"
ball_version="$(awk -F ': ' '/^m_EditorVersion:/{print $2; exit}' "$ball_source/ProjectSettings/ProjectVersion.txt")"
ball_editor="${UNITY_EDITOR:-/Applications/Unity/Hub/Editor/$ball_version/Unity.app/Contents/MacOS/Unity}"
if [ ! -x "$ball_editor" ]; then
    echo "Unity $ball_version 未安装；请在 Unity Hub 安装，或设置 UNITY_EDITOR。" >&2
    exit 1
fi
case "$ball_target" in
    android) ball_method=Ball.Editor.NetworkVerification.BuildAndroid ;;
    android-debug) ball_method=Ball.Editor.NetworkVerification.BuildAndroidDebug ;;
    ios-xcode) ball_method=Ball.Editor.NetworkVerification.BuildIOSForSigning ;;
    mac) ball_method=Ball.Editor.NetworkVerification.BuildDesktop ;;
    verify) ball_method=Ball.Editor.BuildEnvironment.VerifyProject ;;
    camera-verify) ball_method=Ball.Editor.OfficialCameraVerification.Run ;;
    spore-preview) ball_method=Ball.Editor.NetworkVerification.CaptureKingRewardSpore ;;
    *) echo '用法：tools/build-unity.sh android|android-debug|ios-xcode|mac|verify|camera-verify|spore-preview' >&2; exit 2 ;;
esac

# Build from a reusable copy so the main Unity Editor may remain open.
ball_work="$ball_root/verification_mac/project"
ball_lock="$ball_root/verification_mac/.build-lock"
mkdir -p "$ball_work" "$ball_source/Logs"
if ! mkdir "$ball_lock" 2>/dev/null; then
    ball_previous="$(cat "$ball_lock/pid" 2>/dev/null || true)"
    if [ -n "$ball_previous" ] && ! kill -0 "$ball_previous" 2>/dev/null; then
        rm -f "$ball_lock/pid"
        rmdir "$ball_lock"
        mkdir "$ball_lock"
    else
        echo '已有 Unity 构建在运行，请等当前构建完成。' >&2
        exit 1
    fi
fi
echo "$$" > "$ball_lock/pid"
ball_cleanup() {
    ball_status=$?
    trap - EXIT
    rm -f "$ball_lock/pid"
    rmdir "$ball_lock" 2>/dev/null || true
    exit "$ball_status"
}
trap ball_cleanup EXIT
for ball_part in Assets Packages ProjectSettings; do
    mkdir -p "$ball_work/$ball_part"
    rsync -a --delete "$ball_source/$ball_part/" "$ball_work/$ball_part/"
done

ball_log="$ball_source/Logs/mac-$ball_target-build.log"
echo "正在执行 ${ball_target}；日志：$ball_log"
set +e
ball_arguments=(-batchmode -nographics -quit -projectPath "$ball_work"
    -executeMethod "$ball_method" -logFile "$ball_log")
if [ "$ball_target" = camera-verify ]; then
    ball_arguments+=(-officialCameraFixture "$ball_root/work/official-camera-20261020")
fi
"$ball_editor" "${ball_arguments[@]}"
ball_result=$?
set -e
if [ "$ball_result" -ne 0 ]; then
    awk '/error CS|BuildFailedException|Exception:|BALL_|No valid Unity Editor license/{print}' "$ball_log" | tail -n 30
    echo "Unity 构建失败（退出码 ${ball_result}），请查看上述日志。" >&2
    exit "$ball_result"
fi
if [ -d "$ball_work/Builds" ]; then
    mkdir -p "$ball_source/Builds"
    rsync -a "$ball_work/Builds/" "$ball_source/Builds/"
fi
if [ "$ball_target" = camera-verify ]; then
    echo "相机验证通过；日志：$ball_log"
else
    echo "完成：$ball_source/Builds"
fi
