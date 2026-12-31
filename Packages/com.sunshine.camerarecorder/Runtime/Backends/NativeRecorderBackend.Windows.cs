#if UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SunShine.CameraRecorder
{
    /// <summary>Windows: Media Foundation with Direct3D 11, in Native/Windows.</summary>
    internal sealed partial class NativeRecorderBackend
    {
        const string Requirement = "Direct3D11 (Player Settings > Other Settings > Graphics APIs for Windows) on 64-bit Windows";
        static bool IsReady => NativeApi.SSCR_IsReady() != 0;
        public static bool IsSupported => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11 &&
                                          RuntimeInformation.ProcessArchitecture == Architecture.X64;

        public GraphicsFormat SourceFormat(bool linear) =>
            linear ? GraphicsFormat.B8G8R8A8_SRGB : GraphicsFormat.B8G8R8A8_UNorm;

        // The game decides with Application.runInBackground whether it keeps running, as on macOS.
        public void AppPaused(double elapsed) { }

        static partial void AdjustConfig(ref NativeApi.Config config)
        {
            if (config.RecordAudio != 0 || config.RecordMicrophone != 0) config.AudioBitrate = NearestAudioBitrate(config.AudioBitrate);
        }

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
    }
}
#endif
