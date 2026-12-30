using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_IOS
using UnityEditor.iOS.Xcode;
#endif

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>
    /// Command-line builds of the test app. Options:
    /// -sscr-colorspace linear|gamma, -sscr-pipeline project|builtin, -sscr-build-path PATH,
    /// -sscr-scene PATH (another scene than the test scene), -sscr-dev (development build), -sscr-simulator (iOS Simulator instead of a device),
    /// -sscr-graphics gles|vulkan and -sscr-arm64 (Android: 64-bit only, builds faster).
    /// Project settings files are restored after the build. Do not run this from an open editor
    /// with unsaved settings.
    /// </summary>
    public static class BuildScript
    {
        const string DefaultScene = "Assets/CameraRecorderTest/RecorderTest.unity";
        const string TestAppId = "com.sunshine.camerarecorder.test";
        const string MicrophoneText = "Your voice can be recorded with the game.";
        const string PluginRoot = "Packages/com.sunshine.camerarecorder/Plugins/";

        public static void BuildMac()
        {
            Run(() =>
            {
                PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Standalone, TestAppId);
                PlayerSettings.runInBackground = true;
                PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
                PlayerSettings.defaultScreenWidth = 1280;
                PlayerSettings.defaultScreenHeight = 720;
                Build(BuildTarget.StandaloneOSX, Option("-sscr-build-path", "Builds/macOS/RecorderTest.app"));
            });
        }

        public static void BuildWindows()
        {
            Run(() =>
            {
                PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Standalone, TestAppId);
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
                PlayerSettings.runInBackground = true;
                PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
                PlayerSettings.defaultScreenWidth = 1280;
                PlayerSettings.defaultScreenHeight = 720;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
                // Direct3D 12 is included to test its error message with -force-d3d12.
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64,
                    new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Direct3D12 });
                Build(BuildTarget.StandaloneWindows64, Option("-sscr-build-path", "Builds/Windows/RecorderTest.exe"));
            });
        }

        public static void BuildIOS()
        {
            Run(() =>
            {
                string path = Option("-sscr-build-path", "Builds/iOS");
                PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.iOS, TestAppId);
                PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
                PlayerSettings.iOS.sdkVersion = HasFlag("-sscr-simulator")
                    ? iOSSdkVersion.SimulatorSDK
                    : iOSSdkVersion.DeviceSDK;
                Build(BuildTarget.iOS, path);
                ShareDocumentsFolder(path);
            });
        }

        public static void BuildAndroid()
        {
            Run(() =>
            {
                PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, TestAppId);
                PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
                PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel26;
                PlayerSettings.Android.targetArchitectures = HasFlag("-sscr-arm64")
                    ? AndroidArchitecture.ARM64
                    : AndroidArchitecture.ARM64 | AndroidArchitecture.ARMv7;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[]
                {
                    Option("-sscr-graphics", "gles") == "vulkan" ? GraphicsDeviceType.Vulkan : GraphicsDeviceType.OpenGLES3
                });
                Build(BuildTarget.Android, Option("-sscr-build-path", "Builds/Android/RecorderTest.apk"));
            });
        }

        /// <summary>Lets the Files app and Finder open the recordings made by the test app.</summary>
        static void ShareDocumentsFolder(string xcodeProject)
        {
#if UNITY_IOS
            string plistPath = Path.Combine(xcodeProject, "Info.plist");
            var plist = new PlistDocument();
            plist.ReadFromFile(plistPath);
            plist.root.SetBoolean("UIFileSharingEnabled", true);
            plist.root.SetBoolean("LSSupportsOpeningDocumentsInPlace", true);
            plist.WriteToFile(plistPath);
#else
            throw new BuildFailedException("Pass -buildTarget iOS on the command line.");
#endif
        }

        static void Run(Action build)
        {
            var backups = new Dictionary<string, byte[]>();
            foreach (string name in new[] { "ProjectSettings", "QualitySettings", "GraphicsSettings" })
            {
                string file = Path.GetFullPath($"ProjectSettings/{name}.asset");
                backups[file] = File.ReadAllBytes(file);
            }

            int exitCode = 0;
            try
            {
                ConfigurePlugins();
                PlayerSettings.iOS.microphoneUsageDescription = MicrophoneText; // also used by macOS
                PlayerSettings.colorSpace = Option("-sscr-colorspace", "linear") == "gamma"
                    ? ColorSpace.Gamma
                    : ColorSpace.Linear;
                if (Option("-sscr-pipeline", "project") == "builtin")
                    UseBuiltInPipeline();
                build();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                exitCode = 1;
            }
            finally
            {
                // Save first, so nothing in memory overwrites the restored files on exit.
                AssetDatabase.SaveAssets();
                foreach (KeyValuePair<string, byte[]> backup in backups)
                    File.WriteAllBytes(backup.Key, backup.Value);
            }
            if (Application.isBatchMode) EditorApplication.Exit(exitCode);
        }

        static void UseBuiltInPipeline()
        {
            GraphicsSettings.defaultRenderPipeline = null;
            int current = QualitySettings.GetQualityLevel();
            for (int i = 0; i < QualitySettings.names.Length; i++)
            {
                QualitySettings.SetQualityLevel(i, false);
                QualitySettings.renderPipeline = null;
            }
            QualitySettings.SetQualityLevel(current, false);
        }

        static void Build(BuildTarget target, string path)
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { Option("-sscr-scene", DefaultScene) },
                target = target,
                locationPathName = path,
                options = HasFlag("-sscr-dev") ? BuildOptions.Development : BuildOptions.None
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new BuildFailedException($"Build {report.summary.result} with {report.summary.totalErrors} errors.");
            Debug.Log($"SSCR_BUILD: {Path.GetFullPath(path)}");
        }

        /// <summary>Writes the plugin import settings that ship in the .meta files.</summary>
        public static void ConfigurePlugins()
        {
            Configure("macOS/SSCameraRecorder.bundle", importer =>
            {
                importer.SetCompatibleWithEditor(true);
                importer.SetEditorData("OS", "OSX");
                importer.SetEditorData("CPU", "AnyCPU");
                importer.SetCompatibleWithPlatform(BuildTarget.StandaloneOSX, true);
                importer.SetPlatformData(BuildTarget.StandaloneOSX, "CPU", "AnyCPU");
            });
            Configure("Android/SSCameraRecorder.aar", importer =>
            {
                importer.SetCompatibleWithEditor(false);
                importer.SetCompatibleWithPlatform(BuildTarget.Android, true);
            });
            Configure("Windows/SSCameraRecorder.dll", importer =>
            {
                importer.SetCompatibleWithEditor(true);
                importer.SetEditorData("OS", "Windows");
                importer.SetEditorData("CPU", "x86_64");
                importer.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows64, true);
                importer.SetPlatformData(BuildTarget.StandaloneWindows64, "CPU", "x86_64");
            });
            foreach (string file in new[] { "SSCRApi.h", "SSCRAudioMixer.h", "SSCRAudioRing.h", "SSCRAudioSinks.h", "SSCRAudioTimeline.h", "SSCRGallery.h", "SSCRGallery.mm", "SSCRSaves.h", "SSCRMicrophone.h", "SSCRMicrophone.mm", "SSCRRecorder.h", "SSCRRecorder.mm", "SSCRPlugin.mm" })
            {
                Configure("iOS/" + file, importer =>
                {
                    importer.SetCompatibleWithEditor(false);
                    importer.SetCompatibleWithPlatform(BuildTarget.iOS, true);
                    if (!file.EndsWith(".mm")) return;
                    // Unity's Xcode project disables exceptions, but AVAssetWriter throws on some errors.
                    importer.SetPlatformData(BuildTarget.iOS, "CompileFlags", "-fobjc-arc -fobjc-exceptions");
                    importer.SetPlatformData(BuildTarget.iOS, "FrameworkDependencies",
                        "AVFoundation;AudioToolbox;CoreMedia;CoreVideo;Metal;Photos;UIKit;VideoToolbox;");
                });
            }
        }

        static void Configure(string file, Action<PluginImporter> apply)
        {
            var importer = AssetImporter.GetAtPath(PluginRoot + file) as PluginImporter;
            if (importer == null) throw new BuildFailedException($"Plugin not found: {PluginRoot}{file}");
            string before = EditorJsonUtility.ToJson(importer);
            importer.SetCompatibleWithAnyPlatform(false);
            apply(importer);
            if (EditorJsonUtility.ToJson(importer) != before) importer.SaveAndReimport();
        }

        static string Option(string name, string fallback)
        {
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
        }

        static bool HasFlag(string name) => Array.IndexOf(Environment.GetCommandLineArgs(), name) >= 0;
    }
}
