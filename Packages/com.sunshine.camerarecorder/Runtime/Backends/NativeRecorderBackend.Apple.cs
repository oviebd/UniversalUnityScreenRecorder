#if UNITY_EDITOR_OSX || ((UNITY_STANDALONE_OSX || UNITY_IOS) && !UNITY_EDITOR)
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SunShine.CameraRecorder
{
    /// <summary>iOS and macOS: AVAssetWriter with Metal, in Native/Apple.</summary>
    internal sealed partial class NativeRecorderBackend
    {
        const string Requirement = "Metal";
        static bool IsReady => NativeApi.SSCR_IsReady() != 0;
        public static bool IsSupported => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal;

        public GraphicsFormat SourceFormat(bool linear) =>
            linear ? GraphicsFormat.B8G8R8A8_SRGB : GraphicsFormat.B8G8R8A8_UNorm;

        // iOS finishes the file from its own notification. macOS keeps recording.
        public void AppPaused(double elapsed) { }

#if UNITY_IOS && !UNITY_EDITOR
        // iOS links plugins statically, so Unity cannot find the load function by itself.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register() => NativeApi.SSCR_RegisterPlugin();
#endif
    }
}
#endif
