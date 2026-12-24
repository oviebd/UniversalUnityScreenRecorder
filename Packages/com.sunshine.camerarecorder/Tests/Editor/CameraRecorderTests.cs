using System;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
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
            public bool Disposed;

            public void Start(in BackendConfig config, RenderTexture source)
            {
                Config = config;
                Status.State = BackendState.Recording;
            }

            public FrameRequest TryBeginFrame(double timestamp) => NextRequest;
            public void EndFrame(CommandBuffer commands) => Submitted++;
            public void AbortFrame() { }

            public void Stop(double endTimestamp)
            {
                StoppedAt = endTimestamp;
                Status.State = BackendState.Finishing;
            }

            public BackendStatus GetStatus() => Status;
            public string GetErrorMessage() => "fake error";
            public void Dispose() => Disposed = true;
        }

        FakeBackend _backend;
        RenderTexture _source;
        CameraRecorder _recorder;
        double _now;
        string _path;

        [SetUp]
        public void SetUp()
        {
            _now = 10;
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
            _recorder = new CameraRecorder(settings, () => _backend = new FakeBackend(), () => _now, false);
            return _recorder;
        }

        static RecorderErrorCode CodeOf(Task<string> task)
        {
            Assert.IsTrue(task.IsFaulted, "task should have failed");
            return ((RecorderException)task.Exception.InnerException).Code;
        }

        static RecorderErrorCode CodeOf(TestDelegate action) => Assert.Throws<RecorderException>(action).Code;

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
            Assert.AreEqual(RecorderErrorCode.NotSupported,
                CodeOf(() => Create(new RecorderSettings { RecordAudio = true }).Start(_source)));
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
        public void StopPauseAndResumeNeedARecording()
        {
            CameraRecorder recorder = Create();
            Assert.AreEqual(RecorderErrorCode.NotRecording, CodeOf(recorder.StopAsync()));
            Assert.AreEqual(RecorderErrorCode.NotRecording, CodeOf(() => recorder.Pause()));
            Assert.AreEqual(RecorderErrorCode.NotRecording, CodeOf(() => recorder.Resume()));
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
