using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace SunShine.CameraRecorder
{
    /// <summary>
    /// Records cameras or a RenderTexture to an MP4 file. Use it from the main thread.
    /// One instance records one file at a time and can be started again after it stops.
    /// </summary>
    public sealed class CameraRecorder : IDisposable
    {
        static readonly ProfilerMarker s_captureMarker = new ProfilerMarker("SSCR.Capture");
        static readonly ProfilerMarker s_cameraMarker = new ProfilerMarker("SSCR.CameraRender");
        static readonly ProfilerMarker s_submitMarker = new ProfilerMarker("SSCR.Submit");
        static readonly ProfilerMarker s_pollMarker = new ProfilerMarker("SSCR.Poll");

        const double ListenerSearchInterval = 0.5;
        const int DefaultSampleRate = 48000;
        const float MaxVolume = 2;
        const int PermissionPollMilliseconds = 50;
        const int FinishPollMilliseconds = 5;

        readonly RecorderSettings _settings;
        readonly Func<IRecorderBackend> _createBackend;
        readonly Func<double> _now;
        readonly bool _useDriver;

        IRecorderBackend _backend;
        AudioTap _audioTap;
        double _nextListenerSearch;
        bool _warnedAboutListener;
        CommandBuffer _commands;
        CameraRig _cameras; // null while a RenderTexture is recorded
        RenderTexture _source;
        RenderTexture _cameraTarget;
        RenderTexture _encodeTexture;
        FrameClock _clock;
        TaskCompletionSource<string> _completion;
        string _outputPath;
        string _galleryFolder;
        bool _savingToGallery;
        bool _userPaused;
        bool _systemPaused;
        bool _editorPaused;
        bool _stopRequested;
        double _finalElapsed;
        RecorderState _reportedState = RecorderState.Idle;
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

        /// <summary>The optional features that work on this device.</summary>
        public static RecorderCapabilities Capabilities => RecorderBackendFactory.Capabilities;

        /// <summary>
        /// Asks the user for the microphone if that has not happened yet, and returns true when it may
        /// be recorded. The system asks only once. Later the user can change it in the system settings.
        /// </summary>
        public static Task<bool> RequestMicrophonePermissionAsync() =>
            (Capabilities & RecorderCapabilities.Microphone) == 0
                ? Task.FromResult(false)
                : RequestMicrophonePermissionAsync(RecorderBackendFactory.Create());

        internal static async Task<bool> RequestMicrophonePermissionAsync(IRecorderBackend backend)
        {
            if (backend.MicrophonePermission == BackendPermission.NotAsked) backend.RequestMicrophonePermission();
            while (backend.MicrophonePermission == BackendPermission.NotAsked)
                await Task.Delay(PermissionPollMilliseconds);
            return backend.MicrophonePermission == BackendPermission.Granted;
        }

        /// <summary>
        /// Paths of the finished recordings in a folder like RecorderSettings.FolderName, the newest
        /// first. Files that are still being written are left out.
        /// </summary>
        public static string[] FindRecordings(string folderName) => OutputPath.Find(folderName);

        public RecorderState State { get; private set; } = RecorderState.Idle;

        /// <summary>
        /// The state changed. All events are raised on the main thread, and none is raised by Dispose.
        /// </summary>
        public event Action<RecorderState> StateChanged;

        /// <summary>
        /// The file with this path is finished, after StopAsync, at the time limit or because the
        /// recording was interrupted.
        /// </summary>
        public event Action<string> Completed;

        /// <summary>
        /// The recording failed after it had started, and there is no file. Start throws its errors
        /// and does not raise this.
        /// </summary>
        public event Action<RecorderException> Failed;

        /// <summary>
        /// The codec of the current or last file. It can differ from RecorderSettings.Codec, and is
        /// final when the first frame was captured.
        /// </summary>
        public RecorderCodec ActualCodec { get; private set; }

        /// <summary>
        /// Where the copy of the last file is (iOS: its identifier in Photos), when Completed is raised or StopAsync returns. Null
        /// without RecorderSettings.SaveToGallery or when the copy failed.
        /// </summary>
        public string GalleryPath { get; private set; }

        /// <summary>Why the last file could not be copied to the gallery. Null when it was.</summary>
        public RecorderException GalleryError { get; private set; }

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

        /// <summary>Recorded time of the current or last file in seconds, without pauses.</summary>
        public double ElapsedSeconds => IsActive ? LimitedElapsed() : _finalElapsed;

        /// <summary>
        /// Starts recording a camera. The camera is rendered a second time into the recording.
        /// Screen Space - Overlay canvases are not part of any camera and are not recorded.
        /// </summary>
        public void Start(Camera camera)
        {
            if (camera == null) throw new ArgumentNullException(nameof(camera));
            Begin(() => CameraRig.One(camera), null);
        }

        /// <summary>
        /// Records several cameras into one video, in the order of their depth and each in its viewport,
        /// as on the screen. A camera that is disabled is left out until it is enabled again. The
        /// recording ends when all of them are destroyed. With URP, a base camera brings its stack.
        /// </summary>
        public void Start(IReadOnlyList<Camera> cameras)
        {
            if (cameras == null) throw new ArgumentNullException(nameof(cameras));
            Begin(() => CameraRig.Many(cameras), null);
        }

        /// <summary>
        /// Records every camera that draws to the first display, also those that appear later.
        /// Screen Space - Overlay canvases are not drawn by a camera and not in the video.
        /// </summary>
        public void StartAllCameras() => Begin(CameraRig.All, null);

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
            ReportState();
        }

        public void Resume()
        {
            RequireActive("resume");
            _userPaused = false;
            ApplyPause();
            ReportState();
        }

        /// <summary>
        /// Finishes the file and returns its path. Also returns it when the recording has already
        /// ended by itself. Await it; blocking on the task from the main thread would deadlock.
        /// </summary>
        public Task<string> StopAsync()
        {
            // The app may have been interrupted since the last poll.
            if (IsActive) Poll();

            switch (State)
            {
                case RecorderState.Recording:
                case RecorderState.Paused:
                    _stopRequested = true;
                    Task<string> task = _completion.Task;
                    State = RecorderState.Stopping;
                    StopBackend(LimitedElapsed());
                    ReportState();
                    return task;
                case RecorderState.Stopping:
                    _stopRequested = true;
                    return _completion.Task;
                case RecorderState.Stopped when !_stopRequested: // the time limit ended it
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
            string finishedPath = _savingToGallery ? _outputPath : null; // the copy goes on without us
            ReleaseResources();
            State = RecorderState.Disposed;
            if (finishedPath != null) _completion.TrySetResult(finishedPath);
            else if (unfinished)
                Complete(new RecorderException(RecorderErrorCode.Disposed,
                    "The recorder was disposed before the file was finished. The partial file was deleted."));
        }

        bool IsActive => State == RecorderState.Recording || State == RecorderState.Paused;

        void Begin(Func<CameraRig> createCameras, RenderTexture source)
        {
            if (State == RecorderState.Disposed)
                throw new RecorderException(RecorderErrorCode.Disposed, "The recorder was disposed.");
            if (_backend != null)
                throw new RecorderException(RecorderErrorCode.AlreadyRecording,
                    "This recorder is already recording. Stop it before starting again.");
            if (_useDriver && !Application.isPlaying)
                throw new RecorderException(RecorderErrorCode.NotSupported, "Recording needs Play mode.");

            CameraRig cameras = createCameras?.Invoke(); // may refuse the cameras, before a file exists
            string galleryFolder = _settings.SaveToGallery ? OutputPath.CleanFolder(_settings.FolderName) : null;
            BackendConfig config = BuildConfig();
            _outputPath = config.OutputPath;
            try
            {
                _cameras = cameras;
                _source = source;
                _backend = _createBackend();
                if (config.RecordMicrophone) RequireMicrophone(_backend);
                ActualCodec = config.VideoCodec;
                if (config.VideoCodec == RecorderCodec.Hevc && (_backend.Capabilities & RecorderCapabilities.Hevc) == 0)
                {
                    FallBackToH264();
                    config.VideoCodec = ActualCodec;
                }
                CreateTextures(config.Width, config.Height);
                _commands = new CommandBuffer { name = "SSCR Encode" };
                _backend.Start(config, _encodeTexture);
            }
            catch
            {
                ReleaseResources();
                _completion = null;
                State = RecorderState.Failed;
                ReportState();
                throw;
            }

            _galleryFolder = galleryFolder;
            GalleryPath = null;
            GalleryError = null;
            _framesWritten = 0;
            _framesDropped = 0;
            _userPaused = false;
            _systemPaused = false;
            _editorPaused = _useDriver && RecorderDriver.EditorPaused;
            _stopRequested = false;
            _finalElapsed = 0;
            _completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _clock.Start(_now(), _settings.FrameRate);
            _backend.SetClock(0, true);
            State = RecorderState.Recording;
            _nextListenerSearch = 0;
            _warnedAboutListener = false;
            AudioFramesWritten = AudioFramesLost = AudioFramesSilent = 0;
            FollowAudioListener();
            if (_useDriver) RecorderDriver.Add(this);
            if (_editorPaused) ApplyPause();
            ReportState();
        }

        BackendConfig BuildConfig()
        {
            if (_settings.FrameRate < 1 || _settings.FrameRate > 240)
                throw new RecorderException(RecorderErrorCode.InvalidSettings,
                    $"FrameRate must be between 1 and 240, but is {_settings.FrameRate}.");
            if (_settings.VideoBitrate <= 0)
                throw new RecorderException(RecorderErrorCode.InvalidSettings,
                    $"VideoBitrate must be positive, but is {_settings.VideoBitrate}.");
            bool hasSound = _settings.RecordAudio || _settings.RecordMicrophone;
            if (hasSound && _settings.AudioBitrate <= 0)
                throw new RecorderException(RecorderErrorCode.InvalidSettings,
                    $"AudioBitrate must be positive, but is {_settings.AudioBitrate}.");
            if (!(_settings.MaxDurationSeconds >= 0))
                throw new RecorderException(RecorderErrorCode.InvalidSettings,
                    $"MaxDurationSeconds must be 0 or more, but is {_settings.MaxDurationSeconds}.");
            RequireVolume(_settings.GameVolume, nameof(_settings.GameVolume));
            RequireVolume(_settings.MicrophoneVolume, nameof(_settings.MicrophoneVolume));
            int sampleRate = _settings.RecordAudio ? AudioSettings.outputSampleRate : hasSound ? DefaultSampleRate : 0;
            if (_settings.RecordAudio && sampleRate <= 0)
                throw new RecorderException(RecorderErrorCode.NotSupported,
                    "RecordAudio needs Unity's audio system, which is disabled in this project.");

            return new BackendConfig
            {
                Width = EvenSize(_settings.Width, nameof(_settings.Width)),
                Height = EvenSize(_settings.Height, nameof(_settings.Height)),
                FrameRate = _settings.FrameRate,
                VideoBitrate = _settings.VideoBitrate,
                VideoCodec = _settings.Codec,
                RecordAudio = _settings.RecordAudio,
                RecordMicrophone = _settings.RecordMicrophone,
                AudioBitrate = _settings.AudioBitrate,
                AudioSampleRate = sampleRate,
                GameVolume = _settings.GameVolume,
                MicrophoneVolume = _settings.MicrophoneVolume,
                OutputPath = OutputPath.Reserve(_settings)
            };
        }

        void FallBackToH264()
        {
            ActualCodec = RecorderCodec.H264;
            Debug.LogWarning("[CameraRecorder] This device cannot record HEVC with these settings. Recording H.264 instead.");
        }

        static void RequireVolume(float value, string name)
        {
            if (!(value >= 0 && value <= MaxVolume))
                throw new RecorderException(RecorderErrorCode.InvalidSettings,
                    $"{name} must be between 0 and {MaxVolume}, but is {value}.");
        }

        static void RequireMicrophone(IRecorderBackend backend)
        {
            if ((backend.Capabilities & RecorderCapabilities.Microphone) == 0)
                throw new RecorderException(RecorderErrorCode.NotSupported,
                    $"The microphone cannot be recorded on {Application.platform} yet.");
            switch (backend.MicrophonePermission)
            {
                case BackendPermission.Granted:
                    return;
                case BackendPermission.NotAsked:
                    throw new RecorderException(RecorderErrorCode.MicrophonePermissionDenied,
                        "The user was not asked yet. Await CameraRecorder.RequestMicrophonePermissionAsync before Start.");
                case BackendPermission.NotDeclared:
                    throw new RecorderException(RecorderErrorCode.MicrophonePermissionDenied,
                        "Fill in Microphone Usage Description in the Player Settings and build the app again.");
                default:
                    throw new RecorderException(RecorderErrorCode.MicrophonePermissionDenied,
                        "The user did not allow the microphone. It can be changed in the system's privacy settings.");
            }
        }

        static int EvenSize(int value, string name)
        {
            if (value < 2)
                throw new RecorderException(RecorderErrorCode.InvalidSettings, $"{name} must be at least 2, but is {value}.");
            if ((value & 1) == 0) return value;
            Debug.LogWarning($"[CameraRecorder] {name} must be even. Using {value - 1} instead of {value}.");
            return value - 1;
        }

        void CreateTextures(int width, int height)
        {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;

            if (_cameras != null)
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
                if (_cameras != null ? !_cameras.IsAlive : _source == null)
                {
                    Interrupt("The recorded cameras or texture were destroyed.");
                    return;
                }

                if (_settings.MaxDurationSeconds > 0 && _clock.Elapsed(_now()) >= _settings.MaxDurationSeconds)
                {
                    State = RecorderState.Stopping;
                    StopBackend(_settings.MaxDurationSeconds);
                    ReportState();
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
                    if (_cameras != null)
                        using (s_cameraMarker.Auto()) _cameras.Render(_cameraTarget);
                    Submit(_cameras != null ? _cameraTarget : _source);
                    submitted = true;
                }
                finally
                {
                    if (!submitted) _backend.AbortFrame();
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
                if (status.VideoCodec != ActualCodec) FallBackToH264(); // the encoder refused the settings
                if (IsActive) FollowAudioListener();

                switch (status.State)
                {
                    case BackendState.Finishing:
                        if (!IsActive) break;
                        _finalElapsed = LimitedElapsed();
                        State = RecorderState.Interrupted;
                        ReportState();
                        break;
                    case BackendState.Completed when IsActive && _galleryFolder != null: // ended by itself
                        _finalElapsed = LimitedElapsed();
                        State = RecorderState.Interrupted;
                        ReportState();
                        break;
                    case BackendState.Completed:
                        if (!GalleryIsDone()) break;
                        RecorderState final = State == RecorderState.Stopping
                            ? RecorderState.Stopped
                            : RecorderState.Interrupted;
                        if (AudioFramesLost > 0)
                            Debug.LogWarning($"[CameraRecorder] {AudioFramesLost} audio samples were lost and replaced by silence.");
                        if (IsActive) _finalElapsed = LimitedElapsed();
                        string path = _outputPath;
                        ReleaseResources();
                        State = final;
                        _completion.TrySetResult(path);
                        ReportState();
                        Raise(Completed, path);
                        break;
                    case BackendState.Failed:
                        var error = new RecorderException(status.ErrorCode, _backend.GetErrorMessage());
                        // StopAsync delivers the error. Log it too when nobody is waiting yet.
                        if (!_stopRequested) Debug.LogError($"[CameraRecorder] {error.Message}");
                        if (IsActive) _finalElapsed = LimitedElapsed();
                        ReleaseResources();
                        State = RecorderState.Failed;
                        Complete(error);
                        ReportState();
                        Raise(Failed, error);
                        break;
                }
            }
        }

        /// <summary>Starts the copy at the first call. True when nothing is left to wait for.</summary>
        bool GalleryIsDone()
        {
            if (_galleryFolder == null) return true;
            string path = null;
            RecorderException error = null;
            if ((_backend.Capabilities & RecorderCapabilities.SaveToGallery) == 0)
                error = new RecorderException(RecorderErrorCode.NotSupported,
                    $"Saving to the gallery does not work on {Application.platform} yet.");
            else if (!_savingToGallery)
            {
                _backend.SaveToGallery(_outputPath, _galleryFolder);
                _savingToGallery = true;
                return false;
            }
            else if (!_backend.TryGetSaveResult(out path, out error)) return false;

            GalleryPath = path;
            GalleryError = error;
            if (error != null) Debug.LogWarning($"[CameraRecorder] The recording is not in the gallery: {error.Message}");
            return true;
        }

        /// <summary>
        /// Stops and blocks until the file is finished or the time is over. Only for the editor, when
        /// Play mode ends and there are no more frames to wait in.
        /// </summary>
        internal void FinishNow(double timeoutSeconds)
        {
            if (_backend == null) return;
            bool wasRequested = _stopRequested;
            Task<string> stop = StopAsync();
            double deadline = _now() + timeoutSeconds;
            while (_backend != null && _now() < deadline)
            {
                if (_useDriver) GL.Flush(); // the last frames may still be waiting for the GPU
                Thread.Sleep(FinishPollMilliseconds);
                Poll();
            }
            if (_backend != null)
                Debug.LogWarning($"[CameraRecorder] The recording was not finished after {timeoutSeconds:0} seconds.");
            else if (stop.IsFaulted && !wasRequested) // nobody else reports it
                Debug.LogError($"[CameraRecorder] {stop.Exception.InnerException.Message}");
        }

        internal void SetSystemPaused(bool paused)
        {
            if (!IsActive) return;
            _systemPaused = paused;
            ApplyPause();
            if (paused) _backend.AppPaused(_clock.Elapsed(_now()));
            ReportState();
        }

        /// <summary>The Pause button of the Unity editor. The app itself goes on, so the backend is not told.</summary>
        internal void SetEditorPaused(bool paused)
        {
            if (!IsActive) return;
            _editorPaused = paused;
            ApplyPause();
            ReportState();
        }

        void ApplyPause()
        {
            if (_userPaused || _systemPaused || _editorPaused)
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
            StopBackend(LimitedElapsed());
            ReportState();
        }

        /// <summary>Recorded time, which passes the limit for a moment before the recording stops.</summary>
        double LimitedElapsed()
        {
            double elapsed = _clock.Elapsed(_now());
            return _settings.MaxDurationSeconds > 0 ? Math.Min(elapsed, _settings.MaxDurationSeconds) : elapsed;
        }

        /// <summary>Raises StateChanged. Call it last, because a handler may call any method.</summary>
        void ReportState()
        {
            if (State == _reportedState) return;
            _reportedState = State;
            Raise(StateChanged, State);
        }

        /// <summary>An exception in a handler is logged and does not disturb the recording.</summary>
        static void Raise<T>(Action<T> handlers, T value)
        {
            try
            {
                handlers?.Invoke(value);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        void StopBackend(double elapsed)
        {
            _finalElapsed = elapsed;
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
            _savingToGallery = false;
            OutputPath.Release(_outputPath);
            _outputPath = null;
            _commands?.Release();
            _commands = null;
            DestroyTexture(ref _cameraTarget);
            DestroyTexture(ref _encodeTexture);
            _cameras?.Dispose();
            _cameras = null;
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
