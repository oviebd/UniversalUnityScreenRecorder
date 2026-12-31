using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace SunShine.CameraRecorder
{
    /// <summary>Hidden object that gives active recorders their per-frame callbacks.</summary>
    [AddComponentMenu("")]
    internal sealed class RecorderDriver : MonoBehaviour
    {
        static RecorderDriver s_instance;

        // Event handlers of the game may dispose any recorder while a loop runs, so the loops go
        // backwards and check the index.
        readonly List<CameraRecorder> _recorders = new List<CameraRecorder>();
        readonly WaitForEndOfFrame _endOfFrame = new WaitForEndOfFrame();

        public static void Add(CameraRecorder recorder)
        {
            if (s_instance == null)
            {
                // Not HideAndDontSave: in the editor the object would outlive Play mode without its
                // coroutine, and the next recording would get no frames.
                var host = new GameObject("SSCR Recorder Driver") { hideFlags = HideFlags.HideInHierarchy };
                DontDestroyOnLoad(host);
                s_instance = host.AddComponent<RecorderDriver>();
            }
            if (!s_instance._recorders.Contains(recorder)) s_instance._recorders.Add(recorder);
        }

        public static void Remove(CameraRecorder recorder)
        {
            if (s_instance != null) s_instance._recorders.Remove(recorder);
        }

        /// <summary>The Pause button of the Unity editor is on. Always false in a build.</summary>
        internal static bool EditorPaused { get; private set; }

        internal static void SetEditorPaused(bool paused)
        {
            EditorPaused = paused;
            if (s_instance == null) return;
            List<CameraRecorder> recorders = s_instance._recorders;
            for (int i = recorders.Count - 1; i >= 0; i--)
                if (i < recorders.Count) recorders[i].SetEditorPaused(paused);
        }

        /// <summary>For the editor while it is paused, when Update is not called.</summary>
        internal static void PollAll()
        {
            if (s_instance != null) s_instance.Update();
        }

        /// <summary>Finishes the files of all recordings. Blocks, see CameraRecorder.FinishNow.</summary>
        internal static void FinishAll(double timeoutSeconds)
        {
            if (s_instance == null) return;
            List<CameraRecorder> recorders = s_instance._recorders;
            for (int i = recorders.Count - 1; i >= 0; i--)
                if (i < recorders.Count) recorders[i].FinishNow(timeoutSeconds);
        }

        IEnumerator Start()
        {
            while (true)
            {
                yield return _endOfFrame;
                for (int i = _recorders.Count - 1; i >= 0; i--)
                    if (i < _recorders.Count) _recorders[i].Capture();
            }
        }

        void Update()
        {
            for (int i = _recorders.Count - 1; i >= 0; i--)
                if (i < _recorders.Count) _recorders[i].Poll();
        }

        void OnApplicationPause(bool paused)
        {
            for (int i = _recorders.Count - 1; i >= 0; i--)
                if (i < _recorders.Count) _recorders[i].SetSystemPaused(paused);
        }

        void OnDestroy()
        {
            for (int i = _recorders.Count - 1; i >= 0; i--)
                if (i < _recorders.Count) _recorders[i].Dispose();
            if (s_instance == this) s_instance = null;
        }
    }
}
