using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
#if SSCR_URP
using UnityEngine.Rendering.Universal;
#endif

namespace SunShine.CameraRecorder.TestApp
{
    /// <summary>
    /// Adds the cameras that a game may have besides the main one: a minimap in a corner, a UI camera, and
    /// a minimap that the UI shows through a RenderTexture. They leave the color patches of TestPattern free.
    /// </summary>
    sealed class TestCameras : MonoBehaviour
    {
        const int UILayer = 5;

        public Camera Game, Minimap, UI;

        /// <summary>"one" records the game with its URP stack, "several" a list, and "all" what is on the screen.</summary>
        public void Record(CameraRecorder recorder, string mode)
        {
            if (mode == "all") recorder.StartAllCameras();
            else if (mode == "several") recorder.Start(new[] { UI, Minimap, Game }); // the order must not matter
            else recorder.Start(Game);
        }

        public static TestCameras Create(Camera game)
        {
            var cameras = new GameObject("Test Cameras").AddComponent<TestCameras>();
            cameras.Game = game;
            game.cullingMask &= ~(1 << UILayer);
            cameras.Minimap = NewCamera("Minimap", game, new Color32(0, 90, 60, 255));
            cameras.Minimap.depth = game.depth + 1;
            cameras.Minimap.rect = new Rect(0.72f, 0.72f, 0.25f, 0.25f);

            Camera texture = NewCamera("Texture Minimap", game, new Color32(90, 0, 60, 255));
            texture.targetTexture = new RenderTexture(320, 180, 24);

            Camera ui = new GameObject("UI Camera").AddComponent<Camera>();
            cameras.UI = ui;
            ui.cullingMask = 1 << UILayer;
            ui.clearFlags = CameraClearFlags.Depth;
            ui.depth = game.depth + 2;
            ui.orthographic = true;
#if SSCR_URP
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset)
            {
                ui.GetUniversalAdditionalCameraData().renderType = CameraRenderType.Overlay;
                game.GetUniversalAdditionalCameraData().cameraStack.Add(ui);
            }
#endif
            var canvas = new GameObject("UI", typeof(Canvas), typeof(CanvasScaler)) { layer = UILayer }.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = ui;
            canvas.planeDistance = 5;
            var scaler = canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);

            AddBox(canvas, Vector2.zero, new Color(1, 1, 1, 0.5f)); // half transparent: twice would be brighter
            AddBox(canvas, new Vector2(0, 0.25f), Color.cyan);
            var picture = NewUI<RawImage>(canvas, Vector2.right, new Vector2(320, 180));
            picture.texture = texture.targetTexture;
            return cameras;
        }

        static Camera NewCamera(string name, Camera game, Color color)
        {
            Camera camera = new GameObject(name).AddComponent<Camera>();
            camera.CopyFrom(game);
            camera.backgroundColor = color;
            return camera;
        }

        static void AddBox(Canvas canvas, Vector2 corner, Color color) =>
            NewUI<Image>(canvas, corner, new Vector2(240, 120)).color = color;

        static T NewUI<T>(Canvas canvas, Vector2 corner, Vector2 size) where T : Graphic
        {
            var item = new GameObject(typeof(T).Name, typeof(T)) { layer = UILayer }.GetComponent<T>();
            item.transform.SetParent(canvas.transform, false);
            RectTransform rect = item.rectTransform;
            rect.anchorMin = rect.anchorMax = rect.pivot = corner;
            rect.anchoredPosition = new Vector2(corner.x > 0 ? -30 : 30, 30);
            rect.sizeDelta = size;
            return item;
        }
    }
}
