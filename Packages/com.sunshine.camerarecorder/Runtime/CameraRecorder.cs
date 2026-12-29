using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace SunShine.CameraRecorder
{
    /// <summary>
    /// Records a Camera or RenderTexture to an MP4 file. Use it from the main thread.
    /// One instance records one file at a time and can be started again after it stops.
    /// </summary>
    public sealed class CameraRecorder : IDisposable
    {
        static readonly ProfilerMarker s_captureMarker = new ProfilerMarker("SSCR.Capture");
        static readonly ProfilerMarker s_cameraMarker = new ProfilerMarker("SSCR.CameraRender");
        static readonly ProfilerMarker s_submitMarker = new ProfilerMarker("SSCR.Submit");
        static readonly ProfilerMarker s_pollMarker = new ProfilerMarker("SSCR.Poll");

        const double ListenerSearchInterval = 0.5;

        readonly RecorderSettings _settings;
        readonly Func<IRecorderBackend> _createBackend;
        readonly Func<double> _now;
        readonly bool _useDriver;

        IRecorderBackend _backend;
        AudioTap _audioTap;
        double _nextListenerSearch;
        bool _warnedAboutListener;
        CommandBuffer _commands;
        Camera _camera;
        RenderTexture _source;
        RenderTexture _cameraTarget;
        RenderTexture _encodeTexture;
        FrameClock _clock;
        TaskCompletionSource<string> _completion;
        string _outputPath;
        bool _recordsCamera;
        bool _userPaused;
        bool _systemPaused;
        long _framesWritten;
        long _framesDropped;

        public CameraRecorder(RecorderSettings settings)
            : this(settings, RecorderBackendFactory.Create, RealtimeSeconds, true) { }

        internal CameraRecorder(RecorderSettings settings, Func<IRecorderBackend> createBackend,
            Func<double> now, bool useDriver)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _settings = settings.Clone();
            _createBackend = createBackend;
            _now = now;
            _useDriver = useDriver;
        }

        /// <summary>True when this device and graphics API can record.</summary>
        public static bool IsSupported => RecorderBackendFactory.IsSupported;

        public RecorderState State { get; private set; } = RecorderState.Idle;

        /// <summary>Frames written to the current or last file.</summary>
        public long CapturedFrames => _framesWritten;

        /// <summary>Frames skipped because the encoder or GPU was behind.</summary>
        public long DroppedFrames => _framesDropped;

        /// <summary>Frames never offered because the game ran slower than the recording rate.</summary>
        internal long MissedFrames => _clock.MissedFrames;

        /// <summary>Audio counters of the current or last file, in samples per channel.</summary>
        internal long AudioFramesWritten { get; private set; }
        internal long AudioFramesLost { get; private set; }
        internal long AudioFramesSilent { get; private set; }

        /// <summary>Recorded time without pauses, in seconds.</summary>
        internal double ElapsedSeconds => _clock.Elapsed(_now());

        /// <summary>
        /// Starts recording a camera. The camera is rendered a second time into the recording.
        /// Screen Space - Overlay canvases are not part of any camera and are not recorded.
        /// </summary>
        public void Start(Camera camera)
        {
            if (camera == null) throw new ArgumentNullException(nameof(camera));
            Begin(camera, null);
        }

        /// <summary>Starts recording a texture that the game updates itself.</summary>
        public void Start(RenderTexture source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            Begin(null, source);
        }

        public void Pause()
        {
            RequireActive("pause");
            _userPaused = true;
            ApplyPause();
        }

        public void Resume()
        {
            RequireActive("resume");
            _userPaused = false;
            ApplyPause();
        }

        /// <summary>
        /// Finishes the file and returns its path. Await it; blocking on the task from the main
        /// thread would deadlock.
        /// </summary>
        public Task<string> StopAsync()
        {
            // The app may have been interrupted since the last poll.
            if (IsActive) Poll();

            switch (State)
            {
                case RecorderState.Recording:
                case RecorderState.Paused:
                    State = RecorderState.Stopping;
                    StopBackend();
                    return _completion.Task;
                case RecorderState.Stopping:
                    return _completion.Task;
                case RecorderState.Interrupted:
                case RecorderState.Failed:
                    if (_completion != null) return _completion.Task;
                    break;
                case RecorderState.Disposed:
                    return Task.FromException<string>(new RecorderException(
                        RecorderErrorCode.Disposed, "The recorder was disposed."));
            }
            return Task.FromException<string>(new RecorderException(
                RecorderErrorCode.NotRecording, "StopAsync was called without a recording."));
        }

        /// <summary>
        /// Releases everything. A recording that has not finished is cancelled and its partial
        /// file is deleted.
        /// </summary>
        public void Dispose()
        {
            if (State == RecorderState.Disposed) return;
            bool unfinished = _backend != null;
            ReleaseResources();
            State = RecorderState.Disposed;
            if (unfinished)
                Complete(new RecorderException(RecorderErrorCode.Disposed,
                    "The recorder was disposed before the file was finished. The partial file was deleted."));
        }

        bool IsActive => State == RecorderState.Recording || State == RecorderState.Paused;

        void Begin(Camera camera, RenderTexture source)
        {
            if (State == RecorderState.Disposed)
                throw new RecorderException(RecorderErrorCode.Disposed, "The recorder was disposed.");
            if (_backend != null)
                throw new RecorderException(RecorderErrorCode.AlreadyRecording,
                    "This recorder is already recording. Stop it before starting again.");
            if (_useDriver && !Application.isPlaying)
                throw new RecorderException(RecorderErrorCode.NotSupported, "Recording needs Play mode.");

            BackendConfig config = BuildConfig();
            try
            {
                _camera = camera;
                _source = source;
                _recordsCamera = camera != null;
                _backend = _createBackend();
                CreateTextures(config.Width, config.Height);
                _commands = new CommandBuffer { name = "SSCR Encode" };
                _backend.Start(config, _encodeTexture);
            }
            catch
            {
                ReleaseResources();
                _completion = null;
                State = RecorderState.Failed;
                throw;
            }

            _outputPath = config.OutputPath;
            _framesWritten = 0;
            _framesDropped = 0;
            _userPaused = false;
            _systemPaused = false;
            _completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _clock.Start(_now(), _settings.FrameRate);
            _backend.SetClock(0, true);
            State = RecorderState.Recording;
            _nextListenerSearch = 0;
            _warnedAboutListener = false;
            AudioFramesWritten = AudioFramesLost = AudioFramesSilent = 0;
            FollowAudioListener();
            if (_useDriver) RecorderDriver.Add(this);
        }

        BackendConfig BuildConfig()
        {
            if (_settings.FrameRate < 1 || _settings.FrameRate > 240)
                throw new RecorderException(RecorderErrorCode.InvalidSettings,
                    $"FrameRate must be between 1 and 240, but is {_settings.FrameRate}.");
            if (_settings.VideoBitrate <= 0)
                throw new RecorderException(RecorderErrorCode.InvalidSettings,
                    $"VideoBitrate must be positive, but is {_settings.VideoBitrate}.");
            if (_settings.RecordAudio && _settings.AudioBitrate <= 0)
                throw new RecorderException(RecorderErrorCode.InvalidSettings,
                    $"AudioBitrate must be positive, but is {_settings.AudioBitrate}.");
            int sampleRate = _settings.RecordAudio ? AudioSettings.outputSampleRate : 0;
            if (_settings.RecordAudio && sampleRate <= 0)
                throw new RecorderException(RecorderErrorCode.NotSupported,
                    "RecordAudio needs Unity's audio system, which is disabled in this project.");

            return new BackendConfig
            {
                Width = EvenSize(_settings.Width, nameof(_settings.Width)),
                Height = EvenSize(_settings.Height, nameof(_settings.Height)),
                FrameRate = _settings.FrameRate,
                VideoBitrate = _settings.VideoBitrate,
                RecordAudio = _settings.RecordAudio,
                AudioBitrate = _settings.AudioBitrate,
                AudioSampleRate = sampleRate,
                GameVolume = 1,
                MicrophoneVolume = 1,
                OutputPath = ResolveOutputPath(_settings.OutputPath)
            };
        }

        static int EvenSize(int value, string name)
        {
            if (value < 2)
                throw new RecorderException(RecorderErrorCode.InvalidSettings, $"{name} must be at least 2, but is {value}.");
            if ((value & 1) == 0) return value;
            Debug.LogWarning($"[CameraRecorder] {name} must be even. Using {value - 1} instead of {value}.");
            return value - 1;
        }

        static string ResolveOutputPath(string requested)
        {
            try
            {
                string path = string.IsNullOrEmpty(requested)
                    ? Path.Combine(Application.persistentDataPath, "CameraRecorder",
                        $"rec_{DateTime.Now:yyyyMMdd_HHmmss_fff}.mp4")
                    : Path.GetFullPath(requested);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (File.Exists(path))
                    throw new RecorderException(RecorderErrorCode.OutputFileExists, $"The file already exists: {path}");
                return path;
            }
            catch (Exception e) when (!(e is RecorderException))
            {
                throw new RecorderException(RecorderErrorCode.OutputPathInvalid,
                    $"Cannot write to '{requested}': {e.Message}");
            }
        }

        void CreateTextures(int width, int height)
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;

            if (_recordsCamera)
            {
                _cameraTarget = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32,
                    RenderTextureReadWrite.Default)
                {
                    name = "SSCR Camera",
                    antiAliasing = Mathf.Max(1, QualitySettings.antiAliasing)
                };
                RequireCreated(_cameraTarget);
            }

            // The bytes in this texture are what the encoder receives, so they are always
            // gamma-encoded: by the sRGB format in Linear projects, by the content in Gamma ones.
            _encodeTexture = new RenderTexture(width, height, 0, _backend.SourceFormat(linear))
            {
                name = "SSCR Encode"
            };
            RequireCreated(_encodeTexture);
        }

        static void RequireCreated(RenderTexture texture)
        {
            if (!texture.Create())
                throw new RecorderException(RecorderErrorCode.UnsupportedTexture,
                    $"Could not create a {texture.width}x{texture.height} texture.");
        }

        /// <summary>Called at the end of every frame. Allocates nothing.</summary>
        internal void Capture()
        {
            if (State != RecorderState.Recording) return;

            using (s_captureMarker.Auto())
            {
                if (_recordsCamera ? _camera == null : _source == null)
                {
                    Interrupt("The recorded camera or texture was destroyed.");
                    return;
                }

                // Ask the clock on a copy: if the encoder is still opening, this tick must not count.
                FrameClock clock = _clock;
                if (!clock.TryTick(_now(), out double timestamp)) return;

                FrameRequest request = _backend.TryBeginFrame(timestamp);
                if (request == FrameRequest.NotReady || request == FrameRequest.Closed) return;
                _clock = clock;
                if (request == FrameRequest.Dropped) return;

                bool submitted = false;
                try
                {
                    if (_recordsCamera) RenderCamera();
                    Submit(_recordsCamera ? _cameraTarget : _source);
                    submitted = true;
                }
                finally
                {
                    if (!submitted) _backend.AbortFrame();
                }
            }
        }

        void RenderCamera()
        {
            using (s_cameraMarker.Auto())
            {
                RenderTexture previous = _camera.targetTexture;
                _camera.targetTexture = _cameraTarget;
                try
                {
                    _camera.Render();
                }
                finally
                {
                    _camera.targetTexture = previous;
                }
            }
        }

        void Submit(RenderTexture source)
        {
            using (s_submitMarker.Auto())
            {
                // Unity stores render textures bottom row first; video expects the top row first.
                _commands.Clear();
                _commands.Blit(source, _encodeTexture, new Vector2(1, -1), new Vector2(0, 1));
                _backend.EndFrame(_commands);
                Graphics.ExecuteCommandBuffer(_commands);
            }
        }

        /// <summary>Called every frame to pick up progress from the native side.</summary>
        internal void Poll()
        {
            if (_backend == null) return;

            using (s_pollMarker.Auto())
            {
                BackendStatus status = _backend.GetStatus();
                _framesWritten = status.FramesWritten;
                _framesDropped = status.FramesDropped;
                AudioFramesWritten = status.AudioFramesWritten;
                AudioFramesLost = status.AudioFramesLost;
                AudioFramesSilent = status.AudioFramesSilent;
                if (IsActive) FollowAudioListener();

                switch (status.State)
                {
                    case BackendState.Finishing:
                        if (IsActive) State = RecorderState.Interrupted;
                        break;
                    case BackendState.Completed:
                        RecorderState final = State == RecorderState.Stopping
                            ? RecorderState.Stopped
                            : RecorderState.Interrupted;
                        if (AudioFramesLost > 0)
                            Debug.LogWarning($"[CameraRecorder] {AudioFramesLost} audio samples were lost and replaced by silence.");
                        ReleaseResources();
                        State = final;
                        _completion.TrySetResult(_outputPath);
                        break;
                    case BackendState.Failed:
                        var error = new RecorderException(status.ErrorCode, _backend.GetErrorMessage());
                        // StopAsync delivers the error. Log it too when nobody is waiting yet.
                        if (State != RecorderState.Stopping) Debug.LogError($"[CameraRecorder] {error.Message}");
                        ReleaseResources();
                        State = RecorderState.Failed;
                        Complete(error);
                        break;
                }
            }
        }

        internal void SetSystemPaused(bool paused)
        {
            if (!IsActive) return;
            _systemPaused = paused;
            ApplyPause();
            if (paused) _backend.AppPaused(_clock.Elapsed(_now()));
        }

        void ApplyPause()
        {
            if (_userPaused || _systemPaused)
            {
                _clock.Pause(_now());
                State = RecorderState.Paused;
            }
            else
            {
                _clock.Resume(_now());
                State = RecorderState.Recording;
            }
            _backend.SetClock(_clock.Elapsed(_now()), State == RecorderState.Recording);
        }

        void Interrupt(string reason)
        {
            Debug.LogWarning($"[CameraRecorder] Recording ended early: {reason}");
            State = RecorderState.Interrupted;
            StopBackend();
        }

        void StopBackend()
        {
            double elapsed = _clock.Elapsed(_now());
            _backend.SetClock(elapsed, false);
            _backend.Stop(elapsed);
        }

        /// <summary>
        /// Keeps the tap on the listener that is active now. While one works, this only checks it.
        /// </summary>
        void FollowAudioListener()
        {
            if (!_settings.RecordAudio || _audioTap != null && _audioTap.IsListening) return;
            double now = _now();
            if (now < _nextListenerSearch) return;
            _nextListenerSearch = now + ListenerSearchInterval;

            DetachAudioTap();
#pragma warning disable 618 // The replacement does not exist in Unity 2022.3.
            AudioListener[] listeners = UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None);
#pragma warning restore 618
            foreach (AudioListener listener in listeners)
            {
                if (!listener.isActiveAndEnabled) continue;
                _audioTap = AudioTap.Attach(listener, _backend);
                return;
            }
            if (_warnedAboutListener) return;
            _warnedAboutListener = true;
            Debug.LogWarning("[CameraRecorder] No active AudioListener found. The recording is silent until there is one.");
        }

        void DetachAudioTap()
        {
            if (_audioTap != null) _audioTap.Detach();
            _audioTap = null;
        }

        void RequireActive(string action)
        {
            if (!IsActive)
                throw new RecorderException(RecorderErrorCode.NotRecording,
                    $"Cannot {action} while the recorder is {State}.");
        }

        void Complete(RecorderException error)
        {
            _completion.TrySetException(error);
            // Mark the exception as seen, so an ignored task does not raise a second report later.
            _ = _completion.Task.Exception;
        }

        void ReleaseResources()
        {
            if (_useDriver) RecorderDriver.Remove(this);
            DetachAudioTap();
            _backend?.Dispose();
            _backend = null;
            _commands?.Release();
            _commands = null;
            DestroyTexture(ref _cameraTarget);
            DestroyTexture(ref _encodeTexture);
            _camera = null;
            _source = null;
        }

        static void DestroyTexture(ref RenderTexture texture)
        {
            if (texture == null) return;
            texture.Release();
            if (Application.isPlaying) UnityEngine.Object.Destroy(texture);
            else UnityEngine.Object.DestroyImmediate(texture);
            texture = null;
        }

        static double RealtimeSeconds() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    }
}
