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
    /// -sscr-audio records sound, -sscr-tone plays a steady tone instead of beeps,
    /// -sscr-pause AT,LENGTH[,AT,LENGTH...] pauses, -sscr-mic adds the microphone at volume 0,
    /// -sscr-hide AT,LENGTH hides the app on macOS (with -sscr-no-background the game stops meanwhile), -sscr-scenario NAME changes the audio setup (see Scenario).
    /// -sscr-idle makes the cycles wait instead of recording, to compare the memory.
    /// -sscr-size WIDTH,HEIGHT changes the video size, -sscr-hevc the codec.
    /// -sscr-cameras one|several|all adds a minimap and a UI camera (see TestCameras) and hides the minimap from 3 s to 4 s,
    /// -sscr-unlimited runs as fast as possible, to compare the cost of the cameras,
    /// -sscr-screenshot FILE saves what the screen shows at 2 s.
    /// On Android the same options go into one intent extra: adb shell am start ... -e sscr "OPTIONS".
    /// Each prints its results, then quits with code 0 or 1. Without them, buttons are shown.
    /// </summary>
    public sealed class TestRunner : MonoBehaviour
    {
        [Serializable]
        struct RecordResult
        {
            public string path;
            public double realSeconds;
            public double elapsed;
            public double startCallMs;
            public double worstFrameMs;
            public long captured;
            public long dropped;
            public long missed;
            public long audioFrames;
            public long audioLost;
            public long audioSilent;
            public int audioRate;
            public string colorSpace;
            public string pipeline;
        }

        Camera _camera;
        TestSound _sound;
        bool _audio;
        int _failures;

        async void Start()
        {
            _camera = GetComponent<TestPattern>().Camera;
            Application.targetFrameRate = 60;

            Screen.sleepTimeout = SleepTimeout.NeverSleep; // the screen turning off ends a recording
            string record = Option("-sscr-record");
            string cycles = Option("-sscr-cycles");
            bool misuse = HasFlag("-sscr-misuse");
            bool interactive = record == null && cycles == null && !misuse;
            _audio = interactive || HasFlag("-sscr-audio");
            _sound = gameObject.AddComponent<TestSound>();
            _sound.Init(GetComponent<TestPattern>().Flash, HasFlag("-sscr-tone"), interactive ? 0.5f : 0.05f);
            if (interactive)
            {
                gameObject.AddComponent<TestButtons>().Init(this, _camera);
                return;
            }

            int exitCode = 0;
            try
            {
                if (HasFlag("-sscr-mic")) await CameraRecorder.RequestMicrophonePermissionAsync();
                await Task.Delay(1000); // let the first frames settle
                if (record != null) await Record(double.Parse(record), Option("-sscr-out"));
                if (cycles != null) await RunCycles(int.Parse(cycles), !HasFlag("-sscr-idle"));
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

        public RecorderSettings Settings(string path)
        {
            var settings = new RecorderSettings { OutputPath = path, RecordAudio = _audio };
            if (HasFlag("-sscr-mic")) // opened and mixed, but silent, so that the beeps can be measured
            {
                settings.RecordMicrophone = true;
                settings.MicrophoneVolume = 0;
            }
            if (HasFlag("-sscr-hevc")) settings.Codec = RecorderCodec.Hevc;
            string[] size = Option("-sscr-size")?.Split(',');
            if (size == null) return settings;
            settings.Width = int.Parse(size[0]);
            settings.Height = int.Parse(size[1]);
            return settings;
        }

        /// <summary>Audio setups that a game may have. Each changes something at 3 s and maybe at 5 s.</summary>
        void Scenario(string scenario, int step)
        {
            var listener = _camera.GetComponent<AudioListener>();
            switch (scenario)
            {
                case "nolistener": // none at first, then one appears
                    if (step < 2) listener.enabled = step == 1;
                    break;
                case "swap":
                    if (step != 1) break;
                    Destroy(listener);
                    new GameObject("Second Listener").AddComponent<AudioListener>();
                    break;
                case "listenerpause":
                    AudioListener.pause = step == 1;
                    break;
                case "bypass":
                    _sound.Source.bypassListenerEffects = step == 1;
                    break;
                case "volume":
                    AudioListener.volume = step == 1 ? 0.25f : 1;
                    break;
                case "devicereset": // same path as plugging in other headphones
                    if (step == 0) break;
                    AudioConfiguration audio = AudioSettings.GetConfiguration();
                    audio.sampleRate = step == 1 ? 44100 : 48000;
                    AudioSettings.Reset(audio);
                    _sound.CreateClip();
                    break;
            }
        }

        async Task Record(double seconds, string path)
        {
            using var recorder = new CameraRecorder(Settings(path));
            string scenario = Option("-sscr-scenario");
            string[] pause = Option("-sscr-pause")?.Split(',');
            int nextPause = 0;
            double pauseAt = double.MaxValue, pauseLength = 0, allPauses = 0;
            void PlanPause()
            {
                bool more = pause != null && nextPause + 1 < pause.Length;
                pauseAt = more ? double.Parse(pause[nextPause]) : double.MaxValue;
                pauseLength = more ? double.Parse(pause[nextPause + 1]) : 0;
                allPauses += pauseLength;
                nextPause += 2;
            }
            PlanPause();
            string[] hide = Option("-sscr-hide")?.Split(',');
            double nextMemory = 0;
            bool paused = false;
            int step = 0;
            Scenario(scenario, 0);

            string cameraMode = Option("-sscr-cameras");
            TestCameras cameras = cameraMode != null ? TestCameras.Create(_camera) : null;
            string screenshot = Option("-sscr-screenshot");
            using var garbage = Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Memory, "GC Allocated In Frame");
            long garbageFrames = 0, garbageBytes = 0;
            int frames = 0;
            if (cameras != null)
            {
                if (HasFlag("-sscr-unlimited"))
                {
                    QualitySettings.vSyncCount = 0;
                    Application.targetFrameRate = -1;
                }
                await Task.Delay(1000);
                const int Count = 300;
                double before = Time.realtimeSinceStartupAsDouble;
                for (int i = 0; i < Count; i++) // without recording, to compare
                {
                    await Task.Yield();
                    garbageBytes += garbage.LastValue;
                }
                double ms = (Time.realtimeSinceStartupAsDouble - before) * 1000 / Count;
                Debug.Log($"SSCR_GARBAGE: {garbageBytes / Count} bytes and {ms:0.00} ms per frame before the recording");
                garbageBytes = 0;
            }

            int audioRate = AudioSettings.outputSampleRate;
            var clock = Stopwatch.StartNew();
            if (cameras != null) cameras.Record(recorder, cameraMode);
            else recorder.Start(_camera);
            double startMs = clock.Elapsed.TotalMilliseconds;

            double worst = 0, last = clock.Elapsed.TotalSeconds;
            while (clock.Elapsed.TotalSeconds < seconds)
            {
                await Task.Yield();
                double now = clock.Elapsed.TotalSeconds;
                worst = Math.Max(worst, now - last);
                last = now;
                frames++;
                if (now > 1)
                {
                    garbageFrames++;
                    garbageBytes += garbage.LastValue;
                }
                if (cameras != null) cameras.Minimap.enabled = now < 3 || now > 4;
                if (screenshot != null && now >= 2)
                {
                    ScreenCapture.CaptureScreenshot(screenshot);
                    screenshot = null;
                }

                if (step < 1 && now >= 3 || step == 1 && now >= 5) Scenario(scenario, ++step);
                if (now >= nextMemory && seconds > 60)
                {
                    nextMemory += 30;
                    Debug.Log($"SSCR_MEMORY: {now:0} s, footprint {FootprintMegabytes():0.0} MB, managed {GC.GetTotalMemory(false) / 1048576.0:0.0} MB, dropped {recorder.DroppedFrames}");
                }
                if (hide != null && now >= double.Parse(hide[0]))
                {
                    HideApp(double.Parse(hide[1]));
                    Application.runInBackground = !HasFlag("-sscr-no-background"); // later, or a test started behind other windows never begins
                    hide = null;
                }
                if (!paused && now >= pauseAt && now < pauseAt + pauseLength)
                {
                    recorder.Pause();
                    paused = true;
                }
                if (paused && now >= pauseAt + pauseLength)
                {
                    recorder.Resume();
                    paused = false;
                    PlanPause();
                }
            }

            double elapsed = recorder.ElapsedSeconds;
            Task<string> stop = recorder.StopAsync();
            double real = clock.Elapsed.TotalSeconds;
            string output = await stop;
            if (cameras != null)
                Debug.Log($"SSCR_GARBAGE: {garbageBytes / Math.Max(1, garbageFrames)} bytes per frame while recording, {frames / seconds:0} fps");
            Debug.Log($"SSCR_OUTPUT: {output}");
            Debug.Log("SSCR_RESULT: " + JsonUtility.ToJson(new RecordResult
            {
                path = output,
                realSeconds = real - allPauses - startMs / 1000, // the recorder's clock starts at the end of Start
                elapsed = elapsed,
                audioFrames = recorder.AudioFramesWritten,
                audioLost = recorder.AudioFramesLost,
                audioSilent = recorder.AudioFramesSilent,
                audioRate = audioRate,
                startCallMs = startMs,
                worstFrameMs = worst * 1000,
                captured = recorder.CapturedFrames,
                dropped = recorder.DroppedFrames,
                missed = recorder.MissedFrames,
                colorSpace = QualitySettings.activeColorSpace.ToString(),
                pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline == null ? "Built-in" : "SRP"
            }));
        }

        public async Task RunCycles(int count, bool record = true)
        {
            for (int i = 1; i <= count; i++)
            {
                if (!record) await Task.Delay(1000);
                string path = null;
                if (record) using (var recorder = new CameraRecorder(Settings(null)))
                {
                    recorder.Start(_camera);
                    await Task.Delay(1000);
                    path = await recorder.StopAsync();
                    Check(recorder.CapturedFrames > 20, $"cycle {i} wrote {recorder.CapturedFrames} frames, dropped {recorder.DroppedFrames}");
                }
                if (record) File.Delete(path);
                // The system frees memory in its own time, so the lowest of several values counts.
                double lowest = double.MaxValue;
                for (int n = 0; n < 15; n++)
                {
                    await Task.Delay(100);
                    lowest = Math.Min(lowest, FootprintMegabytes());
                }
                Debug.Log($"SSCR_MEMORY: cycle {i} footprint {lowest:0.0} MB, managed {GC.GetTotalMemory(true) / 1048576.0:0.0} MB, handles {HandleCount()}");
            }
        }

        public async Task RunMisuse()
        {
            string folder = Path.Combine(Application.persistentDataPath, "CameraRecorder", "misuse_" + DateTime.Now.Ticks);
            string NewPath(string file) => Path.Combine(folder, file + ".mp4");

            // Start twice.
            using (var recorder = new CameraRecorder(Settings(NewPath("start_twice"))))
            {
                recorder.Start(_camera);
                await Task.Delay(500);
                Check(CodeOf(() => recorder.Start(_camera)) == RecorderErrorCode.AlreadyRecording, "second Start throws AlreadyRecording");
                await Task.Delay(500);
                Check(File.Exists(await recorder.StopAsync()) && recorder.CapturedFrames > 20, $"first recording survived ({recorder.CapturedFrames} frames)");
            }

            // Stop before the first frame.
            using (var recorder = new CameraRecorder(Settings(NewPath("no_frames"))))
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
                var recorder = new CameraRecorder(Settings(NewPath("dispose_" + delay)));
                recorder.Start(_camera);
                if (delay > 0) await Task.Delay(delay);
                recorder.Dispose();
                await Task.Delay(500);
                Check(!File.Exists(NewPath("dispose_" + delay)), $"dispose after {delay} ms leaves no file");
                Check(recorder.State == RecorderState.Disposed, $"dispose after {delay} ms ends as Disposed");
            }
            var stopping = new CameraRecorder(Settings(NewPath("dispose_stopping")));
            stopping.Start(_camera);
            await Task.Delay(500);
            Task<string> pending = stopping.StopAsync();
            stopping.Dispose();
            Check(await CodeOf(pending) == RecorderErrorCode.Disposed, "dispose while stopping fails the pending stop");
            await Task.Delay(500);
            Check(!File.Exists(NewPath("dispose_stopping")), "dispose while stopping leaves no file");

            // Dispose at many different moments, so that some hit a running audio callback.
            for (int i = 0; i < 20; i++)
            {
                var recorder = new CameraRecorder(Settings(NewPath("dispose_many_" + i)));
                recorder.Start(_camera);
                await Task.Delay(40 + i * 7);
                recorder.Dispose();
            }
            // An encoder that is still opening deletes its file afterwards.
            var cleanup = Stopwatch.StartNew();
            while (Directory.GetFiles(folder, "dispose_many_*").Length > 0 && cleanup.Elapsed.TotalSeconds < 5) await Task.Delay(50);
            Check(Directory.GetFiles(folder, "dispose_many_*").Length == 0,
                $"20 quick starts and disposes leave no file ({cleanup.Elapsed.TotalSeconds:0.0} s)");
            Check(_camera.GetComponent<AudioTap>() == null, "no hidden audio component is left behind");

            // An existing file is kept.
            File.WriteAllText(NewPath("existing"), "keep");
            using (var recorder = new CameraRecorder(Settings(NewPath("existing"))))
                Check(CodeOf(() => recorder.Start(_camera)) == RecorderErrorCode.OutputFileExists, "existing file is refused");
            Check(File.ReadAllText(NewPath("existing")) == "keep", "existing file is untouched");

            // Pause removes time.
            using (var recorder = new CameraRecorder(Settings(NewPath("pause"))))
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
            using (var recorder = new CameraRecorder(Settings(NewPath("texture"))))
            {
                recorder.Start(texture);
                await Task.Delay(1500);
                Debug.Log($"SSCR_TEXTURE: {await recorder.StopAsync()}");
            }

            // The source disappears while recording.
            using (var recorder = new CameraRecorder(Settings(NewPath("destroyed"))))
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

#if !UNITY_STANDALONE_WIN || UNITY_EDITOR
        static long HandleCount() => 0; // measured only on Windows
#endif

#if UNITY_STANDALONE_OSX && !UNITY_EDITOR
        const string ObjC = "/usr/lib/libobjc.A.dylib";
        [DllImport(ObjC)] static extern IntPtr objc_getClass(string name);
        [DllImport(ObjC)] static extern IntPtr sel_registerName(string name);
        [DllImport(ObjC)] static extern IntPtr objc_msgSend(IntPtr target, IntPtr selector);
        [DllImport(ObjC)] static extern void objc_msgSend(IntPtr target, IntPtr selector, IntPtr argument);
        [DllImport(ObjC)] static extern void objc_msgSend(IntPtr target, IntPtr selector, IntPtr action, IntPtr argument, double delay);

        /// <summary>Hides the app as Command-H does, and shows it again even if the game stands still.</summary>
        static void HideApp(double seconds)
        {
            IntPtr app = objc_msgSend(objc_getClass("NSApplication"), sel_registerName("sharedApplication"));
            objc_msgSend(app, sel_registerName("hide:"), IntPtr.Zero);
            objc_msgSend(app, sel_registerName("performSelector:withObject:afterDelay:"), sel_registerName("unhide:"), IntPtr.Zero, seconds);
        }
#else
        static void HideApp(double seconds) => throw new PlatformNotSupportedException("-sscr-hide works on macOS only.");
#endif

        void OnApplicationFocus(bool focus) => Debug.Log($"SSCR_FOCUS: {focus} at {Time.realtimeSinceStartup:0.00}");
        void OnApplicationPause(bool paused) => Debug.Log($"SSCR_APP_PAUSE: {paused} at {Time.realtimeSinceStartup:0.00}");

        static string Option(string name)
        {
            string[] args = Arguments();
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        static bool HasFlag(string name) => Array.IndexOf(Arguments(), name) >= 0;

#if UNITY_ANDROID && !UNITY_EDITOR
        static string[] s_arguments;

        internal static string[] Arguments()
        {
            if (s_arguments != null) return s_arguments;
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent = activity.Call<AndroidJavaObject>("getIntent");
            string extra = intent.Call<string>("getStringExtra", "sscr") ?? "";
            return s_arguments = extra.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>Proportional memory of this process, including its share of libraries.</summary>
        static double FootprintMegabytes()
        {
            using var debug = new AndroidJavaClass("android.os.Debug");
            return debug.CallStatic<long>("getPss") / 1024.0;
        }
#elif UNITY_STANDALONE_WIN && !UNITY_EDITOR
        internal static string[] Arguments() => Environment.GetCommandLineArgs();

        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool K32GetProcessMemoryInfo(IntPtr process, ulong[] info, int size);

        [DllImport("kernel32.dll")] static extern bool GetProcessHandleCount(IntPtr process, out uint count);

        static long HandleCount() => GetProcessHandleCount(GetCurrentProcess(), out uint count) ? count : -1;

        /// <summary>The process's private memory. Graphics memory is not included.</summary>
        static double FootprintMegabytes()
        {
            var info = new ulong[10]; // PROCESS_MEMORY_COUNTERS_EX: two 32-bit values, then PrivateUsage as the 9th value
            info[0] = 80;
            return K32GetProcessMemoryInfo(GetCurrentProcess(), info, 80) ? info[9] / 1048576.0 : -1;
        }
#else
        internal static string[] Arguments()
        {
#if UNITY_IOS && !UNITY_EDITOR
            // Unity does not see the options of an iOS app, but it sees environment variables.
            return (Environment.GetEnvironmentVariable("SSCR_ARGS") ?? "").Split(' ');
#else
            return Environment.GetCommandLineArgs();
#endif
        }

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
#endif
    }
}
