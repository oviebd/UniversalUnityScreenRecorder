# Changelog

## [0.4.0] - Unreleased
- `RecorderSettings.FromQuality` has four presets: Low, Medium, High and VeryHigh.
- `MaxDurationSeconds` stops a recording by itself. Paused time does not count.
- `FolderName` and `FileName` choose where the file goes. A name that exists gets a number.
- Events `StateChanged`, `Completed` and `Failed`, and `CameraRecorder.ElapsedSeconds`.
- `CameraRecorderBehaviour` records without code. Its Inspector has every setting, and buttons in Play mode.
- A prefab with a record button, and menu entries under GameObject > Camera Recorder.
- `RecordMicrophone` records the microphone, alone or mixed with the game's sound. `GameVolume` and
  `MicrophoneVolume` set the balance, and `RequestMicrophonePermissionAsync` asks the user.
- `RecorderSettings.Codec` can be `Hevc`, for smaller files. Devices without it record H.264, and
  `CameraRecorder.ActualCodec` tells which one was used.
- `SaveToGallery` copies the finished file to the Movies folder on macOS and Android, Videos on Windows, and Photos on iOS.
  `CameraRecorder.GalleryPath` and `GalleryError` tell the result.
- A gallery prefab to watch and delete recordings in the app, and `CameraRecorder.FindRecordings`.
- `CameraRecorder.Capabilities` tells which optional features work on this device.
- iOS builds get default permission sentences for the microphone and Photos if the game has none.
- Android builds declare the microphone if Microphone Usage Description is filled in, and storage access for Android 8 and 9.
- Fixed lost frames on phones whose frames come unevenly: a 60 fps recording had only 48 on a Galaxy S21.
- Fixed Android files that were larger than `VideoBitrate` asks for.
- Fixed recordings without frames, and so without a file, from the second time in Play mode on when domain reload is off.
- Leaving Play mode in the editor during a recording now finishes the file. It was deleted before.
- Several cameras in one video, such as the game, the UI and a minimap: `Start(cameras)` and `StartAllCameras()`,
  and `CameraChoice` and `Cameras` in `CameraRecorderBehaviour`.
- Fixed recording in Unity 2022.3, which did not find the native plugins on macOS and Windows.
- Fixed the list of the gallery, which was not cut off at its edge in URP when the game has a minimap camera.
- Fixed UI that was missing when an overlay camera of a URP stack draws it.
- Fixed UI of Screen Space - Camera canvases that was too large in a video smaller than the screen, or too small in a larger one.
- **Tools > Camera Recorder > Recorder Window** records in the editor without changes to the scene. It can
  start with Play mode, and lists the recordings.
- The Recorder Window and the Inspector have a panel with the time, the state and the frame counters, and
  settings in parts that open and close. They follow the editor's dark or light theme.
- The editor's Pause button now pauses the recording. The video had a gap before.
- An example scene, in the Package Manager under Samples.
- A manual in `Documentation~`, as Markdown and PDF. The README is now a short overview.
- A native plugin that does not match the C# code now gives a `PluginNotLoaded` error that says so.
- Experimental: record on 64-bit Windows 10 or newer with Direct3D 11. Tested on one PC, with an NVIDIA card.

## [0.3.0] - Unreleased
- Experimental: record on Android 8 or newer with Vulkan or OpenGL ES 3.1. Tested on one phone, a Galaxy S21.
- Fixed wrong strong colors in Android recordings, seen on a Galaxy S21.

## [0.2.0] - Unreleased
- `RecorderSettings.RecordAudio` records the active AudioListener as an AAC track.
- Added `RecorderSettings.AudioBitrate`.

## [0.1.0] - Unreleased
- Record a Camera or RenderTexture to H.264 MP4 on macOS and iOS (video only).
