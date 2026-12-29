using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SunShine.CameraRecorder
{
    /// <summary>Same values as SSCRState in SSCRApi.h.</summary>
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

    /// <summary>Same values as SSCRPermission in SSCRApi.h.</summary>
    internal enum BackendPermission
    {
        NotAsked = 0,
        Granted = 1,
        Denied = 2,
        /// <summary>The app lacks the text or the entry that the system requires.</summary>
        NotDeclared = 3
    }

    internal struct BackendStatus
    {
        public BackendState State;
        public RecorderErrorCode ErrorCode;
        /// <summary>The codec that the file really has.</summary>
        public RecorderCodec VideoCodec;
        public long FramesWritten;
        public long FramesDropped;
        public long AudioFramesWritten;
        public long AudioFramesLost;
        /// <summary>Silence written because no sound arrived.</summary>
        public long AudioFramesSilent;
    }

    internal struct BackendConfig
    {
        public int Width;
        public int Height;
        public int FrameRate;
        /// <summary>Of H.264. The backend uses less for HEVC.</summary>
        public int VideoBitrate;
        public RecorderCodec VideoCodec;
        /// <summary>The game's sound.</summary>
        public bool RecordAudio;
        public bool RecordMicrophone;
        public int AudioBitrate;
        public int AudioSampleRate;
        /// <summary>1 leaves the sound as it is.</summary>
        public float GameVolume;
        public float MicrophoneVolume;
        public string OutputPath;
    }

    /// <summary>
    /// One platform encoder. Every member except WriteAudio is called on the main thread, and none
    /// may block.
    /// A backend instance handles a single recording.
    /// </summary>
    internal interface IRecorderBackend : IDisposable
    {
        /// <summary>Valid before Start.</summary>
        RecorderCapabilities Capabilities { get; }

        /// <summary>Valid before Start, where Capabilities has Microphone.</summary>
        BackendPermission MicrophonePermission { get; }

        /// <summary>Asks the user if that has not happened yet. Does not wait for the answer.</summary>
        void RequestMicrophonePermission();

        /// <summary>Format of the texture passed to Start. Valid before Start.</summary>
        GraphicsFormat SourceFormat(bool linear);

        /// <param name="source">SourceFormat texture that is upright in memory (row 0 on top).</param>
        void Start(in BackendConfig config, RenderTexture source);

        /// <summary>Reserves room for one frame before any rendering is spent on it.</summary>
        FrameRequest TryBeginFrame(double timestamp);

        /// <summary>Adds the copy of the reserved frame to a command buffer.</summary>
        void EndFrame(CommandBuffer commands);

        /// <summary>Gives a reserved frame back, for example when rendering threw.</summary>
        void AbortFrame();

        /// <summary>Tells the audio side that recorded time is at this value and runs or stands still.</summary>
        void SetClock(double elapsed, bool running);

        /// <summary>Audio thread. Must not lock or allocate. May still be called after Dispose.</summary>
        void WriteAudio(float[] samples, int channels, int sampleRate);

        void Stop(double endTimestamp);

        /// <summary>The app went to the background. A backend that cannot continue there finishes the file.</summary>
        void AppPaused(double elapsed);

        BackendStatus GetStatus();

        string GetErrorMessage();

        /// <summary>
        /// Copies the completed file to the gallery in the background. Only where Capabilities has
        /// SaveToGallery. The copy goes on after Dispose.
        /// </summary>
        void SaveToGallery(string path, string folder);

        /// <summary>False while the copy runs. Exactly one of the results is not null after that.</summary>
        bool TryGetSaveResult(out string galleryPath, out RecorderException error);
    }
}
