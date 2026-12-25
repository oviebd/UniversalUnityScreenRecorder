#!/usr/bin/env python3
"""Checks the sound of a recording of the test scene. Needs ffmpeg, ffprobe and numpy.

usage: verify_audio.py VIDEO [--real SECONDS] [--tone] [--ignore FROM TO] [--wav FILE]
By default measures the distance between each white bar and its beep. With --tone it checks
that a steady 440 Hz tone has the right pitch and no gaps or clicks.
--wav uses sound that another decoder extracted (stereo 48 kHz float, starting at time 0).
Exits with 1 if any check fails.
"""
import argparse
import json
import subprocess
import sys

import numpy as np

RATE = 48000
failed = False


def check(ok, text):
    global failed
    failed |= not ok
    print(("PASS " if ok else "FAIL ") + text)


def run(*args):
    return subprocess.run(args, check=True, capture_output=True).stdout


def flashes(video):
    """Times of the frames in which the white bar appears."""
    probe = json.loads(run("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries",
                           "packet=pts_time", "-of", "json", video))
    times = sorted(float(p["pts_time"]) for p in probe["packets"])
    raw = run("ffmpeg", "-v", "error", "-i", video, "-map", "0:v", "-fps_mode", "passthrough",
              "-vf", "scale=1920:1080,crop=200:60:860:229,scale=1:1:flags=area", "-pix_fmt", "gray", "-f", "rawvideo", "-")
    bright = np.frombuffer(raw, np.uint8) > 128
    assert len(bright) == len(times), (len(bright), len(times))
    return [times[i] for i in range(1, len(times)) if bright[i] and not bright[i - 1]]


def beeps(sound):
    """Times at which sound starts after at least 0.3 s without any."""
    loud = np.flatnonzero(np.abs(sound) > 0.3 * np.abs(sound).max())
    starts = loud[np.concatenate([[True], np.diff(loud) > 0.3 * RATE])]
    return starts / RATE


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("video")
    parser.add_argument("--real", type=float)
    parser.add_argument("--tone", action="store_true")
    parser.add_argument("--ignore", type=float, nargs=2)
    parser.add_argument("--wav")
    args = parser.parse_args()

    info = json.loads(run("ffprobe", "-v", "error", "-show_entries",
                          "stream=codec_type,codec_name,profile,sample_rate,channels,start_time,duration,bit_rate",
                          "-of", "json", args.video))
    audio = [s for s in info["streams"] if s["codec_type"] == "audio"][0]
    video = [s for s in info["streams"] if s["codec_type"] == "video"][0]
    check((audio["codec_name"], audio["channels"]) == ("aac", 2) and audio["sample_rate"] in ("44100", "48000"),
          f"{audio['codec_name']} {audio['profile']} {audio['sample_rate']} Hz, {audio['channels']} channels, {audio['bit_rate']} bit/s")
    a, v = float(audio["duration"]), float(video["duration"])
    check(abs(a - v) <= 0.1, f"audio {a:.3f} s, video {v:.3f} s, starts {audio['start_time']} and {video['start_time']}")
    if args.real:
        check(abs(a - args.real) <= 0.1, f"audio {a:.3f} s, real {args.real:.3f} s, difference {a - args.real:+.3f} s")

    if args.wav:
        raw = open(args.wav, "rb").read()
    else:
        raw = run("ffmpeg", "-v", "error", "-i", args.video, "-map", "0:a", "-af", "aresample=48000:async=1:first_pts=0",
                  "-ac", "2", "-f", "f32le", "-")
    stereo = np.frombuffer(raw, np.float32).reshape(-1, 2)
    sound = stereo[:, 0].astype(np.float64)
    check(np.abs(stereo[:, 0] - stereo[:, 1]).max() < 0.02, "both channels carry the sound")

    if args.tone:
        tone(sound, args.ignore)
    else:
        sync(args.video, sound, args.ignore)
    sys.exit(failed)


def tone(sound, ignore):
    # Residual after predicting each sample of a pure 440 Hz tone from the two before it.
    w = 2 * np.pi * 440 / RATE
    level = np.sqrt(2 * np.mean(sound[RATE // 2:-RATE // 2] ** 2))
    residual = np.abs(sound[2:] - 2 * np.cos(w) * sound[1:-1] + sound[:-2]) / level
    envelope = np.sqrt(2 * np.mean(sound[:len(sound) // 480 * 480].reshape(-1, 480) ** 2, axis=1)) / level
    keep = np.ones(len(envelope), bool)
    keep[:20] = keep[-10:] = False
    if ignore:
        keep[int(ignore[0] * 100):int(ignore[1] * 100)] = False
    windows = residual[:len(residual) // 480 * 480].reshape(-1, 480).max(axis=1)
    keep = keep[:len(windows)]
    check(envelope[:len(keep)][keep].min() > 0.9, f"no gaps, lowest level {envelope[:len(keep)][keep].min():.3f} of the average {level:.4f}")
    check(windows[keep].max() < 0.05, f"no clicks, largest jump {windows[keep].max():.4f} of the level")
    middle = sound[len(sound) // 4: len(sound) * 3 // 4] * np.hanning(len(sound) * 3 // 4 - len(sound) // 4)
    spectrum = np.abs(np.fft.rfft(middle, 1 << 22))
    hertz = np.argmax(spectrum) * RATE / (1 << 22)
    check(abs(hertz - 440) < 0.5, f"pitch {hertz:.2f} Hz")


def sync(video, sound, ignore):
    seen, heard = flashes(video), beeps(sound)
    pairs = []
    for flash in seen:
        if ignore and ignore[0] <= flash <= ignore[1]:
            continue
        nearest = heard[np.argmin(np.abs(heard - flash))]
        pairs.append((flash, (nearest - flash) * 1000))
    pairs = [p for p in pairs if p[0] < len(sound) / RATE - 0.2]
    offsets = np.array([p[1] for p in pairs])
    check(len(pairs) > 3, f"{len(seen)} flashes, {len(heard)} beeps, {len(pairs)} compared")
    check(abs(np.median(offsets)) <= 40, f"beep after flash: median {np.median(offsets):+.1f} ms, mean {offsets.mean():+.1f} ms")
    check(np.abs(offsets).max() <= 60, f"range {offsets.min():+.1f} to {offsets.max():+.1f} ms")
    if pairs[-1][0] > 180:
        first = np.array([o for t, o in pairs if t < 60])
        last = np.array([o for t, o in pairs if t > pairs[-1][0] - 60])
        slope = np.polyfit([t for t, _ in pairs], offsets, 1)[0] * (pairs[-1][0] - pairs[0][0])
        check(abs(np.median(last) - np.median(first)) < 10,
              f"drift: median {np.median(first):+.1f} ms in the first minute, {np.median(last):+.1f} ms in the last, trend {slope:+.1f} ms")


if __name__ == "__main__":
    main()
