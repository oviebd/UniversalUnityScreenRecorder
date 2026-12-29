using NUnit.Framework;
using SunShine.CameraRecorder.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace SunShine.CameraRecorder.Tests
{
    public class BehaviourTests
    {
        const string Prefabs = "Packages/com.sunshine.camerarecorder/Prefabs/";

        GameObject _host;

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_host);

        CameraRecorderBehaviour Create()
        {
            _host = new GameObject("Recorder");
            return _host.AddComponent<CameraRecorderBehaviour>();
        }

        [Test]
        public void PresetReplacesOnlyItsOwnSettings()
        {
            CameraRecorderBehaviour recorder = Create();
            recorder.Quality = RecorderQuality.Low;
            recorder.Settings.Width = 1280;
            recorder.Settings.Height = 720;
            recorder.Settings.FrameRate = 99;
            recorder.Settings.FileName = "Clip";
            recorder.Settings.MaxDurationSeconds = 7;

            RecorderSettings result = recorder.EffectiveSettings();
            Assert.AreEqual((640, 360, 24), (result.Width, result.Height, result.FrameRate));
            Assert.AreEqual(("Clip", 7f, true), (result.FileName, result.MaxDurationSeconds, result.RecordAudio));
            Assert.AreEqual(1280, recorder.Settings.Width, "the component's own settings stay");

            recorder.UsePreset = false;
            result = recorder.EffectiveSettings();
            Assert.AreEqual((1280, 720, 99), (result.Width, result.Height, result.FrameRate));
        }

        [Test]
        public void ProblemsAreLoggedAndReportedButNotThrown()
        {
            CameraRecorderBehaviour recorder = Create();
            recorder.Camera = _host.AddComponent<Camera>();
            recorder.Settings.MaxDurationSeconds = -1;
            string reason = null;
            recorder.OnFailed.AddListener(text => reason = text);
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(".*"));
            recorder.StartRecording();
            StringAssert.Contains("[", reason);
            Assert.AreEqual(RecorderState.Idle, recorder.State);
        }

        [Test]
        public void ButtonsWithoutARecordingDoNothing()
        {
            CameraRecorderBehaviour recorder = Create();
            recorder.PauseRecording();
            recorder.ResumeRecording();
            recorder.StopRecording();
            Assert.AreEqual(RecorderState.Idle, recorder.State);
        }

        [TestCase("Camera Recorder", typeof(CameraRecorderBehaviour))]
        [TestCase("Recording Gallery", typeof(RecordingGallery))]
        public void PrefabIsComplete(string name, System.Type main)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Prefabs + name + ".prefab");
            Assert.IsNotNull(prefab.GetComponent(main));
            foreach (MonoBehaviour script in prefab.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (script.GetType().Assembly != typeof(RecordButton).Assembly) continue;
                SerializedProperty property = new SerializedObject(script).GetIterator();
                while (property.NextVisible(true))
                    if (property.propertyType == SerializedPropertyType.ObjectReference && property.name[0] == '_') // ours
                        Assert.IsNotNull(property.objectReferenceValue, $"{script.name}: {property.name}");
            }
        }

        [Test]
        public void MenuAddsAGallery()
        {
            Assert.IsTrue(EditorApplication.ExecuteMenuItem("GameObject/Camera Recorder/Gallery"));
            _host = Selection.activeGameObject;
            Assert.IsNotNull(_host.GetComponent<RecordingGallery>());
        }

        [TestCase("Recorder with Button")]
        [TestCase("Recorder without UI")]
        public void MenuAddsARecorder(string item)
        {
            Assert.IsTrue(EditorApplication.ExecuteMenuItem("GameObject/Camera Recorder/" + item));
            _host = Selection.activeGameObject;
            Assert.IsNotNull(_host.GetComponent<CameraRecorderBehaviour>());
        }
    }
}
