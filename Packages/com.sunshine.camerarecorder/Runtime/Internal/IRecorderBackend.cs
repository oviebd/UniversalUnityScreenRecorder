using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace SunShine.CameraRecorder
{
    internal enum BackendState
    {
        None = 0,
        Starting = 1,
        Recording = 2,
        Finishing = 3,
        Completed = 4,
        Failed = 5,
        Cancelled = 6
    }

    internal enum FrameRequest
    {
        Accepted,
        /// <summary>The encoder is still opening. Not counted as a drop.</summary>
        NotReady,
        /// <summary>The encoder is behind. The backend counted the drop.</summary>
        Dropped,
        Closed
    }

    internal struct BackendStatus
    {
        public BackendState State;
        public RecorderErrorCode ErrorCode;
        public long FramesWritten;
        public long FramesDropped;
    }

    internal struct BackendConfig
    {
        public int Width;
        public int Height;
        public int FrameRate;
        public int VideoBitrate;
        public string OutputPath;
    }

    /// <summary>
    /// One platform encoder. Every member is called on the main thread and none may block.
    /// A backend instance handles a single recording.
    /// </summary>
    internal interface IRecorderBackend : IDisposable
    {
        /// <param name="source">8-bit BGRA texture that is upright in memory (row 0 on top).</param>
        void Start(in BackendConfig config, RenderTexture source);

        /// <summary>Reserves room for one frame before any rendering is spent on it.</summary>
        FrameRequest TryBeginFrame(double timestamp);

        /// <summary>Adds the copy of the reserved frame to a command buffer.</summary>
        void EndFrame(CommandBuffer commands);

        /// <summary>Gives a reserved frame back, for example when rendering threw.</summary>
        void AbortFrame();

        void Stop(double endTimestamp);

        BackendStatus GetStatus();

        string GetErrorMessage();
    }
}
