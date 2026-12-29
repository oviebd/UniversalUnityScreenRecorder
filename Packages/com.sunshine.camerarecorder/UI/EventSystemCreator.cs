using UnityEngine;
using UnityEngine.EventSystems;

namespace SunShine.CameraRecorder.UI
{
    /// <summary>Buttons need an EventSystem. Scenes with other UI already have one.</summary>
    static class EventSystemCreator
    {
        public static void CreateIfMissing()
        {
            if (EventSystem.current != null) return;
            var events = new GameObject("Event System", typeof(EventSystem));
#if SSCR_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            events.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
#else
            events.AddComponent<StandaloneInputModule>();
#endif
        }
    }
}
