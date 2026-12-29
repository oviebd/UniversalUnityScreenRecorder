using UnityEditor;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>Menu entries that put a recorder into the scene.</summary>
    static class RecorderMenu
    {
        const string ButtonPrefab = "Packages/com.sunshine.camerarecorder/Prefabs/Camera Recorder.prefab";

        [MenuItem("GameObject/Camera Recorder/Recorder with Button", false, 10)]
        static void AddWithButton(MenuCommand command)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ButtonPrefab);
            if (prefab == null)
            {
                Debug.LogError($"[CameraRecorder] The prefab was not found: {ButtonPrefab}");
                return;
            }
            Place((GameObject)PrefabUtility.InstantiatePrefab(prefab), command);
        }

        [MenuItem("GameObject/Camera Recorder/Recorder without UI", false, 11)]
        static void AddWithoutUI(MenuCommand command) =>
            Place(new GameObject("Camera Recorder", typeof(CameraRecorderBehaviour)), command);

        [MenuItem("Tools/Camera Recorder/Open Recordings Folder")]
        static void OpenRecordings() => CameraRecorderBehaviourEditor.OpenFolder(new RecorderSettings().FolderName);

        static void Place(GameObject item, MenuCommand command)
        {
            GameObjectUtility.SetParentAndAlign(item, command.context as GameObject);
            Undo.RegisterCreatedObjectUndo(item, "Create " + item.name);
            Selection.activeGameObject = item;
        }
    }
}
