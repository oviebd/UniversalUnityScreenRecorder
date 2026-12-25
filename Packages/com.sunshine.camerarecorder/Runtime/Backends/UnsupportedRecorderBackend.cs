using UnityEngine;
using UnityEngine.Rendering;

namespace SunShine.CameraRecorder
{
    internal sealed class UnsupportedRecorderBackend : IRecorderBackend
    {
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
        public BackendStatus GetStatus() => default;
        public string GetErrorMessage() => string.Empty;
        public void Dispose() { }
    }
}
