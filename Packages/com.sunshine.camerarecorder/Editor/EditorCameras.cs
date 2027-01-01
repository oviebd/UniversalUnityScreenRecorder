using System.Collections.Generic;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>
    /// Finds cameras by their place in the Hierarchy. Unlike a reference, that survives Play mode and
    /// scene changes, and works for cameras that the game creates.
    /// </summary>
    static class EditorCameras
    {
        /// <summary>Paths of the cameras in the loaded scenes. Equal ones get a number.</summary>
        public static SortedList<string, Camera> Find()
        {
            var cameras = new SortedList<string, Camera>(System.StringComparer.Ordinal);
#pragma warning disable 618 // The replacement does not exist in Unity 2022.3.
            Camera[] found = Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
#pragma warning restore 618
            foreach (Camera camera in found)
            {
                string path = PathOf(camera.transform), name = path;
                for (int i = 2; cameras.ContainsKey(name); i++) name = $"{path} ({i})";
                cameras.Add(name, camera);
            }
            return cameras;
        }

        /// <summary>Null when there is no such camera.</summary>
        public static Camera Resolve(string path)
        {
            if (string.IsNullOrEmpty(path)) return Camera.main != null ? Camera.main : GameCamera();
            return Find().TryGetValue(path, out Camera camera) ? camera : null;
        }

        /// <summary>The ones that are in the scene now.</summary>
        public static List<Camera> Resolve(List<string> paths)
        {
            var cameras = new List<Camera>();
            SortedList<string, Camera> found = Find();
            foreach (string path in paths)
                if (found.TryGetValue(path, out Camera camera)) cameras.Add(camera);
                else Debug.LogWarning($"[CameraRecorder] The camera '{path}' is not in the scene and not recorded.");
            return cameras;
        }

        /// <summary>
        /// The best guess for scenes without a MainCamera tag: the active camera that fills most of the
        /// screen, and the top one of several. Cameras without a background, as for UI, come last.
        /// </summary>
        static Camera GameCamera()
        {
            Camera best = null;
            (bool, float, float) bestRank = default;
            foreach (Camera camera in Camera.allCameras)
            {
                if (camera.targetTexture != null || CameraRig.IsOverlay(camera)) continue;
                var rank = (camera.clearFlags <= CameraClearFlags.SolidColor, camera.rect.width * camera.rect.height, camera.depth);
                if (best != null && rank.CompareTo(bestRank) <= 0) continue;
                best = camera;
                bestRank = rank;
            }
            return best;
        }

        static string PathOf(Transform item) =>
            item.parent == null ? item.name : PathOf(item.parent) + " > " + item.name;
    }
}
