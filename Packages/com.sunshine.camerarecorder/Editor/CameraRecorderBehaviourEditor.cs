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
        static bool s_showEvents;

        public override bool RequiresConstantRepaint() => Application.isPlaying;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            RecorderSettingsGUI.DrawSupport();

            var settings = new RecorderSettingsGUI(serializedObject);
            settings.Field("Camera", "Camera", "The camera to record. When empty, the main camera.");
            settings.DrawVideo(targets.Length == 1 ? ((CameraRecorderBehaviour)target).EffectiveSettings() : null);
            settings.DrawSound();
            if (serializedObject.FindProperty("Settings.RecordMicrophone").boolValue &&
                string.IsNullOrEmpty(PlayerSettings.iOS.microphoneUsageDescription))
                EditorGUILayout.HelpBox("Builds need Microphone Usage Description in the Player Settings. Without it " +
                                        "the system does not allow the microphone.", MessageType.Warning);
            settings.DrawFile();
            DrawEvents();
            serializedObject.ApplyModifiedProperties();
            if (Application.isPlaying && targets.Length == 1) DrawControls((CameraRecorderBehaviour)target);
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
            RecorderSettingsGUI.Header($"{state}, {recorder.ElapsedSeconds:0.0} s");
            using (new EditorGUILayout.HorizontalScope())
            {
                Button("Start", !active && state != RecorderState.Stopping, recorder.StartRecording);
                if (state == RecorderState.Paused) Button("Resume", true, recorder.ResumeRecording);
                else Button("Pause", active, recorder.PauseRecording);
                Button("Stop", active, recorder.StopRecording);
            }
        }

        internal static void Button(string label, bool enabled, Action onClick)
        {
            using (new EditorGUI.DisabledScope(!enabled))
                if (GUILayout.Button(label)) onClick();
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
