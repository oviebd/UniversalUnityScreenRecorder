using System;
using System.IO;
using System.Threading.Tasks;
using SunShine.CameraRecorder.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

namespace SunShine.CameraRecorder.TestApp
{
    /// <summary>
    /// Operates the example scene like a user would, through its controls only.
    /// Command line: -sscr-demo FOLDER_NAME [-sscr-shots FOLDER]. Quits with code 0 or 1.
    /// </summary>
    sealed class DemoDriver : MonoBehaviour
    {
        static string s_folder;
        static string s_shots;
        bool _failed;
        int _width;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Launch()
        {
            s_folder = Option("-sscr-demo");
            s_shots = Option("-sscr-shots");
            if (s_folder != null) new GameObject("Demo Driver").AddComponent<DemoDriver>();
        }

        async void Start()
        {
            try
            {
                Screen.sleepTimeout = SleepTimeout.NeverSleep; // the screen turning off ends a recording
                await Task.Delay(1000);
                Debug.Log($"SSCR_SCREEN: {Screen.width}x{Screen.height} {Screen.fullScreenMode}, {CameraRecorder.Capabilities}");
                Screenshot("idle");
                if (HasFlag("-sscr-look")) await Task.Delay(500);
                else
                {
                    if (HasFlag("-sscr-mic")) await RunSounds();
                    else
                    {
                        if (!HasFlag("-sscr-mouse")) await RunAll();
                        if (!OnPhone) await RunMouse();
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _failed = true;
            }
            Debug.Log($"SSCR_EXIT: {(_failed ? 1 : 0)}");
            Application.Quit(_failed ? 1 : 0);
        }

        async Task RunAll()
        {
            if (HasFlag("-sscr-codec"))
            {
                Field("Folder", s_folder);
                Field("Time limit, s (0 = none)", "3");
                await RecordCodecs();
                return;
            }
            if (HasFlag("-sscr-gallery"))
            {
                await RunGallery();
                return;
            }
            _width = Screen.width;
            Field("Folder", s_folder);
            Field("File name", "Clip");
            Field("Time limit, s (0 = none)", "3");
            Get<Toggle>("Record game sound").isOn = true;
            for (int i = 0; i < 4; i++)
            {
                Get<Dropdown>("Quality").value = i;
                Click("Start");
                Check(!Get<Button>("Start").interactable && Get<Button>("Stop").interactable, "buttons follow the recording");
                await Task.Delay(1500);
                Check(Screen.width == _width, $"the window keeps its size ({Screen.width}x{Screen.height})");
                if (i == 2) Screenshot("recording");
                await Finished($"quality {i}, ended by the limit");
            }

            Get<Dropdown>("Quality").value = 4;
            Field("Full width", "1280");
            Field("Full height", "720");
            Field("Frames per second", "25");
            Field("Video Mbit/s", "3");
            Field("File name", "Paused.mp4");
            Click("Start");
            for (int i = 0; i < 2; i++)
            {
                await Task.Delay(1000);
                Click("Pause");
                await Task.Delay(1200);
                Check(Progress().Contains("Paused") && !Get<Button>("Pause").interactable, "paused");
                Click("Resume");
            }
            await Finished("custom, two pauses, ended by the limit");

            await RecordCodecs();

            await RunGallery();

            Get<Toggle>("Record game sound").isOn = false;
            Click("Start");
            await Task.Delay(1500);
            Click("Stop");
            await Finished("no sound, stopped by the button");

            Field("Folder", "../Outside");
            Click("Start");
            Check(Result().StartsWith("Error: [OutputPathInvalid]"), "a bad folder is explained: " + Result());
            Check(Get<Button>("Start").interactable, "Start works again after an error");
            Field("Folder", s_folder);
            Field("Full width", "");
            Click("Start");
            Check(Result().StartsWith("Error: Width"), "an empty width is explained: " + Result());
            Screenshot("error");
            await Task.Delay(500);
        }

        /// <summary>Records files of different shapes, copies them to the system's gallery and uses the app's gallery.</summary>
        async Task RunGallery()
        {
            string folder = s_folder + "/Gallery";
            Field("Folder", folder);
            Field("Time limit, s (0 = none)", "3");
            Get<Toggle>("Record game sound").isOn = true;
            Get<Toggle>("Save to Gallery").isOn = true;
            Get<Dropdown>("Quality").value = 0;
            string copy = null;
            for (int i = 0; i < 3; i++)
            {
                Get<Dropdown>("Codec").value = i == 1 ? 1 : 0;
                Field("Full width", i == 2 ? "1080" : "1920");
                Field("Full height", i == 2 ? "1920" : "1080");
                Field("File name", i == 2 ? "Portrait" : "Movie 50% #1 \u09ad\u09bf\u09a1\u09bf\u0993"); // twice the same name
                Click("Start");
                await Finished($"gallery {i}");
                string[] lines = Result().Split('\n');
                string file = lines[0].Substring(lines[0].IndexOf(": ", StringComparison.Ordinal) + 2);
                copy = lines.Length > 1 && lines[1].StartsWith("Copy: ") ? lines[1].Substring(6) : null;
                Check(CopyExists(copy) && (OnPhone || new FileInfo(copy).Length == new FileInfo(file).Length), $"the copy is complete: {copy}");
            }
            Get<Toggle>("Save to Gallery").isOn = false;
            Get<Dropdown>("Codec").value = 0;
            Field("Full width", "1920");
            Field("Full height", "1080");

            string broken = Path.Combine(Application.persistentDataPath, folder, "Broken.mp4");
            File.WriteAllText(broken, "not a video");
            Vector2 start = Get<Button>("Start").transform.position;
            Click("Gallery");
            await Task.Delay(3000);
            GalleryItem[] items = FindObjectsByType<GalleryItem>(FindObjectsSortMode.None);
            Array.Sort(items, (a, b) => a.transform.GetSiblingIndex() - b.transform.GetSiblingIndex());
            Check(items.Length == 4 && Path.GetFullPath(items[0].Path) == Path.GetFullPath(broken), $"{items.Length} recordings, the newest first");
            Check(Array.TrueForAll(items, item => !item.WaitsForThumbnail), "every thumbnail was tried");
            Check(!items[0].GetComponent<Button>().interactable && items[1].GetComponent<Button>().interactable, "only a broken file cannot be opened");
            var hits = new System.Collections.Generic.List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = start }, hits);
            Check(hits[0].gameObject.GetComponentInParent<RecordingGallery>() != null, "the gallery covers the buttons behind it");
            Screenshot("gallery");
            await Task.Delay(300);

            items[1].GetComponent<Button>().onClick.Invoke();
            await Task.Delay(1500);
            Click("Play or Pause");
            string pausedAt = PlayerText();
            Check(pausedAt.StartsWith("0:01 / 0:03"), $"it plays: {pausedAt}");
            Screenshot("gallery_portrait");
            await Task.Delay(1200);
            Check(PlayerText() == pausedAt, "pause");
            Click("Play or Pause");
            await Task.Delay(3000);
            Check(PlayerText().StartsWith("0:03") && GameObject.Find("Play or Pause").transform.Find("Play").gameObject.activeSelf, $"the end: {PlayerText()}");
            Click("Play or Pause");
            await Task.Delay(1000);
            Check(!PlayerText().StartsWith("0:03"), $"it plays again: {PlayerText()}");
            Click("Close Player");
            items[2].GetComponent<Button>().onClick.Invoke();
            await Task.Delay(1200);
            Check(PlayerText().StartsWith("0:0") && PlayerText().EndsWith("0:03"), $"HEVC plays: {PlayerText()}");
            Screenshot("gallery_hevc");
            await Task.Delay(300);
            Click("Close Player");

            items[0].transform.Find("Delete").GetComponent<Button>().onClick.Invoke();
            Screenshot("gallery_question");
            await Task.Delay(300);
            Click("Keep");
            Check(File.Exists(broken), "keep");
            foreach (int i in new[] { 0, 1 })
            {
                items[i].transform.Find("Delete").GetComponent<Button>().onClick.Invoke();
                Click("Delete Now");
                Check(!File.Exists(items[i].Path), "delete");
            }
            await Task.Delay(100);
            Check(GameObject.Find("Message").GetComponent<Text>().text == "2 recordings" && CopyExists(copy), "the copy stays");
            Click("Close Gallery");
            Check(!FindAnyObjectByType<RecordingGallery>().IsOpen, "closed");
            Field("Folder", s_folder);
            Field("Time limit, s (0 = none)", "0");
            Field("File name", "");
        }

        static bool OnPhone => Application.isMobilePlatform;

        /// <summary>iOS tells only an identifier in Photos, which the app may not look up.</summary>
        static bool CopyExists(string copy) => OnPhone ? !string.IsNullOrEmpty(copy) : File.Exists(copy);

        static string PlayerText() => GameObject.Find("Player Message").GetComponent<Text>().text;

        /// <summary>Both codecs at High, HEVC with a pause, and both with few bits.</summary>
        async Task RecordCodecs()
        {
            for (int i = 0; i < 3; i++)
            {
                Get<Dropdown>("Quality").value = 2;
                Get<Dropdown>("Codec").value = i > 0 ? 1 : 0;
                Field("Full width", "1920");
                Field("Full height", "1080");
                Field("File name", i == 0 ? "CodecH264" : i == 1 ? "CodecHevc" : "CodecHevcPaused");
                Click("Start");
                await Task.Delay(1500);
                if (i == 1) Screenshot("hevc");
                if (i == 2)
                {
                    Click("Pause");
                    await Task.Delay(700);
                    Click("Resume");
                }
                bool hasHevc = (CameraRecorder.Capabilities & RecorderCapabilities.Hevc) != 0;
                string expected = i > 0 && hasHevc && !HasFlag("-sscr-no-hevc") ? "Codec: Hevc" : "Codec: H264";
                Check(Progress().Contains(expected), expected);
                await Finished($"codec {i}");
            }

            // Few enough bits that both codecs use all they may, to compare the size of the files.
            Get<Dropdown>("Quality").value = 4;
            Field("Video Mbit/s", "0.8");
            Field("Time limit, s (0 = none)", "10");
            for (int i = 0; i < 2; i++)
            {
                Get<Dropdown>("Codec").value = i;
                Field("File name", i == 0 ? "SmallH264" : "SmallHevc");
                Click("Start");
                await Task.Delay(9000);
                await Finished($"small, codec {i}");
            }
            Get<Dropdown>("Codec").value = 0;
            Field("Time limit, s (0 = none)", "3");
        }

        /// <summary>The four combinations of game and microphone, and the volumes. Needs the microphone permission.</summary>
        async Task RunSounds()
        {
            double seconds = double.Parse(Option("-sscr-seconds") ?? "4");
            Field("Folder", s_folder);
            for (int i = 0; i < 4; i++) await RecordSound($"Game{i & 1}Mic{i >> 1}", (i & 1) == 1, i > 1, 1, 1, 4);
            await RecordSound("Quiet", true, true, 0.25f, 0, 4);
            await RecordSound("Long", true, true, 1, 1, seconds);
            await RecordApart(20);
        }

        /// <summary>The game and the microphone in two files at once, to compare their timing.</summary>
        async Task RecordApart(double seconds)
        {
            var recorder = FindAnyObjectByType<CameraRecorderBehaviour>();
            recorder.Settings.RecordAudio = false;
            recorder.Settings.RecordMicrophone = true;
            recorder.Settings.FolderName = s_folder;
            recorder.Settings.FileName = "ApartMicrophone";
            Field("File name", "ApartGame");
            Get<Toggle>("Record game sound").isOn = true;
            Get<Toggle>("Record microphone").isOn = false;
            string second = null;
            recorder.OnCompleted.AddListener(path => second = path);
            recorder.StartRecording();
            double first = recorder.ElapsedSeconds;
            Click("Start");
            Debug.Log($"SSCR_APART: the microphone file started {(recorder.ElapsedSeconds - first) * 1000:0.0} ms earlier at most");
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            recorder.StopRecording();
            Click("Stop");
            await Finished("ApartGame");
            for (int i = 0; i < 50 && second == null; i++) await Task.Delay(100);
            Check(File.Exists(second), $"microphone only, by the component: {second}");
            await RecordShifted(recorder);
        }

        /// <summary>The microphone in two files that start apart, with a pause in the second one.</summary>
        async Task RecordShifted(CameraRecorderBehaviour early)
        {
            CameraRecorderBehaviour late = Instantiate(early);
            early.Settings.FileName = "ShiftedEarly";
            late.Settings.FileName = "ShiftedLate";
            int files = 0;
            early.OnCompleted.AddListener(_ => files++);
            late.OnCompleted.AddListener(_ => files++);
            early.StartRecording();
            await Task.Delay(1370);
            late.StartRecording();
            double before = early.ElapsedSeconds - late.ElapsedSeconds;
            await Task.Delay(8000);
            late.PauseRecording();
            double pausedAt = late.ElapsedSeconds;
            await Task.Delay(1730);
            late.ResumeRecording();
            double after = early.ElapsedSeconds - late.ElapsedSeconds;
            await Task.Delay(8000);
            late.StopRecording();
            early.StopRecording();
            for (int i = 0; i < 50 && files < 2; i++) await Task.Delay(100);
            Check(files == 2, "two microphone recordings at once");
            Debug.Log($"SSCR_SHIFT: {before:0.0000} {pausedAt:0.0000} {after:0.0000}");
        }

        async Task RecordSound(string name, bool game, bool microphone, float gameVolume, float microphoneVolume, double seconds)
        {
            Field("File name", name);
            Get<Toggle>("Record game sound").isOn = game;
            Get<Toggle>("Record microphone").isOn = microphone;
            Get<Slider>("Game volume").value = gameVolume;
            Get<Slider>("Microphone volume").value = microphoneVolume;
            Click("Start");
            for (int i = 0; i < 6000 && !Progress().Contains("Recording") && Result() == ""; i++) await Task.Delay(50); // the permission
            Check(Progress().Contains("Recording"), $"{name} records: {Result()}");
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            if (name == "Game1Mic1") Screenshot("sound");
            Click("Stop");
            await Finished(name);
        }

        /// <summary>Clicks the record button prefab with a virtual mouse, through Unity's whole input path.</summary>
        async Task RunMouse()
        {
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            foreach (InputDevice device in InputSystem.devices)
                if (device is Pointer) InputSystem.DisableDevice(device); // someone may be using the real mouse
            var mouse = InputSystem.AddDevice<Mouse>();
            var recorder = FindAnyObjectByType<CameraRecorderBehaviour>();
            GameObject.Find("Result").GetComponent<Text>().text = "";
            await Press(mouse, "Record or Stop");
            Check(recorder.State == RecorderState.Recording, "a click on the button starts");
            await Task.Delay(1100);
            Screenshot("button_recording");
            await Press(mouse, "Pause or Resume");
            Check(recorder.State == RecorderState.Paused, "a click pauses");
            double paused = recorder.ElapsedSeconds;
            await Task.Delay(800);
            Screenshot("button_paused");
            Check(recorder.ElapsedSeconds == paused, "the time stands still");
            await Press(mouse, "Pause or Resume");
            Check(recorder.State == RecorderState.Recording, "a click resumes");
            await Task.Delay(1000);
            await Press(mouse, "Record or Stop");
            await Finished($"button, {recorder.ElapsedSeconds:0.00} s");

            // Both recorders at once.
            Field("Folder", s_folder ?? "x");
            Field("File name", "Both");
            Get<InputField>("Full width").text = "1920";
            await Press(mouse, "Start");
            await Press(mouse, "Record or Stop");
            await Task.Delay(2000);
            string second = null;
            recorder.OnCompleted.AddListener(path => second = path);
            await Press(mouse, "Stop");
            await Finished("example controls while the button records");
            Check(recorder.State == RecorderState.Recording, "the other recording goes on");
            await Press(mouse, "Record or Stop");
            for (int i = 0; i < 50 && second == null; i++) await Task.Delay(100);
            Check(File.Exists(second), $"button at the same time: {second}");

            // A scene without an EventSystem, and a scene change while recording.
            DestroyImmediate(EventSystem.current.gameObject);
            CameraRecorderBehaviour copy = Instantiate(recorder);
            Destroy(recorder.gameObject);
            await Task.Delay(300);
            string kept = null;
            copy.OnCompleted.AddListener(path => kept = path);
            await Press(mouse, "Record or Stop");
            Check(copy.State == RecorderState.Recording, "the prefab made its own EventSystem");
            await Task.Delay(1000);
            Destroy(copy.gameObject);
            for (int i = 0; i < 50 && kept == null; i++) await Task.Delay(100);
            Check(File.Exists(kept), $"destroying the recorder keeps the file: {kept}");
        }

        static async Task Press(Mouse mouse, string target)
        {
            // By type, because the record button has an icon called Stop too.
            RectTransform rect = null;
            foreach (Button button in FindObjectsByType<Button>(FindObjectsSortMode.None))
                if (button.name == target) rect = (RectTransform)button.transform;
            var state = new MouseState { position = rect.TransformPoint(rect.rect.center) };
            InputSystem.QueueStateEvent(mouse, state);
            await Task.Delay(60);
            var hits = new System.Collections.Generic.List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = state.position }, hits);
            Debug.Log($"SSCR_CLICK: {target} at {state.position}, on top: {(hits.Count > 0 ? hits[0].gameObject.name : "nothing")}, frame {Time.frameCount}");
            InputSystem.QueueStateEvent(mouse, state.WithButton(MouseButton.Left));
            await Task.Delay(60);
            InputSystem.QueueStateEvent(mouse, state.WithButton(MouseButton.Left, false));
            await Task.Delay(60);
        }

        async Task Finished(string name)
        {
            for (int i = 0; i < 100 && Result() == ""; i++) await Task.Delay(100);
            Check(Result().StartsWith("File"), $"{name}: {Result()} | {Progress().Replace("\n", ", ")}");
            string path = Result().Split('\n')[0].Substring(Result().IndexOf(": ", StringComparison.Ordinal) + 2);
            Check(File.Exists(path), "the file exists");
            await Task.Yield();
        }

        void Check(bool ok, string text)
        {
            _failed |= !ok;
            Debug.Log($"SSCR_CHECK: {(ok ? "PASS" : "FAIL")} {text}");
        }

        static string Progress() => GameObject.Find("Progress").GetComponent<Text>().text;
        static string Result() => GameObject.Find("Result").GetComponent<Text>().text;
        static void Field(string label, string text) => Get<InputField>(label).text = text;
        static T Get<T>(string label) where T : Component => GameObject.Find(label).GetComponentInChildren<T>();

        static void Click(string button)
        {
            var target = Get<Button>(button);
            if (!target.interactable) throw new InvalidOperationException($"{button} cannot be clicked.");
            target.onClick.Invoke();
        }

        static void Screenshot(string name)
        {
            if (s_shots != null) ScreenCapture.CaptureScreenshot(Path.Combine(s_shots, name + ".png"));
        }

        static string Option(string name)
        {
            string[] args = TestRunner.Arguments();
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        static bool HasFlag(string name) => Array.IndexOf(TestRunner.Arguments(), name) >= 0;
    }
}
