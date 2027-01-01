using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace SunShine.CameraRecorder
{
    /// <summary>
    /// Records a camera without code: set it up in the Inspector and call its methods from buttons
    /// or other UnityEvents. Scripts that need more control can use CameraRecorder directly.
    /// </summary>
    [AddComponentMenu("Camera Recorder/Camera Recorder")]
    [DisallowMultipleComponent]
    public sealed class CameraRecorderBehaviour : MonoBehaviour
    {
        [Serializable] public sealed class StateEvent : UnityEvent<RecorderState> { }
        [Serializable] public sealed class TextEvent : UnityEvent<string> { }

        /// <summary>One records Camera, Several records Cameras, and All what is on the screen.</summary>
        public CameraChoice CameraChoice = CameraChoice.One;

        /// <summary>The camera to record. When empty, the main camera at the start of the recording.</summary>
        public Camera Camera;

        /// <summary>The cameras to record when CameraChoice is Several. See CameraRecorder.Start.</summary>
        public List<Camera> Cameras = new List<Camera>();

        /// <summary>
        /// Takes the frame rate and bitrates from Quality. Settings.Width and Settings.Height are then
        /// the full size of the preset.
        /// </summary>
        public bool UsePreset = true;

        public RecorderQuality Quality = RecorderQuality.High;

        /// <summary>Read at the start of each recording.</summary>
        public RecorderSettings Settings = new RecorderSettings { RecordAudio = true };

        public StateEvent OnStateChanged = new StateEvent();

        /// <summary>The file is finished. Passes its full path.</summary>
        public TextEvent OnCompleted = new TextEvent();

        /// <summary>The recording did not start or failed, and there is no file. Passes the reason.</summary>
        public TextEvent OnFailed = new TextEvent();

        CameraRecorder _recorder;
        bool _asking;

        public RecorderState State => _recorder?.State ?? RecorderState.Idle;

        /// <summary>Recorded time of the current or last file in seconds, without pauses.</summary>
        public double ElapsedSeconds => _recorder?.ElapsedSeconds ?? 0;

        /// <summary>For the Inspector. Null before the first recording.</summary>
        internal CameraRecorder Recorder => _recorder;

        bool IsActive => State == RecorderState.Recording || State == RecorderState.Paused;

        /// <summary>
        /// Does nothing while a recording runs. Problems are logged and passed to OnFailed. When the
        /// microphone is on and the user has not answered yet, the recording starts after the answer.
        /// </summary>
        public void StartRecording()
        {
            if (_asking || IsActive || State == RecorderState.Stopping) return;
            if (Settings.RecordMicrophone) AskThenBegin();
            else Begin();
        }

        async void AskThenBegin()
        {
            _asking = true;
            try
            {
                await CameraRecorder.RequestMicrophonePermissionAsync(); // Begin reports a refusal
            }
            finally
            {
                _asking = false;
            }
            if (this != null) Begin();
        }

        void Begin()
        {
            try
            {
                Camera camera = Camera != null ? Camera : Camera.main;
                if (CameraChoice == CameraChoice.One && camera == null)
                    throw new RecorderException(RecorderErrorCode.InvalidSettings,
                        "There is no camera to record. Set Camera, or tag a camera as MainCamera.");

                _recorder?.Dispose();
                _recorder = new CameraRecorder(EffectiveSettings());
                _recorder.StateChanged += OnStateChanged.Invoke;
                _recorder.Completed += OnCompleted.Invoke;
                _recorder.Failed += error => OnFailed.Invoke(error.Message);
                switch (CameraChoice)
                {
                    case CameraChoice.Several:
                        _recorder.Start(Cameras);
                        break;
                    case CameraChoice.All:
                        _recorder.StartAllCameras();
                        break;
                    default:
                        _recorder.Start(camera);
                        break;
                }
            }
            catch (RecorderException e)
            {
                Debug.LogError($"[CameraRecorder] {e.Message}", this);
                OnFailed.Invoke(e.Message);
            }
        }

        /// <summary>Does nothing unless a recording runs.</summary>
        public void PauseRecording()
        {
            if (State == RecorderState.Recording) _recorder.Pause();
        }

        /// <summary>Does nothing unless the recording is paused.</summary>
        public void ResumeRecording()
        {
            if (State == RecorderState.Paused) _recorder.Resume();
        }

        /// <summary>Finishes the file. OnCompleted reports it. Does nothing without a recording.</summary>
        public void StopRecording()
        {
            if (IsActive) _recorder.StopAsync();
        }

        /// <summary>The settings after the preset was applied.</summary>
        internal RecorderSettings EffectiveSettings() => UsePreset ? Settings.WithQuality(Quality) : Settings.Clone();

        // Keeps the file when another scene is loaded: the recorder finishes it on its own.
        void OnDestroy() => StopRecording();
    }
}
