using UnityEditor;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>
    /// Draws the recording settings, for the Inspector and the Recorder Window. The object needs the
    /// fields UsePreset, Quality and Settings.
    /// </summary>
    readonly struct RecorderSettingsGUI
    {
        static readonly string[] s_qualities = { "Low", "Medium", "High", "Very High", "Custom" };
        static readonly int s_custom = s_qualities.Length - 1;

        readonly SerializedObject _object;

        public RecorderSettingsGUI(SerializedObject target) => _object = target;

        /// <summary>A warning when this editor cannot record.</summary>
        public static void DrawSupport()
        {
            if (!CameraRecorder.IsSupported)
                EditorGUILayout.HelpBox(
                    $"This editor cannot record with {SystemInfo.graphicsDeviceType}. macOS and iOS need Metal, Windows " +
                    "needs Direct3D11, and Android needs Vulkan or OpenGLES3.", MessageType.Warning);
        }

        /// <param name="result">The settings after the preset was applied, or null to not show them.</param>
        public void DrawVideo(RecorderSettings result)
        {
            Header("Video");
            SerializedProperty usePreset = _object.FindProperty("UsePreset");
            SerializedProperty quality = _object.FindProperty("Quality");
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
            else if (result != null)
            {
                EditorGUILayout.LabelField(" ", $"{result.Width} x {result.Height}, {result.FrameRate} fps, " +
                                                $"{result.VideoBitrate * (result.Codec == RecorderCodec.Hevc ? 0.75 : 1) / 1e6:0.0} Mbit/s", EditorStyles.miniLabel);
            }
            Field("Settings.Codec", "Codec", "HEVC makes smaller files, but not every device can play them. " +
                                             "Where it cannot be recorded, the video becomes H.264.");
            Field("Settings.MaxDurationSeconds", "Time Limit", "Seconds, without pauses. 0 means no limit.");
        }

        public void DrawSound()
        {
            Header("Sound");
            Field("Settings.RecordAudio", "Record Game Sound", "Records what the active AudioListener hears.");
            bool game = _object.FindProperty("Settings.RecordAudio").boolValue;
            if (game) Volume("Settings.GameVolume", "Game Volume");
            Field("Settings.RecordMicrophone", "Record Microphone", "Mixed with the game's sound into one track. The user is asked for permission.");
            bool microphone = _object.FindProperty("Settings.RecordMicrophone").boolValue;
            if (microphone) Volume("Settings.MicrophoneVolume", "Microphone Volume");
            if (!_object.FindProperty("UsePreset").boolValue && (game || microphone))
                Field("Settings.AudioBitrate", "Sound Bitrate", "Bits per second.");
        }

        public void DrawFile()
        {
            Header("File");
            Field("Settings.FolderName", "Folder", "Under Application.persistentDataPath. May contain subfolders: Replays/Level 1");
            Field("Settings.FileName", "File Name", "When empty, the date and time. A name that exists gets a number.");
            Field("Settings.SaveToGallery", "Save to Gallery", "Also copies the file to the user's Movies folder (macOS, Android), Videos folder (Windows) or Photos (iOS).");
            if (GUILayout.Button("Open Recordings Folder"))
                CameraRecorderBehaviourEditor.OpenFolder(_object.FindProperty("Settings.FolderName").stringValue);
        }

        void Volume(string property, string label) =>
            EditorGUILayout.Slider(_object.FindProperty(property), 0, 2, new GUIContent(label, "Only in the file. 1 is unchanged."));

        public void Field(string property, string label, string tooltip) =>
            EditorGUILayout.PropertyField(_object.FindProperty(property), new GUIContent(label, tooltip));

        public static void Header(string title)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }
    }
}
