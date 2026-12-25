# Camera Recorder

Records a Camera or RenderTexture to an H.264 MP4 at runtime.
This version supports macOS and iOS (Metal), video only.

```csharp
using SunShine.CameraRecorder;

var recorder = new CameraRecorder(new RecorderSettings {
    Width = 1920, Height = 1080, FrameRate = 30, VideoBitrate = 8_000_000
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
- Await `StopAsync`. Blocking on it from the main thread deadlocks.
- Recording needs Play mode and a window. It does not run with `-batchmode`.

## Limits

- **Screen Space - Overlay canvases are not recorded.** No camera renders them. Use
  Screen Space - Camera or World Space for UI that must be in the video.
- The recorded camera is rendered twice, once for the screen and once for the video.
- Effects that depend on the previous frame, such as TAA and motion blur, share their history
  between the two renders and can look different while recording.
- Quitting the app during a recording can leave an unplayable partial file.
