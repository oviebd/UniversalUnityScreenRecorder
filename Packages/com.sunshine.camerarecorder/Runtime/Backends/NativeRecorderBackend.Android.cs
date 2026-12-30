#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace SunShine.CameraRecorder
{
    /// <summary>Android: MediaCodec with Vulkan or OpenGL ES, in Native/Android.</summary>
    internal sealed partial class NativeRecorderBackend
    {
        // Not a frame: makes the render thread free graphics objects of finished recordings.
        const int CollectEvent = 1000;

        static readonly UnityAction s_collect = Collect;
        static IntPtr s_collectFunction;

        const string Requirement = "Vulkan or OpenGLES3";
        static bool IsVulkan => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan;
        static bool IsReady => NativeApi.SSCR_IsReady() == (IsVulkan ? 2 : 1);
        public static bool IsSupported => IsVulkan || SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES3;

        public GraphicsFormat SourceFormat(bool linear) =>
            linear ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm;

        // Android may end the app in the background, and an unfinished MP4 cannot be opened.
        public void AppPaused(double elapsed)
        {
            Debug.Log("[CameraRecorder] App entered the background. Finishing the recording.");
            Stop(elapsed);
        }

        // Loads the plugin through Java, which gives it access to permissions, encoders and the gallery.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Register()
        {
            try { using var helper = new AndroidJavaClass("com.sunshine.camerarecorder.SSCRAndroid"); }
            catch (AndroidJavaException e) { Debug.LogException(e); }
        }

        partial void OnReleased()
        {
            s_collectFunction = _renderEvent;
            Application.onBeforeRender -= s_collect;
            Application.onBeforeRender += s_collect;
            Collect();
        }

        // The GPU may need a few more frames before its memory can be freed.
        static void Collect()
        {
            if (NativeApi.SSCR_NeedsCollect() != 0) GL.IssuePluginEvent(s_collectFunction, CollectEvent);
            else Application.onBeforeRender -= s_collect;
        }
    }
}
#endif
