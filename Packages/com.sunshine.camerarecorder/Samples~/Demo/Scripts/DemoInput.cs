using UnityEngine;
using UnityEngine.EventSystems;

namespace SunShine.CameraRecorder.Demo
{
    /// <summary>Makes the buttons work with the old and the new Input System.</summary>
    [RequireComponent(typeof(EventSystem))]
    public sealed class DemoInput : MonoBehaviour
    {
        void Awake()
        {
#if SSCR_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            gameObject.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
#else
            gameObject.AddComponent<StandaloneInputModule>();
#endif
        }
    }
}
