using System;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace SunShine.CameraRecorder.Demo
{
    /// <summary>The settings on the screen. Read turns them into RecorderSettings.</summary>
    public sealed class DemoSettings : MonoBehaviour
    {
        const int Custom = 4; // the entry after the four presets

        [SerializeField] CanvasGroup _group;
        [SerializeField] Toggle _allCameras;
        [SerializeField] Dropdown _quality;
        [SerializeField] Dropdown _codec;
        [SerializeField] InputField _width;
        [SerializeField] InputField _height;
        [SerializeField] InputField _frameRate;
        [SerializeField] InputField _videoBitrate;
        [SerializeField] InputField _audioBitrate;
        [SerializeField] Text _result;
        [SerializeField] Toggle _recordAudio;
        [SerializeField] Slider _gameVolume;
        [SerializeField] Toggle _recordMicrophone;
        [SerializeField] Slider _microphoneVolume;
        [SerializeField] Text _microphoneHint;
        [SerializeField] InputField _maxDuration;
        [SerializeField] InputField _folderName;
        [SerializeField] InputField _fileName;
        [SerializeField] Toggle _saveToGallery;
        [SerializeField] Text _galleryHint;

        void Start()
        {
            ShowPreset();
            RecorderCapabilities capabilities = CameraRecorder.Capabilities;
            if ((capabilities & RecorderCapabilities.Microphone) == 0)
            {
                _recordMicrophone.interactable = _microphoneVolume.interactable = false;
                _microphoneHint.text = "not on this device";
            }
            if ((capabilities & RecorderCapabilities.SaveToGallery) == 0)
            {
                _saveToGallery.interactable = false;
                _galleryHint.text = "not on this device";
            }
        }

        /// <summary>The game and the minimap, or only the game.</summary>
        public bool AllCameras => _allCameras.isOn;

        public string FolderName => _folderName.text;

        /// <summary>The recorder copies its settings, so changes only count for the next recording.</summary>
        public void SetLocked(bool locked) => _group.interactable = !locked;

        public RecorderSettings Read()
        {
            RecorderSettings settings = ReadQuality();
            settings.Codec = (RecorderCodec)_codec.value; // H264 is used where HEVC does not work
            settings.RecordAudio = _recordAudio.isOn;
            settings.GameVolume = _gameVolume.value;
            settings.RecordMicrophone = _recordMicrophone.isOn;
            settings.MicrophoneVolume = _microphoneVolume.value;
            settings.MaxDurationSeconds = Number(_maxDuration, "Time limit");
            settings.FolderName = _folderName.text;
            settings.FileName = _fileName.text;
            settings.SaveToGallery = _saveToGallery.isOn;
            return settings;
        }

        /// <summary>Called when the quality or the size changes.</summary>
        public void ShowPreset()
        {
            bool custom = _quality.value == Custom;
            _frameRate.interactable = _videoBitrate.interactable = _audioBitrate.interactable = custom;
            try
            {
                RecorderSettings settings = ReadQuality();
                if (!custom)
                {
                    _frameRate.text = settings.FrameRate.ToString();
                    _videoBitrate.text = (settings.VideoBitrate / 1e6).ToString("0.0", CultureInfo.InvariantCulture);
                    _audioBitrate.text = (settings.AudioBitrate / 1000).ToString();
                }
                _result.text = $"{settings.Width} x {settings.Height}";
            }
            catch (FormatException e)
            {
                _result.text = e.Message;
            }
        }

        RecorderSettings ReadQuality()
        {
            int width = (int)Number(_width, "Width");
            int height = (int)Number(_height, "Height");
            if (_quality.value != Custom)
                return RecorderSettings.FromQuality((RecorderQuality)_quality.value, width, height);

            return new RecorderSettings
            {
                Width = width,
                Height = height,
                FrameRate = (int)Number(_frameRate, "Frame rate"),
                VideoBitrate = (int)(Number(_videoBitrate, "Video bitrate") * 1_000_000),
                AudioBitrate = (int)(Number(_audioBitrate, "Sound bitrate") * 1000)
            };
        }

        static float Number(InputField field, string name)
        {
            if (float.TryParse(field.text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) return value;
            throw new FormatException($"{name} is not a number.");
        }
    }
}
