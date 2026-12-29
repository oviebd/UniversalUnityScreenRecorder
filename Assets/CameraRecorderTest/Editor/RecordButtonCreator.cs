using SunShine.CameraRecorder.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace SunShine.CameraRecorder.TestApp.Editor
{
    /// <summary>
    /// Builds the prefab with the recorder and its button. This is not shipped, and it replaces
    /// changes made to the prefab by hand.
    /// </summary>
    public static class RecordButtonCreator
    {
        public const string Path = "Packages/com.sunshine.camerarecorder/Prefabs/Camera Recorder.prefab";

        const float Height = 88;

        static readonly Color s_red = new Color32(235, 64, 52, 255);

        [MenuItem("Tools/Camera Recorder/Recreate Record Button Prefab")]
        public static void Create()
        {
            var root = new GameObject("Camera Recorder", typeof(CameraRecorderBehaviour));

            var canvas = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvas.transform.SetParent(root.transform, false);
            canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.GetComponent<Canvas>().sortingOrder = 100; // above the game's own UI
            var scaler = canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            scaler.referenceResolution = new Vector2(720, 720);

            // The bar gets wider when the time and the pause button appear.
            var bar = new GameObject("Record Button", typeof(Image), typeof(HorizontalLayoutGroup), typeof(ContentSizeFitter));
            var rect = (RectTransform)bar.transform;
            rect.SetParent(canvas.transform, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0);
            rect.anchoredPosition = new Vector2(0, 40);
            rect.sizeDelta = new Vector2(0, Height);
            bar.GetComponent<Image>().color = new Color(0.07f, 0.08f, 0.12f, 0.75f);
            SetLayout(bar.GetComponent<HorizontalLayoutGroup>(), 8);
            bar.GetComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;

            Button record = CreateButton(bar.transform, "Record or Stop");
            GameObject recordIcon = CreateIcon(record.transform, "Record", "Knob", s_red, Vector2.zero, new Vector2(52, 52));
            GameObject stopIcon = CreateIcon(record.transform, "Stop", null, s_red, Vector2.zero, new Vector2(34, 34));

            var details = new GameObject("Details", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            details.transform.SetParent(bar.transform, false);
            SetLayout(details.GetComponent<HorizontalLayoutGroup>(), 0);

            var time = new GameObject("Time", typeof(Text), typeof(LayoutElement)).GetComponent<Text>();
            time.transform.SetParent(details.transform, false);
            time.GetComponent<LayoutElement>().minWidth = 96;
            time.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            time.fontSize = 30;
            time.alignment = TextAnchor.MiddleCenter;
            time.color = Color.white;
            time.raycastTarget = false;
            time.text = "00:00";

            Button pause = CreateButton(details.transform, "Pause or Resume");
            var pauseIcon = new GameObject("Pause", typeof(RectTransform));
            pauseIcon.transform.SetParent(pause.transform, false);
            CreateIcon(pauseIcon.transform, "Left Bar", null, Color.white, new Vector2(-9, 0), new Vector2(10, 34));
            CreateIcon(pauseIcon.transform, "Right Bar", null, Color.white, new Vector2(9, 0), new Vector2(10, 34));
            var resumeIcon = new GameObject("Resume", typeof(PlayIcon));
            resumeIcon.transform.SetParent(pause.transform, false);
            resumeIcon.GetComponent<PlayIcon>().raycastTarget = false;
            ((RectTransform)resumeIcon.transform).sizeDelta = new Vector2(32, 36);

            DemoSceneCreator.Set(bar.AddComponent<RecordButton>(),
                ("_recorder", root.GetComponent<CameraRecorderBehaviour>()),
                ("_recordButton", record), ("_recordIcon", recordIcon), ("_stopIcon", stopIcon),
                ("_details", details), ("_time", time),
                ("_pauseButton", pause), ("_pauseIcon", pauseIcon), ("_resumeIcon", resumeIcon));
            stopIcon.SetActive(false);
            resumeIcon.SetActive(false);
            details.SetActive(false);

            PrefabUtility.SaveAsPrefabAsset(root, Path);
            Object.DestroyImmediate(root);
        }

        static Button CreateButton(Transform parent, string name)
        {
            // The see-through image catches the touches.
            var button = new GameObject(name, typeof(Image), typeof(Button), typeof(LayoutElement)).GetComponent<Button>();
            button.transform.SetParent(parent, false);
            button.GetComponent<Image>().color = new Color(1, 1, 1, 0.12f);
            button.GetComponent<LayoutElement>().minWidth = Height - 16;
            Navigation navigation = button.navigation;
            navigation.mode = Navigation.Mode.None; // the game's keys must not press it
            button.navigation = navigation;
            return button;
        }

        static GameObject CreateIcon(Transform parent, string name, string sprite, Color color, Vector2 position, Vector2 size)
        {
            var image = new GameObject(name, typeof(Image)).GetComponent<Image>();
            image.transform.SetParent(parent, false);
            if (sprite != null) image.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>($"UI/Skin/{sprite}.psd");
            image.color = color;
            image.raycastTarget = false;
            image.rectTransform.anchoredPosition = position;
            image.rectTransform.sizeDelta = size;
            return image.gameObject;
        }

        static void SetLayout(HorizontalLayoutGroup group, int padding)
        {
            group.padding = new RectOffset(padding, padding, padding, padding);
            group.spacing = 8;
            group.childControlWidth = group.childControlHeight = true;
            group.childForceExpandWidth = false;
            group.childForceExpandHeight = true;
        }
    }
}
