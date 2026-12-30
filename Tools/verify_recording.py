#!/usr/bin/env python3
"""Checks a recording of the test scene. Needs ffmpeg and ffprobe.

usage: verify_recording.py VIDEO [--real SECONDS] [--fps 30] [--size 1920x1080] [--frame-at SECONDS] [--png OUT.png]
                           [--codec h264|hevc]
Exits with 1 if any check fails.
"""
import argparse
import json
import subprocess
import sys

W, H = 1920, 1080
# Patch centers in pixels, from TestPattern.cs (108 px per unit), and their sRGB values.
PATCHES = {
    "red": (312, 486, (255, 0, 0)),
    "green": (744, 486, (0, 255, 0)),
    "blue": (1176, 486, (0, 0, 255)),
    "gray": (1608, 486, (128, 128, 128)),
}
TOLERANCE = 5
# The color conversion that the file asks players for. Android files use BT.601.
MATRICES = {"bt709": "bt709", "bt470bg": "bt601", "smpte170m": "bt601"}

failed = False


def check(ok, text):
    global failed
    failed |= not ok
    print(("PASS " if ok else "FAIL ") + text)


def run(*args):
    return subprocess.run(args, check=True, capture_output=True).stdout


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("video")
    parser.add_argument("--real", type=float)
    parser.add_argument("--fps", type=float, default=30)
    parser.add_argument("--frame-at", type=float, default=1)
    parser.add_argument("--png")
    parser.add_argument("--size", default="1920x1080")
    parser.add_argument("--codec", default="h264")
    args = parser.parse_args()

    info = json.loads(run("ffprobe", "-v", "error", "-select_streams", "v:0", "-count_frames",
                          "-show_entries",
                          "stream=codec_name,codec_tag_string,profile,width,height,avg_frame_rate,nb_read_frames,duration,"
                          "bit_rate,color_space,color_transfer,color_primaries,color_range"
                          ":frame=pts_time,duration_time",
                          "-of", "json", args.video))
    stream = info["streams"][0]
    times = [float(f["pts_time"]) for f in info["frames"]]
    print(json.dumps({k: v for k, v in stream.items() if not isinstance(v, (dict, list))}))

    check(stream["codec_name"] == args.codec, f"codec {stream['codec_name']}")
    # Apple's players show HEVC only with this tag.
    if args.codec == "hevc": check(stream["codec_tag_string"] == "hvc1", f"tag {stream['codec_tag_string']}")
    check(f"{stream['width']}x{stream['height']}" == args.size, f"size {stream['width']}x{stream['height']}")
    # The first picture stands for the time that the encoder needs to open, so the rate counts from the second.
    check(times[1] - times[0] <= 0.5, f"the first picture stands for {(times[1] - times[0]) * 1000:.0f} ms")
    average = (len(times) - 2) / (times[-1] - times[1])
    check(abs(average - args.fps) < args.fps * 0.02, f"average frame rate {average:.3f}")

    gaps = [b - a for a, b in zip(times, times[1:])]
    check(min(gaps) > 0, f"timestamps strictly increase ({len(times)} frames, "
                         f"gap min {min(gaps) * 1000:.1f} ms, max {max(gaps) * 1000:.1f} ms)")
    if args.real:
        # Not the header's duration: in files from Windows it counts the time before the first picture twice.
        duration = max(float(f["pts_time"]) + float(f.get("duration_time", 0)) for f in info["frames"])
        difference = duration - args.real
        check(abs(difference) <= 0.1, f"duration {duration:.3f} s, real {args.real:.3f} s, difference {difference:+.3f} s")

    matrix = MATRICES.get(stream.get("color_space"))
    check(matrix is not None, f"the file names its color conversion ({stream.get('color_space')})")
    decode = ["ffmpeg", "-v", "error", "-ss", str(args.frame_at), "-i", args.video, "-frames:v", "1",
              "-vf", f"scale={W}:{H}:in_color_matrix={matrix or 'bt709'}:in_range=tv:out_range=pc:flags=accurate_rnd+full_chroma_int"]
    pixels = run(*decode, "-pix_fmt", "rgb24", "-f", "rawvideo", "-")
    if args.png:
        run(*decode, "-pix_fmt", "rgb24", "-y", args.png)

    def pixel(x, y):
        i = (y * W + x) * 3
        return pixels[i:i + 3]

    for name, (cx, cy, expected) in PATCHES.items():
        samples = [pixel(x, y) for y in range(cy - 40, cy + 40, 4) for x in range(cx - 40, cx + 40, 4)]
        mean = [sum(s[c] for s in samples) / len(samples) for c in range(3)]
        off = max(abs(m - e) for m, e in zip(mean, expected))
        check(off <= TOLERANCE, f"{name} {tuple(round(m, 1) for m in mean)} expected {expected}, off by {off:.1f}")

    def bright(x0, y0, x1, y1):
        return sum(min(pixel(x, y)) > 200 for y in range(y0, y1, 2) for x in range(x0, x1, 2))

    corners = {
        "top left": bright(0, 0, W // 2, 160),
        "top right": bright(W // 2, 0, W, 160),
        "bottom left": bright(0, H - 160, W // 3, H),
        "bottom right": bright(2 * W // 3, H - 160, W, H),
    }
    check(corners["top left"] > 100 and sum(corners.values()) == corners["top left"],
          f"white text only in the top-left corner {corners}")
    sys.exit(failed)


if __name__ == "__main__":
    main()
