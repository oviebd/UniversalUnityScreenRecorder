#!/bin/bash
# Copies the example scene from Assets, where it is edited, into the package, where buyers get it.
# Run it after every change to the example. Never edit the copy.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
sample="$root/Packages/com.sunshine.camerarecorder/Samples~/Demo"
mkdir -p "$sample"
rsync -a --delete --exclude .DS_Store "$root/Assets/CameraRecorderDemo/" "$sample/"
echo "Copied to $sample"
