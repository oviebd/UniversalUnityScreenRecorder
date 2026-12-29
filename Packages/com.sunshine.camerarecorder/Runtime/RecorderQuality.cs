namespace SunShine.CameraRecorder
{
    /// <summary>Presets for RecorderSettings.FromQuality. The size is relative to the size you pass.</summary>
    public enum RecorderQuality
    {
        /// <summary>Half the size, 24 frames per second, 2.6 Mbit/s video, 96 kbit/s sound.</summary>
        Low,
        /// <summary>Three quarters of the size, 24 frames per second, 5.2 Mbit/s video, 128 kbit/s sound.</summary>
        Medium,
        /// <summary>Full size, 30 frames per second, 10.5 Mbit/s video, 192 kbit/s sound.</summary>
        High,
        /// <summary>Full size, 60 frames per second, 16.8 Mbit/s video, 256 kbit/s sound (192 on Windows).</summary>
        VeryHigh
    }
}
