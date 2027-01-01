using System;
using SunShine.CameraRecorder.UI;
using UnityEngine;
using UnityEngine.UI;

namespace SunShine.CameraRecorder.Demo
{
    /// <summary>
    /// The Start, Pause, Resume and Stop buttons. This is the script to read first: it is
    /// everything a game needs to record.
    /// </summary>
    public sealed class DemoControls : MonoBehaviour
    {
        [SerializeField] Camera _camera;
        [SerializeField] DemoSettings _settings;
        [SerializeField] DemoInfo _info;
        [SerializeField] RecordingGallery _gallery;
        [SerializeField] Button _start;
        [SerializeField] Button _pause;
        [SerializeField] Button _resume;
        [SerializeField] Button _stop;

        CameraRecorder _recorder;

        void Start()
        {
            Application.targetFrameRate = 60; // phones run at 30 otherwise, and VeryHigh records 60
            ShowState(RecorderState.Idle);
        }

        // Cancels a recording that is still running.
        void OnDestroy() => _recorder?.Dispose();

        public async void StartRecording()
        {
            _info.ClearResult();
            try
            {
                RecorderSettings settings = _settings.Read();
                if (settings.RecordMicrophone)
                {
                    _start.interactable = false;
                    await CameraRecorder.RequestMicrophonePermissionAsync(); // Start explains a refusal
                    if (this == null) return; // another scene was loaded meanwhile
                    _start.interactable = true;
                }
                _recorder?.Dispose();
                _recorder = new CameraRecorder(settings);
                _recorder.StateChanged += ShowState;
                _recorder.Completed += _info.ShowRecording;
                _recorder.Failed += _info.ShowError;
                _info.Watch(_recorder);
                if (_settings.AllCameras) _recorder.StartAllCameras();
                else _recorder.Start(_camera); // or a list: _recorder.Start(new[] { _camera, minimap })
            }
            catch (Exception e) // for example a file name that is not valid
            {
                _info.ShowError(e);
            }
        }

        public void PauseRecording() => _recorder.Pause();

        public void ResumeRecording() => _recorder.Resume();

        // Completed reports the file. A script can also use: string path = await _recorder.StopAsync();
        public void StopRecording() => _recorder.StopAsync();

        public void OpenGallery()
        {
            _gallery.FolderName = _settings.FolderName;
            _gallery.Open();
        }

        void ShowState(RecorderState state)
        {
            bool active = state == RecorderState.Recording || state == RecorderState.Paused;
            bool busy = active || state == RecorderState.Stopping;
            _start.interactable = !busy;
            _pause.interactable = state == RecorderState.Recording;
            _resume.interactable = state == RecorderState.Paused;
            _stop.interactable = active;
            _settings.SetLocked(busy);
        }
    }
}
