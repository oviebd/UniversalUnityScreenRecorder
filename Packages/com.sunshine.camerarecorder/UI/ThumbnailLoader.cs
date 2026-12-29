using System;
using UnityEngine;
using UnityEngine.Video;

namespace SunShine.CameraRecorder.UI
{
    /// <summary>Copies the first picture of a video into a small texture, one video at a time.</summary>
    [AddComponentMenu("")]
    [RequireComponent(typeof(VideoPlayer))]
    public sealed class ThumbnailLoader : MonoBehaviour
    {
        const int LongerSide = 256;
        const float TimeoutSeconds = 5;

        VideoPlayer _video;
        Action<RenderTexture, double> _onDone;
        float _deadline;

        public bool IsBusy => _onDone != null;

        void Awake()
        {
            _video = GetComponent<VideoPlayer>();
            _video.playOnAwake = false;
            _video.source = VideoSource.Url;
            _video.renderMode = VideoRenderMode.APIOnly;
            _video.audioOutputMode = VideoAudioOutputMode.None;
            _video.sendFrameReadyEvents = true;
            _video.prepareCompleted += video => video.Play();
            _video.frameReady += (video, frame) => Finish(CopySmall(video.texture));
            _video.errorReceived += (video, reason) => Finish(null);
        }

        /// <param name="onDone">Gets the texture and the length in seconds, or null when it cannot be played.</param>
        public void Load(string path, Action<RenderTexture, double> onDone)
        {
            Cancel();
            _onDone = onDone;
            _deadline = Time.realtimeSinceStartup + TimeoutSeconds;
            _video.url = path;
            _video.Prepare();
        }

        /// <summary>Closes the file. Load's onDone is not called any more.</summary>
        public void Cancel()
        {
            _onDone = null;
            if (_video != null) _video.Stop();
        }

        void Update()
        {
            if (IsBusy && Time.realtimeSinceStartup > _deadline) Finish(null);
        }

        void Finish(RenderTexture thumbnail)
        {
            if (!IsBusy) return; // Play can report a second picture
            Action<RenderTexture, double> onDone = _onDone;
            double seconds = _video.length;
            Cancel();
            onDone(thumbnail, seconds);
        }

        RenderTexture CopySmall(Texture picture)
        {
            if (!IsBusy) return null;
            float scale = (float)LongerSide / Mathf.Max(picture.width, picture.height, LongerSide);
            var small = new RenderTexture(Mathf.Max(1, (int)(picture.width * scale)), Mathf.Max(1, (int)(picture.height * scale)), 0);
            Graphics.Blit(picture, small);
            return small;
        }
    }
}
