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
        public override bool RequiresConstantRepaint() => Application.isPlaying;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            RecorderSettingsGUI.DrawSupport();
            GUILayout.Space(4);
            if (Application.isPlaying && targets.Length == 1) DrawPanel((CameraRecorderBehaviour)target);

            var settings = new RecorderSettingsGUI(serializedObject);
            using (var section = new RecorderGUI.Section("Capture", "Camera Icon"))
                if (section.IsOpen)
                {
                    CameraChoice? choice = settings.DrawCameraChoice();
                    if (choice == CameraChoice.One) settings.Field("Camera", "Camera", "The camera to record. When empty, the main camera.");
                    if (choice == CameraChoice.Several)
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            GUILayout.Space(12); // the arrow of a list is left of it
                            EditorGUILayout.PropertyField(serializedObject.FindProperty("Cameras"),
                                new GUIContent("Cameras", "With URP, a base camera brings the overlay cameras of its stack."));
                        }
                }
            settings.DrawVideo(targets.Length == 1 ? ((CameraRecorderBehaviour)target).EffectiveSettings() : null);
            settings.DrawSound(true);
            settings.DrawFile(true);
            using (var section = new RecorderGUI.Section("Events", "EventSystem Icon", false))
                if (section.IsOpen)
                {
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("OnStateChanged"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("OnCompleted"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("OnFailed"));
                }
            serializedObject.ApplyModifiedProperties();
        }

        static void DrawPanel(CameraRecorderBehaviour behaviour)
        {
            Camera camera = behaviour.Camera != null ? behaviour.Camera : Camera.main;
            new RecorderPanel
            {
                Recorder = behaviour.Recorder,
                Camera = RecorderPanel.CameraText(behaviour.CameraChoice, camera, behaviour.Cameras.Count),
                Settings = behaviour.EffectiveSettings(),
                StartLabel = "Record",
                CanStart = CameraRecorder.IsSupported && behaviour.State != RecorderState.Stopping,
                Start = behaviour.StartRecording,
                Stop = behaviour.StopRecording,
                Pause = behaviour.PauseRecording,
                Resume = behaviour.ResumeRecording
            }.Draw();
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
