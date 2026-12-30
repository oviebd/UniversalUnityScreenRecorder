#if UNITY_ANDROID
using System.IO;
using System.Xml;
using UnityEditor;
using UnityEditor.Android;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>
    /// Declares the permissions that a recording needs. The microphone is declared only if Microphone
    /// Usage Description is filled in, as on iOS and macOS, so that other games do not list it.
    /// </summary>
    internal sealed class AndroidPermissions : IPostGenerateGradleAndroidProject
    {
        const string AndroidNamespace = "http://schemas.android.com/apk/res/android";

        /// <summary>Late, so that permissions from the game's own build steps are seen.</summary>
        public int callbackOrder => 1000;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string file = Path.Combine(path, "src/main/AndroidManifest.xml");
            var manifest = new XmlDocument();
            manifest.Load(file);
            if (!string.IsNullOrWhiteSpace(PlayerSettings.iOS.microphoneUsageDescription))
                AddIfMissing(manifest, "android.permission.RECORD_AUDIO", 0);
            // Saving to the gallery needs this up to Android 9. Newer versions ignore the entry.
            AddIfMissing(manifest, "android.permission.WRITE_EXTERNAL_STORAGE", 28);
            // Else the build adds this one by itself, for every version.
            AddIfMissing(manifest, "android.permission.READ_EXTERNAL_STORAGE", 28);
            manifest.Save(file);
        }

        static void AddIfMissing(XmlDocument manifest, string permission, int maxSdk)
        {
            foreach (XmlElement old in manifest.DocumentElement.GetElementsByTagName("uses-permission"))
                if (old.GetAttribute("name", AndroidNamespace) == permission) return;
            XmlElement entry = manifest.CreateElement("uses-permission");
            entry.SetAttribute("name", AndroidNamespace, permission);
            if (maxSdk > 0) entry.SetAttribute("maxSdkVersion", AndroidNamespace, maxSdk.ToString());
            manifest.DocumentElement.AppendChild(entry);
            Debug.Log($"[CameraRecorder] Added {permission} to the Android manifest.");
        }
    }
}
#endif
