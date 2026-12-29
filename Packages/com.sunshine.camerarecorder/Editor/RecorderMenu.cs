using UnityEditor;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>Menu entries that put a recorder into the scene.</summary>
    static class RecorderMenu
    {
        const string ButtonPrefab = "Packages/com.sunshine.camerarecorder/Prefabs/Camera Recorder.prefab";
        const string GalleryPrefab = "Packages/com.sunshine.camerarecorder/Prefabs/Recording Gallery.prefab";

        [MenuItem("GameObject/Camera Recorder/Recorder with Button", false, 10)]
        static void AddWithButton(MenuCommand command) => PlacePrefab(ButtonPrefab, command);

        [MenuItem("GameObject/Camera Recorder/Recorder without UI", false, 11)]
        static void AddWithoutUI(MenuCommand command) =>
            Place(new GameObject("Camera Recorder", typeof(CameraRecorderBehaviour)), command);

        [MenuItem("GameObject/Camera Recorder/Gallery", false, 12)]
        static void AddGallery(MenuCommand command) => PlacePrefab(GalleryPrefab, command);

        [MenuItem("Tools/Camera Recorder/Open Recordings Folder")]
        static void OpenRecordings() => CameraRecorderBehaviourEditor.OpenFolder(new RecorderSettings().FolderName);

        static void PlacePrefab(string path, MenuCommand command)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) Debug.LogError($"[CameraRecorder] The prefab was not found: {path}");
            else Place((GameObject)PrefabUtility.InstantiatePrefab(prefab), command);
        }

        static void Place(GameObject item, MenuCommand command)
        {
            GameObjectUtility.SetParentAndAlign(item, command.context as GameObject);
            Undo.RegisterCreatedObjectUndo(item, "Create " + item.name);
            Selection.activeGameObject = item;
        }
    }
}
