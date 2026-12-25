using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace SunShine.CameraRecorder.TestApp
{
    /// <summary>
    /// On-screen controls for phones. They sit on an overlay canvas, so they must not show up in
    /// the recording.
    /// </summary>
    public sealed class TestButtons : MonoBehaviour
    {
        TestRunner _runner;
        Camera _camera;
        CameraRecorder _recorder;
        Text _status;
        Text _recordLabel;
        string _message = "Ready";
        bool _busy;

        public void Init(TestRunner runner, Camera recorded)
        {
            _runner = runner;
            _camera = recorded;

            var events = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            events.transform.SetParent(transform);

            var canvas = new GameObject("Controls", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);

            _recordLabel = AddButton(canvas.transform, "Start", new Vector2(-340, 60), ToggleRecording);
            AddButton(canvas.transform, "Self-test", new Vector2(-120, 60), RunSelfTest);
            _status = AddText(canvas.transform, new Vector2(230, 60), new Vector2(460, 100), Color.white);
        }

        void Update()
        {
            bool active = _recorder != null && (_recorder.State == RecorderState.Recording || _recorder.State == RecorderState.Paused);
            _recordLabel.text = active ? "Stop" : "Start";
            _status.text = active
                ? $"{_recorder.State}  frames {_recorder.CapturedFrames}  dropped {_recorder.DroppedFrames}"
                : _message;

            // Ended without a tap on Stop, for example after a trip to the background.
            if (!_busy && _recorder != null && !active) Finish();
        }

        void OnApplicationPause(bool paused) => Debug.Log($"SSCR_APP: pause={paused} recorder={_recorder?.State}");

        void ToggleRecording()
        {
            if (_busy) return;
            if (_recorder != null)
            {
                Finish();
                return;
            }
            try
            {
                _recorder = new CameraRecorder(_runner.Settings(null));
                _recorder.Start(_camera);
                Debug.Log("SSCR_APP: recording started");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _message = e.Message;
                _recorder = null;
            }
        }

        async void Finish()
        {
            _busy = true;
            CameraRecorder recorder = _recorder;
            RecorderState endedAs = recorder.State;
            try
            {
                string path = await recorder.StopAsync();
                _message = $"{endedAs}: {Path.GetFileName(path)}";
                Debug.Log($"SSCR_OUTPUT: {path} endedAs={endedAs} captured={recorder.CapturedFrames} dropped={recorder.DroppedFrames} missed={recorder.MissedFrames} audio={recorder.AudioFramesWritten} audioLost={recorder.AudioFramesLost} audioSilent={recorder.AudioFramesSilent}");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _message = e.Message;
            }
            recorder.Dispose();
            _recorder = null;
            _busy = false;
        }

        async void RunSelfTest()
        {
            if (_busy || _recorder != null) return;
            _busy = true;
            _message = "Self-test running (about 60 s)";
            try
            {
                await _runner.RunCycles(10);
                await _runner.RunMisuse();
                _message = "Self-test finished, see log";
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _message = e.Message;
            }
            _busy = false;
        }

        static Text AddButton(Transform parent, string label, Vector2 position, Action onClick)
        {
            var holder = new GameObject(label, typeof(Image), typeof(Button));
            holder.GetComponent<Image>().color = new Color(1, 1, 1, 0.85f);
            holder.GetComponent<Button>().onClick.AddListener(() => onClick());
            Place(holder, parent, position, new Vector2(200, 80));
            Text text = AddText(holder.transform, Vector2.zero, new Vector2(200, 80), Color.black);
            var rect = (RectTransform)text.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            text.text = label;
            return text;
        }

        static Text AddText(Transform parent, Vector2 position, Vector2 size, Color color)
        {
            var holder = new GameObject("Text", typeof(Text));
            var text = holder.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 24;
            text.color = color;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            Place(holder, parent, position, size);
            return text;
        }

        static void Place(GameObject item, Transform parent, Vector2 position, Vector2 size)
        {
            var rect = (RectTransform)item.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }
    }
}
