using UnityEngine;

namespace SunShine.CameraRecorder.Demo
{
    /// <summary>Something to record: turning cubes and a short melody made by code.</summary>
    [RequireComponent(typeof(AudioSource))]
    public sealed class DemoWorld : MonoBehaviour
    {
        const int SampleRate = 48000;
        const float NoteSeconds = 0.25f;

        // Semitones above A3.
        static readonly int[] s_melody = { 0, 3, 7, 12, 7, 3, -4, 0, 3, 8, 3, 0, -5, 2, 7, 10 };

        [SerializeField] Transform[] _cubes;

        AudioSource _source;

        void Awake()
        {
            _source = GetComponent<AudioSource>();
            PlayMelody();
            AudioSettings.OnAudioConfigurationChanged += OnAudioChanged;
        }

        void OnDestroy() => AudioSettings.OnAudioConfigurationChanged -= OnAudioChanged;

        void Update()
        {
            for (int i = 0; i < _cubes.Length; i++)
                _cubes[i].Rotate(new Vector3(20, 45 + 25 * i, 10) * Time.deltaTime, Space.World);
        }

        // Unity empties clips made by code when the headphones or speakers change.
        void OnAudioChanged(bool deviceChanged) => PlayMelody();

        void PlayMelody()
        {
            var samples = new float[(int)(SampleRate * NoteSeconds) * s_melody.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                float time = (float)i / SampleRate;
                int note = (int)(time / NoteSeconds);
                float noteTime = time - note * NoteSeconds;
                float hertz = 220 * Mathf.Pow(2, s_melody[note] / 12f);
                float volume = Mathf.Min(1, noteTime * 200) * Mathf.Exp(-9 * noteTime);
                samples[i] = 0.4f * volume * Mathf.Sin(2 * Mathf.PI * hertz * noteTime);
            }
            AudioClip clip = AudioClip.Create("Melody", samples.Length, 1, SampleRate, false);
            clip.SetData(samples, 0);
            _source.clip = clip;
            _source.Play();
        }
    }
}
