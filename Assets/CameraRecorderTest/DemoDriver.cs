using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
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
                await Task.Delay(1000);
                Debug.Log($"SSCR_SCREEN: {Screen.width}x{Screen.height} {Screen.fullScreenMode}");
                Screenshot("idle");
                if (HasFlag("-sscr-look")) await Task.Delay(500);
                else await RunAll();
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

            Field("Time limit, s (0 = none)", "0");
            Field("File name", "");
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

        async Task Finished(string name)
        {
            for (int i = 0; i < 100 && Result() == ""; i++) await Task.Delay(100);
            Check(Result().StartsWith("File"), $"{name}: {Result()} | {Progress().Replace("\n", ", ")}");
            string path = Result().Substring(Result().IndexOf(": ", StringComparison.Ordinal) + 2);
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
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        static bool HasFlag(string name) => Array.IndexOf(Environment.GetCommandLineArgs(), name) >= 0;
    }
}
