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
                var host = new GameObject("SSCR Recorder Driver") { hideFlags = HideFlags.HideAndDontSave };
                DontDestroyOnLoad(host);
                s_instance = host.AddComponent<RecorderDriver>();
            }
            if (!s_instance._recorders.Contains(recorder)) s_instance._recorders.Add(recorder);
        }

        public static void Remove(CameraRecorder recorder)
        {
            if (s_instance != null) s_instance._recorders.Remove(recorder);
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
