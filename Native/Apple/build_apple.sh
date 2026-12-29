#!/bin/bash
# Builds the universal macOS bundle and copies the sources for iOS.
# Usage: UNITY=/path/to/Unity.app/Contents/MacOS/Unity Native/Apple/build_apple.sh
set -euo pipefail

here="$(cd "$(dirname "$0")" && pwd)"
shared="$(cd "$here/../Shared" && pwd)"
plugins="$here/../../Packages/com.sunshine.camerarecorder/Plugins"
unity="${UNITY:-/Applications/Unity/Hub/Editor/6000.7.1f1/Unity.app/Contents/MacOS/Unity}"
contents="$(dirname "$(dirname "$unity")")"

headers=""
for dir in "$contents/Resources/PluginAPI" "$contents/PluginAPI"; do
  if [ -f "$dir/IUnityGraphicsMetal.h" ]; then headers="$dir"; fi
done
if [ -z "$headers" ]; then echo "Unity plugin headers not found under $contents" >&2; exit 1; fi

bundle="$plugins/macOS/SSCameraRecorder.bundle"
mkdir -p "$bundle/Contents/MacOS"

# Move the finished file into place: an open editor may still have the old one loaded.
binary="$(mktemp)"
xcrun -sdk macosx clang++ -bundle -std=c++17 -fobjc-arc -O2 -Wall -Wextra -Werror \
  -fvisibility=hidden -arch arm64 -arch x86_64 -mmacosx-version-min=11.0 \
  -isystem "$headers" -I "$shared" "$here/SSCRGallery.mm" "$here/SSCRMicrophone.mm" "$here/SSCRRecorder.mm" "$here/SSCRPlugin.mm" \
  -framework Foundation -framework AVFoundation -framework AudioToolbox -framework CoreMedia -framework CoreVideo -framework VideoToolbox -framework Metal \
  -o "$binary"
mv -f "$binary" "$bundle/Contents/MacOS/SSCameraRecorder"

cat > "$bundle/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleExecutable</key><string>SSCameraRecorder</string>
  <key>CFBundleIdentifier</key><string>com.sunshine.camerarecorder.macos</string>
  <key>CFBundleName</key><string>SSCameraRecorder</string>
  <key>CFBundlePackageType</key><string>BNDL</string>
  <key>CFBundleShortVersionString</key><string>0.2.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
</dict>
</plist>
PLIST
codesign --force --sign - "$bundle"

mkdir -p "$plugins/iOS"
for file in "$shared"/SSCR*.h "$here"/SSCR*.h "$here"/SSCR*.mm; do
  source="Native/$(basename "$(dirname "$file")")/$(basename "$file")"
  { echo "// GENERATED COPY of $source. Do not edit."; cat "$file"; } > "$plugins/iOS/$(basename "$file")"
done

echo "Built $bundle"
