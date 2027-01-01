# Camera Recorder Manual

Version 0.4.0

Camera Recorder records one or more Unity cameras, or a RenderTexture, to an MP4 file while your game runs. The game's sound and the player's microphone can be in the file too.

**It records cameras, not the screen.** What no recorded camera draws, such as a Screen Space - Overlay canvas, is not in the video. This is useful: your record button and your menus stay out of the picture.

**Contents**

1. [Start in five minutes](#1-start-in-five-minutes)
2. [Settings](#2-settings)
3. [Features](#3-features)
4. [Scripting reference](#4-scripting-reference)
5. [Platforms and permissions](#5-platforms-and-permissions)
6. [The example scene](#6-the-example-scene)
7. [Problems and solutions](#7-problems-and-solutions)
8. [Limits](#8-limits)

## 1. Start in five minutes

You need Unity 2022.3 or newer, with the Built-in Render Pipeline or URP.

| Platform | Needs | Status |
| --- | --- | --- |
| macOS 11 or newer | Metal | Supported |
| iOS 14 or newer | Metal | Supported |
| Android 8 (API 26) or newer | Vulkan or OpenGL ES 3.1 | Experimental: tested on one phone, a Galaxy S21 with Android 15 |
| Windows 10 or newer, 64-bit | Direct3D 11 | Experimental: tested on one PC, with an NVIDIA GeForce MX150 |

What differs between the platforms is in [Platforms and permissions](#5-platforms-and-permissions).

### Install

1. Open **Window > Package Manager**.
2. Choose **+ > Install package from disk** (**Add package from disk** in Unity 2022.3).
3. Select the file `package.json` in the folder `com.sunshine.camerarecorder`.

After an update of the package, restart the Unity editor. It keeps the old native plugin loaded until then.

### Without code

1. Choose **GameObject > Camera Recorder > Recorder with Button**.
2. Press Play and click the red button. Click it again to stop.
3. Select the new object and click **Open Recordings Folder** in the Inspector. Your video is there.

The recorder uses the main camera unless you set another one. The button needs the Unity UI package, and adds an EventSystem if the scene has none.

To use your own buttons, choose **Recorder without UI** instead. Then connect the **On Click** event of each button to a method of `CameraRecorderBehaviour`: `StartRecording`, `PauseRecording`, `ResumeRecording` or `StopRecording`.

### With code

Put this script on any object, and call `StartRecording` and `StopRecording` from your game:

```csharp
using SunShine.CameraRecorder;
using UnityEngine;

public class MyRecorder : MonoBehaviour
{
    CameraRecorder _recorder;

    public void StartRecording()
    {
        RecorderSettings settings = RecorderSettings.FromQuality(RecorderQuality.High);
        settings.RecordAudio = true; // sound is off unless you ask for it

        _recorder?.Dispose();
        _recorder = new CameraRecorder(settings);
        _recorder.Completed += path => Debug.Log($"Saved: {path}");
        _recorder.Failed += error => Debug.LogError(error.Message);
        _recorder.Start(Camera.main);
    }

    public void StopRecording() => _recorder.StopAsync();

    // Cancels a recording that still runs.
    void OnDestroy() => _recorder?.Dispose();
}
```

`Camera.main` is the camera with the tag **MainCamera**. If your scene has none, pass your own camera to `Start`.

### Record in the Unity editor

To make a video without adding anything to your scene, open **Tools > Camera Recorder > Recorder Window**.

![The Recorder Window](images/window.png)

- **Play and Record** enters Play mode and starts. In Play mode the button is called **Record**.
- **Record on Play** starts a recording every time you enter Play mode, also while the window is closed.
- **Record** chooses the cameras. **All Cameras** records what all of them draw on the screen. With **Chosen Cameras**, mark the ones you want. With **One Camera**, **Automatic** is the camera with the tag **MainCamera**, or else the one that fills most of the screen.
- The settings are the same as in the Inspector. They belong to you and are not part of your scene or build.
- The panel on top shows the state, the time and the number of frames. **Written** frames are in the file. **Dropped** means that the encoder was too slow, and **Missed** that the game ran slower than the recording.
- **Recordings** lists the files in the folder. The buttons of a file play it, show it in Finder or Explorer, and delete it for good. The folder button in the title opens the folder.
- Click a title to close or open its part.
- The editor's Pause button pauses the recording, and leaving Play mode finishes the file.

Keep Unity in front while you record. In the background it can run your game at a much lower frame rate, or not draw it at all when other windows cover it. The video then misses frames. The editor uses the encoder of your computer, also when the build target is a phone.

If your scripts have their own assembly definition, add a reference to `SunShine.CameraRecorder`, and to `SunShine.CameraRecorder.UI` for the gallery.

## 2. Settings

The Inspector and `RecorderSettings` have the same settings.

![The Inspector](images/inspector.png)

| In code | In the Inspector | Default | Meaning |
| --- | --- | --- | --- |
| `Width`, `Height` | Full Size, or Size with **Custom** | 1920, 1080 | Size of the video in pixels. Odd numbers are rounded down |
| `FrameRate` | Frames per Second | 30 | 1 to 240. The game must run at least this fast |
| `VideoBitrate` | Video Bitrate | 8,000,000 | Bits per second with H.264. HEVC uses 75% of it |
| `Codec` | Codec | `H264` | `H264` or `Hevc` |
| `MaxDurationSeconds` | Time Limit | 0 | Stops by itself after this time. Pauses do not count. 0 means no limit |
| `RecordAudio` | Record Game Sound | off | Records what the active AudioListener hears. A new component has it on |
| `GameVolume` | Game Volume | 1 | 0 to 2, only in the file |
| `RecordMicrophone` | Record Microphone | off | Records the system's default microphone |
| `MicrophoneVolume` | Microphone Volume | 1 | 0 to 2, only in the file |
| `AudioBitrate` | Sound Bitrate | 128,000 | Bits per second. Windows has only 96, 128, 160 and 192 kbit/s and uses the nearest |
| `FolderName` | Folder | `CameraRecorder` | Folder for the file. May contain subfolders: `Replays/Level 1` |
| `FileName` | File Name | empty | When empty, the date and time |
| `OutputPath` | not shown | empty | The full path instead of `FolderName` and `FileName` |
| `SaveToGallery` | Save to Gallery | off | Also copies the file to where the user looks for videos |

A recorder copies its settings when it is created. Changes after that count for the next recorder.

### Quality presets

`RecorderSettings.FromQuality` fills in the size, the frame rate and the bitrates. In the Inspector, choose **Quality**. **Custom** shows the single values.

| Quality | Size | Frames per second | Video | Sound |
| --- | --- | --- | --- | --- |
| `Low` | 50% | 24 | 2.6 Mbit/s | 96 kbit/s |
| `Medium` | 75% | 24 | 5.2 Mbit/s | 128 kbit/s |
| `High` | 100% | 30 | 10.5 Mbit/s | 192 kbit/s |
| `VeryHigh` | 100% | 60 | 16.8 Mbit/s | 256 kbit/s, on Windows 192 |

100% is the size you pass, or 1920 x 1080. For a portrait game, pass a portrait size:

```csharp
settings = RecorderSettings.FromQuality(RecorderQuality.Medium, 1080, 1920);
```

- The bitrate is a target. A simple picture makes a smaller file.
- Phones run at 30 frames per second unless you set `Application.targetFrameRate = 60`. `VeryHigh` needs that.

## 3. Features

### Pause and resume

```csharp
recorder.Pause();
recorder.Resume();
```

Picture and sound stop together, and nothing from the pause is in the file. `ElapsedSeconds` does not count it either.

### Files and folders

Files go to `Application.persistentDataPath/<FolderName>/<FileName>.mp4`. On a Mac that is `~/Library/Application Support/<company>/<product>/`.

- If the name exists, the new file gets a number: `Clip (1).mp4`. A recording never replaces a file.
- Characters that some system does not allow are refused on every platform: `< > : " / \ | ? *`. In `FolderName`, `/` separates subfolders.
- With `OutputPath`, `Start` throws `OutputFileExists` if the file exists.

`CameraRecorder.FindRecordings("CameraRecorder")` returns the finished files in a folder, the newest first.

### Game sound

`RecordAudio` records what the active `AudioListener` hears, in stereo.

- Without an active listener the recording is silent, and a warning is logged. When another listener becomes active, for example in a new scene, the recorder uses that one.
- `AudioListener.volume` and `AudioListener.pause` change the recording as they change the speakers. `GameVolume` changes only the recording.
- **Audio Sources with Bypass Listener Effects are not recorded.** FMOD and Wwise are not recorded either, because they do not play through Unity's audio.
- When the player plugs in headphones, the recording goes on. Unity empties audio clips that were made by a script at that moment. Make them again in `AudioSettings.OnAudioConfigurationChanged`.

### Microphone

First write a sentence for the player in **Player Settings > Other Settings > Microphone Usage Description**. Then ask for permission before the recording:

```csharp
if (await CameraRecorder.RequestMicrophonePermissionAsync())
    settings.RecordMicrophone = true;
settings.GameVolume = 0.6f; // quieter game, so that the voice is clear
```

`CameraRecorderBehaviour` asks by itself. With `RecordAudio` and `RecordMicrophone`, both are mixed into one sound track.

- About the first third of a second has no voice, because opening the microphone takes a moment.
- If the microphone is unplugged, the system's new default microphone takes over. If there is none at the start, the recording fails.
- The microphone stays open during a pause, and the system shows its orange dot. Nothing from the pause is in the file.
- With speakers, the microphone also hears the game. Headphones avoid this echo.

### HEVC

HEVC, also called H.265, needs a lower bitrate than H.264 for about the same quality.

```csharp
settings.Codec = RecorderCodec.Hevc;
```

- If the device cannot record HEVC, the video becomes H.264 and a warning is logged. The recording does not fail. `ActualCodec` tells which one the file has.
- Detailed pictures with much movement gain the most. Simple pictures give files of about the same size.
- Some browsers, older devices and Windows PCs cannot play HEVC. Use H.264 for videos that players share.

### Save to the gallery

With `SaveToGallery`, the finished file is also copied to where the user looks for videos: on macOS and Android the Movies folder and on Windows the Videos folder, into a folder named like `FolderName`, and on iOS the Photos app.

```csharp
settings.SaveToGallery = true;
```

- `StopAsync` and `Completed` wait for the copy. Then `GalleryPath` has its path, or on iOS its identifier in Photos. If there is no copy, `GalleryError` tells why.
- If the copy fails, a warning is logged and the recording itself is kept.
- An existing file is not replaced. The copy gets a number instead.

### A gallery in your game

**GameObject > Camera Recorder > Gallery** adds a window that lists the recordings with a picture of each. Players can watch, pause and delete them.

1. Add the gallery to the scene. It is hidden at first.
2. Connect a button's **On Click** event to `RecordingGallery.Open`.
3. If you changed the folder of the recorder, set the same **Folder Name** in the gallery.

Deleting removes the game's own file. A copy in the Movies folder or in Photos stays. The gallery is a normal prefab, so you can change its colors, texts and layout.

The sound of a video that plays in the gallery is not recorded, even if a recording runs meanwhile.

### Recording several cameras

A game often has one camera for the world, one for the UI and one for a minimap. The recorder puts them into one video, as they are on the screen:

```csharp
recorder.Start(new[] { gameCamera, minimapCamera, uiCamera }); // these cameras
recorder.StartAllCameras();                                    // every camera on the screen
```

In `CameraRecorderBehaviour`, choose **Record > Chosen Cameras** or **All Cameras**.

- The cameras are drawn in the order of their **Depth**, and each one in its **Viewport Rect**.
- A camera that you disable disappears from the video until you enable it again. The recording ends when all chosen cameras are destroyed.
- **All Cameras** also records cameras that appear later, and goes on through a scene change. It leaves out cameras of other displays.
- **URP:** put the UI camera as an **Overlay** camera into the **Stack** of the game camera. A base camera brings its whole stack, so you only need to choose the base camera. A second base camera with a full viewport covers everything below it, because URP gives every base camera a background.
- **Built-in pipeline:** set **Clear Flags** of the UI camera to **Depth only** and give it a higher **Depth**.
- A camera with a **Target Texture** is not recorded itself, because it does not draw to the screen. A minimap that you show with a RawImage is in the video if the camera of that canvas is recorded.
- UI must be on a **Screen Space - Camera** or **World Space** canvas. It has the same size in the video as on the screen, also when the video is smaller. If the shape of the video differs from the screen, the canvas is laid out again for the video.
- Every recorded camera is rendered twice, so more cameras cost more.

### Recording a RenderTexture

```csharp
recorder.Start(renderTexture);
```

Use this for a picture that your game already renders. The recorder does not render anything then, so it costs less than recording a camera. The picture is stretched to `Width` and `Height`, so use the same shape.

## 4. Scripting reference

Everything is in the namespace `SunShine.CameraRecorder`. The gallery and the record button are in `SunShine.CameraRecorder.UI`. Use all of it from the main thread.

### CameraRecorder

One recorder makes one file at a time. After it has stopped, you can start it again.

| Member | Meaning |
| --- | --- |
| `new CameraRecorder(settings)` | Copies the settings. Nothing starts yet |
| `Start(camera)`, `Start(renderTexture)` | Starts. Throws a `RecorderException` if that is not possible |
| `Start(cameras)`, `StartAllCameras()` | The same with several cameras in one video. See [Recording several cameras](#recording-several-cameras) |
| `Pause()`, `Resume()` | Throw `NotRecording` if no recording runs |
| `StopAsync()` | Finishes the file and returns its path. Throws if the recording failed |
| `Dispose()` | Releases everything. A recording that still runs is cancelled and its file is deleted |
| `State` | See the table below |
| `ElapsedSeconds` | Recorded time without pauses |
| `CapturedFrames`, `DroppedFrames` | Frames in the file, and frames left out because the encoder or the graphics card was too slow |
| `ActualCodec` | The codec of the file. Final when the first frame was recorded |
| `GalleryPath`, `GalleryError` | Result of `SaveToGallery`: the path of the copy (iOS: its identifier in Photos), or why there is none. Both are null without it |
| `CameraRecorder.IsSupported` | True if this device and graphics API can record |
| `CameraRecorder.Capabilities` | Optional features of this device: `Hevc`, `Microphone`, `SaveToGallery`, or `None` |
| `CameraRecorder.RequestMicrophonePermissionAsync()` | Asks the player if needed. Returns true if the microphone may be recorded |
| `CameraRecorder.FindRecordings(folderName)` | Paths of the finished recordings, the newest first |

Instead of events you can wait for the file:

```csharp
try
{
    string path = await recorder.StopAsync();
    Debug.Log(path);
}
catch (RecorderException e)
{
    Debug.LogError($"{e.Code}: {e.Message}");
}
```

**Always use `await` with `StopAsync`.** `StopAsync().Result` and `.Wait()` freeze the game forever.

Before you offer a feature in your menu, ask whether the device has it:

```csharp
bool hasMicrophone = (CameraRecorder.Capabilities & RecorderCapabilities.Microphone) != 0;
```

### Events

| Event | When |
| --- | --- |
| `StateChanged` | The state changed |
| `Completed` | The file is finished: after `StopAsync`, at the time limit, or after an interruption |
| `Failed` | The recording failed after it had started. There is no file |

`Start` throws its errors and does not raise `Failed`. `Dispose` raises no events.

### RecorderState

| State | Meaning |
| --- | --- |
| `Idle` | Nothing was recorded yet |
| `Recording`, `Paused` | A recording runs |
| `Stopping` | The file is being finished |
| `Stopped` | The file is finished |
| `Interrupted` | The recording ended without `StopAsync`, for example because the camera was destroyed or the phone's app went to the background. The file is kept, and `StopAsync` returns it |
| `Failed` | There is no file |
| `Disposed` | The recorder cannot be used any more |

### RecorderErrorCode

`RecorderException` has a `Code` and a `Message` with the details.

| Code | Meaning and what to do |
| --- | --- |
| `Unknown` | The system gave no reason. Unity's log may tell more |
| `NotSupported` | The graphics API, the platform or a feature does not work here, or no microphone is connected. The message says which |
| `InvalidSettings` | A number is out of range, or the chosen cameras cannot be recorded. The message says which. `CameraRecorderBehaviour` also reports this when there is no camera |
| `AlreadyRecording` | `Start` was called twice. Stop first |
| `NotRecording` | `Pause`, `Resume` or `StopAsync` was called without a recording |
| `NoFrames` | The recording was stopped before the first frame |
| `OutputFileExists` | The file in `OutputPath` exists |
| `OutputPathInvalid` | The name is not allowed or the folder cannot be written |
| `PluginNotLoaded` | The native plugin is missing or old. Restart the Unity editor |
| `UnsupportedTexture` | The graphics card cannot make a texture of this size |
| `EncoderSetupFailed` | The encoder refused the size, frame rate or bitrate. Try a preset |
| `EncodingFailed` | The encoder or the disk failed during the recording. The storage may be full |
| `Disposed` | `Dispose` was called before |
| `MicrophonePermissionDenied` | The player did not allow the microphone, was not asked, or the usage description is missing. The message says which |
| `GalleryPermissionDenied` | The system does not allow writing to the gallery. The recording is kept |
| `SaveToGalleryFailed` | The copy failed. The recording is kept |

### CameraRecorderBehaviour

The component for use without code. Its methods never throw. They log problems and raise `OnFailed`.

| Member | Meaning |
| --- | --- |
| `CameraChoice` | `One` records `Camera`, `Several` records `Cameras`, `All` records every camera on the screen |
| `Camera` | The camera to record. When empty, the main camera |
| `Cameras` | The cameras for `Several` |
| `UsePreset`, `Quality` | Use a preset. `Settings.Width` and `Settings.Height` are then its full size |
| `Settings` | All other settings, read at each start |
| `StartRecording()`, `PauseRecording()`, `ResumeRecording()`, `StopRecording()` | Do nothing when they do not fit the state |
| `State`, `ElapsedSeconds` | As in `CameraRecorder` |
| `OnStateChanged`, `OnCompleted`, `OnFailed` | Events in the Inspector. `OnCompleted` passes the path, `OnFailed` the reason |

If the object is destroyed during a recording, for example by a scene change, the file is still finished.

### RecordingGallery and RecordButton

| Member | Meaning |
| --- | --- |
| `RecordingGallery.FolderName` | The folder to show |
| `RecordingGallery.Open()`, `Close()` | Shows or hides the window |
| `RecordingGallery.IsOpen` | True while the window is visible |

`RecordButton` needs no code. It is the script of the button prefab.

## 5. Platforms and permissions

| Feature | macOS | iOS | Android | Windows |
| --- | --- | --- | --- | --- |
| Picture, game sound, pause, time limit | yes | yes | yes | yes |
| Microphone | yes | yes | yes | yes |
| HEVC | with a hardware encoder | with a hardware encoder | with a hardware encoder | with a hardware encoder |
| Save to the gallery | Movies folder | Photos | Movies folder | Videos folder |

Where a feature is missing: `RecordMicrophone` makes `Start` throw `NotSupported`. `Hevc` becomes H.264 with a warning. `SaveToGallery` logs a warning, and the recording is kept.

### macOS

- The recording continues in the background if **Run In Background** is on in the Player Settings. Otherwise Unity stops the game, and the recording pauses with it.
- Apps with the hardened runtime or the App Sandbox need `com.apple.security.device.audio-input` for the microphone.
- Apps with the App Sandbox need `com.apple.security.assets.movies.read-write` for `SaveToGallery`.
- In the Unity editor, macOS asks for the microphone in the name of Unity.

### iOS

- When the app goes to the background, the file is finished. The state becomes `Interrupted`, and `StopAsync` returns the file.
- Short interruptions, such as Control Center, only pause the recording.
- Game sound needs no permission.
- iOS asks for the microphone and for Photos with a sentence from your app. Apple wants both sentences in every app that contains this plugin. If yours has none, the build adds a default one. Write your own for the microphone in **Player Settings > Microphone Usage Description**, and for Photos as `NSPhotoLibraryAddUsageDescription` in `Info.plist`, with a build step whose `callbackOrder` is below 1000.
- iOS asks for Photos at the first `SaveToGallery`, after the recording. The app may only add videos and sees none of the user's. Albums would need access to everything, so `FolderName` has no effect in Photos.
- While the microphone is open, iOS changes how the app plays sound. The game's sound stops for about 0.4 seconds when the recording starts, also in the video. Then it plays from the speaker again.

### Android

- When the app is paused, the file is finished as on iOS. That includes screens that cover the app, such as permission dialogs. Ask for permissions before you start.
- Files are in the app's own folder. The phone's gallery does not show them. With `SaveToGallery` it shows the copy, usually as an album with the name of the folder.
- The build declares the permission for the microphone only if **Player Settings > Microphone Usage Description** is filled in. Android does not show that sentence, so tell the player yourself why you ask.
- Saving to the gallery needs no permission since Android 10. On Android 8 and 9, the player is asked at the first copy, after the recording. The build declares this permission for those versions only.
- Vulkan and OpenGL ES give the same video. With Vulkan, a background thread copies every frame, about 9 ms for a 1080p frame on a Galaxy S21. The game does not wait for it. If a slow phone drops frames, use a smaller size or OpenGLES3.
- Videos are marked as BT.601, because phone encoders convert colors that way. A player that ignores the mark shows strong colors slightly wrong.

### Windows

- **Direct3D 12 is not supported**, and new projects in recent Unity versions use it by default. In **Player Settings > Other Settings**, turn off **Auto Graphics API for Windows** and put **Direct3D11** first. The editor uses the same setting.
- The graphics card encodes the video if it can. Otherwise Windows does it on the CPU.
- HEVC needs an encoder in the graphics card that runs the game. Many laptops have two graphics cards, and some small ones, such as the GeForce MX series, have no encoder.
- Windows 10 plays HEVC only with Microsoft's **HEVC Video Extensions** from the Store. That also applies to the gallery in your game.
- Windows does not ask for the microphone. If its privacy settings block desktop apps, `RequestMicrophonePermissionAsync` returns false. The player can change that in **Settings > Privacy > Microphone**.
- If Windows' **Controlled folder access** is on, it can block the copy to the Videos folder. `GalleryError` tells it, and the recording itself is kept.
- Windows "N" editions need Microsoft's Media Feature Pack.
- 32-bit Windows and Windows on ARM are not supported.

### All phones

The recording ends when the screen turns off. If the player may not touch the screen for a while, set this during the recording:

```csharp
Screen.sleepTimeout = SleepTimeout.NeverSleep;
```

## 6. The example scene

Open the **Package Manager**, select **Camera Recorder**, open **Samples** and import **Demo**. Then open the scene `CameraRecorderDemo`. It needs the Unity UI package.

![The example scene](images/demo.png)

| Part | What it shows |
| --- | --- |
| Settings, on the right | Every setting of `RecorderSettings` except `OutputPath`. The microphone and the gallery copy are turned off where they do not work. Scroll down for the microphone, the time limit and the file |
| Buttons | Start, Pause, Resume, Stop and the gallery |
| Text at the bottom | State, time, codec, frames, then the path of the file or the error |
| Red button | The prefab without code. It has its own settings, and its files go to the folder `CameraRecorder/Button` |
| Cubes and melody | Something to see and hear in the video |
| Minimap | A second camera. **Record the minimap too** uses `StartAllCameras` instead of `Start(camera)` |

The text **Camera canvas** is on a Screen Space - Camera canvas, so it is in the video. The settings and buttons are on an overlay canvas, so they are not. In a portrait window the settings move to the bottom.

The scripts are short and made for reading:

| Script | What it does |
| --- | --- |
| `DemoControls` | Starts, pauses and stops. **Read this one first** |
| `DemoSettings` | Turns the fields on the screen into `RecorderSettings` |
| `DemoInfo` | Shows the progress, the file or the error |
| `DemoWorld`, `DemoLayout`, `DemoInput` | The cubes and the melody, the portrait layout, and support for both input systems. Not about recording |

## 7. Problems and solutions

| Problem | Solution |
| --- | --- |
| My UI is not in the video | It is on a Screen Space - Overlay canvas: change the canvas to **Screen Space - Camera** or **World Space**. Or another camera draws it: see [Recording several cameras](#recording-several-cameras) |
| The UI covers the game with black | The UI camera is a second base camera in URP. Make it an **Overlay** camera in the stack of the game camera |
| Start throws `NotSupported` on Windows | The project uses Direct3D 12. See [Windows](#windows) |
| `PluginNotLoaded` after an update | Restart the Unity editor |
| The video has no sound | Turn on `RecordAudio`. Check that the scene has an active AudioListener, and that the sources do not use Bypass Listener Effects |
| The microphone is refused | Fill in **Microphone Usage Description** and build again. If the player refused before, the system does not ask again. It can be changed in the system's privacy settings |
| My voice is too quiet, or the game too loud | Lower `GameVolume` or raise `MicrophoneVolume`, up to 2 |
| The video is not smooth | Compare the game's frame rate with `FrameRate`: the recorder cannot record frames that the game does not render. Then look at `DroppedFrames`. If it grows, use a smaller size |
| The game runs slower while recording | Every recorded camera is rendered twice, once for the screen and once for the video. Record fewer cameras, use a smaller size or a lower frame rate, or record a RenderTexture |
| The picture looks stretched | A camera with a fixed `aspect` or a RenderTexture of another shape is stretched. Use a `Width` and `Height` of the same shape |
| The file cannot be opened | The app was closed during the recording. Stop the recording before you quit |
| The recording ends by itself | A time limit is set, all recorded cameras were destroyed, or the phone's app went to the background |
| The game freezes when I stop | Use `await recorder.StopAsync()`, never `.Result` or `.Wait()` |
| Nothing is recorded in batch mode | Recording needs Play mode and a window. It does not run with `-batchmode` |

The recorder writes its messages to Unity's log. They start with `[CameraRecorder]`.

## 8. Limits

- Screen Space - Overlay canvases are not recorded.
- Every recorded camera is rendered twice.
- Effects that use the previous frame, such as TAA and motion blur, can look different while recording. Both renders share their history.
- On phones, a recording ends when the app goes to the background. It cannot continue in the same file.
- Audio Sources with Bypass Listener Effects, FMOD and Wwise are not recorded.
- HDRP and Direct3D 12 are not supported.
- The recorder does not work with `-batchmode`.
- At the start, the first picture stands still while the encoder opens: usually less than half a second in the first recording after the app started, and less than a tenth in later ones. Sound and timing are right.
- Quitting the app during a recording can leave a file that cannot be opened.
- In the Unity editor, leaving Play mode during a recording finishes the file. The editor waits a moment for it.
