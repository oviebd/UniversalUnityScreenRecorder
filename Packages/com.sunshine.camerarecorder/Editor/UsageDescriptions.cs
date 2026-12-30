#if UNITY_IOS
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.iOS.Xcode;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>
    /// iOS shows these sentences when it asks the player for permission. Apple wants them in every app
    /// that contains the code for it, even if the game never uses it. This adds a default where the
    /// game has none, and never replaces a sentence.
    /// </summary>
    internal sealed class UsageDescriptions : IPostprocessBuildWithReport
    {
        /// <summary>Late, so that the game's own build steps can set their sentences before.</summary>
        public int callbackOrder => 1000;

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.iOS) return;
            string path = Path.Combine(report.summary.outputPath, "Info.plist");
            var plist = new PlistDocument();
            plist.ReadFromFile(path);
            AddIfMissing(plist, "NSMicrophoneUsageDescription", "Your voice can be recorded with the game.");
            AddIfMissing(plist, "NSPhotoLibraryAddUsageDescription", "Your recordings can be saved to Photos.");
            plist.WriteToFile(path);
        }

        static void AddIfMissing(PlistDocument plist, string key, string text)
        {
            if (plist.root.values.TryGetValue(key, out PlistElement old) &&
                old is PlistElementString sentence && !string.IsNullOrWhiteSpace(sentence.value)) return;
            plist.root.SetString(key, text);
            Debug.Log($"[CameraRecorder] Added {key} to Info.plist: \"{text}\"");
        }
    }
}
#endif
