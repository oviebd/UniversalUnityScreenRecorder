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

        /// <summary>
        /// Average video bitrate of H.264 in bits per second. Hevc uses 75% of it, for a smaller file
        /// of about the same quality.
        /// </summary>
        public int VideoBitrate = 8_000_000;

        /// <summary>
        /// Hevc makes smaller files. Where it does not work, the video becomes H264 and a warning is
        /// logged. CameraRecorder.ActualCodec tells which one was used.
        /// </summary>
        public RecorderCodec Codec = RecorderCodec.H264;

        /// <summary>
        /// Records what the scene's active AudioListener hears, as stereo AAC. Audio plugins that
        /// bypass Unity's mixer are not included.
        /// </summary>
        public bool RecordAudio = false;

        /// <summary>
        /// Records the system's default microphone. With RecordAudio, both are mixed into one track.
        /// Works where CameraRecorder.Capabilities has Microphone, and needs the user's permission:
        /// await CameraRecorder.RequestMicrophonePermissionAsync before Start.
        /// </summary>
        public bool RecordMicrophone = false;

        /// <summary>Volume of the game's sound in the file, from 0 to 2. The player hears no change.</summary>
        public float GameVolume = 1;

        /// <summary>Volume of the microphone in the file, from 0 to 2.</summary>
        public float MicrophoneVolume = 1;

        /// <summary>Audio bitrate in bits per second.</summary>
        public int AudioBitrate = 128_000;

        /// <summary>
        /// Recorded seconds after which the recording stops by itself and finishes the file. Paused
        /// time does not count. 0 means no limit.
        /// </summary>
        public float MaxDurationSeconds = 0;

        /// <summary>
        /// Folder under Application.persistentDataPath for the file. May contain subfolders, such as
        /// "Replays/Level 1".
        /// </summary>
        public string FolderName = "CameraRecorder";

        /// <summary>
        /// Name of the file, with or without ".mp4". If it exists, a number is added: "Clip (1).mp4".
        /// When empty, the name is made from the date and time.
        /// </summary>
        public string FileName;

        /// <summary>
        /// Full path of the MP4 to create. When set, FolderName and FileName are ignored, and Start
        /// throws if the file exists.
        /// </summary>
        public string OutputPath;

        /// <summary>
        /// Also copies the finished file to where the user looks for videos, in a folder with the name
        /// of FolderName: the Movies folder on macOS and Android, Videos on Windows, Photos on iOS
        /// (without a folder). If that fails, a warning is logged and the recording itself is kept. See CameraRecorder.GalleryPath and GalleryError.
        /// </summary>
        public bool SaveToGallery = false;

        /// <summary>
        /// Settings with the size, frame rate and bitrates of a preset. Everything else keeps its
        /// default and can be changed afterwards.
        /// </summary>
        /// <param name="width">Width at full size. Low and Medium record a smaller picture.</param>
        /// <param name="height">Height at full size.</param>
        public static RecorderSettings FromQuality(RecorderQuality quality, int width = 1920, int height = 1080)
        {
            switch (quality)
            {
                case RecorderQuality.Low: return Preset(width, height, 0.5f, 24, 2_600_000, 96_000);
                case RecorderQuality.Medium: return Preset(width, height, 0.75f, 24, 5_200_000, 128_000);
                case RecorderQuality.High: return Preset(width, height, 1, 30, 10_500_000, 192_000);
                case RecorderQuality.VeryHigh: return Preset(width, height, 1, 60, 16_800_000, 256_000);
                default: throw new ArgumentOutOfRangeException(nameof(quality), quality, null);
            }
        }

        static RecorderSettings Preset(int width, int height, float scale, int frameRate, int videoBitrate, int audioBitrate) =>
            new RecorderSettings
            {
                Width = (int)(width * scale) & ~1, // video sizes are even
                Height = (int)(height * scale) & ~1,
                FrameRate = frameRate,
                VideoBitrate = videoBitrate,
                AudioBitrate = audioBitrate
            };

        /// <summary>A copy with the preset applied. Width and Height are the full size of the preset.</summary>
        internal RecorderSettings WithQuality(RecorderQuality quality)
        {
            RecorderSettings settings = Clone();
            RecorderSettings preset = FromQuality(quality, Width, Height);
            settings.Width = preset.Width;
            settings.Height = preset.Height;
            settings.FrameRate = preset.FrameRate;
            settings.VideoBitrate = preset.VideoBitrate;
            settings.AudioBitrate = preset.AudioBitrate;
            return settings;
        }

        internal RecorderSettings Clone() => (RecorderSettings)MemberwiseClone();
    }
}
