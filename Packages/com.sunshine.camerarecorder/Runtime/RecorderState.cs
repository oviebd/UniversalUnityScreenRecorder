namespace SunShine.CameraRecorder
{
    public enum RecorderState
    {
        /// <summary>Nothing recorded yet.</summary>
        Idle,
        Recording,
        Paused,
        /// <summary>StopAsync was called or MaxDurationSeconds was reached, and the file is being finished.</summary>
        Stopping,
        /// <summary>
        /// Recording ended without a StopAsync call, for example because the iOS app went to the
        /// background or the camera was destroyed. StopAsync returns the finished file.
        /// </summary>
        Interrupted,
        /// <summary>The file is finished.</summary>
        Stopped,
        Failed,
        Disposed
    }
}
