namespace SunShine.CameraRecorder
{
    internal static class RecorderBackendFactory
    {
        public static bool IsSupported
        {
            get
            {
#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN || ((UNITY_STANDALONE_OSX || UNITY_STANDALONE_WIN || UNITY_IOS || UNITY_ANDROID) && !UNITY_EDITOR)
                return NativeRecorderBackend.IsSupported;
#else
                return false;
#endif
            }
        }

        /// <summary>None when recording is not supported or the native plugin does not load.</summary>
        public static RecorderCapabilities Capabilities
        {
            get
            {
                if (!IsSupported) return RecorderCapabilities.None;
#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN || ((UNITY_STANDALONE_OSX || UNITY_STANDALONE_WIN || UNITY_IOS || UNITY_ANDROID) && !UNITY_EDITOR)
                try
                {
                    NativeApi.RequireMatchingPlugin();
                }
                catch (RecorderException) // Start reports it
                {
                    return RecorderCapabilities.None;
                }
#endif
                return Create().Capabilities;
            }
        }

        public static IRecorderBackend Create()
        {
#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN || ((UNITY_STANDALONE_OSX || UNITY_STANDALONE_WIN || UNITY_IOS || UNITY_ANDROID) && !UNITY_EDITOR)
            return new NativeRecorderBackend();
#else
            return new UnsupportedRecorderBackend();
#endif
        }
    }
}
