using SunShine.CameraRecorder.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;
using static SunShine.CameraRecorder.TestApp.Editor.DemoSceneCreator;

namespace SunShine.CameraRecorder.TestApp.Editor
{
    /// <summary>
    /// Builds the gallery prefab. This is not shipped, and it replaces changes made to the prefab by hand.
    /// </summary>
    public static class GalleryCreator
    {
        public const string Path = "Packages/com.sunshine.camerarecorder/Prefabs/Recording Gallery.prefab";

        const float RowHeight = 112;
        const float ButtonHeight = 52;

        static readonly Color s_background = new Color32(16, 18, 27, 255);
        static readonly Color s_red = new Color32(200, 52, 44, 255);

        [MenuItem("Tools/Camera Recorder/Recreate Gallery Prefab")]
        public static void Create()
        {
            var root = new GameObject("Recording Gallery", typeof(RecordingGallery));
            Canvas canvas = CreateCanvas("Canvas", RenderMode.ScreenSpaceOverlay);
            canvas.transform.SetParent(root.transform, false);
            canvas.sortingOrder = 200; // above the record button

            Image window = CreatePanel(canvas.transform, "Window", s_background); // catches every touch
            RectTransform safe = CreateArea(window.transform, "Safe Area");

            // The bar at the top.
            RectTransform bar = CreateArea(safe, "Top Bar");
            Dock(bar, 1, 76);
            SetRow(bar, 12, 12);
            Text title = CreateText(bar, "Title", "Recordings", TextAnchor.MiddleLeft);
            title.fontSize = 26;
            SetWidth(title, 170);
            Text message = CreateText(bar, "Message", "", TextAnchor.MiddleLeft);
            ShareWidth(message);
            Button close = CreateSmallButton(bar, "Close Gallery", "Close", 110);

            // The list.
            GameObject scroll = DefaultControls.CreateScrollView(DemoSceneCreator.Resources());
            scroll.name = "List";
            DemoSceneCreator.ClipWithoutStencil(scroll);
            scroll.transform.SetParent(safe, false);
            scroll.GetComponent<Image>().color = Color.clear;
            var scrollArea = (RectTransform)scroll.transform;
            Stretch(scrollArea, Vector2.zero);
            scrollArea.offsetMax = new Vector2(0, -76);
            var list = scroll.GetComponent<ScrollRect>();
            list.horizontal = false;
            list.scrollSensitivity = 20;
            Object.DestroyImmediate(list.horizontalScrollbar.gameObject);
            SetLayout(list.content.gameObject.AddComponent<VerticalLayoutGroup>(), 12, 8);
            list.content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            GalleryItem item = CreateItem(list.content);

            GalleryPlayer player = CreatePlayer(root.transform, safe);
            var thumbnails = new GameObject("Thumbnail Loader", typeof(VideoPlayer), typeof(ThumbnailLoader));
            thumbnails.transform.SetParent(root.transform, false);
            thumbnails.GetComponent<VideoPlayer>().playOnAwake = false;

            // The question before deleting.
            Image question = CreatePanel(window.transform, "Question", new Color(0, 0, 0, 0.75f));
            Image box = CreatePanel(question.transform, "Box", new Color32(38, 42, 56, 255));
            box.rectTransform.anchorMin = box.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            box.rectTransform.sizeDelta = new Vector2(560, 220);
            Text questionText = CreateText(box.transform, "Text", "", TextAnchor.MiddleCenter);
            Stretch(questionText.rectTransform, new Vector2(20, 20));
            questionText.rectTransform.offsetMin = new Vector2(20, 84);
            RectTransform answers = CreateArea(box.transform, "Answers");
            Dock(answers, 0, 84);
            SetRow(answers, 16, 16);
            Button keep = CreateSmallButton(answers, "Keep", "Keep", 256);
            Button delete = CreateSmallButton(answers, "Delete Now", "Delete", 256);
            delete.image.color = s_red;
            delete.GetComponentInChildren<Text>().color = Color.white;

            Set(root.GetComponent<RecordingGallery>(),
                ("_window", window.gameObject), ("_safeArea", safe), ("_list", list), ("_itemTemplate", item),
                ("_message", message), ("_closeButton", close),
                ("_question", question.gameObject), ("_questionText", questionText), ("_deleteButton", delete), ("_keepButton", keep),
                ("_player", player), ("_thumbnails", thumbnails.GetComponent<ThumbnailLoader>()));
            item.gameObject.SetActive(false);
            question.gameObject.SetActive(false);
            window.gameObject.SetActive(false);
            PrefabUtility.SaveAsPrefabAsset(root, Path);
            Object.DestroyImmediate(root);
        }

        static GalleryItem CreateItem(Transform list)
        {
            Image row = CreatePanel(list, "Recording", new Color(1, 1, 1, 0.07f));
            SetHeight(row, RowHeight);
            SetRow(row, 8, 12);
            var open = row.gameObject.AddComponent<Button>(); // the whole row

            Image frame = CreatePanel(row.transform, "Thumbnail", Color.black);
            frame.raycastTarget = false;
            SetWidth(frame, 170);
            var thumbnail = CreateArea(frame.transform, "Picture").gameObject.AddComponent<RawImage>();
            thumbnail.raycastTarget = false;
            AspectRatioFitter shape = AddFitter(thumbnail);

            var texts = new GameObject("Texts", typeof(RectTransform), typeof(VerticalLayoutGroup));
            texts.transform.SetParent(row.transform, false);
            SetLayout(texts.GetComponent<VerticalLayoutGroup>(), 6, 4);
            texts.GetComponent<VerticalLayoutGroup>().childForceExpandHeight = true;
            ShareWidth(texts.transform);
            Text name = CreateText(texts.transform, "Name", "", TextAnchor.LowerLeft);
            name.verticalOverflow = VerticalWrapMode.Truncate;
            Text details = CreateText(texts.transform, "Details", "", TextAnchor.UpperLeft);
            details.fontSize = 16;
            details.color = new Color(1, 1, 1, 0.65f);

            Button delete = CreateSmallButton(row.transform, "Delete", "Delete", 100);
            var item = row.gameObject.AddComponent<GalleryItem>();
            Set(item, ("_thumbnail", thumbnail), ("_thumbnailShape", shape), ("_name", name), ("_details", details),
                ("_openButton", open), ("_deleteButton", delete));
            return item;
        }

        static GalleryPlayer CreatePlayer(Transform root, Transform safeArea)
        {
            Image view = CreatePanel(safeArea, "Player View", Color.black);
            RectTransform screen = CreateArea(view.transform, "Screen");
            screen.offsetMin = new Vector2(0, 76);
            var picture = CreateArea(screen, "Picture").gameObject.AddComponent<RawImage>();
            AspectRatioFitter shape = AddFitter(picture);

            RectTransform bar = CreateArea(view.transform, "Bottom Bar");
            Dock(bar, 0, 76);
            SetRow(bar, 12, 16);
            Button play = CreateSmallButton(bar, "Play or Pause", "", 80);
            Object.DestroyImmediate(play.GetComponentInChildren<Text>().gameObject);
            var playIcon = new GameObject("Play", typeof(PlayIcon));
            playIcon.transform.SetParent(play.transform, false);
            playIcon.GetComponent<PlayIcon>().raycastTarget = false;
            playIcon.GetComponent<PlayIcon>().color = Color.black;
            ((RectTransform)playIcon.transform).sizeDelta = new Vector2(24, 28);
            RectTransform pauseIcon = CreateArea(play.transform, "Pause");
            foreach (float x in new[] { -7f, 7f })
            {
                Image line = CreatePanel(pauseIcon, "Bar", Color.black);
                line.raycastTarget = false;
                line.rectTransform.anchorMin = line.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
                line.rectTransform.sizeDelta = new Vector2(8, 28);
                line.rectTransform.anchoredPosition = new Vector2(x, 0);
            }

            RectTransform track = CreateArea(bar, "Progress Track");
            ShareWidth(track);
            Image line1 = CreatePanel(track, "Line", new Color(1, 1, 1, 0.25f));
            line1.rectTransform.anchorMin = new Vector2(0, 0.5f);
            line1.rectTransform.anchorMax = new Vector2(1, 0.5f);
            line1.rectTransform.sizeDelta = new Vector2(0, 8);
            Image progress = CreatePanel(line1.transform, "Progress", Color.white);
            Text message = CreateText(bar, "Player Message", "", TextAnchor.MiddleCenter);
            SetWidth(message, 150);
            Button close = CreateSmallButton(bar, "Close Player", "Back", 110);

            var holder = new GameObject("Player", typeof(VideoPlayer), typeof(GalleryPlayer));
            holder.transform.SetParent(root, false);
            holder.GetComponent<VideoPlayer>().playOnAwake = false;
            var player = holder.GetComponent<GalleryPlayer>();
            Set(player, ("_view", view.gameObject), ("_picture", picture), ("_pictureShape", shape),
                ("_playButton", play), ("_playIcon", playIcon), ("_pauseIcon", pauseIcon.gameObject),
                ("_progress", progress.rectTransform), ("_message", message), ("_closeButton", close));
            view.gameObject.SetActive(false);
            return player;
        }

        static RectTransform CreateArea(Transform parent, string name)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            Stretch(rect, Vector2.zero);
            return rect;
        }

        static Image CreatePanel(Transform parent, string name, Color color)
        {
            var image = CreateArea(parent, name).gameObject.AddComponent<Image>();
            image.color = color;
            return image;
        }

        static Button CreateSmallButton(Transform parent, string name, string label, float width)
        {
            var button = DefaultControls.CreateButton(DemoSceneCreator.Resources()).GetComponent<Button>();
            button.transform.SetParent(parent, false);
            button.name = name;
            Text text = button.GetComponentInChildren<Text>();
            text.text = label;
            text.fontSize = 20;
            Navigation navigation = button.navigation;
            navigation.mode = Navigation.Mode.None; // the game's keys must not press it
            button.navigation = navigation;
            SetWidth(button, width);
            return button;
        }

        static AspectRatioFitter AddFitter(Component picture)
        {
            var fitter = picture.gameObject.AddComponent<AspectRatioFitter>();
            fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            fitter.aspectRatio = 16f / 9;
            return fitter;
        }

        static void SetWidth(Component item, float width)
        {
            var layout = item.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = layout.preferredWidth = width;
            layout.minHeight = ButtonHeight;
            layout.flexibleWidth = 0;
        }

        /// <summary>Items keep the width they ask for, side by side.</summary>
        static void SetRow(Component row, int padding, float spacing)
        {
            var group = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            SetLayout(group, padding, spacing);
            group.childForceExpandWidth = false;
        }

        /// <summary>Fills the width at the top (1) or the bottom (0) of the parent.</summary>
        static void Dock(RectTransform rect, float edge, float height)
        {
            rect.anchorMin = new Vector2(0, edge);
            rect.anchorMax = new Vector2(1, edge);
            rect.pivot = new Vector2(0.5f, edge);
            rect.sizeDelta = new Vector2(0, height);
            rect.anchoredPosition = Vector2.zero;
        }
    }
}
