using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;

namespace SunShine.CameraRecorder.UI
{
    /// <summary>Plays one recording over the list of the gallery.</summary>
    [AddComponentMenu("")]
    [RequireComponent(typeof(VideoPlayer))]
    public sealed class GalleryPlayer : MonoBehaviour
    {
        [SerializeField] GameObject _view;
        [SerializeField] RawImage _picture;
        [SerializeField] AspectRatioFitter _pictureShape;
        [SerializeField] Button _playButton;
        [SerializeField] GameObject _playIcon;
        [SerializeField] GameObject _pauseIcon;
        [SerializeField] RectTransform _progress;
        [SerializeField] Text _message;
        [SerializeField] Button _closeButton;

        VideoPlayer _video;
        bool _playing;
        bool _ended;
        int _shownSeconds;

        public bool IsOpen => _view.activeSelf;

        void Awake()
        {
            _video = GetComponent<VideoPlayer>();
            _video.playOnAwake = false;
            _video.source = VideoSource.Url;
            _video.renderMode = VideoRenderMode.APIOnly;
            _video.audioOutputMode = VideoAudioOutputMode.Direct; // not through the scene, so it is never recorded
            _video.prepareCompleted += ShowPicture;
            _video.loopPointReached += video =>
            {
                ShowPlaying(false);
                _ended = true;
            };
            _video.errorReceived += ShowProblem;
            _playButton.onClick.AddListener(TogglePlay);
            _closeButton.onClick.AddListener(Close);
        }

        /// <summary>Plays as soon as the file is open.</summary>
        public void Open(string path)
        {
            _view.SetActive(true);
            _picture.enabled = false;
            _playButton.interactable = false;
            _message.text = "";
            _shownSeconds = -1;
            ShowPlaying(false);
            _video.url = path;
            _video.Prepare();
        }

        public void Close()
        {
            if (!IsOpen) return;
            _video.Stop();
            _picture.texture = null;
            _view.SetActive(false);
        }

        void Update()
        {
            if (!IsOpen || !_video.isPrepared) return;
            double seconds = _ended ? _video.length : _video.time; // the time stops a little before the end
            _progress.anchorMax = new Vector2(_video.length > 0 ? Mathf.Clamp01((float)(seconds / _video.length)) : 0, 1);
            if (WholeSeconds(seconds) == _shownSeconds) return; // makes a new text only once per second
            _shownSeconds = WholeSeconds(seconds);
            _message.text = $"{Time(seconds)} / {Time(_video.length)}";
        }

        void ShowPicture(VideoPlayer video)
        {
            _picture.texture = video.texture;
            _picture.enabled = true;
            _pictureShape.aspectRatio = (float)video.width / video.height;
            _playButton.interactable = true;
            TogglePlay();
        }

        void ShowProblem(VideoPlayer video, string reason)
        {
            _playButton.interactable = false;
            _message.text = "This video cannot be played.";
            Debug.LogWarning($"[CameraRecorder] {reason}");
        }

        void TogglePlay()
        {
            if (_playing) _video.Pause();
            else _video.Play(); // starts again after the end
            ShowPlaying(!_playing);
        }

        void ShowPlaying(bool playing)
        {
            _playing = playing;
            _ended = false;
            _playIcon.SetActive(!playing);
            _pauseIcon.SetActive(playing);
        }

        /// <summary>A video of three seconds is often a few milliseconds shorter.</summary>
        static int WholeSeconds(double seconds) => (int)(seconds + 0.05);

        internal static string Time(double seconds) => $"{WholeSeconds(seconds) / 60}:{WholeSeconds(seconds) % 60:00}";
    }
}
