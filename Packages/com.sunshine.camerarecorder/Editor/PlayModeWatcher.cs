using UnityEditor;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>
    /// Tells the recorders what the editor does with Play mode. Leaving it finishes the files, which
    /// would otherwise be deleted with the scene, and the editor's Pause button pauses the recordings.
    /// </summary>
    [InitializeOnLoad]
    static class PlayModeWatcher
    {
        const double TimeoutSeconds = 10;

        static PlayModeWatcher()
        {
            RecorderDriver.SetEditorPaused(EditorApplication.isPaused);
            EditorApplication.playModeStateChanged += OnChanged;
            EditorApplication.pauseStateChanged += state => RecorderDriver.SetEditorPaused(state == PauseState.Paused);
            EditorApplication.update += PollWhilePaused;
        }

        static void OnChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingPlayMode) RecorderDriver.FinishAll(TimeoutSeconds);
        }

        // Lets a recording that is stopped during the pause finish.
        static void PollWhilePaused()
        {
            if (EditorApplication.isPlaying && EditorApplication.isPaused) RecorderDriver.PollAll();
        }
    }
}
