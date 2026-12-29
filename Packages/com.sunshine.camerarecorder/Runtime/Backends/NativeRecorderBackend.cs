#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN || ((UNITY_STANDALONE_OSX || UNITY_STANDALONE_WIN || UNITY_IOS || UNITY_ANDROID) && !UNITY_EDITOR)
using System;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

namespace SunShine.CameraRecorder
{
    /// <summary>
    /// Calls the native recorder through NativeApi. This file is the same for every platform. What
    /// differs is in NativeRecorderBackend.Apple.cs, .Android.cs and .Windows.cs: Requirement,
    /// IsReady, IsSupported, SourceFormat and AppPaused, and the two optional methods below.
    /// </summary>
    internal sealed partial class NativeRecorderBackend : IRecorderBackend
    {
        int _session;
        int _slot = -1;
        volatile int _audioSink;
        IntPtr _renderEvent;
        int _save;

        /// <summary>Changes values that the platform's encoders do not accept.</summary>
        static partial void AdjustConfig(ref NativeApi.Config config);

        /// <summary>Called after the native recording was released.</summary>
        partial void OnReleased();

        public RecorderCapabilities Capabilities => (RecorderCapabilities)NativeApi.SSCR_GetCapabilities();

        public BackendPermission MicrophonePermission => (BackendPermission)NativeApi.SSCR_GetMicrophonePermission();

        public void RequestMicrophonePermission() => NativeApi.SSCR_RequestMicrophonePermission();

        public void Start(in BackendConfig config, RenderTexture source)
        {
            if (!IsSupported)
                throw new RecorderException(RecorderErrorCode.NotSupported,
                    $"Recording needs {Requirement}, but the graphics API is {SystemInfo.graphicsDeviceType}.");
            NativeApi.RequireMatchingPlugin();
            if (!IsReady)
                throw new RecorderException(RecorderErrorCode.PluginNotLoaded,
                    "The native plugin did not receive Unity's graphics interface.");

            var native = new NativeApi.Config
            {
                Width = config.Width,
                Height = config.Height,
                FrameRate = config.FrameRate,
                VideoBitrate = config.VideoBitrate,
                VideoCodec = (int)config.VideoCodec,
                RecordAudio = config.RecordAudio ? 1 : 0,
                RecordMicrophone = config.RecordMicrophone ? 1 : 0,
                AudioBitrate = config.AudioBitrate,
                AudioSampleRate = config.AudioSampleRate,
                GameVolume = config.GameVolume,
                MicrophoneVolume = config.MicrophoneVolume
            };

            AdjustConfig(ref native);

            // Can sync with the render thread, so it is called once per recording.
            IntPtr texture = source.GetNativeTexturePtr();
            _renderEvent = NativeApi.SSCR_GetRenderEventFunc();
            _session = NativeApi.SSCR_Create(ref native, ToUtf8(config.OutputPath), texture, out int error);
            if (_session == 0)
                throw new RecorderException((RecorderErrorCode)error,
                    "The native recorder rejected the settings or the source texture.");
            _audioSink = NativeApi.SSCR_GetAudioSink(_session);
        }

        public FrameRequest TryBeginFrame(double timestamp)
        {
            int slot = NativeApi.SSCR_BeginFrame(_session, ToNanoseconds(timestamp));
            if (slot >= 0)
            {
                _slot = slot;
                return FrameRequest.Accepted;
            }
            if (slot == NativeApi.FrameDropped) return FrameRequest.Dropped;
            return slot == NativeApi.FrameNotReady ? FrameRequest.NotReady : FrameRequest.Closed;
        }

        public void EndFrame(CommandBuffer commands)
        {
            commands.IssuePluginEvent(_renderEvent, _slot);
            _slot = -1;
        }

        public void AbortFrame()
        {
            if (_slot < 0) return;
            NativeApi.SSCR_AbortFrame(_slot);
            _slot = -1;
        }

        public void SetClock(double elapsed, bool running) =>
            NativeApi.SSCR_SetClock(_session, ToNanoseconds(elapsed), running ? 1 : 0);

        // The native side ignores a handle that was released in the meantime.
        public void WriteAudio(float[] samples, int channels, int sampleRate) =>
            NativeApi.SSCR_WriteAudio(_audioSink, samples, samples.Length / channels, channels, sampleRate);

        public void Stop(double endTimestamp) => NativeApi.SSCR_Stop(_session, ToNanoseconds(endTimestamp));

        public BackendStatus GetStatus()
        {
            NativeApi.SSCR_GetStatus(_session, out NativeApi.Status native);
            return new BackendStatus
            {
                State = (BackendState)native.State,
                ErrorCode = (RecorderErrorCode)native.ErrorCode,
                VideoCodec = (RecorderCodec)native.VideoCodec,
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
            int length = NativeApi.SSCR_GetErrorMessage(_session, buffer, buffer.Length);
            return Encoding.UTF8.GetString(buffer, 0, length);
        }

        public void SaveToGallery(string path, string folder) =>
            _save = NativeApi.SSCR_SaveToGallery(ToUtf8(path), ToUtf8(folder));

        public bool TryGetSaveResult(out string galleryPath, out RecorderException error)
        {
            galleryPath = null;
            error = null;
            var buffer = new byte[4096];
            int length = NativeApi.SSCR_GetSaveResult(_save, out int code, buffer, buffer.Length);
            if (length < 0) return false;
            string text = Encoding.UTF8.GetString(buffer, 0, length);
            if (code == 0) galleryPath = text;
            else error = new RecorderException((RecorderErrorCode)code, text);
            return true;
        }

        /// <summary>Cancels an unfinished recording and deletes its partial file.</summary>
        public void Dispose()
        {
            AbortFrame();
            _audioSink = 0;
            if (_session == 0) return;
            NativeApi.SSCR_Release(_session);
            _session = 0;
            OnReleased();
        }

        static byte[] ToUtf8(string text) => Encoding.UTF8.GetBytes(text + "\0");

        static long ToNanoseconds(double seconds) => (long)(seconds * 1e9);
    }
}
#endif
