# Camera Recorder

Records a Camera or RenderTexture, with the game's sound, to an H.264 and AAC MP4 at runtime.

| Platform | Needs | Status |
| --- | --- | --- |
| macOS 11, iOS 14 | Metal | Supported |
| Android 8 (API 26) | Vulkan or OpenGL ES 3.1 | **Experimental: tested on one phone, a Galaxy S21 with Android 15** |
| Windows 10, 64-bit | Direct3D 11 | **Experimental: tested on one PC, with an NVIDIA GeForce MX150** |

On Android, both graphics APIs give the same video. With Vulkan, every frame passes through the CPU on a
thread of the recorder, about 9 ms per 1080p frame on a Galaxy S21. The game does not wait for it. If a
slow phone drops frames (`DroppedFrames`), use a smaller size or OpenGLES3.

On Windows, Direct3D 12 is not supported yet, and new projects in recent Unity versions use it by default.
Turn off Auto Graphics API for Windows in Player Settings and put Direct3D11 first. With Direct3D 12,
`Start` throws `NotSupported`. The graphics card encodes the video if it can, otherwise Windows does it on
the CPU. Windows "N" editions need Microsoft's Media Feature Pack.

```csharp
using SunShine.CameraRecorder;

var recorder = new CameraRecorder(new RecorderSettings {
    Width = 1920, Height = 1080, FrameRate = 30, VideoBitrate = 8_000_000,
    RecordAudio = true, AudioBitrate = 128_000   // sound is off by default
});
recorder.Start(camera);                 // or Start(renderTexture)
string path = await recorder.StopAsync();
recorder.Dispose();
```

Without `OutputPath`, files go to `Application.persistentDataPath/CameraRecorder`.
An existing file is never overwritten.

## Behavior

- Errors are `RecorderException`s with a `Code`. A failure during recording is logged, and
  `StopAsync` throws it.
- Frames are dropped, never queued without limit, when the encoder is behind. See `DroppedFrames`.
- `Dispose` during a recording cancels it and deletes the partial file.
- On iOS, going to the background finishes the file. `State` becomes `Interrupted` and `StopAsync`
  returns the file. Short interruptions such as Control Center pause the recording instead.
- On Android the file is also finished when the app is paused. That includes screens that cover the
  app, such as permission dialogs, because Android reports those in the same way. Ask for
  permissions before you start.
- The screen turning off also ends a recording on phones. Set
  `Screen.sleepTimeout = SleepTimeout.NeverSleep` while recording if players may not touch the screen.
- Await `StopAsync`. Blocking on it from the main thread deadlocks.
- Recording needs Play mode and a window. It does not run with `-batchmode`.

## Sound

- `RecordAudio` records what the active `AudioListener` hears, as stereo. Surround is mixed down.
  The microphone is never used and no permission is needed.
- Without an active listener the recording is silent and one warning is logged. Capture follows
  the listener when it changes, for example after loading a scene.
- `Pause` cuts sound and picture at the same time. `AudioListener.pause` and `AudioListener.volume`
  affect the recording as they affect the speakers.
- After an audio device change the recording continues. Unity empties clips created by scripts at
  that moment, so recreate those in `AudioSettings.OnAudioConfigurationChanged`.

## Limits

- **Sources with Bypass Listener Effects are not recorded**, because sound is captured as a
  listener effect. Plugins with their own audio engine, such as FMOD and Wwise, are not either.
- **Screen Space - Overlay canvases are not recorded.** No camera renders them. Use
  Screen Space - Camera or World Space for UI that must be in the video.
- The recorded camera is rendered twice, once for the screen and once for the video.
- Effects that depend on the previous frame, such as TAA and motion blur, share their history
  between the two renders and can look different while recording.
- Android videos are marked as BT.601, because phone encoders convert colors that way. Players that
  ignore the mark and assume BT.709 show strong colors slightly wrong.
- On Android, files are in the app's own folder. The Gallery does not show them.
- On Windows, sound is encoded at 96, 128, 160 or 192 kbit/s. Other values use the nearest one.
- 32-bit Windows and Windows on ARM are not supported.
- Quitting the app during a recording can leave an unplayable partial file.
