using UnityEngine;

namespace SunShine.CameraRecorder.TestApp
{
    /// <summary>
    /// Starts a beep in the same frame in which a white bar appears. Tools/verify_recording.py
    /// measures the distance between the two. Can play a steady tone instead.
    /// </summary>
    public sealed class TestSound : MonoBehaviour
    {
        // Not a multiple of the frame or audio block time, so the errors average out.
        const float Interval = 1.0373f;
        const float FlashSeconds = 0.15f;

        public AudioSource Source { get; private set; }

        GameObject _flash;
        double _next;
        double _flashEnd;
        bool _steady;

        public void Init(GameObject flash, bool steady, float volume)
        {
            _flash = flash;
            _steady = steady;
            Source = gameObject.AddComponent<AudioSource>();
            Source.spatialBlend = 0;
            Source.volume = volume;
            Source.loop = steady;
            _next = Time.realtimeSinceStartupAsDouble + 0.5;
            CreateClip();
        }

        /// <summary>Also needed after AudioSettings.Reset, which empties clips made by scripts.</summary>
        public void CreateClip()
        {
            Source.clip = _steady ? Tone(440, 1, false) : Tone(1000, 0.1f, true);
            if (_steady) Source.Play();
        }

        void Update()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (now >= _next)
            {
                _next = now + Interval;
                _flashEnd = now + FlashSeconds;
                if (!_steady) Source.Play();
            }
            bool show = now < _flashEnd;
            if (_flash.activeSelf != show) _flash.SetActive(show);
        }

        static AudioClip Tone(float hertz, float seconds, bool startAtPeak)
        {
            const int rate = 48000;
            var samples = new float[(int)(rate * seconds)];
            for (int i = 0; i < samples.Length; i++)
            {
                float angle = 2 * Mathf.PI * hertz * i / rate;
                samples[i] = startAtPeak ? Mathf.Cos(angle) : Mathf.Sin(angle);
            }
            AudioClip clip = AudioClip.Create("Tone", samples.Length, 1, rate, false);
            clip.SetData(samples, 0);
            return clip;
        }
    }
}
