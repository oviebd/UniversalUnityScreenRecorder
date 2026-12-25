#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN || ((UNITY_STANDALONE_OSX || UNITY_STANDALONE_WIN || UNITY_IOS || UNITY_ANDROID) && !UNITY_EDITOR)
using System;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SunShine.CameraRecorder
{
    /// <summary>
    /// Calls the native recorder, which has the same functions on every platform: AVAssetWriter in
    /// Native/Apple, MediaCodec in Native/Android, Media Foundation in Native/Windows.
    /// </summary>
    internal sealed class NativeRecorderBackend : IRecorderBackend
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

#if UNITY_ANDROID && !UNITY_EDITOR
        // Not a frame: makes the render thread free graphics objects of finished recordings.
        const int CollectEvent = 1000;

        [DllImport(Library)] static extern int SSCR_NeedsCollect();
        static readonly UnityEngine.Events.UnityAction s_collect = Collect;
        static IntPtr s_collectFunction;

        const string Requirement = "Vulkan or OpenGLES3";
        static bool IsVulkan => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan;
        static bool IsReady => SSCR_IsReady() == (IsVulkan ? 2 : 1);
        public static bool IsSupported => IsVulkan || SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES3;

        public GraphicsFormat SourceFormat(bool linear) =>
            linear ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm;

        // Android may end the app in the background, and an unfinished MP4 cannot be opened.
        public void AppPaused(double elapsed)
        {
            Debug.Log("[CameraRecorder] App entered the background. Finishing the recording.");
            Stop(elapsed);
        }

        // The GPU may need a few more frames before its memory can be freed.
        static void Collect()
        {
            if (SSCR_NeedsCollect() != 0) GL.IssuePluginEvent(s_collectFunction, CollectEvent);
            else Application.onBeforeRender -= s_collect;
        }
#elif UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
        const string Requirement = "Direct3D11 (Player Settings > Other Settings > Graphics APIs for Windows) on 64-bit Windows";
        static bool IsReady => SSCR_IsReady() != 0;
        public static bool IsSupported => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11 &&
                                          RuntimeInformation.ProcessArchitecture == Architecture.X64;

        public GraphicsFormat SourceFormat(bool linear) =>
            linear ? GraphicsFormat.B8G8R8A8_SRGB : GraphicsFormat.B8G8R8A8_UNorm;

        // The game decides with Application.runInBackground whether it keeps running, as on macOS.
        public void AppPaused(double elapsed) { }

        /// <summary>Windows' AAC encoder has only four bitrates.</summary>
        static int NearestAudioBitrate(int wanted)
        {
            int best = 96_000;
            foreach (int candidate in new[] { 128_000, 160_000, 192_000 })
                if (Math.Abs(candidate - wanted) < Math.Abs(best - wanted)) best = candidate;
            if (best != wanted)
                Debug.LogWarning($"[CameraRecorder] Windows cannot encode sound with {wanted} bit/s. Using {best}.");
            return best;
        }
#else
        const string Requirement = "Metal";
        static bool IsReady => SSCR_IsReady() != 0;
        public static bool IsSupported => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal;

        public GraphicsFormat SourceFormat(bool linear) =>
            linear ? GraphicsFormat.B8G8R8A8_SRGB : GraphicsFormat.B8G8R8A8_UNorm;

        // iOS finishes the file from its own notification. macOS keeps recording.
        public void AppPaused(double elapsed) { }
#endif

#if UNITY_IOS && !UNITY_EDITOR
        // iOS links plugins statically, so Unity cannot find the load function by itself.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register() => SSCR_RegisterPlugin();
#endif

        public void Start(in BackendConfig config, RenderTexture source)
        {
            if (!IsSupported)
                throw new RecorderException(RecorderErrorCode.NotSupported,
                    $"Recording needs {Requirement}, but the graphics API is {SystemInfo.graphicsDeviceType}.");
            if (!IsReady)
                throw new RecorderException(RecorderErrorCode.PluginNotLoaded,
                    "The native plugin did not receive Unity's graphics interface.");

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

#if UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
            if (config.RecordAudio) native.AudioBitrate = NearestAudioBitrate(config.AudioBitrate);
#endif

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
#if UNITY_ANDROID && !UNITY_EDITOR
            s_collectFunction = _renderEvent;
            Application.onBeforeRender -= s_collect;
            Application.onBeforeRender += s_collect;
            Collect();
#endif
        }

        static long ToNanoseconds(double seconds) => (long)(seconds * 1e9);
    }
}
#endif
