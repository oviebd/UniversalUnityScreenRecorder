using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SunShine.CameraRecorder.TestApp
{
    /// <summary>
    /// Command line: -sscr-record SECONDS [-sscr-out FILE], -sscr-cycles COUNT, -sscr-misuse.
    /// Each prints its results, then quits with code 0 or 1. Without them, buttons are shown.
    /// </summary>
    public sealed class TestRunner : MonoBehaviour
    {
        [Serializable]
        struct RecordResult
        {
            public string path;
            public double realSeconds;
            public double startCallMs;
            public double worstFrameMs;
            public long captured;
            public long dropped;
            public long missed;
            public string colorSpace;
            public string pipeline;
        }

        Camera _camera;
        int _failures;

        async void Start()
        {
            _camera = GetComponent<TestPattern>().Camera;
            Application.targetFrameRate = 60;

            string record = Option("-sscr-record");
            string cycles = Option("-sscr-cycles");
            bool misuse = HasFlag("-sscr-misuse");
            if (record == null && cycles == null && !misuse)
            {
                gameObject.AddComponent<TestButtons>().Init(this, _camera);
                return;
            }

            int exitCode = 0;
            try
            {
                await Task.Delay(1000); // let the first frames settle
                if (record != null) await Record(double.Parse(record), Option("-sscr-out"));
                if (cycles != null) await RunCycles(int.Parse(cycles));
                if (misuse) await RunMisuse();
                if (_failures > 0) exitCode = 1;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                exitCode = 1;
            }
            Debug.Log($"SSCR_EXIT: {exitCode}");
            Application.Quit(exitCode);
        }

        async Task Record(double seconds, string path)
        {
            using var recorder = new CameraRecorder(new RecorderSettings { OutputPath = path });
            var clock = Stopwatch.StartNew();
            recorder.Start(_camera);
            double startMs = clock.Elapsed.TotalMilliseconds;

            double worst = 0, last = clock.Elapsed.TotalSeconds;
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                await Task.Yield();
                double now = clock.Elapsed.TotalSeconds;
                worst = Math.Max(worst, now - last);
                last = now;
            }

            Task<string> stop = recorder.StopAsync();
            double real = clock.Elapsed.TotalSeconds;
            string output = await stop;
            Debug.Log($"SSCR_OUTPUT: {output}");
            Debug.Log("SSCR_RESULT: " + JsonUtility.ToJson(new RecordResult
            {
                path = output,
                realSeconds = real,
                startCallMs = startMs,
                worstFrameMs = worst * 1000,
                captured = recorder.CapturedFrames,
                dropped = recorder.DroppedFrames,
                missed = recorder.MissedFrames,
                colorSpace = QualitySettings.activeColorSpace.ToString(),
                pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline == null ? "Built-in" : "SRP"
            }));
        }

        public async Task RunCycles(int count)
        {
            for (int i = 1; i <= count; i++)
            {
                string path;
                using (var recorder = new CameraRecorder(new RecorderSettings()))
                {
                    recorder.Start(_camera);
                    await Task.Delay(2000);
                    path = await recorder.StopAsync();
                    Check(recorder.CapturedFrames > 50, $"cycle {i} wrote {recorder.CapturedFrames} frames, dropped {recorder.DroppedFrames}");
                }
                File.Delete(path);
                await Task.Delay(500);
                Debug.Log($"SSCR_MEMORY: cycle {i} footprint {FootprintMegabytes():0.0} MB, managed {GC.GetTotalMemory(true) / 1048576.0:0.0} MB");
            }
        }

        public async Task RunMisuse()
        {
            string folder = Path.Combine(Application.persistentDataPath, "CameraRecorder", "misuse_" + DateTime.Now.Ticks);
            string NewPath(string file) => Path.Combine(folder, file + ".mp4");

            // Start twice.
            using (var recorder = new CameraRecorder(new RecorderSettings { OutputPath = NewPath("start_twice") }))
            {
                recorder.Start(_camera);
                await Task.Delay(500);
                Check(CodeOf(() => recorder.Start(_camera)) == RecorderErrorCode.AlreadyRecording, "second Start throws AlreadyRecording");
                await Task.Delay(500);
                Check(File.Exists(await recorder.StopAsync()) && recorder.CapturedFrames > 20, $"first recording survived ({recorder.CapturedFrames} frames)");
            }

            // Stop before the first frame.
            using (var recorder = new CameraRecorder(new RecorderSettings { OutputPath = NewPath("no_frames") }))
            {
                recorder.Start(_camera);
                Check(await CodeOf(recorder.StopAsync()) == RecorderErrorCode.NoFrames, "immediate stop reports NoFrames");
                Check(!File.Exists(NewPath("no_frames")), "immediate stop leaves no file");
                recorder.Start(_camera);
                await Task.Delay(500);
                Check(File.Exists(await recorder.StopAsync()), "same recorder works after NoFrames");
            }

            // Dispose while recording, while starting and while stopping.
            foreach (int delay in new[] { 0, 500 })
            {
                var recorder = new CameraRecorder(new RecorderSettings { OutputPath = NewPath("dispose_" + delay) });
                recorder.Start(_camera);
                if (delay > 0) await Task.Delay(delay);
                recorder.Dispose();
                await Task.Delay(500);
                Check(!File.Exists(NewPath("dispose_" + delay)), $"dispose after {delay} ms leaves no file");
                Check(recorder.State == RecorderState.Disposed, $"dispose after {delay} ms ends as Disposed");
            }
            var stopping = new CameraRecorder(new RecorderSettings { OutputPath = NewPath("dispose_stopping") });
            stopping.Start(_camera);
            await Task.Delay(500);
            Task<string> pending = stopping.StopAsync();
            stopping.Dispose();
            Check(await CodeOf(pending) == RecorderErrorCode.Disposed, "dispose while stopping fails the pending stop");
            await Task.Delay(500);
            Check(!File.Exists(NewPath("dispose_stopping")), "dispose while stopping leaves no file");

            // An existing file is kept.
            File.WriteAllText(NewPath("existing"), "keep");
            using (var recorder = new CameraRecorder(new RecorderSettings { OutputPath = NewPath("existing") }))
                Check(CodeOf(() => recorder.Start(_camera)) == RecorderErrorCode.OutputFileExists, "existing file is refused");
            Check(File.ReadAllText(NewPath("existing")) == "keep", "existing file is untouched");

            // Pause removes time.
            using (var recorder = new CameraRecorder(new RecorderSettings { OutputPath = NewPath("pause") }))
            {
                recorder.Start(_camera);
                await Task.Delay(1000);
                recorder.Pause();
                await Task.Delay(1000);
                recorder.Resume();
                await Task.Delay(1000);
                double expected = recorder.ElapsedSeconds;
                Check(File.Exists(await recorder.StopAsync()) && expected > 1.8 && expected < 2.3, $"pause is cut out (expected duration {expected:0.000})");
                Debug.Log($"SSCR_PAUSE: {expected:0.000} {NewPath("pause")}");
            }

            // The RenderTexture overload, with a size that differs from the video.
            var texture = new RenderTexture(1280, 720, 24);
            Camera extra = new GameObject("Extra Camera").AddComponent<Camera>();
            extra.CopyFrom(_camera);
            extra.targetTexture = texture;
            using (var recorder = new CameraRecorder(new RecorderSettings { OutputPath = NewPath("texture") }))
            {
                recorder.Start(texture);
                await Task.Delay(1500);
                Debug.Log($"SSCR_TEXTURE: {await recorder.StopAsync()}");
            }

            // The source disappears while recording.
            using (var recorder = new CameraRecorder(new RecorderSettings { OutputPath = NewPath("destroyed") }))
            {
                recorder.Start(extra);
                await Task.Delay(500);
                Destroy(extra.gameObject);
                await Task.Delay(500);
                Check(recorder.State == RecorderState.Interrupted, "destroyed camera ends as Interrupted");
                Check(File.Exists(await recorder.StopAsync()), "destroyed camera keeps the file");
            }
            texture.Release();
            Debug.Log($"SSCR_MISUSE_DONE: {_failures} failures");
        }

        void Check(bool passed, string what)
        {
            if (!passed) _failures++;
            Debug.Log($"SSCR_CHECK: {(passed ? "PASS" : "FAIL")} {what}");
        }

        static RecorderErrorCode CodeOf(Action action)
        {
            try { action(); }
            catch (RecorderException e) { return e.Code; }
            return 0;
        }

        static async Task<RecorderErrorCode> CodeOf(Task task)
        {
            try { await task; }
            catch (RecorderException e) { return e.Code; }
            return 0;
        }

        static string Option(string name)
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        static bool HasFlag(string name) => Array.IndexOf(Environment.GetCommandLineArgs(), name) >= 0;

#if UNITY_IOS && !UNITY_EDITOR
        const string System_ = "__Internal";
#else
        const string System_ = "/usr/lib/libSystem.dylib";
#endif
        [DllImport(System_)] static extern int getpid();
        [DllImport(System_)] static extern int proc_pid_rusage(int pid, int flavor, ulong[] info);

        /// <summary>The number Activity Monitor and Xcode show, including GPU and video buffers.</summary>
        static double FootprintMegabytes()
        {
            var info = new ulong[64]; // rusage_info_v0: 16-byte uuid, then ri_phys_footprint as the 8th value
            return proc_pid_rusage(getpid(), 0, info) == 0 ? info[9] / 1048576.0 : -1;
        }
    }
}
