using UnityEngine;

namespace SunShine.CameraRecorder.Demo
{
    /// <summary>Puts the panel on the right in landscape and at the bottom in portrait, and the minimap beside it.</summary>
    public sealed class DemoLayout : MonoBehaviour
    {
        [SerializeField] RectTransform _panel;
        [SerializeField] Camera _minimap;
        [SerializeField, Range(0, 1)] float _landscapeWidth = 0.42f;
        [SerializeField, Range(0, 1)] float _portraitHeight = 0.62f;

        void Update()
        {
            // The safe area leaves out notches and rounded corners.
            var screen = new Vector2(Screen.width, Screen.height);
            Vector2 min = Screen.safeArea.min / screen;
            Vector2 max = Screen.safeArea.max / screen;
            if (screen.x > screen.y) min.x = Mathf.Lerp(max.x, min.x, _landscapeWidth);
            else max.y = Mathf.Lerp(min.y, max.y, _portraitHeight);

            if (_panel.anchorMin == min && _panel.anchorMax == max) return;
            _panel.anchorMin = min;
            _panel.anchorMax = max;
            _minimap.rect = screen.x > screen.y ? new Rect(0.02f, 0.04f, 0.22f, 0.25f) : new Rect(0.6f, 0.7f, 0.36f, 0.15f);
        }
    }
}
