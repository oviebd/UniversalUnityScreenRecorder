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

        static readonly string[] s_cameraChoices = { "One Camera", "Chosen Cameras", "All Cameras" };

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

        /// <returns>The choice, or null when several objects differ.</returns>
        public CameraChoice? DrawCameraChoice()
        {
            SerializedProperty choice = _object.FindProperty("CameraChoice");
            EditorGUI.showMixedValue = choice.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            int chosen = EditorGUILayout.Popup(new GUIContent("Record", "Several cameras become one picture, as on the screen: " +
                "in the order of their Depth, and each in its Viewport Rect. Screen Space - Overlay canvases are never in the video."),
                choice.enumValueIndex, s_cameraChoices);
            if (EditorGUI.EndChangeCheck()) choice.enumValueIndex = chosen;
            EditorGUI.showMixedValue = false;
            return choice.hasMultipleDifferentValues ? null : (CameraChoice)choice.enumValueIndex;
        }

        /// <param name="result">The settings after the preset was applied, or null to not show them.</param>
        public void DrawVideo(RecorderSettings result)
        {
            using var section = new RecorderGUI.Section("Video", "VideoClip Icon");
            if (!section.IsOpen) return;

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
            DrawSize(preset);
            if (!preset || mixed)
            {
                Field("Settings.FrameRate", "Frames per Second", "The game must run at least this fast.");
                Field("Settings.VideoBitrate", "Video Bitrate", "Bits per second with H.264. HEVC uses 75% of it.");
            }
            else if (result != null)
            {
                Rect line = EditorGUILayout.GetControlRect(false, 16);
                line.xMin += EditorGUIUtility.labelWidth + 2;
                RecorderGUI.Subtitle(line, Describe(result, result.Codec));
            }
            Field("Settings.Codec", "Codec", "HEVC makes smaller files, but not every device can play them. " +
                                             "Where it cannot be recorded, the video becomes H.264.");
            Field("Settings.MaxDurationSeconds", "Time Limit", "Seconds, without pauses. 0 means no limit.", "s");
        }

        /// <summary>Size, frame rate and bitrate: 1920 × 1080 · 30 fps · 10.5 Mbit/s</summary>
        internal static string Describe(RecorderSettings settings, RecorderCodec codec) =>
            $"{settings.Width} × {settings.Height}  ·  {settings.FrameRate} fps  ·  " +
            $"{settings.VideoBitrate * (codec == RecorderCodec.Hevc ? 0.75 : 1) / 1e6:0.0} Mbit/s";

        // Width and height in one line.
        void DrawSize(bool preset)
        {
            Rect line = EditorGUILayout.GetControlRect();
            Rect fields = EditorGUI.PrefixLabel(line, new GUIContent(preset ? "Full Size" : "Size",
                "Width and height in pixels. Low and Medium record a smaller picture."));
            const float gap = 18;
            float width = (fields.width - gap) / 2;
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            EditorGUI.PropertyField(new Rect(fields.x, fields.y, width, fields.height), _object.FindProperty("Settings.Width"), GUIContent.none);
            RecorderGUI.Subtitle(new Rect(fields.x + width, fields.y, gap, fields.height), "×", TextAnchor.MiddleCenter);
            EditorGUI.PropertyField(new Rect(fields.xMax - width, fields.y, width, fields.height), _object.FindProperty("Settings.Height"), GUIContent.none);
            EditorGUI.indentLevel = indent;
        }

        /// <param name="buildNeedsDescription">Warns when builds would not get the microphone.</param>
        public void DrawSound(bool buildNeedsDescription = false)
        {
            using var section = new RecorderGUI.Section("Sound", "AudioSource Icon");
            if (!section.IsOpen) return;

            Field("Settings.RecordAudio", "Record Game Sound", "Records what the active AudioListener hears.");
            bool game = _object.FindProperty("Settings.RecordAudio").boolValue;
            if (game) Volume("Settings.GameVolume", "Game Volume");
            Field("Settings.RecordMicrophone", "Record Microphone", "Mixed with the game's sound into one track. The user is asked for permission.");
            bool microphone = _object.FindProperty("Settings.RecordMicrophone").boolValue;
            if (microphone) Volume("Settings.MicrophoneVolume", "Microphone Volume");
            if (!_object.FindProperty("UsePreset").boolValue && (game || microphone))
                Field("Settings.AudioBitrate", "Sound Bitrate", "Bits per second.");
            if (microphone && buildNeedsDescription && string.IsNullOrEmpty(PlayerSettings.iOS.microphoneUsageDescription))
                EditorGUILayout.HelpBox("Builds need Microphone Usage Description in the Player Settings. Without it " +
                                        "the system does not allow the microphone.", MessageType.Warning);
        }

        /// <param name="folderButton">Adds a button that opens the folder.</param>
        public void DrawFile(bool folderButton)
        {
            using var section = new RecorderGUI.Section("File", "Folder Icon");
            if (!section.IsOpen) return;

            Field("Settings.FolderName", "Folder", "Under Application.persistentDataPath. May contain subfolders: Replays/Level 1");
            Field("Settings.FileName", "File Name", "When empty, the date and time. A name that exists gets a number.");
            Field("Settings.SaveToGallery", "Save to Gallery", "Also copies the file to the user's Movies folder (macOS, Android), Videos folder (Windows) or Photos (iOS).");
            if (!folderButton) return;
            GUILayout.Space(4);
            if (GUILayout.Button("Open Recordings Folder", GUILayout.Height(24)))
                CameraRecorderBehaviourEditor.OpenFolder(_object.FindProperty("Settings.FolderName").stringValue);
        }

        void Volume(string property, string label) =>
            EditorGUILayout.Slider(_object.FindProperty(property), 0, 2, new GUIContent(label, "Only in the file. 1 is unchanged."));

        public void Field(string property, string label, string tooltip, string unit = null)
        {
            SerializedProperty value = _object.FindProperty(property);
            var content = new GUIContent(label, tooltip);
            if (unit == null)
            {
                EditorGUILayout.PropertyField(value, content);
                return;
            }
            Rect line = EditorGUILayout.GetControlRect();
            const float unitWidth = 14;
            EditorGUI.PropertyField(new Rect(line.x, line.y, line.width - unitWidth, line.height), value, content);
            RecorderGUI.Subtitle(new Rect(line.xMax - unitWidth, line.y, unitWidth, line.height), unit, TextAnchor.MiddleRight);
        }
    }
}
