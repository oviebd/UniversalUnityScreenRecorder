namespace SunShine.CameraRecorder
{
    internal static class RecorderBackendFactory
    {
        public static bool IsSupported
        {
            get
            {
#if (UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)) || (UNITY_IOS && !UNITY_EDITOR)
                return AppleRecorderBackend.IsSupported;
#else
                return false;
#endif
            }
        }

        public static IRecorderBackend Create()
        {
#if (UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)) || (UNITY_IOS && !UNITY_EDITOR)
            return new AppleRecorderBackend();
#else
            return new UnsupportedRecorderBackend();
#endif
        }
    }
}
