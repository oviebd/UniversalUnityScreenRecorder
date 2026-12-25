#!/bin/bash
# Builds SSCameraRecorder.dll (64-bit) on a Mac with mingw-w64: brew install mingw-w64
# Uses cmake from the PATH, or the one in the Android SDK.
# Usage: UNITY=/path/to/Unity.app/Contents/MacOS/Unity Native/Windows/build_windows.sh
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
unity="${UNITY:-/Applications/Unity/Hub/Editor/6000.7.1f1/Unity.app/Contents/MacOS/Unity}"
api="${unity%/MacOS/Unity}/Resources/PluginAPI"
[ -d "$api" ] || api="${unity%/MacOS/Unity}/PluginAPI"
cmake="$(command -v cmake || ls "$HOME"/Library/Android/sdk/cmake/*/bin/cmake | tail -1)"

"$cmake" -S "$here" -B "$here/build" -G "Unix Makefiles" -DCMAKE_TOOLCHAIN_FILE="$here/mingw-w64.cmake" \
  -DCMAKE_BUILD_TYPE=Release -DSSCR_PLUGIN_API="$api" >/dev/null
"$cmake" --build "$here/build" -j 4

plugins="$here/../../Packages/com.sunshine.camerarecorder/Plugins/Windows"
mkdir -p "$plugins"
cp "$here/build/SSCameraRecorder.dll" "$plugins/"
echo "Needs:"; x86_64-w64-mingw32-objdump -p "$plugins/SSCameraRecorder.dll" | sed -n 's/.*DLL Name: /  /p'
