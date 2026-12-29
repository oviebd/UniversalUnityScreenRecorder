using UnityEngine;

namespace SunShine.CameraRecorder
{
    /// <summary>How the video is compressed. SSCRApi.h uses the same values.</summary>
    public enum RecorderCodec
    {
        /// <summary>Plays everywhere.</summary>
        [InspectorName("H.264")] H264 = 0,

        /// <summary>
        /// H.265. Smaller files of about the same quality, but some old devices, browsers and Windows PCs
        /// cannot play them. Where the device cannot record it, the video becomes H264.
        /// </summary>
        [InspectorName("HEVC (H.265)")] Hevc = 1
    }
}
