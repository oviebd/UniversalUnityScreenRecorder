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
        const float NarrowButton = 50;

        SerializedObject _serialized;
        FileInfo[] _files = Array.Empty<FileInfo>();
        string _filesError;
        Vector2 _scroll;
        [SerializeField] bool _showSettings = true;

        [MenuItem("Tools/Camera Recorder/Recorder Window", false, 0)]
        static void Open() => GetWindow<RecorderWindow>().Show();

        void OnEnable()
        {
            titleContent = new GUIContent("Camera Recorder");
            minSize = new Vector2(320, 260);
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
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            RecorderSettingsGUI.DrawSupport();
            DrawControls();
            DrawStatus();
            DrawSettings();
            DrawFiles();
            EditorGUILayout.EndScrollView();
        }

        static void DrawControls()
        {
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (EditorRecording.IsActive) CameraRecorderBehaviourEditor.Button("Stop", true, EditorRecording.Stop);
                else
                {
                    bool ready = CameraRecorder.IsSupported && !EditorRecording.IsBusy &&
                                 !EditorApplication.isCompiling && !EditorUtility.scriptCompilationFailed &&
                                 EditorApplication.isPlaying == EditorApplication.isPlayingOrWillChangePlaymode;
                    CameraRecorderBehaviourEditor.Button(EditorApplication.isPlaying ? "Record" : "Play and Record", ready,
                        EditorRecording.Start);
                }
                // The editor's own pause cannot be ended here.
                bool canPause = EditorRecording.IsActive && !EditorApplication.isPaused;
                if (EditorRecording.State == RecorderState.Paused && canPause)
                    CameraRecorderBehaviourEditor.Button("Resume", true, EditorRecording.Resume);
                else CameraRecorderBehaviourEditor.Button("Pause", canPause, EditorRecording.Pause);
            }
        }

        static void DrawStatus()
        {
            if (EditorRecording.Error != null) EditorGUILayout.HelpBox(EditorRecording.Error, MessageType.Error);
            CameraRecorder recorder = EditorRecording.Recorder;
            if (recorder == null || EditorRecording.State == RecorderState.Failed) return;

            string state = EditorRecording.State.ToString();
            if (EditorRecording.IsActive && EditorApplication.isPaused) state += " with the editor";
            EditorGUILayout.LabelField($"{state}, {recorder.ElapsedSeconds:0.0} s", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(new GUIContent(
                $"{recorder.ActualCodec.ToString().ToUpperInvariant()}, {recorder.CapturedFrames} frames written, " +
                $"{recorder.DroppedFrames} dropped, {recorder.MissedFrames} missed",
                "Dropped: the encoder was too slow. Missed: the game ran slower than the recording, for example " +
                "because Unity was in the background."), EditorStyles.miniLabel);
        }

        void DrawSettings()
        {
            RecorderWindowSettings settings = RecorderWindowSettings.instance;
            _serialized.Update();
            EditorGUILayout.Space();
            EditorGUILayout.PropertyField(_serialized.FindProperty("RecordOnPlay"),
                new GUIContent("Record on Play", "Starts a recording every time you enter Play mode, also while this window is closed."));

            using (new EditorGUI.DisabledScope(EditorRecording.IsBusy)) // they are read at the start
            {
                DrawCamera(_serialized.FindProperty("CameraPath"));
                _showSettings = EditorGUILayout.Foldout(_showSettings, "Settings", true);
                if (_showSettings)
                {
                    var gui = new RecorderSettingsGUI(_serialized);
                    gui.DrawVideo(settings.EffectiveSettings());
                    gui.DrawSound();
                    gui.DrawFile();
                }
            }
            if (!_serialized.ApplyModifiedProperties()) return;
            settings.Save();
            FindFiles();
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
            int chosen = EditorGUILayout.Popup(new GUIContent("Camera", "Automatic is the camera with the tag MainCamera, or else the active one on top."), shown, names.ToArray());
            if (EditorGUI.EndChangeCheck() && chosen != shown) path.stringValue = chosen == 0 ? "" : names[chosen];
        }

        void DrawFiles()
        {
            RecorderSettingsGUI.Header("Recordings");
            if (_filesError != null) EditorGUILayout.HelpBox(_filesError, MessageType.Error);
            else if (_files.Length == 0) EditorGUILayout.LabelField("There are no recordings in this folder.", EditorStyles.miniLabel);

            string show = Application.platform == RuntimePlatform.OSXEditor ? "Finder" : "Explorer";
            FileInfo delete = null;
            foreach (FileInfo file in _files)
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(new GUIContent(file.Name, $"{file.FullName}\n{file.LastWriteTime:g}"), GUILayout.MinWidth(80));
                    GUILayout.Label($"{file.Length / 1e6:0.0} MB", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                    if (GUILayout.Button("Play", GUILayout.Width(NarrowButton))) EditorUtility.OpenWithDefaultApp(file.FullName);
                    if (GUILayout.Button(new GUIContent(show, "Show the file in " + show), GUILayout.Width(NarrowButton)))
                        EditorUtility.RevealInFinder(file.FullName);
                    if (GUILayout.Button("Delete", GUILayout.Width(NarrowButton))) delete = file;
                }
            if (delete != null) Delete(delete);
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
