using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>Records a camera in Play mode without changes to the scene, and lists the recordings.</summary>
    sealed class RecorderWindow : EditorWindow
    {
        const string Automatic = "Automatic";
        const float Margin = 10;
        const float RowHeight = 40;

        SerializedObject _serialized;
        FileInfo[] _files = Array.Empty<FileInfo>();
        string _filesError;
        Vector2 _scroll;
        GUIStyle _page;

        [MenuItem("Tools/Camera Recorder/Recorder Window", false, 0)]
        static void Open() => GetWindow<RecorderWindow>().Show();

        void OnEnable()
        {
            titleContent = new GUIContent("Camera Recorder", RecorderGUI.Icon("Camera Icon"));
            minSize = new Vector2(320, 260);
            wantsMouseMove = true; // buttons react to the mouse
            _serialized = RecorderWindowSettings.instance.Serialize();
            EditorRecording.Changed += OnChanged;
            FindFiles();
        }

        void OnDisable() => EditorRecording.Changed -= OnChanged;

        void OnFocus() => FindFiles();

        void OnChanged()
        {
            FindFiles();
            Repaint();
        }

        // Ten times per second, for the time and the frame counters.
        void OnInspectorUpdate()
        {
            if (EditorRecording.IsBusy) Repaint();
        }

        void OnGUI()
        {
            if (Event.current.type == EventType.MouseMove) Repaint();
            _page ??= new GUIStyle { padding = new RectOffset((int)Margin, (int)Margin, (int)Margin, 2) };
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            using (new EditorGUILayout.VerticalScope(_page))
            {
                RecorderSettingsGUI.DrawSupport();
                DrawPanel();
                if (EditorRecording.Error != null)
                {
                    EditorGUILayout.HelpBox(EditorRecording.Error, MessageType.Error);
                    GUILayout.Space(8);
                }
                DrawSettings();
                DrawFiles();
            }
            EditorGUILayout.EndScrollView();
        }

        static void DrawPanel()
        {
            RecorderWindowSettings settings = RecorderWindowSettings.instance;
            Camera camera = EditorCameras.Resolve(settings.CameraPath);
            new RecorderPanel
            {
                Recorder = EditorRecording.Recorder,
                Camera = RecorderPanel.CameraText(settings.CameraChoice, camera, settings.CameraPaths.Count),
                Settings = settings.EffectiveSettings(),
                StartLabel = EditorApplication.isPlaying ? "Record" : "Play and Record",
                CanStart = CameraRecorder.IsSupported && !EditorRecording.IsBusy &&
                           !EditorApplication.isCompiling && !EditorUtility.scriptCompilationFailed &&
                           EditorApplication.isPlaying == EditorApplication.isPlayingOrWillChangePlaymode,
                Start = EditorRecording.Start,
                Stop = EditorRecording.Stop,
                Pause = EditorRecording.Pause,
                Resume = EditorRecording.Resume
            }.Draw();
        }

        void DrawSettings()
        {
            RecorderWindowSettings settings = RecorderWindowSettings.instance;
            _serialized.Update();
            using (var section = new RecorderGUI.Section("Capture", "Camera Icon"))
                if (section.IsOpen)
                {
                    using (new EditorGUI.DisabledScope(EditorRecording.IsBusy))
                    {
                        CameraChoice? choice = new RecorderSettingsGUI(_serialized).DrawCameraChoice();
                        if (choice == CameraChoice.One) DrawCamera(_serialized.FindProperty("CameraPath"));
                        if (choice == CameraChoice.Several) DrawCameras(_serialized.FindProperty("CameraPaths"));
                    }
                    EditorGUILayout.PropertyField(_serialized.FindProperty("RecordOnPlay"),
                        new GUIContent("Record on Play", "Starts a recording every time you enter Play mode, also while this window is closed."));
                }

            using (new EditorGUI.DisabledScope(EditorRecording.IsBusy)) // they are read at the start
            {
                var gui = new RecorderSettingsGUI(_serialized);
                gui.DrawVideo(settings.EffectiveSettings());
                gui.DrawSound();
                gui.DrawFile(false); // the list has the button
            }
            if (!_serialized.ApplyModifiedProperties()) return;
            settings.Save();
            FindFiles();
        }

        /// <summary>A checkbox for every camera of the scene, and for chosen ones that are not in it.</summary>
        static void DrawCameras(SerializedProperty paths)
        {
            SortedList<string, Camera> found = EditorCameras.Find();
            var names = new List<string>(found.Keys);
            for (int i = 0; i < paths.arraySize; i++)
            {
                string path = paths.GetArrayElementAtIndex(i).stringValue;
                if (!found.ContainsKey(path)) names.Add(path);
            }
            if (names.Count == 0) EditorGUILayout.LabelField(" ", "There are no cameras in the scene");

            foreach (string name in names)
            {
                int index = -1;
                for (int i = 0; i < paths.arraySize && index < 0; i++)
                    if (paths.GetArrayElementAtIndex(i).stringValue == name) index = i;

                string note = !found.TryGetValue(name, out Camera camera) ? " (not in the scene)"
                    : camera.targetTexture != null ? " (draws to a texture)" : "";
                Rect line = EditorGUILayout.GetControlRect();
                line.xMin += EditorGUIUtility.labelWidth + 2;
                bool chosen = EditorGUI.ToggleLeft(line, new GUIContent(name + note, name + note), index >= 0);
                if (chosen == index >= 0) continue;
                if (!chosen)
                {
                    paths.DeleteArrayElementAtIndex(index);
                    continue;
                }
                paths.InsertArrayElementAtIndex(paths.arraySize);
                paths.GetArrayElementAtIndex(paths.arraySize - 1).stringValue = name;
            }
        }

        static void DrawCamera(SerializedProperty path)
        {
            var names = new List<string> { Automatic };
            names.AddRange(EditorCameras.Find().Keys);
            int shown = path.stringValue.Length == 0 ? 0 : names.IndexOf(path.stringValue, 1);
            if (shown < 0)
            {
                shown = names.Count;
                names.Add(path.stringValue + " (not in the scene)");
            }
            EditorGUI.BeginChangeCheck();
            int chosen = EditorGUILayout.Popup(new GUIContent("Camera", "Automatic is the camera with the tag MainCamera, or else the one that fills most of the screen."), shown, names.ToArray());
            if (EditorGUI.EndChangeCheck() && chosen != shown) path.stringValue = chosen == 0 ? "" : names[chosen];
        }

        void DrawFiles()
        {
            string note = _files.Length == 0 ? null : _files.Length == 1 ? "1 file" : _files.Length + " files";
            using var section = new RecorderGUI.Section("Recordings", "VideoPlayer Icon", hasCorner: true, note: note);
            if (RecorderGUI.IconButton(section.Corner, "FolderOpened Icon", "Open the recordings folder"))
                CameraRecorderBehaviourEditor.OpenFolder(RecorderWindowSettings.instance.Settings.FolderName);
            if (!section.IsOpen) return;

            if (_filesError != null) EditorGUILayout.HelpBox(_filesError, MessageType.Error);
            else if (_files.Length == 0)
            {
                Rect empty = GUILayoutUtility.GetRect(0, 40, GUILayout.ExpandWidth(true));
                RecorderGUI.Subtitle(empty, "No recordings in this folder yet", TextAnchor.MiddleCenter);
            }

            FileInfo delete = null;
            for (int i = 0; i < _files.Length; i++)
                if (DrawFile(_files[i], i > 0)) delete = _files[i];
            if (delete != null) Delete(delete);
        }

        /// <returns>True when the file should be deleted.</returns>
        static bool DrawFile(FileInfo file, bool line)
        {
            string show = Application.platform == RuntimePlatform.OSXEditor ? "Finder" : "Explorer";
            Rect row = GUILayoutUtility.GetRect(0, RowHeight, GUILayout.ExpandWidth(true));
            if (line) RecorderGUI.Line(row);

            const float button = 26, gap = 2;
            var play = new Rect(row.xMax - 3 * button - 2 * gap + 4, row.center.y - button / 2, button, button);
            var reveal = new Rect(play.xMax + gap, play.y, button, button);
            var trash = new Rect(reveal.xMax + gap, play.y, button, button);
            var text = new Rect(row.x + 1, row.y + 4, play.x - row.x - 7, 17);
            RecorderGUI.Label(text, new GUIContent(file.Name, file.FullName));
            text.y += 17;
            text.height = 14;
            RecorderGUI.Subtitle(text, $"{file.LastWriteTime:g}  ·  {file.Length / 1e6:0.0} MB");

            if (RecorderGUI.IconButton(play, "PlayButton", "Play the video")) EditorUtility.OpenWithDefaultApp(file.FullName);
            if (RecorderGUI.IconButton(reveal, "Folder Icon", "Show the file in " + show)) EditorUtility.RevealInFinder(file.FullName);
            return RecorderGUI.TrashButton(trash, "Delete the file");
        }

        void Delete(FileInfo file)
        {
            if (EditorUtility.DisplayDialog("Delete the recording?", $"{file.Name}\n\nThis cannot be undone.", "Delete", "Cancel"))
                try
                {
                    file.Delete();
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Debug.LogError($"[CameraRecorder] Cannot delete the recording: {e.Message}");
                }
            FindFiles();
            GUIUtility.ExitGUI(); // the dialog ended the layout of this event
        }

        void FindFiles()
        {
            _filesError = null;
            try
            {
                string[] paths = CameraRecorder.FindRecordings(RecorderWindowSettings.instance.Settings.FolderName);
                _files = Array.ConvertAll(paths, path => new FileInfo(path));
                foreach (FileInfo file in _files) file.Refresh(); // reads size and date now, not while drawing
            }
            catch (RecorderException e) // a folder name that is not valid
            {
                _files = Array.Empty<FileInfo>();
                _filesError = e.Message;
            }
        }
    }
}
