using System;

namespace SunShine.CameraRecorder
{
    /// <summary>What this device can do beyond H.264 and the game's sound. SSCRApi.h uses the same bits.</summary>
    [Flags]
    public enum RecorderCapabilities
    {
        None = 0,
        Hevc = 1,
        Microphone = 2,
        SaveToGallery = 4
    }
}
