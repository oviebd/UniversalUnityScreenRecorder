#if UNITY_EDITOR_OSX || UNITY_EDITOR_WIN
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace SunShine.CameraRecorder.Tests
{
    /// <summary>Compares the C# side with SSCRApi.h, so that a change to only one of them is noticed.</summary>
    public class NativeApiTests
    {
        // The copy for iOS is part of the package; Native/ is not.
        static readonly string s_header =
            File.ReadAllText(Path.GetFullPath("Packages/com.sunshine.camerarecorder/Plugins/iOS/SSCRApi.h"));

        [Test]
        public void VersionMatchesHeader()
        {
            Assert.AreEqual(NativeApi.Version, Number(@"SSCR_API_VERSION = (\d+);"));
        }

        [Test]
        public void StructSizesMatchHeader()
        {
            Assert.AreEqual(Marshal.SizeOf<NativeApi.Config>(), Number(@"sizeof\(SSCRConfig\) == (\d+)"));
            Assert.AreEqual(Marshal.SizeOf<NativeApi.Status>(), Number(@"sizeof\(SSCRStatus\) == (\d+)"));
        }

        [TestCase("SSCRConfig", typeof(NativeApi.Config))]
        [TestCase("SSCRStatus", typeof(NativeApi.Status))]
        public void FieldsMatchHeader(string name, Type type)
        {
            string body = Regex.Match(s_header, $@"struct {name} \{{(.*?)\n\}};", RegexOptions.Singleline).Groups[1].Value;
            MatchCollection native = Regex.Matches(body, @"^\s*(int32_t|int64_t|float) (\w+);", RegexOptions.Multiline);
            var managed = type.GetFields();
            Assert.AreEqual(managed.Length, native.Count);
            for (int i = 0; i < managed.Length; i++)
            {
                string fieldType = managed[i].FieldType == typeof(int) ? "int32_t"
                    : managed[i].FieldType == typeof(long) ? "int64_t" : "float";
                Assert.AreEqual(fieldType, native[i].Groups[1].Value, managed[i].Name);
                StringAssert.AreEqualIgnoringCase(managed[i].Name, native[i].Groups[2].Value);
            }
        }

        [TestCase("SSCRState", "SSCRState", typeof(BackendState))]
        [TestCase("SSCRErrorCode", "SSCRError", typeof(RecorderErrorCode))]
        [TestCase("SSCRCodec", "SSCRCodec", typeof(RecorderCodec))]
        [TestCase("SSCRCapability", "SSCRCapability", typeof(RecorderCapabilities))]
        [TestCase("SSCRPermission", "SSCRPermission", typeof(BackendPermission))]
        public void EnumsMatchHeader(string name, string prefix, Type type)
        {
            string body = Regex.Match(s_header, $@"enum {name} : int32_t \{{(.*?)\}};", RegexOptions.Singleline).Groups[1].Value;
            MatchCollection values = Regex.Matches(body, $@"{prefix}(\w+) = (\d+),");
            Assert.Greater(values.Count, 1);
            foreach (Match value in values)
            {
                if (name == "SSCRErrorCode" && value.Groups[1].Value == "None") continue; // C# has no such error
                Assert.AreEqual((int)Enum.Parse(type, value.Groups[1].Value), int.Parse(value.Groups[2].Value), value.Value);
            }
        }

        [Test]
        public void LoadedPluginMatches()
        {
            NativeApi.RequireMatchingPlugin();
        }

        // Unity 6 saves them in a format from which Unity 2022.3 does not read the platforms, and then it
        // does not find the plugin. If this fails, restore the old .meta file.
        [Test]
        public void PluginSettingsWorkInUnity2022()
        {
            string folder = Path.GetFullPath("Packages/com.sunshine.camerarecorder/Plugins");
            foreach (string path in Directory.GetFiles(folder, "*.meta", SearchOption.AllDirectories))
            {
                string text = File.ReadAllText(path);
                if (text.Contains("platformData:")) StringAssert.Contains("  serializedVersion: 2\n", text, path);
            }
        }

        static int Number(string pattern)
        {
            Match match = Regex.Match(s_header, pattern);
            Assert.IsTrue(match.Success, pattern);
            return int.Parse(match.Groups[1].Value);
        }
    }
}
#endif
