using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace SunShine.CameraRecorder.Tests
{
    public class CameraRecorderTests
    {
        sealed class FakeBackend : IRecorderBackend
        {
            public BackendConfig Config;
            public BackendStatus Status;
            public FrameRequest NextRequest = FrameRequest.Accepted;
            public int Submitted;
            public double StoppedAt = -1;
            public bool CompletesOnStop;
            public bool Disposed;
            public double ClockElapsed = -1;
            public bool ClockRunning;
            public int AudioCalls;

            public double AppPausedAt = -1;
            public RecorderCapabilities Capabilities { get; set; }
            public BackendPermission MicrophonePermission { get; set; }
            public BackendPermission Answer;
            public void RequestMicrophonePermission() => MicrophonePermission = Answer;
            public GraphicsFormat SourceFormat(bool linear) => GraphicsFormat.R8G8B8A8_UNorm;
            public void AppPaused(double elapsed) => AppPausedAt = elapsed;

            public void Start(in BackendConfig config, RenderTexture source)
            {
                Config = config;
                Status.VideoCodec = config.VideoCodec;
                Status.State = BackendState.Recording;
            }

            public FrameRequest TryBeginFrame(double timestamp) => NextRequest;
            public void EndFrame(CommandBuffer commands) => Submitted++;
            public void AbortFrame() { }

            public void SetClock(double elapsed, bool running)
            {
                ClockElapsed = elapsed;
                ClockRunning = running;
            }

            public void WriteAudio(float[] samples, int channels, int sampleRate) => AudioCalls++;

            public void Stop(double endTimestamp)
            {
                StoppedAt = endTimestamp;
                Status.State = CompletesOnStop ? BackendState.Completed : BackendState.Finishing;
            }

            public BackendStatus GetStatus() => Status;
            public string GetErrorMessage() => "fake error";

            public string SavedPath, SavedFolder, SaveResult;
            public RecorderException SaveError;

            public void SaveToGallery(string path, string folder) => (SavedPath, SavedFolder) = (path, folder);

            public bool TryGetSaveResult(out string galleryPath, out RecorderException error)
            {
                (galleryPath, error) = (SaveResult, SaveError);
                return SaveResult != null || SaveError != null;
            }
            public void Dispose() => Disposed = true;
        }

        FakeBackend _backend;
        RecorderCapabilities _capabilities;
        BackendPermission _permission;
        RenderTexture _source;
        CameraRecorder _recorder;
        double _now;
        string _path;

        [SetUp]
        public void SetUp()
        {
            _now = 10;
            _capabilities = RecorderCapabilities.Microphone;
            _permission = BackendPermission.Granted;
            _source = new RenderTexture(64, 64, 0);
            _source.Create();
            _path = Path.Combine(Application.temporaryCachePath, Guid.NewGuid() + ".mp4");
        }

        [TearDown]
        public void TearDown()
        {
            _recorder?.Dispose();
            _recorder = null;
            _source.Release();
            UnityEngine.Object.DestroyImmediate(_source);
            File.Delete(_path);
        }

        CameraRecorder Create(RecorderSettings settings = null)
        {
            settings ??= new RecorderSettings { Width = 64, Height = 64 };
            settings.OutputPath ??= _path;
            _recorder = new CameraRecorder(settings, () => _backend = new FakeBackend
            {
                Capabilities = _capabilities, MicrophonePermission = _permission
            }, () => _now, false);
            return _recorder;
        }

        static RecorderErrorCode CodeOf(Task<string> task)
        {
            Assert.IsTrue(task.IsFaulted, "task should have failed");
            return ((RecorderException)task.Exception.InnerException).Code;
        }

        static RecorderErrorCode CodeOf(TestDelegate action) => Assert.Throws<RecorderException>(action).Code;

        static RecorderSettings WithMicrophone() => new RecorderSettings { Width = 64, Height = 64, RecordMicrophone = true };

        [Test]
        public void MicrophoneSettingsReachTheBackend()
        {
            RecorderSettings settings = WithMicrophone();
            settings.GameVolume = 0.5f;
            settings.MicrophoneVolume = 1.5f;
            Create(settings).Start(_source);
            Assert.IsTrue(_backend.Config.RecordMicrophone);
            Assert.IsFalse(_backend.Config.RecordAudio);
            Assert.AreEqual((0.5f, 1.5f), (_backend.Config.GameVolume, _backend.Config.MicrophoneVolume));
            Assert.AreEqual(48000, _backend.Config.AudioSampleRate, "the game's sound is not needed");
        }

        [TestCase(BackendPermission.NotAsked, "RequestMicrophonePermissionAsync")]
        [TestCase(BackendPermission.Denied, "privacy settings")]
        [TestCase(BackendPermission.NotDeclared, "Usage Description")]
        public void MissingPermissionIsExplained(int permission, string hint)
        {
            _permission = (BackendPermission)permission;
            CameraRecorder recorder = Create(WithMicrophone());
            var error = Assert.Throws<RecorderException>(() => recorder.Start(_source));
            Assert.AreEqual(RecorderErrorCode.MicrophonePermissionDenied, error.Code);
            StringAssert.Contains(hint, error.Message);
            Assert.IsTrue(_backend.Disposed);
        }

        [Test]
        public void MicrophoneIsRefusedWhereItDoesNotWork()
        {
            _capabilities = RecorderCapabilities.None;
            CameraRecorder recorder = Create(WithMicrophone());
            Assert.AreEqual(RecorderErrorCode.NotSupported, CodeOf(() => recorder.Start(_source)));
        }

        [TestCase(-0.1f)]
        [TestCase(2.1f)]
        [TestCase(float.NaN)]
        public void VolumeOutOfRangeIsRejected(float volume)
        {
            CameraRecorder recorder = Create(new RecorderSettings { Width = 64, Height = 64, MicrophoneVolume = volume });
            Assert.AreEqual(RecorderErrorCode.InvalidSettings, CodeOf(() => recorder.Start(_source)));
        }

        [TestCase(BackendPermission.Granted, true)]
        [TestCase(BackendPermission.Denied, false)]
        public void PermissionRequestReturnsTheAnswer(int answer, bool allowed)
        {
            var backend = new FakeBackend { Answer = (BackendPermission)answer };
            Task<bool> task = CameraRecorder.RequestMicrophonePermissionAsync(backend);
            Assert.IsTrue(task.IsCompleted);
            Assert.AreEqual(allowed, task.Result);
        }

        static RecorderSettings WithHevc() => new RecorderSettings { Width = 64, Height = 64, Codec = RecorderCodec.Hevc };

        [Test]
        public void HevcReachesTheBackend()
        {
            _capabilities = RecorderCapabilities.Hevc;
            CameraRecorder recorder = Create(WithHevc());
            recorder.Start(_source);
            recorder.Poll();
            Assert.AreEqual(RecorderCodec.Hevc, _backend.Config.VideoCodec);
            Assert.AreEqual(RecorderCodec.Hevc, recorder.ActualCodec);
        }

        [Test]
        public void HevcBecomesH264WhereItDoesNotWork()
        {
            CameraRecorder recorder = Create(WithHevc());
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("H.264 instead"));
            recorder.Start(_source);
            recorder.Poll();
            Assert.AreEqual(RecorderCodec.H264, _backend.Config.VideoCodec);
            Assert.AreEqual(RecorderCodec.H264, recorder.ActualCodec);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void EncoderMayStillRefuseHevc()
        {
            _capabilities = RecorderCapabilities.Hevc;
            CameraRecorder recorder = Create(WithHevc());
            recorder.Start(_source);
            _backend.Status.VideoCodec = RecorderCodec.H264;
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("H.264 instead"));
            recorder.Poll();
            recorder.Poll();
            Assert.AreEqual(RecorderCodec.H264, recorder.ActualCodec);
            LogAssert.NoUnexpectedReceived(); // one warning only
        }

        CameraRecorder RecordToGallery(string folder = "A\\B")
        {
            CameraRecorder recorder = Create(new RecorderSettings
                { Width = 64, Height = 64, SaveToGallery = true, FolderName = folder });
            recorder.Start(_source);
            return recorder;
        }

        [Test]
        public void CompletedWaitsForTheGallery()
        {
            _capabilities = RecorderCapabilities.SaveToGallery;
            CameraRecorder recorder = RecordToGallery();
            string completed = null;
            recorder.Completed += path => completed = path + " " + recorder.GalleryPath;
            Task<string> task = recorder.StopAsync();
            _backend.Status.State = BackendState.Completed;
            recorder.Poll();
            recorder.Poll();
            Assert.AreEqual((_path, "A/B"), (_backend.SavedPath, _backend.SavedFolder));
            Assert.AreEqual((RecorderState.Stopping, false), (recorder.State, task.IsCompleted));
            _backend.SaveResult = "/Movies/A/B/Clip.mp4";
            recorder.Poll();
            Assert.AreEqual(_path, task.Result);
            Assert.AreEqual(_path + " /Movies/A/B/Clip.mp4", completed);
            Assert.IsNull(recorder.GalleryError);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RecordingIsKeptWithoutTheGallery(bool supported)
        {
            _capabilities = supported ? RecorderCapabilities.SaveToGallery : RecorderCapabilities.None;
            CameraRecorder recorder = RecordToGallery();
            _backend.SaveError = new RecorderException(RecorderErrorCode.SaveToGalleryFailed, "disk full");
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("not in the gallery"));
            Task<string> task = recorder.StopAsync();
            _backend.Status.State = BackendState.Completed;
            recorder.Poll();
            recorder.Poll();
            Assert.AreEqual(_path, task.Result);
            Assert.AreEqual(RecorderState.Stopped, recorder.State);
            Assert.IsNull(recorder.GalleryPath);
            Assert.AreEqual(supported ? RecorderErrorCode.SaveToGalleryFailed : RecorderErrorCode.NotSupported, recorder.GalleryError.Code);
        }

        [Test]
        public void DisposeDuringTheCopyKeepsTheFile()
        {
            _capabilities = RecorderCapabilities.SaveToGallery;
            CameraRecorder recorder = RecordToGallery();
            Task<string> task = recorder.StopAsync();
            _backend.Status.State = BackendState.Completed;
            recorder.Poll();
            recorder.Dispose();
            Assert.AreEqual(_path, task.Result);
        }

        [Test]
        public void InterruptedRecordingAlsoGoesToTheGallery()
        {
            _capabilities = RecorderCapabilities.SaveToGallery;
            CameraRecorder recorder = RecordToGallery();
            _backend.Status.State = BackendState.Completed;
            recorder.Poll();
            Assert.AreEqual(RecorderState.Interrupted, recorder.State);
            recorder.Poll();
            _backend.SaveResult = "copy";
            recorder.Poll();
            Assert.AreEqual((RecorderState.Interrupted, "copy"), (recorder.State, recorder.GalleryPath));
            Assert.AreEqual(_path, recorder.StopAsync().Result);
        }

        [Test]
        public void GalleryFolderIsChecked()
        {
            Create(new RecorderSettings { SaveToGallery = true, FolderName = "../Other" });
            Assert.AreEqual(RecorderErrorCode.OutputPathInvalid, CodeOf(() => _recorder.Start(_source)));
        }

        [Test]
        public void FindsFinishedRecordingsNewestFirst()
        {
            string folder = "Tests/" + Guid.NewGuid();
            Assert.IsEmpty(CameraRecorder.FindRecordings(folder));
            string directory = Path.Combine(Application.persistentDataPath, folder);
            Directory.CreateDirectory(directory);
            try
            {
                string Make(string name, int age)
                {
                    string path = Path.Combine(directory, name);
                    File.WriteAllText(path, "");
                    File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-age));
                    return new FileInfo(path).FullName;
                }
                string old = Make("a.mp4", 2), young = Make("b.mp4", 1);
                Make("c.txt", 0);
                var running = new RecorderSettings { Width = 64, Height = 64, OutputPath = Path.Combine(directory, "running.mp4") };
                Create(running).Start(_source);
                Make("running.mp4", 0);
                CollectionAssert.AreEqual(new[] { young, old }, CameraRecorder.FindRecordings(folder));
            }
            finally
            {
                _recorder.Dispose();
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void OddSizesRoundDownWithWarning()
        {
            LogAssert.Expect(LogType.Warning, "[CameraRecorder] Width must be even. Using 100 instead of 101.");
            LogAssert.Expect(LogType.Warning, "[CameraRecorder] Height must be even. Using 50 instead of 51.");
            Create(new RecorderSettings { Width = 101, Height = 51 }).Start(_source);
            Assert.AreEqual(100, _backend.Config.Width);
            Assert.AreEqual(50, _backend.Config.Height);
        }

        [Test]
        public void BadSettingsAreRejected()
        {
            Assert.AreEqual(RecorderErrorCode.InvalidSettings,
                CodeOf(() => Create(new RecorderSettings { Width = 1 }).Start(_source)));
            Assert.AreEqual(RecorderErrorCode.InvalidSettings,
                CodeOf(() => Create(new RecorderSettings { FrameRate = 0 }).Start(_source)));
            Assert.AreEqual(RecorderErrorCode.InvalidSettings,
                CodeOf(() => Create(new RecorderSettings { VideoBitrate = 0 }).Start(_source)));
            Assert.AreEqual(RecorderErrorCode.InvalidSettings,
                CodeOf(() => Create(new RecorderSettings { RecordAudio = true, AudioBitrate = 0 }).Start(_source)));
            Assert.AreEqual(RecorderErrorCode.InvalidSettings,
                CodeOf(() => Create(new RecorderSettings { MaxDurationSeconds = -1 }).Start(_source)));
        }

        [Test]
        public void ExistingFileIsNotOverwritten()
        {
            File.WriteAllText(_path, "keep me");
            Assert.AreEqual(RecorderErrorCode.OutputFileExists, CodeOf(() => Create().Start(_source)));
            Assert.AreEqual("keep me", File.ReadAllText(_path));
        }

        [Test]
        public void SecondStartFailsAndFirstContinues()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            FakeBackend first = _backend;
            Assert.AreEqual(RecorderErrorCode.AlreadyRecording, CodeOf(() => recorder.Start(_source)));
            Assert.AreEqual(RecorderState.Recording, recorder.State);
            Assert.AreSame(first, _backend);
            recorder.Capture();
            Assert.AreEqual(1, first.Submitted);
        }

        [Test]
        public void StopReturnsPathWhenBackendCompletes()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            _now += 2;
            Task<string> stop = recorder.StopAsync();
            Assert.AreEqual(2, _backend.StoppedAt, 1e-9);
            Assert.AreEqual(RecorderState.Stopping, recorder.State);
            Assert.AreSame(stop, recorder.StopAsync());

            FakeBackend used = _backend;
            used.Status.State = BackendState.Completed;
            recorder.Poll();
            Assert.AreEqual(_path, stop.Result);
            Assert.AreEqual(RecorderState.Stopped, recorder.State);
            Assert.IsTrue(used.Disposed);

            recorder.Start(_source);
            Assert.AreEqual(RecorderState.Recording, recorder.State);
        }

        [Test]
        public void BackendFailureReachesStopAsync()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            Task<string> stop = recorder.StopAsync();
            _backend.Status.State = BackendState.Failed;
            _backend.Status.ErrorCode = RecorderErrorCode.NoFrames;
            recorder.Poll();
            Assert.AreEqual(RecorderErrorCode.NoFrames, CodeOf(stop));
            Assert.AreEqual(RecorderState.Failed, recorder.State);
        }

        [Test]
        public void FailureWhileRecordingIsLoggedAndKeptForStop()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            _backend.Status.State = BackendState.Failed;
            _backend.Status.ErrorCode = RecorderErrorCode.EncodingFailed;
            LogAssert.Expect(LogType.Error, "[CameraRecorder] [EncodingFailed] fake error");
            recorder.Poll();
            Assert.AreEqual(RecorderErrorCode.EncodingFailed, CodeOf(recorder.StopAsync()));
        }

        [Test]
        public void NativeInterruptionKeepsTheFile()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            _backend.Status.State = BackendState.Completed; // finished in the background
            recorder.Poll();
            Assert.AreEqual(RecorderState.Interrupted, recorder.State);
            Assert.AreEqual(_path, recorder.StopAsync().Result);
        }

        [Test]
        public void SystemPauseDoesNotUndoUserPause()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            recorder.Pause();
            recorder.SetSystemPaused(true);
            recorder.SetSystemPaused(false);
            Assert.AreEqual(RecorderState.Paused, recorder.State);
            recorder.Resume();
            Assert.AreEqual(RecorderState.Recording, recorder.State);
        }

        [Test]
        public void EditorPauseStopsTheClockAndKeepsUserPause()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            _now += 2;
            recorder.SetEditorPaused(true);
            Assert.AreEqual((2.0, false), (_backend.ClockElapsed, _backend.ClockRunning));
            Assert.AreEqual(-1, _backend.AppPausedAt);
            _now += 3;
            recorder.SetEditorPaused(false);
            Assert.AreEqual(RecorderState.Recording, recorder.State);
            Assert.AreEqual(2, recorder.ElapsedSeconds, 1e-9);
            recorder.Pause();
            recorder.SetEditorPaused(true);
            recorder.SetEditorPaused(false);
            Assert.AreEqual(RecorderState.Paused, recorder.State);
        }

        [Test]
        public void BackendLearnsWhenTheAppIsPaused()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            _now += 2;
            recorder.SetSystemPaused(true);
            Assert.AreEqual(2, _backend.AppPausedAt, 1e-9);
            _backend.Status.State = BackendState.Finishing; // Android finishes the file here
            recorder.Poll();
            Assert.AreEqual(RecorderState.Interrupted, recorder.State);
            recorder.SetSystemPaused(false);
            Assert.AreEqual(RecorderState.Interrupted, recorder.State);
        }

        [Test]
        public void AudioClockFollowsPauseAndStop()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            Assert.AreEqual((0.0, true), (_backend.ClockElapsed, _backend.ClockRunning));
            _now += 2;
            recorder.Pause();
            Assert.AreEqual(2, _backend.ClockElapsed, 1e-9);
            Assert.IsFalse(_backend.ClockRunning);
            _now += 5;
            recorder.Resume();
            Assert.AreEqual(2, _backend.ClockElapsed, 1e-9);
            Assert.IsTrue(_backend.ClockRunning);
            _now += 1;
            recorder.StopAsync();
            Assert.AreEqual(3, _backend.ClockElapsed, 1e-9);
            Assert.IsFalse(_backend.ClockRunning);
        }

        [Test]
        public void AudioTapFollowsTheActiveListener()
        {
            foreach (AudioListener other in Resources.FindObjectsOfTypeAll<AudioListener>()) other.enabled = false;
            var first = new GameObject("First", typeof(AudioListener));
            var second = new GameObject("Second", typeof(AudioListener));
            try
            {
                second.SetActive(false);
                CameraRecorder recorder = Create(new RecorderSettings { Width = 64, Height = 64, RecordAudio = true });
                recorder.Start(_source);
                Assert.IsTrue(_backend.Config.RecordAudio);
                Assert.Greater(_backend.Config.AudioSampleRate, 0);
                Assert.IsNotNull(first.GetComponent<AudioTap>());

                first.SetActive(false);
                second.SetActive(true);
                _now += 1;
                recorder.Poll();
                Assert.IsNull(first.GetComponent<AudioTap>());
                Assert.IsNotNull(second.GetComponent<AudioTap>());

                second.SetActive(false);
                LogAssert.Expect(LogType.Warning,
                    "[CameraRecorder] No active AudioListener found. The recording is silent until there is one.");
                _now += 1;
                recorder.Poll();
                _now += 1;
                recorder.Poll(); // warns only once

                recorder.Dispose();
                Assert.IsNull(second.GetComponent<AudioTap>());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }
        }

        [Test]
        public void NoAudioComponentWithoutRecordAudio()
        {
            var listener = new GameObject("Listener", typeof(AudioListener));
            try
            {
                Create().Start(_source);
                Assert.IsFalse(_backend.Config.RecordAudio);
                Assert.IsNull(listener.GetComponent<AudioTap>());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(listener);
            }
        }

        [Test]
        public void EncoderNotReadyDoesNotUseUpTheFirstFrame()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            _backend.NextRequest = FrameRequest.NotReady;
            recorder.Capture();
            _backend.NextRequest = FrameRequest.Accepted;
            recorder.Capture();
            Assert.AreEqual(1, _backend.Submitted);
        }

        [Test]
        public void DisposeWhileRecordingCancels()
        {
            CameraRecorder recorder = Create();
            recorder.Start(_source);
            Task<string> stop = recorder.StopAsync();
            FakeBackend used = _backend;
            recorder.Dispose();
            recorder.Dispose();
            Assert.IsTrue(used.Disposed);
            Assert.AreEqual(RecorderErrorCode.Disposed, CodeOf(stop));
            Assert.AreEqual(RecorderErrorCode.Disposed, CodeOf(recorder.StopAsync()));
            Assert.AreEqual(RecorderErrorCode.Disposed, CodeOf(() => recorder.Start(_source)));
        }

        [Test]
        public void FinishNowKeepsTheFile()
        {
            CameraRecorder recorder = Create();
            string completed = null;
            recorder.Completed += path => completed = path;
            recorder.Start(_source);
            _backend.CompletesOnStop = true;
            recorder.FinishNow(1);
            Assert.AreEqual(_path, completed);
            Assert.AreEqual(RecorderState.Stopped, recorder.State);
            recorder.FinishNow(1); // nothing left to do
            Assert.AreEqual(RecorderState.Stopped, recorder.State);
        }

        [Test]
        public void StopPauseAndResumeNeedARecording()
        {
            CameraRecorder recorder = Create();
            Assert.AreEqual(RecorderErrorCode.NotRecording, CodeOf(recorder.StopAsync()));
            Assert.AreEqual(RecorderErrorCode.NotRecording, CodeOf(() => recorder.Pause()));
            Assert.AreEqual(RecorderErrorCode.NotRecording, CodeOf(() => recorder.Resume()));
        }

        [Test]
        public void RecordingStopsAtTheLimitWithoutCountingPauses()
        {
            CameraRecorder recorder = Create(new RecorderSettings { Width = 64, Height = 64, MaxDurationSeconds = 3 });
            string completed = null;
            recorder.Completed += path => completed = path;
            recorder.Start(_source);
            _now += 2;
            recorder.Pause();
            _now += 10;
            recorder.Capture();
            Assert.AreEqual(RecorderState.Paused, recorder.State);
            recorder.Resume();
            _now += 0.9;
            recorder.Capture();
            Assert.AreEqual(RecorderState.Recording, recorder.State);
            _now += 0.2;
            Assert.AreEqual(3, recorder.ElapsedSeconds, 1e-9);
            recorder.Capture();
            Assert.AreEqual(RecorderState.Stopping, recorder.State);
            Assert.AreEqual(3, _backend.StoppedAt, 1e-9);
            Assert.AreEqual(1, _backend.Submitted);

            _backend.Status.State = BackendState.Completed;
            recorder.Poll();
            Assert.AreEqual(RecorderState.Stopped, recorder.State);
            Assert.AreEqual(_path, completed);
            Assert.AreEqual(_path, recorder.StopAsync().Result);
            _now += 5;
            Assert.AreEqual(3, recorder.ElapsedSeconds, 1e-9);
        }

        [Test]
        public void EventsFollowTheRecording()
        {
            CameraRecorder recorder = Create();
            var events = new List<string>();
            recorder.StateChanged += state => events.Add(state.ToString());
            recorder.Completed += path => events.Add("file " + (path == _path));
            recorder.Failed += error => events.Add("error " + error.Code);

            recorder.Start(_source);
            recorder.Pause();
            recorder.Pause();
            recorder.Resume();
            recorder.StopAsync();
            _backend.Status.State = BackendState.Completed;
            recorder.Poll();
            CollectionAssert.AreEqual(
                new[] { "Recording", "Paused", "Recording", "Stopping", "Stopped", "file True" }, events);

            events.Clear();
            recorder.Start(_source);
            recorder.StopAsync();
            _backend.Status.State = BackendState.Failed;
            _backend.Status.ErrorCode = RecorderErrorCode.NoFrames;
            recorder.Poll();
            recorder.Dispose();
            CollectionAssert.AreEqual(new[] { "Recording", "Stopping", "Failed", "error NoFrames" }, events);
        }

        [Test]
        public void HandlersMayThrowDisposeOrStartAgain()
        {
            CameraRecorder recorder = Create();
            int started = 0;
            recorder.StateChanged += state =>
            {
                if (state == RecorderState.Recording && started++ == 0) throw new InvalidOperationException("from the game");
            };
            recorder.Completed += path => recorder.Start(_source);
            LogAssert.Expect(LogType.Exception, "InvalidOperationException: from the game");
            recorder.Start(_source);
            recorder.StopAsync();
            _backend.Status.State = BackendState.Completed;
            recorder.Poll();
            Assert.AreEqual(RecorderState.Recording, recorder.State);
            Assert.AreEqual(2, started);

            recorder.StateChanged += state => recorder.Dispose();
            Task<string> stop = recorder.StopAsync();
            Assert.AreEqual(RecorderState.Disposed, recorder.State);
            Assert.AreEqual(RecorderErrorCode.Disposed, CodeOf(stop));
        }

        [Test]
        public void NamesBecomeAFreePath()
        {
            string folder = "Tests/" + Guid.NewGuid();
            string directory = Path.Combine(Application.persistentDataPath, folder.Replace('/', Path.DirectorySeparatorChar));
            var settings = new RecorderSettings { FolderName = folder, FileName = "Clip.mp4" };
            var paths = new List<string>();
            try
            {
                paths.Add(OutputPath.Reserve(settings)); // no file yet, only reserved
                Assert.AreEqual(Path.Combine(directory, "Clip.mp4"), paths[0]);
                paths.Add(OutputPath.Reserve(settings));
                Assert.AreEqual(Path.Combine(directory, "Clip (1).mp4"), paths[1]);
                File.WriteAllText(paths[0], "x");
                OutputPath.Release(paths[0]);
                OutputPath.Release(paths[1]);
                Assert.AreEqual(paths[1], OutputPath.Reserve(settings));

                settings.FileName = null;
                paths.Add(OutputPath.Reserve(settings));
                StringAssert.StartsWith("rec_", Path.GetFileName(paths[2]));
            }
            finally
            {
                foreach (string path in paths) OutputPath.Release(path);
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
        }

        [TestCase("../Other", "Clip")]
        [TestCase("/tmp", "Clip")]
        [TestCase("C:\\Temp", "Clip")]
        [TestCase("A//B", "Clip")]
        [TestCase("Clips", "a/b")]
        [TestCase("Clips", "what?")]
        [TestCase("Clips", ".mp4")]
        public void BadNamesAreRefused(string folder, string file)
        {
            var settings = new RecorderSettings { FolderName = folder, FileName = file };
            Assert.AreEqual(RecorderErrorCode.OutputPathInvalid, CodeOf(() => OutputPath.Reserve(settings)));
        }

        [TestCase(RecorderQuality.Low, 960, 540, 24, 2_600_000, 96_000)]
        [TestCase(RecorderQuality.Medium, 1440, 810, 24, 5_200_000, 128_000)]
        [TestCase(RecorderQuality.High, 1920, 1080, 30, 10_500_000, 192_000)]
        [TestCase(RecorderQuality.VeryHigh, 1920, 1080, 60, 16_800_000, 256_000)]
        public void QualityPresets(RecorderQuality quality, int width, int height, int frameRate, int video, int audio)
        {
            RecorderSettings settings = RecorderSettings.FromQuality(quality);
            Assert.AreEqual((width, height, frameRate, video, audio),
                (settings.Width, settings.Height, settings.FrameRate, settings.VideoBitrate, settings.AudioBitrate));
        }

        [Test]
        public void PresetSizesAreEven()
        {
            RecorderSettings settings = RecorderSettings.FromQuality(RecorderQuality.Medium, 1170, 2532);
            Assert.AreEqual((876, 1898), (settings.Width, settings.Height));
        }

        [Test]
        public void UnsupportedBackendSaysSo()
        {
            _recorder = new CameraRecorder(new RecorderSettings { Width = 64, Height = 64, OutputPath = _path },
                () => new UnsupportedRecorderBackend(), () => _now, false);
            Assert.AreEqual(RecorderErrorCode.NotSupported, CodeOf(() => _recorder.Start(_source)));
            Assert.AreEqual(RecorderState.Failed, _recorder.State);
        }
    }
}
