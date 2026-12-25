using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace SunShine.CameraRecorder.TestApp.Editor
{
    public static class TestSceneCreator
    {
        const string Folder = "Assets/CameraRecorderTest/";

        [MenuItem("Tools/Camera Recorder/Recreate Test Scene")]
        public static void Create()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("Recorder Test");
            var pattern = root.AddComponent<TestPattern>();
            pattern.UnlitShader = AssetDatabase.LoadAssetAtPath<Shader>(Folder + "TestUnlit.shader");
            root.AddComponent<TestRunner>();
            EditorSceneManager.SaveScene(scene, Folder + "RecorderTest.unity");
        }
    }
}
