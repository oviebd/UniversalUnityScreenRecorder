#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN || ((UNITY_STANDALONE_OSX || UNITY_STANDALONE_WIN || UNITY_IOS || UNITY_ANDROID) && !UNITY_EDITOR)
using System;
using System.Runtime.InteropServices;

namespace SunShine.CameraRecorder
{
    /// <summary>
    /// The functions of the native plugin, which are the same on every platform. They are described
    /// in Native/Shared/SSCRApi.h. Change both together and raise Version.
    /// </summary>
    internal static class NativeApi
    {
        public const int Version = 3;

        // Answers of SSCR_BeginFrame that are not a slot.
        public const int FrameDropped = -1;
        public const int FrameNotReady = -2;

#if UNITY_IOS && !UNITY_EDITOR
        const string Library = "__Internal";
#else
        const string Library = "SSCameraRecorder";
#endif

        [StructLayout(LayoutKind.Sequential)]
        public struct Config
        {
            public int Width;
            public int Height;
            public int FrameRate;
            public int VideoBitrate;
            public int VideoCodec;
            public int RecordAudio;
            public int RecordMicrophone;
            public int AudioBitrate;
            public int AudioSampleRate;
            public float GameVolume;
            public float MicrophoneVolume;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Status
        {
            public int State;
            public int ErrorCode;
            public int VideoCodec;
            public long FramesWritten;
            public long FramesDropped;
            public long AudioFramesWritten;
            public long AudioFramesLost;
            public long AudioFramesSilent;
        }

        [DllImport(Library)] public static extern int SSCR_GetApiVersion();
        [DllImport(Library)] public static extern void SSCR_RegisterPlugin();
        [DllImport(Library)] public static extern int SSCR_IsReady();
        [DllImport(Library)] public static extern int SSCR_GetCapabilities();
        [DllImport(Library)] public static extern int SSCR_GetMicrophonePermission();
        [DllImport(Library)] public static extern void SSCR_RequestMicrophonePermission();
        [DllImport(Library)] public static extern int SSCR_Create(ref Config config, byte[] pathUtf8, IntPtr texture, out int errorCode);
        [DllImport(Library)] public static extern int SSCR_BeginFrame(int session, long timestampNs);
        [DllImport(Library)] public static extern void SSCR_AbortFrame(int slot);
        [DllImport(Library)] public static extern void SSCR_SetClock(int session, long elapsedNs, int running);
        [DllImport(Library)] public static extern int SSCR_GetAudioSink(int session);
        [DllImport(Library)] public static extern void SSCR_WriteAudio(int sink, float[] samples, int frames, int channels, int sampleRate);
        [DllImport(Library)] public static extern void SSCR_Stop(int session, long endTimestampNs);
        [DllImport(Library)] public static extern void SSCR_Release(int session);
        [DllImport(Library)] public static extern int SSCR_NeedsCollect();
        [DllImport(Library)] public static extern void SSCR_GetStatus(int session, out Status status);
        [DllImport(Library)] public static extern int SSCR_GetErrorMessage(int session, byte[] buffer, int capacity);
        [DllImport(Library)] public static extern int SSCR_SaveToGallery(byte[] pathUtf8, byte[] folderUtf8);
        [DllImport(Library)] public static extern int SSCR_GetSaveResult(int save, out int errorCode, byte[] textUtf8, int capacity);
        [DllImport(Library)] public static extern IntPtr SSCR_GetRenderEventFunc();

        /// <summary>
        /// Throws when the native plugin is missing or does not belong to this C# code. Without this
        /// check, a different struct layout could crash the game.
        /// </summary>
        public static void RequireMatchingPlugin()
        {
            int found;
            try
            {
                found = SSCR_GetApiVersion();
            }
            catch (DllNotFoundException e)
            {
                throw new RecorderException(RecorderErrorCode.PluginNotLoaded, $"The native plugin was not found: {e.Message}");
            }
            catch (EntryPointNotFoundException)
            {
                found = 0; // older than the version number
            }
            if (found != Version)
                throw new RecorderException(RecorderErrorCode.PluginNotLoaded,
                    $"The native plugin has version {found}, but this package needs {Version}. " +
                    "Restart the Unity editor after updating the package.");
        }
    }
}
#endif
