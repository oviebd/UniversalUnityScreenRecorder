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
