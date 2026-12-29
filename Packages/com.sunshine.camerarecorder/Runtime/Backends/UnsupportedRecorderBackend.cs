using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SunShine.CameraRecorder
{
    internal sealed class UnsupportedRecorderBackend : IRecorderBackend
    {
        public RecorderCapabilities Capabilities => RecorderCapabilities.None;
        public BackendPermission MicrophonePermission => BackendPermission.Denied;
        public void RequestMicrophonePermission() { }

        public GraphicsFormat SourceFormat(bool linear) =>
            linear ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm;

        public void Start(in BackendConfig config, RenderTexture source)
        {
            throw new RecorderException(RecorderErrorCode.NotSupported,
                $"Recording is not supported on {Application.platform} yet.");
        }

        public FrameRequest TryBeginFrame(double timestamp) => FrameRequest.Closed;
        public void EndFrame(CommandBuffer commands) { }
        public void AbortFrame() { }
        public void SetClock(double elapsed, bool running) { }
        public void WriteAudio(float[] samples, int channels, int sampleRate) { }
        public void Stop(double endTimestamp) { }
        public void AppPaused(double elapsed) { }
        public BackendStatus GetStatus() => default;
        public string GetErrorMessage() => string.Empty;
        public void SaveToGallery(string path, string folder) { }

        public bool TryGetSaveResult(out string galleryPath, out RecorderException error)
        {
            galleryPath = null;
            error = new RecorderException(RecorderErrorCode.NotSupported, "There is no gallery.");
            return true;
        }

        public void Dispose() { }
    }
}
