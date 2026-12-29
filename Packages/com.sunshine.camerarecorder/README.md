# Camera Recorder

Records a Camera or RenderTexture, with the game's sound, to an MP4 with H.264 or HEVC video
and AAC sound at runtime.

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

## Without code

1. Choose **GameObject > Camera Recorder > Recorder with Button**.
2. Press Play and click the red button. Click it again to stop.
3. **Open Recordings Folder** in the Inspector shows the file.

The recorder uses the main camera unless you set another one. The button is on an overlay canvas, so it is
not in the video. It needs the Unity UI package and adds an EventSystem if the scene has none.

For your own UI choose **Recorder without UI** and connect your buttons to `StartRecording`,
`PauseRecording`, `ResumeRecording` and `StopRecording` of `CameraRecorderBehaviour`. Its events
`OnStateChanged`, `OnCompleted` (with the path) and `OnFailed` (with the reason) are in the Inspector.
If the object is destroyed while recording, for example by a scene change, the file is still finished.

## With code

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

The Package Manager offers a **Demo** sample: one scene to try every setting. Read `DemoControls.cs` first.
The sample needs the Unity UI package.

## Microphone

macOS only so far. `CameraRecorder.Capabilities` says whether it works, and elsewhere `Start` throws
`NotSupported`.

1. Fill in **Microphone Usage Description** in the Player Settings. The system shows this text to the user.
   Without it the system would end the app, so `Start` throws instead.
2. Ask before the recording. `CameraRecorderBehaviour` does this by itself.

```csharp
if (await CameraRecorder.RequestMicrophonePermissionAsync())
    settings.RecordMicrophone = true;    // RecordAudio is separate; with both, they are mixed
settings.GameVolume = 0.6f;              // 0 to 2, only in the file
settings.MicrophoneVolume = 1.2f;
```

- It records the system's default microphone. If that is unplugged, the new default one takes over.
- Opening it takes a moment, so about the first third of a second has no voice.
- It stays open during a pause, and macOS shows its orange dot. Nothing from the pause is in the file.
- With speakers, the microphone also hears the game. Headphones avoid this echo.
- A Mac app with the hardened runtime or the App Sandbox needs the entitlement
  `com.apple.security.device.audio-input`.

## HEVC

macOS only so far, on Macs that have a hardware encoder for it.

```csharp
settings.Codec = RecorderCodec.Hevc;     // H264 is the default
// ...
Debug.Log(recorder.ActualCodec);         // what the file really has
```

- Where HEVC does not work, the video becomes H.264 and a warning is logged. The recording never fails
  because of it. `CameraRecorder.Capabilities` tells it in advance.
- `VideoBitrate` always means H.264. HEVC gets 75% of it, which looked about the same in our tests.
- Detailed pictures with much movement gain the most. Simple pictures do not reach the bitrate, and their
  files stay about the same size or become slightly larger.
- Keep H.264 for videos that players share: some browsers, older devices and Windows PCs cannot play HEVC.

## Save to the gallery

macOS only so far. The file is also copied to the user's Movies folder, into a folder named like `FolderName`.

```csharp
settings.SaveToGallery = true;
// ...
string path = await recorder.StopAsync();   // the app's own file, always
Debug.Log(recorder.GalleryPath);            // the copy, or null
Debug.Log(recorder.GalleryError);           // why there is no copy, or null
```

- `StopAsync` and `Completed` wait for the copy, so both paths are known then.
- If the copy fails, or the platform cannot do it, a warning is logged and the recording is kept.
- An existing file is never replaced. The copy gets a number instead.
- A Mac app with the App Sandbox needs the entitlement `com.apple.security.assets.movies.read-write`.

## Gallery in the app

**GameObject > Camera Recorder > Gallery** adds a window that lists the app's recordings with a picture of
each. Players can watch, pause and delete them. Call `Open` of `RecordingGallery` from a button, and set
`FolderName` to the folder of your recordings. You can change the prefab to match your game.

- Deleting removes the app's own file. The copy in the Movies folder stays.
- For your own window use `CameraRecorder.FindRecordings(folderName)`, which returns the finished files.
- The videos' sound goes straight to the speakers, so a recording that runs meanwhile does not contain it.
- The pictures and the player use Unity's `VideoPlayer`.

## Settings

`RecorderSettings.FromQuality(RecorderQuality.High)` fills in the size, frame rate and bitrates. Pass a
width and height for another full size than 1920x1080.

| Quality | Size | Frames per second | Video | Sound |
| --- | --- | --- | --- | --- |
| Low | 50% | 24 | 2.6 Mbit/s | 96 kbit/s |
| Medium | 75% | 24 | 5.2 Mbit/s | 128 kbit/s |
| High | 100% | 30 | 10.5 Mbit/s | 192 kbit/s |
| VeryHigh | 100% | 60 | 16.8 Mbit/s | 256 kbit/s, on Windows 192 |

The video bitrate is a target and is for H.264. A simple picture makes a smaller file. The game must run at least as fast as
the recording: set `Application.targetFrameRate = 60` on phones for VeryHigh.

- `MaxDurationSeconds` stops the recording by itself and finishes the file. Paused time does not count.
- Files go to `Application.persistentDataPath/<FolderName>/<FileName>.mp4`. The folder is
  `CameraRecorder` and the name is the date and time unless you set them. If the name exists, the file
  becomes `Clip (1).mp4`.
- `OutputPath` sets the full path instead. `Start` throws if that file exists.

## Events

```csharp
recorder.StateChanged += state => Debug.Log(state);
recorder.Completed += path => Debug.Log($"Saved {path}");   // also at the time limit
recorder.Failed += error => Debug.Log(error.Code);          // there is no file
```

They are raised on the main thread. `Start` throws its own errors, and `Dispose` raises no events.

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
- On Android, files are in the app's own folder. The phone's Gallery does not show them.
- On Windows, sound is encoded at 96, 128, 160 or 192 kbit/s. Other values use the nearest one.
- 32-bit Windows and Windows on ARM are not supported.
- Quitting the app during a recording can leave an unplayable partial file.
