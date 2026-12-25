#if (UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)) || (UNITY_IOS && !UNITY_EDITOR)
using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace SunShine.CameraRecorder
{
    /// <summary>AVAssetWriter backend for macOS and iOS. The native side is Native/Apple.</summary>
    internal sealed class AppleRecorderBackend : IRecorderBackend
    {
#if UNITY_IOS && !UNITY_EDITOR
        const string Library = "__Internal";
#else
        const string Library = "SSCameraRecorder";
#endif

        const int FrameDropped = -1;
        const int FrameNotReady = -2;

        [StructLayout(LayoutKind.Sequential)]
        struct NativeConfig
        {
            public int Width;
            public int Height;
            public int FrameRate;
            public int VideoBitrate;
            public int RecordAudio;
            public int AudioBitrate;
            public int AudioSampleRate;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NativeStatus
        {
            public int State;
            public int ErrorCode;
            public long FramesWritten;
            public long FramesDropped;
            public long AudioFramesWritten;
            public long AudioFramesLost;
            public long AudioFramesSilent;
        }

        [DllImport(Library)] static extern void SSCR_RegisterPlugin();
        [DllImport(Library)] static extern int SSCR_IsReady();
        [DllImport(Library)] static extern int SSCR_Create(ref NativeConfig config, byte[] pathUtf8, IntPtr texture, out int errorCode);
        [DllImport(Library)] static extern int SSCR_BeginFrame(int session, long timestampNs);
        [DllImport(Library)] static extern void SSCR_AbortFrame(int slot);
        [DllImport(Library)] static extern void SSCR_SetClock(int session, long elapsedNs, int running);
        [DllImport(Library)] static extern int SSCR_GetAudioSink(int session);
        [DllImport(Library)] static extern void SSCR_WriteAudio(int sink, float[] samples, int frames, int channels, int sampleRate);
        [DllImport(Library)] static extern void SSCR_Stop(int session, long endTimestampNs);
        [DllImport(Library)] static extern void SSCR_Release(int session);
        [DllImport(Library)] static extern void SSCR_GetStatus(int session, out NativeStatus status);
        [DllImport(Library)] static extern int SSCR_GetErrorMessage(int session, byte[] buffer, int capacity);
        [DllImport(Library)] static extern IntPtr SSCR_GetRenderEventFunc();

        int _session;
        int _slot = -1;
        volatile int _audioSink;
        IntPtr _renderEvent;

        public static bool IsSupported => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal;

#if UNITY_IOS && !UNITY_EDITOR
        // iOS links plugins statically, so Unity cannot find the load function by itself.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register() => SSCR_RegisterPlugin();
#endif

        public void Start(in BackendConfig config, RenderTexture source)
        {
            if (!IsSupported)
                throw new RecorderException(RecorderErrorCode.NotSupported,
                    $"Recording needs Metal, but the graphics API is {SystemInfo.graphicsDeviceType}.");
            if (SSCR_IsReady() == 0)
                throw new RecorderException(RecorderErrorCode.PluginNotLoaded,
                    "The native plugin did not receive Unity's Metal interface.");

            var native = new NativeConfig
            {
                Width = config.Width,
                Height = config.Height,
                FrameRate = config.FrameRate,
                VideoBitrate = config.VideoBitrate,
                RecordAudio = config.RecordAudio ? 1 : 0,
                AudioBitrate = config.AudioBitrate,
                AudioSampleRate = config.AudioSampleRate
            };

            // Can sync with the render thread, so it is called once per recording.
            IntPtr texture = source.GetNativeTexturePtr();
            _renderEvent = SSCR_GetRenderEventFunc();
            _session = SSCR_Create(ref native, Encoding.UTF8.GetBytes(config.OutputPath + "\0"), texture, out int error);
            if (_session == 0)
                throw new RecorderException((RecorderErrorCode)error,
                    "The native recorder rejected the settings or the source texture.");
            _audioSink = SSCR_GetAudioSink(_session);
        }

        public FrameRequest TryBeginFrame(double timestamp)
        {
            int slot = SSCR_BeginFrame(_session, ToNanoseconds(timestamp));
            if (slot >= 0)
            {
                _slot = slot;
                return FrameRequest.Accepted;
            }
            if (slot == FrameDropped) return FrameRequest.Dropped;
            return slot == FrameNotReady ? FrameRequest.NotReady : FrameRequest.Closed;
        }

        public void EndFrame(CommandBuffer commands)
        {
            commands.IssuePluginEvent(_renderEvent, _slot);
            _slot = -1;
        }

        public void AbortFrame()
        {
            if (_slot < 0) return;
            SSCR_AbortFrame(_slot);
            _slot = -1;
        }

        public void SetClock(double elapsed, bool running) =>
            SSCR_SetClock(_session, ToNanoseconds(elapsed), running ? 1 : 0);

        // The native side ignores a handle that was released in the meantime.
        public void WriteAudio(float[] samples, int channels, int sampleRate) =>
            SSCR_WriteAudio(_audioSink, samples, samples.Length / channels, channels, sampleRate);

        public void Stop(double endTimestamp) => SSCR_Stop(_session, ToNanoseconds(endTimestamp));

        public BackendStatus GetStatus()
        {
            SSCR_GetStatus(_session, out NativeStatus native);
            return new BackendStatus
            {
                State = (BackendState)native.State,
                ErrorCode = (RecorderErrorCode)native.ErrorCode,
                FramesWritten = native.FramesWritten,
                FramesDropped = native.FramesDropped,
                AudioFramesWritten = native.AudioFramesWritten,
                AudioFramesLost = native.AudioFramesLost,
                AudioFramesSilent = native.AudioFramesSilent
            };
        }

        public string GetErrorMessage()
        {
            var buffer = new byte[1024];
            int length = SSCR_GetErrorMessage(_session, buffer, buffer.Length);
            return Encoding.UTF8.GetString(buffer, 0, length);
        }

        /// <summary>Cancels an unfinished recording and deletes its partial file.</summary>
        public void Dispose()
        {
            AbortFrame();
            _audioSink = 0;
            if (_session == 0) return;
            SSCR_Release(_session);
            _session = 0;
        }

        static long ToNanoseconds(double seconds) => (long)(seconds * 1e9);
    }
}
#endif
