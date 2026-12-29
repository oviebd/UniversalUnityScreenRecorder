using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

namespace SunShine.CameraRecorder.UI
{
    /// <summary>
    /// A window with the recordings of this app: watch them or delete them. Call Open, for example
    /// from a button. It shows the app's own files, not the copies in the system's gallery.
    /// </summary>
    [AddComponentMenu("Camera Recorder/Recording Gallery")]
    public sealed class RecordingGallery : MonoBehaviour
    {
        /// <summary>The folder to show, the same as RecorderSettings.FolderName.</summary>
        public string FolderName = "CameraRecorder";

        [Header("List")]
        [SerializeField] GameObject _window;
        [SerializeField] RectTransform _safeArea;
        [SerializeField] ScrollRect _list;
        [SerializeField] GalleryItem _itemTemplate;
        [SerializeField] Text _message;
        [SerializeField] Button _closeButton;

        [Header("Question before deleting")]
        [SerializeField] GameObject _question;
        [SerializeField] Text _questionText;
        [SerializeField] Button _deleteButton;
        [SerializeField] Button _keepButton;

        [Header("Other parts")]
        [SerializeField] GalleryPlayer _player;
        [SerializeField] ThumbnailLoader _thumbnails;

        readonly List<GalleryItem> _items = new List<GalleryItem>();
        GalleryItem _toDelete;

        public bool IsOpen => _window.activeSelf;

        void Awake()
        {
            _itemTemplate.gameObject.SetActive(false);
            _closeButton.onClick.AddListener(Close);
            _deleteButton.onClick.AddListener(DeleteNow);
            _keepButton.onClick.AddListener(() => _question.SetActive(false));
        }

        void Start() => EventSystemCreator.CreateIfMissing();

        void OnDestroy() => Clear();

        /// <summary>Shows the window with the recordings that exist now.</summary>
        public void Open()
        {
            Clear();
            _window.SetActive(true);
            _question.SetActive(false);
            try
            {
                foreach (string path in CameraRecorder.FindRecordings(FolderName)) AddItem(path);
                ShowCount();
            }
            catch (Exception e) // a folder name that is not valid, or a folder that cannot be read
            {
                _message.text = e.Message;
            }
            _list.verticalNormalizedPosition = 1;
        }

        public void Close()
        {
            _player.Close();
            _window.SetActive(false);
            Clear();
        }

        void Update()
        {
            if (!IsOpen) return;
            FitSafeArea();
            if (_player.IsOpen || _thumbnails.IsBusy) return; // phones can decode only few videos at once
            foreach (GalleryItem item in _items)
            {
                if (!item.WaitsForThumbnail || !IsVisible(item)) continue;
                _thumbnails.Load(item.Path, item.ShowVideo);
                return;
            }
        }

        void AddItem(string path)
        {
            GalleryItem item = Instantiate(_itemTemplate, _itemTemplate.transform.parent);
            item.gameObject.SetActive(true);
            item.Init(path, () => _player.Open(path), () => AskToDelete(item));
            _items.Add(item);
        }

        void AskToDelete(GalleryItem item)
        {
            _toDelete = item;
            _questionText.text = $"Delete {Path.GetFileName(item.Path)}?\nThis cannot be undone.";
            _question.SetActive(true);
        }

        void DeleteNow()
        {
            _question.SetActive(false);
            try
            {
                _thumbnails.Cancel(); // Windows does not delete a file that is open
                File.Delete(_toDelete.Path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                _message.text = $"Not deleted: {e.Message}";
                return;
            }
            _items.Remove(_toDelete);
            Destroy(_toDelete.gameObject);
            ShowCount();
        }

        void ShowCount() => _message.text =
            _items.Count == 0 ? "No recordings yet" : _items.Count == 1 ? "1 recording" : $"{_items.Count} recordings";

        void Clear()
        {
            _thumbnails.Cancel();
            foreach (GalleryItem item in _items)
                if (item != null) Destroy(item.gameObject);
            _items.Clear();
        }

        bool IsVisible(GalleryItem item)
        {
            RectTransform view = _list.viewport;
            Bounds bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(view, item.transform);
            return bounds.max.y > view.rect.yMin && bounds.min.y < view.rect.yMax;
        }

        /// <summary>Keeps the content away from notches and rounded corners.</summary>
        void FitSafeArea()
        {
            var screen = new Vector2(Screen.width, Screen.height);
            _safeArea.anchorMin = Screen.safeArea.min / screen;
            _safeArea.anchorMax = Screen.safeArea.max / screen;
        }
    }
}
