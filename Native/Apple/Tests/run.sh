#!/bin/bash
# Tests the audio ring and timeline, once with each sanitizer.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT
check() {
  xcrun clang++ -std=c++17 -O1 -g -Wall -Wextra -Werror -fsanitize="$1" "$here/audio_tests.cpp" -o "$out/$2"
  "$out/$2" > "$out/$2.txt" 2>&1
}
check address,undefined memory & memory=$!
check thread thread & thread=$!
result=0
wait $memory || result=1
wait $thread || result=1
cat "$out"/*.txt
exit $result
