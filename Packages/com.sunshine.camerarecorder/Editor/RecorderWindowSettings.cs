using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>What was chosen in the Recorder Window. Kept per user and project, outside of the assets.</summary>
    [FilePath("UserSettings/SunShineCameraRecorder.asset", FilePathAttribute.Location.ProjectFolder)]
    sealed class RecorderWindowSettings : ScriptableSingleton<RecorderWindowSettings>
    {
        public CameraChoice CameraChoice = CameraChoice.All;

        /// <summary>See EditorCameras. Empty for the automatic choice.</summary>
        public string CameraPath = "";

        /// <summary>For CameraChoice.Several.</summary>
        public List<string> CameraPaths = new List<string>();
        public bool RecordOnPlay;
        public bool UsePreset = true;
        public RecorderQuality Quality = RecorderQuality.High;
        public RecorderSettings Settings = new RecorderSettings { RecordAudio = true };

        public RecorderSettings EffectiveSettings() => UsePreset ? Settings.WithQuality(Quality) : Settings.Clone();

        public SerializedObject Serialize()
        {
            hideFlags &= ~HideFlags.NotEditable; // the fields would be grey
            return new SerializedObject(this);
        }

        public void Save() => Save(true);
    }
}
