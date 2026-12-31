using UnityEditor;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>
    /// Keeps the video when the user leaves Play mode during a recording. Without this, the recorder
    /// would be disposed with the scene, which deletes the unfinished file.
    /// </summary>
    [InitializeOnLoad]
    static class PlayModeExit
    {
        const double TimeoutSeconds = 10;

        static PlayModeExit() => EditorApplication.playModeStateChanged += OnChanged;

        static void OnChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingPlayMode) RecorderDriver.FinishAll(TimeoutSeconds);
        }
    }
}
