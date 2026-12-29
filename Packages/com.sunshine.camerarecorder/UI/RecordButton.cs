using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SunShine.CameraRecorder.UI
{
    /// <summary>
    /// A button that starts and stops a recording. While recording it also shows the time and a
    /// pause button. The prefab's canvas is an overlay, so it is not in the video.
    /// </summary>
    [AddComponentMenu("Camera Recorder/Record Button")]
    public sealed class RecordButton : MonoBehaviour
    {
        [SerializeField] CameraRecorderBehaviour _recorder;

        [Header("Record and stop")]
        [SerializeField] Button _recordButton;
        [SerializeField] GameObject _recordIcon;
        [SerializeField] GameObject _stopIcon;

        [Header("Only visible while recording")]
        [SerializeField] GameObject _details;
        [SerializeField] Text _time;
        [SerializeField] Button _pauseButton;
        [SerializeField] GameObject _pauseIcon;
        [SerializeField] GameObject _resumeIcon;

        int _shownSeconds = -1;

        void Awake()
        {
            _recordButton.onClick.AddListener(ToggleRecording);
            _pauseButton.onClick.AddListener(TogglePause);
        }

        void OnEnable()
        {
            _recorder.OnStateChanged.AddListener(ShowState);
            ShowState(_recorder.State);
        }

        void OnDisable() => _recorder.OnStateChanged.RemoveListener(ShowState);

        void Start()
        {
            if (EventSystem.current == null) CreateEventSystem();
        }

        void Update()
        {
            int seconds = (int)_recorder.ElapsedSeconds;
            if (seconds == _shownSeconds) return; // makes a new text only once per second
            _shownSeconds = seconds;
            _time.text = $"{seconds / 60:00}:{seconds % 60:00}";
        }

        void ToggleRecording()
        {
            if (IsActive(_recorder.State)) _recorder.StopRecording();
            else _recorder.StartRecording();
        }

        void TogglePause()
        {
            if (_recorder.State == RecorderState.Paused) _recorder.ResumeRecording();
            else _recorder.PauseRecording();
        }

        void ShowState(RecorderState state)
        {
            bool active = IsActive(state);
            bool paused = state == RecorderState.Paused;
            _recordButton.interactable = state != RecorderState.Stopping;
            _recordIcon.SetActive(!active);
            _stopIcon.SetActive(active);
            _details.SetActive(active);
            _pauseIcon.SetActive(!paused);
            _resumeIcon.SetActive(paused);
        }

        static bool IsActive(RecorderState state) => state == RecorderState.Recording || state == RecorderState.Paused;

        /// <summary>Buttons need an EventSystem. Scenes with other UI already have one.</summary>
        static void CreateEventSystem()
        {
            var events = new GameObject("Event System", typeof(EventSystem));
#if SSCR_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            events.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
#else
            events.AddComponent<StandaloneInputModule>();
#endif
        }
    }
}
