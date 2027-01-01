namespace SunShine.CameraRecorder
{
    /// <summary>Which cameras CameraRecorderBehaviour records.</summary>
    public enum CameraChoice
    {
        One,
        /// <summary>Several cameras in one picture, as on the screen.</summary>
        Several,
        /// <summary>Every camera that draws to the first display.</summary>
        All
    }
}
