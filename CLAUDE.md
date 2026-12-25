# Camera Recorder for Unity

Unity plugin that records a game Camera (or any RenderTexture) to MP4 at runtime.
Targets: iOS, macOS, Android, Windows. Sold on the Unity Asset Store.

## Scope

This is a separate, standalone project. It shares no code with the existing
SunShine Native Screen Recorder, but both may be installed in the same Unity project
and may be merged later. So:

- Put all C# in the `SunShine.CameraRecorder` namespace, with its own asmdef files.
- Prefix every exported native function and Objective-C class with `SSCR`.
- Use the Android package `com.sunshine.camerarecorder`.
- Give native binaries unique names (`SSCameraRecorder.*`).
- Do not copy code from the old plugin unless asked.

## Settings to confirm (edit these first)

- Minimum Unity version: 2022.3 LTS
- Render pipelines: Built-in and URP first, HDRP later
- Minimum OS: iOS 14, macOS 11, Android API 26, Windows 10 x64
- Package id: `com.sunshine.camerarecorder`
- Unity editor path: `UNITY=/Applications/Unity/Hub/Editor/6000.7.1f1/Unity.app/Contents/MacOS/Unity`

If a value above is still a placeholder when you need it, ask. Do not guess.

## Layout

```
Packages/com.sunshine.camerarecorder/
  Runtime/            C# API and per-platform backends
  Editor/             Build scripts, inspector
  Plugins/iOS/        .mm sources, compiled by Xcode
  Plugins/macOS/      built .bundle
  Plugins/Android/    built .aar
  Plugins/Windows/    built .dll
  Tests/
  Samples~/
Native/
  Apple/              shared Objective-C++ core for iOS and macOS
  Android/            Gradle project
  Shared/             C++ audio code and its tests, used by every platform
  Windows/            CMake project
```

`Native/Apple` and `Native/Shared` are the single source of truth for Apple code. A script copies them to
`Plugins/iOS` and builds the macOS bundle. Never hand-edit the copies.

## Architecture

Camera -> RenderTexture -> native encoder -> MP4
AudioListener (`OnAudioFilterRead`) -> ring buffer -> AAC -> same MP4

| Platform | Encoder | GPU path |
| --- | --- | --- |
| iOS, macOS | AVAssetWriter | Metal blit into CVPixelBuffer |
| Android GLES | MediaCodec + MediaMuxer | Copy into an AHardwareBuffer, own thread draws it into the encoder input Surface |
| Android Vulkan | MediaCodec + MediaMuxer | Copy into CPU-readable memory in Unity's command buffer, own thread waits for a VkEvent, uploads it to GLES and draws it into the encoder input Surface |
| Windows | Media Foundation Sink Writer | D3D11: copy into a shared texture, own thread and device convert it to NV12 (BT.709). D3D12 later |

All backends implement one internal C# interface, `IRecorderBackend`.
Platform `#if` blocks belong only in the backend factory and backend files.

## Public API

```csharp
var recorder = new CameraRecorder(new RecorderSettings {
    Width = 1920, Height = 1080, FrameRate = 30,
    VideoBitrate = 8_000_000, RecordAudio = false
});
recorder.Start(camera);                  // overload: Start(RenderTexture)
recorder.Pause();
recorder.Resume();
string path = await recorder.StopAsync();
recorder.Dispose();
```

Do not change public API without asking.

## Hard rules

- No FFmpeg in the shipped plugin. ffmpeg/ffprobe are fine as local test tools.
- No `Texture2D.ReadPixels` in the recording path.
- No GPU stall or blocking wait on the main or render thread.
- No managed allocation per frame while recording.
- Timestamps come from a real clock, never from `frameCount / fps`. They must strictly increase.
- Width and height must be even. Round down and log a warning.
- If the encoder is not ready, drop the frame and count it. Never block or queue without a limit.
- Native errors reach C# with a code and message. No silent failures.
- Never call the Unity API from a native callback thread.
- Handle app pause, stop before the first frame, double start, and dispose while recording.

## Known traps

- Images can come out vertically flipped, depending on graphics API.
- Linear vs Gamma projects: check colors in both.
- Android hardware encoders may convert RGB with BT.601 even when BT.709 is requested, so the format
  asks for BT.601 PAL. The emulator does not show this; check colors on a phone.
- Media Foundation's MP4 writer shows pictures one frame late when the encoder uses B-frames. They are
  turned off, and `SSCRMp4Fix.h` corrects the file if an encoder uses them anyway.
- Screen Space Overlay canvases are not rendered by a camera. Document this; do not hide it.
- A second camera doubles render cost. The later goal is copying the main camera's output.
- iOS plugins are statically linked: use `DllImport("__Internal")` and register the
  rendering plugin explicitly. macOS loads the bundle by name.
- `GetNativeTexturePtr` can sync with the render thread. Call it once per texture and cache it.

## Commands

Close the Unity editor for this project before running batch mode.

```bash
# EditMode tests (do not add -quit)
"$UNITY" -batchmode -projectPath . -runTests -testPlatform EditMode \
  -testResults results.xml -logFile -

# Player build; BuildScript lives in Editor/ and must exit non-zero on failure
"$UNITY" -batchmode -quit -projectPath . -buildTarget StandaloneOSX \
  -executeMethod SunShine.CameraRecorder.Editor.BuildScript.BuildMac -logFile -

# Inspect a recording
ffprobe -v error -count_frames -show_entries \
  stream=codec_name,width,height,avg_frame_rate,nb_read_frames,duration \
  -of json out.mp4

# Pull a frame out and look at it
ffmpeg -v error -ss 5 -i out.mp4 -frames:v 1 frame.png
```

Do not use `-nographics` for anything that renders.

## How to work

- One platform and one feature at a time. Do not start the next phase unasked.
- Plan first for anything touching native code, then implement.
- "It compiles" is not done. Done means a recording was made, checked with ffprobe,
  and a frame was looked at.
- Say plainly what you could not test, such as real-device behavior.
- When unsure about a native API, read the official docs or headers rather than guessing.
- Commit after each verified step.

## Phases

1. iOS and macOS, video only
2. Audio and A/V sync
3. Android GLES, then Vulkan
4. Windows D3D11, then D3D12
5. Main-camera copy without a second render, instant replay, samples, docs
