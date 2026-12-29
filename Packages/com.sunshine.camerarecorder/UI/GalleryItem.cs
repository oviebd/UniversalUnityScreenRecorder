using System;
using System.IO;
using UnityEngine;
using UnityEngine.UI;

namespace SunShine.CameraRecorder.UI
{
    /// <summary>One recording in the list of the gallery.</summary>
    [AddComponentMenu("")]
    public sealed class GalleryItem : MonoBehaviour
    {
        [SerializeField] RawImage _thumbnail;
        [SerializeField] AspectRatioFitter _thumbnailShape;
        [SerializeField] Text _name;
        [SerializeField] Text _details;
        [SerializeField] Button _openButton;
        [SerializeField] Button _deleteButton;

        string _fileDetails;

        public string Path { get; private set; }

        /// <summary>True until ShowVideo was called.</summary>
        public bool WaitsForThumbnail { get; private set; }

        public void Init(string path, Action open, Action delete)
        {
            Path = path;
            WaitsForThumbnail = true;
            var file = new FileInfo(path);
            _name.text = System.IO.Path.GetFileNameWithoutExtension(path);
            _fileDetails = $"{file.LastWriteTime:yyyy-MM-dd HH:mm}, {file.Length / 1e6:0.0} MB";
            _details.text = _fileDetails;
            _thumbnail.enabled = false;
            _openButton.onClick.AddListener(() => open());
            _deleteButton.onClick.AddListener(() => delete());
        }

        /// <param name="thumbnail">Null when the video cannot be played. This item destroys it.</param>
        public void ShowVideo(RenderTexture thumbnail, double seconds)
        {
            WaitsForThumbnail = false;
            _openButton.interactable = thumbnail != null;
            _details.text = thumbnail != null ? $"{GalleryPlayer.Time(seconds)}, {_fileDetails}" : $"Cannot be played, {_fileDetails}";
            if (thumbnail == null) return;
            _thumbnail.texture = thumbnail;
            _thumbnail.enabled = true;
            _thumbnailShape.aspectRatio = (float)thumbnail.width / thumbnail.height;
        }

        void OnDestroy()
        {
            var texture = _thumbnail.texture as RenderTexture;
            if (texture == null) return;
            texture.Release();
            Destroy(texture);
        }
    }
}
