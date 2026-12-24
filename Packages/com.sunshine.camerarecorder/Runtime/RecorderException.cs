using System;

namespace SunShine.CameraRecorder
{
    /// <summary>Values are shared with Native/Apple/SSCRRecorder.h. Keep both in sync.</summary>
    public enum RecorderErrorCode
    {
        Unknown = 1,
        NotSupported = 2,
        InvalidSettings = 3,
        AlreadyRecording = 4,
        NotRecording = 5,
        NoFrames = 6,
        OutputFileExists = 7,
        OutputPathInvalid = 8,
        PluginNotLoaded = 9,
        UnsupportedTexture = 10,
        EncoderSetupFailed = 11,
        EncodingFailed = 12,
        Disposed = 13
    }

    public sealed class RecorderException : Exception
    {
        public RecorderErrorCode Code { get; }

        public RecorderException(RecorderErrorCode code, string message)
            : base($"[{code}] {message}")
        {
            Code = code;
        }
    }
}
