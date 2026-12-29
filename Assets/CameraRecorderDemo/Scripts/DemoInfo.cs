using System;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

namespace SunShine.CameraRecorder.Demo
{
    /// <summary>Shows the progress of the recording, and then its file or its error.</summary>
    public sealed class DemoInfo : MonoBehaviour
    {
        [SerializeField] Text _progress;
        [SerializeField] Text _result;

        CameraRecorder _recorder;

        public void Watch(CameraRecorder recorder) => _recorder = recorder;

        public void ClearResult() => _result.text = "";

        public void ShowFile(string path)
        {
            double megabytes = new FileInfo(path).Length / 1e6;
            _result.text = $"File ({megabytes:0.00} MB): {path}";
        }

        /// <summary>The file of the watched recorder, and its copy in the gallery.</summary>
        public void ShowRecording(string path)
        {
            ShowFile(path);
            if (_recorder.GalleryPath != null) _result.text += $"\nCopy: {_recorder.GalleryPath}";
            if (_recorder.GalleryError != null) _result.text += $"\nNo copy: {_recorder.GalleryError.Message}";
        }

        public void ShowError(Exception error) => ShowReason(error.Message);

        public void ShowReason(string reason) => _result.text = $"Error: {reason}";

        void Start()
        {
            if (!CameraRecorder.IsSupported)
                _result.text = $"This device cannot record with {SystemInfo.graphicsDeviceType}.";
        }

        void Update()
        {
            _progress.text = _recorder == null
                ? "State: Idle"
                : $"State: {_recorder.State}\n" +
                  $"Time: {_recorder.ElapsedSeconds:0.0} s\n" +
                  $"Codec: {_recorder.ActualCodec}, frames: {_recorder.CapturedFrames}, dropped: {_recorder.DroppedFrames}";
        }
    }
}
