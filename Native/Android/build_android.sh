#!/bin/bash
# Builds SSCameraRecorder.aar with the tools that come with Unity's Android support.
# Usage: UNITY=/path/to/Unity.app/Contents/MacOS/Unity Native/Android/build_android.sh
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
unity="${UNITY:-/Applications/Unity/Hub/Editor/6000.7.1f1/Unity.app/Contents/MacOS/Unity}"
player="${unity%/Unity.app/*}/PlaybackEngines/AndroidPlayer"
[ -d "$player/NDK" ] || { echo "Unity's Android support was not found at $player" >&2; exit 1; }

export JAVA_HOME="$player/OpenJDK" ANDROID_HOME="$player/SDK" SSCR_NDK="$player/NDK"
SSCR_NDK_VERSION="$(sed -n "s/^Pkg.Revision *= *//p" "$SSCR_NDK/source.properties")"
export SSCR_NDK_VERSION
export SSCR_PLUGIN_API="${unity%/MacOS/Unity}/Resources/PluginAPI"
[ -d "$SSCR_PLUGIN_API" ] || SSCR_PLUGIN_API="${unity%/MacOS/Unity}/PluginAPI"
unset ANDROID_SDK_ROOT
launcher="$(ls "$player"/Tools/gradle/lib/gradle-launcher-*.jar)"
"$JAVA_HOME/bin/java" -classpath "$launcher" org.gradle.launcher.GradleMain \
  -p "$here" --no-daemon -q :recorder:assembleRelease

plugins="$here/../../Packages/com.sunshine.camerarecorder/Plugins/Android"
mkdir -p "$plugins"
cp "$here/recorder/build/outputs/aar/recorder-release.aar" "$plugins/SSCameraRecorder.aar"
unzip -l "$plugins/SSCameraRecorder.aar"
