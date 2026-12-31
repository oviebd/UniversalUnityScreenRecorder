using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>The Inspector of CameraRecorderBehaviour, with buttons to record in Play mode.</summary>
    [CustomEditor(typeof(CameraRecorderBehaviour))]
    [CanEditMultipleObjects]
    public sealed class CameraRecorderBehaviourEditor : UnityEditor.Editor
    {
        static readonly string[] s_qualities = { "Low", "Medium", "High", "Very High", "Custom" };
        static readonly int s_custom = s_qualities.Length - 1;

        static bool s_showEvents;

        public override bool RequiresConstantRepaint() => Application.isPlaying;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            if (!CameraRecorder.IsSupported)
                EditorGUILayout.HelpBox(
                    $"This editor cannot record with {SystemInfo.graphicsDeviceType}. macOS and iOS need Metal, Windows " +
                    "needs Direct3D11, and Android needs Vulkan or OpenGLES3.", MessageType.Warning);

            Field("Camera", "Camera", "The camera to record. When empty, the main camera.");
            DrawVideo();
            DrawSound();
            DrawFile();
            DrawEvents();
            serializedObject.ApplyModifiedProperties();
            if (Application.isPlaying && targets.Length == 1) DrawControls((CameraRecorderBehaviour)target);
        }

        void DrawVideo()
        {
            Header("Video");
            SerializedProperty usePreset = serializedObject.FindProperty("UsePreset");
            SerializedProperty quality = serializedObject.FindProperty("Quality");
            bool mixed = usePreset.hasMultipleDifferentValues || quality.hasMultipleDifferentValues;
            int shown = usePreset.boolValue ? quality.enumValueIndex : s_custom;

            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            int chosen = EditorGUILayout.Popup(new GUIContent("Quality"), shown, s_qualities);
            if (EditorGUI.EndChangeCheck())
            {
                usePreset.boolValue = chosen != s_custom;
                if (chosen != s_custom) quality.enumValueIndex = chosen;
            }
            EditorGUI.showMixedValue = false;

            bool preset = usePreset.boolValue;
            Field("Settings.Width", preset ? "Full Width" : "Width", "In pixels. Low and Medium record a smaller picture.");
            Field("Settings.Height", preset ? "Full Height" : "Height", "In pixels. Low and Medium record a smaller picture.");
            if (!preset || mixed)
            {
                Field("Settings.FrameRate", "Frames per Second", "The game must run at least this fast.");
                Field("Settings.VideoBitrate", "Video Bitrate", "Bits per second with H.264. HEVC uses 75% of it.");
            }
            else if (targets.Length == 1)
            {
                RecorderSettings result = ((CameraRecorderBehaviour)target).EffectiveSettings();
                EditorGUILayout.LabelField(" ", $"{result.Width} x {result.Height}, {result.FrameRate} fps, " +
                                                $"{result.VideoBitrate * (result.Codec == RecorderCodec.Hevc ? 0.75 : 1) / 1e6:0.0} Mbit/s", EditorStyles.miniLabel);
            }
            Field("Settings.Codec", "Codec", "HEVC makes smaller files, but not every device can play them. " +
                                             "Where it cannot be recorded, the video becomes H.264.");
            Field("Settings.MaxDurationSeconds", "Time Limit", "Seconds, without pauses. 0 means no limit.");
        }

        void DrawSound()
        {
            Header("Sound");
            Field("Settings.RecordAudio", "Record Game Sound", "Records what the active AudioListener hears.");
            bool game = serializedObject.FindProperty("Settings.RecordAudio").boolValue;
            if (game) Volume("Settings.GameVolume", "Game Volume");
            Field("Settings.RecordMicrophone", "Record Microphone", "Mixed with the game's sound into one track. The user is asked for permission.");
            bool microphone = serializedObject.FindProperty("Settings.RecordMicrophone").boolValue;
            if (microphone) Volume("Settings.MicrophoneVolume", "Microphone Volume");
            if (microphone && string.IsNullOrEmpty(PlayerSettings.iOS.microphoneUsageDescription))
                EditorGUILayout.HelpBox("Builds need Microphone Usage Description in the Player Settings. Without it " +
                                        "the system does not allow the microphone.", MessageType.Warning);
            if (!serializedObject.FindProperty("UsePreset").boolValue && (game || microphone))
                Field("Settings.AudioBitrate", "Sound Bitrate", "Bits per second.");
        }

        void DrawFile()
        {
            Header("File");
            Field("Settings.FolderName", "Folder", "Under Application.persistentDataPath. May contain subfolders: Replays/Level 1");
            Field("Settings.FileName", "File Name", "When empty, the date and time. A name that exists gets a number.");
            Field("Settings.SaveToGallery", "Save to Gallery", "Also copies the file to the user's Movies folder (macOS, Android), Videos folder (Windows) or Photos (iOS).");
            if (GUILayout.Button("Open Recordings Folder"))
                OpenFolder(serializedObject.FindProperty("Settings.FolderName").stringValue);
        }

        void DrawEvents()
        {
            EditorGUILayout.Space();
            s_showEvents = EditorGUILayout.Foldout(s_showEvents, "Events", true);
            if (!s_showEvents) return;
            EditorGUILayout.PropertyField(serializedObject.FindProperty("OnStateChanged"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("OnCompleted"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("OnFailed"));
        }

        static void DrawControls(CameraRecorderBehaviour recorder)
        {
            RecorderState state = recorder.State;
            bool active = state == RecorderState.Recording || state == RecorderState.Paused;
            Header($"{state}, {recorder.ElapsedSeconds:0.0} s");
            using (new EditorGUILayout.HorizontalScope())
            {
                Button("Start", !active && state != RecorderState.Stopping, recorder.StartRecording);
                if (state == RecorderState.Paused) Button("Resume", true, recorder.ResumeRecording);
                else Button("Pause", active, recorder.PauseRecording);
                Button("Stop", active, recorder.StopRecording);
            }
        }

        static void Button(string label, bool enabled, Action onClick)
        {
            using (new EditorGUI.DisabledScope(!enabled))
                if (GUILayout.Button(label)) onClick();
        }

        void Volume(string property, string label) =>
            EditorGUILayout.Slider(serializedObject.FindProperty(property), 0, 2, new GUIContent(label, "Only in the file. 1 is unchanged."));

        void Field(string property, string label, string tooltip) =>
            EditorGUILayout.PropertyField(serializedObject.FindProperty(property), new GUIContent(label, tooltip));

        static void Header(string title)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }

        /// <summary>Opens the folder, or the nearest parent that exists.</summary>
        internal static void OpenFolder(string name)
        {
            string root = Application.persistentDataPath;
            string folder = string.IsNullOrEmpty(name) ? root : Path.Combine(root, name);
            EditorUtility.OpenWithDefaultApp(Directory.Exists(folder) ? folder : root);
        }
    }
}
