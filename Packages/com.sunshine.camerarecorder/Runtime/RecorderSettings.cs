using System;

namespace SunShine.CameraRecorder
{
    /// <summary>Options for one recording. Copied when recording starts.</summary>
    [Serializable]
    public sealed class RecorderSettings
    {
        /// <summary>Output width in pixels. Odd values are rounded down.</summary>
        public int Width = 1920;

        /// <summary>Output height in pixels. Odd values are rounded down.</summary>
        public int Height = 1080;

        /// <summary>Highest number of frames captured per second.</summary>
        public int FrameRate = 30;

        /// <summary>Average video bitrate in bits per second.</summary>
        public int VideoBitrate = 8_000_000;

        /// <summary>Not supported yet. Starting with this set to true throws.</summary>
        public bool RecordAudio = false;

        /// <summary>
        /// Full path of the MP4 to create. When empty, a timestamped file is created under
        /// Application.persistentDataPath. An existing file is never overwritten.
        /// </summary>
        public string OutputPath;

        internal RecorderSettings Clone() => (RecorderSettings)MemberwiseClone();
    }
}
