using UnityEngine;

namespace SunShine.CameraRecorder
{
    /// <summary>
    /// Hidden component next to the AudioListener. Hands a copy of the final mix to the backend and
    /// leaves the sound as it is.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class AudioTap : MonoBehaviour
    {
        AudioListener _listener;
        volatile IRecorderBackend _backend;
        volatile int _sampleRate;

        public static AudioTap Attach(AudioListener listener, IRecorderBackend backend)
        {
            var tap = listener.gameObject.AddComponent<AudioTap>();
            tap.hideFlags = HideFlags.HideInInspector | HideFlags.DontSave;
            tap._listener = listener;
            tap._sampleRate = AudioSettings.outputSampleRate;
            tap._backend = backend;
            return tap;
        }

        /// <summary>False once the listener was disabled, deactivated or destroyed.</summary>
        public bool IsListening => isActiveAndEnabled && _listener != null && _listener.enabled;

        public void Detach()
        {
            _backend = null;
            if (Application.isPlaying) Destroy(this);
            else DestroyImmediate(this);
        }

        void OnEnable() => AudioSettings.OnAudioConfigurationChanged += OnConfigurationChanged;
        void OnDisable() => AudioSettings.OnAudioConfigurationChanged -= OnConfigurationChanged;
        void OnConfigurationChanged(bool deviceChanged) => _sampleRate = AudioSettings.outputSampleRate;

        // Audio thread: no Unity API, no locks, no allocations.
        void OnAudioFilterRead(float[] data, int channels) => _backend?.WriteAudio(data, channels, _sampleRate);
    }
}
