# Camera Recorder

Records one or more cameras, or a RenderTexture, with the game's sound, to an MP4 file while the game runs.

**[Read the manual](Documentation~/Manual.md)** for every setting, the scripting reference, the rules of
each platform, and solutions to common problems. It is also there as a PDF.

| Platform | Needs | Status |
| --- | --- | --- |
| macOS 11, iOS 14 | Metal | Supported |
| Android 8 (API 26) | Vulkan or OpenGL ES 3.1 | **Experimental: tested on one phone, a Galaxy S21 with Android 15** |
| Windows 10, 64-bit | Direct3D 11, not 12 | **Experimental: tested on one PC, with an NVIDIA GeForce MX150** |

- One camera, several cameras in one picture (game, UI, minimap), or all of them
- Pause and resume, a time limit, quality presets, folders and file names
- The game's sound and the microphone, alone or mixed
- H.264, or HEVC for smaller files
- A copy in the user's Movies folder (macOS, Android), Videos folder (Windows) or Photos (iOS)
- A window to record in the Unity editor, without changes to the scene
- Prefabs: a record button, and a gallery to watch and delete recordings in the game

## Without code

1. Choose **GameObject > Camera Recorder > Recorder with Button**.
2. Press Play and click the red button. Click it again to stop.
3. **Open Recordings Folder** in the Inspector shows the file.

## With code

```csharp
using SunShine.CameraRecorder;

RecorderSettings settings = RecorderSettings.FromQuality(RecorderQuality.High);
settings.RecordAudio = true;            // sound is off by default

var recorder = new CameraRecorder(settings);
recorder.Start(camera);                 // or StartAllCameras(), or Start(renderTexture)
string path = await recorder.StopAsync();
recorder.Dispose();
```

The Package Manager offers a **Demo** sample: one scene to try every setting. Read `DemoControls.cs` first.

## Know this first

- It records cameras, not the screen. **Screen Space - Overlay canvases are not in the video.**
- Every recorded camera is rendered twice, once for the screen and once for the video.
- On phones, going to the background finishes the file.
- Restart the Unity editor after an update of the package.
