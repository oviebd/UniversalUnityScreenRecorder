using System;
using UnityEditor;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>
    /// The recording of the Recorder Window. It adds nothing to the scene and goes on when the window
    /// is closed.
    /// </summary>
    [InitializeOnLoad]
    static class EditorRecording
    {
        const string StartKey = "SunShine.CameraRecorder.StartOnPlay";

        static CameraRecorder s_recorder;
        static bool s_asking;

        /// <summary>The state changed or a file is finished.</summary>
        public static event Action Changed;

        /// <summary>Null before the first recording.</summary>
        public static CameraRecorder Recorder => s_recorder;

        /// <summary>Why the last recording did not work. Null when it did.</summary>
        public static string Error { get; private set; }

        public static RecorderState State => s_recorder?.State ?? RecorderState.Idle;
        public static bool IsActive => State == RecorderState.Recording || State == RecorderState.Paused;
        public static bool IsBusy => s_asking || IsActive || State == RecorderState.Stopping;

        static EditorRecording() => EditorApplication.playModeStateChanged += OnPlayModeChanged;

        /// <summary>Enters Play mode first when needed.</summary>
        public static void Start()
        {
            if (IsBusy) return;
            if (EditorApplication.isPlaying)
            {
                Begin();
                return;
            }
            SessionState.SetBool(StartKey, true); // survives the domain reload
            EditorApplication.isPlaying = true;
        }

        static void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.EnteredPlayMode)
            {
                bool start = SessionState.GetBool(StartKey, false) || RecorderWindowSettings.instance.RecordOnPlay;
                SessionState.EraseBool(StartKey);
                if (start && !IsBusy) Begin();
            }
            else if (change == PlayModeStateChange.EnteredEditMode) SessionState.EraseBool(StartKey);
            Changed?.Invoke();
        }

        static async void Begin()
        {
            Error = null;
            try
            {
                RecorderWindowSettings window = RecorderWindowSettings.instance;
                RecorderSettings settings = window.EffectiveSettings();
                if (settings.RecordMicrophone)
                {
                    s_asking = true;
                    try
                    {
                        await CameraRecorder.RequestMicrophonePermissionAsync(); // Start explains a refusal
                    }
                    finally
                    {
                        s_asking = false;
                    }
                    if (!EditorApplication.isPlaying) return;
                }

                Camera camera = EditorCameras.Resolve(window.CameraPath);
                if (window.CameraChoice == CameraChoice.One && camera == null)
                    throw new RecorderException(RecorderErrorCode.InvalidSettings, window.CameraPath.Length == 0
                        ? "There is no active camera to record."
                        : $"The camera '{window.CameraPath}' is not in the scene. Choose another one in the Recorder Window.");

                s_recorder?.Dispose();
                s_recorder = new CameraRecorder(settings);
                s_recorder.StateChanged += _ => Changed?.Invoke();
                s_recorder.Completed += path =>
                {
                    Debug.Log($"[CameraRecorder] Saved {path}");
                    Changed?.Invoke();
                };
                s_recorder.Failed += error => Report(error.Message);
                switch (window.CameraChoice)
                {
                    case CameraChoice.Several:
                        s_recorder.Start(EditorCameras.Resolve(window.CameraPaths));
                        break;
                    case CameraChoice.All:
                        s_recorder.StartAllCameras();
                        break;
                    default:
                        s_recorder.Start(camera);
                        break;
                }
            }
            catch (RecorderException e)
            {
                Debug.LogError($"[CameraRecorder] {e.Message}");
                Report(e.Message);
            }
        }

        static void Report(string error)
        {
            Error = error;
            Changed?.Invoke();
        }

        // Completed or Failed reports the result.
        public static void Stop()
        {
            if (IsActive) s_recorder.StopAsync();
        }

        public static void Pause()
        {
            if (State == RecorderState.Recording) s_recorder.Pause();
        }

        public static void Resume()
        {
            if (State == RecorderState.Paused) s_recorder.Resume();
        }
    }
}
