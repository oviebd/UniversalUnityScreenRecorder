using System;
using SunShine.CameraRecorder.Demo;
using SunShine.CameraRecorder.UI;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SunShine.CameraRecorder.TestApp.Editor
{
    /// <summary>
    /// Builds the example scene, so that new settings can be added in code. This is not shipped, and
    /// it replaces changes made to the scene by hand.
    /// </summary>
    public static class DemoSceneCreator
    {
        const string Folder = "Assets/CameraRecorderDemo/";
        const float RowHeight = 34;
        const int FontSize = 18;

        static readonly Color s_text = new Color(0.93f, 0.94f, 0.97f);

        [MenuItem("Tools/Camera Recorder/Recreate Example Scene")]
        public static void Create()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Camera camera = CreateWorld();
            CreateCameraCanvas(camera);
            DemoInfo info = CreatePanel(camera, CreateMinimap());
            CreateRecordButton(camera, info);
            var gallery = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(GalleryCreator.Path));
            Set(info.GetComponent<DemoControls>(), ("_gallery", gallery.GetComponent<RecordingGallery>()));
            new GameObject("Event System", typeof(EventSystem), typeof(DemoInput));
            EditorSceneManager.SaveScene(scene, Folder + "CameraRecorderDemo.unity");
            AssetDatabase.SaveAssets();
        }

        static Camera CreateWorld()
        {
            var camera = new GameObject("Recorded Camera", typeof(Camera), typeof(AudioListener)).GetComponent<Camera>();
            camera.tag = "MainCamera";
            camera.transform.position = new Vector3(0, 0, -8);
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color32(24, 30, 48, 255);

            var world = new GameObject("World", typeof(AudioSource));
            var source = world.GetComponent<AudioSource>();
            source.loop = true;
            source.playOnAwake = false;
            source.volume = 0.5f;
            var cubes = new Object[]
            {
                CreateCube(world.transform, "Orange Cube", new Vector3(-2.6f, 0, 0), new Color32(255, 140, 40, 255)),
                CreateCube(world.transform, "Green Cube", Vector3.zero, new Color32(70, 200, 120, 255)),
                CreateCube(world.transform, "Blue Cube", new Vector3(2.6f, 0, 0), new Color32(70, 140, 255, 255))
            };
            var script = new SerializedObject(world.AddComponent<DemoWorld>());
            SerializedProperty list = script.FindProperty("_cubes");
            list.arraySize = cubes.Length;
            for (int i = 0; i < cubes.Length; i++) list.GetArrayElementAtIndex(i).objectReferenceValue = cubes[i];
            script.ApplyModifiedPropertiesWithoutUndo();
            return camera;
        }

        /// <summary>A second camera in a corner of the screen, to record several cameras.</summary>
        static Camera CreateMinimap()
        {
            var camera = new GameObject("Minimap Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetPositionAndRotation(new Vector3(0, 10, 0), Quaternion.Euler(90, 0, 0));
            camera.orthographic = true;
            camera.orthographicSize = 2.4f;
            camera.depth = 1; // above the game
            camera.rect = new Rect(0.02f, 0.04f, 0.22f, 0.25f);
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color32(58, 70, 104, 255);
            return camera;
        }

        static Transform CreateCube(Transform parent, string name, Vector3 position, Color color)
        {
            string path = $"{Folder}{name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(AssetDatabase.LoadAssetAtPath<Shader>(Folder + "DemoCube.shader"));
                AssetDatabase.CreateAsset(material, path);
            }
            material.color = color;

            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Object.DestroyImmediate(cube.GetComponent<Collider>());
            cube.name = name;
            cube.transform.SetParent(parent);
            cube.transform.position = position;
            cube.transform.localScale = Vector3.one * 1.4f;
            cube.GetComponent<MeshRenderer>().sharedMaterial = material;
            return cube.transform;
        }

        static void CreateCameraCanvas(Camera camera)
        {
            Canvas canvas = CreateCanvas("Camera Canvas (in the video)", RenderMode.ScreenSpaceCamera);
            canvas.worldCamera = camera;
            canvas.planeDistance = 5;
            Text text = CreateText(canvas.transform, "Label", "Camera canvas: this text is in the video", TextAnchor.UpperLeft);
            text.fontSize = 26;
            Stretch(text.rectTransform, new Vector2(24, 24));
        }

        static DemoInfo CreatePanel(Camera camera, Camera minimap)
        {
            Canvas canvas = CreateCanvas("Overlay Canvas (not in the video)", RenderMode.ScreenSpaceOverlay);
            var panel = new GameObject("Panel", typeof(Image), typeof(VerticalLayoutGroup));
            panel.transform.SetParent(canvas.transform, false);
            panel.GetComponent<Image>().color = new Color(0.07f, 0.08f, 0.12f, 0.9f);
            var panelRect = (RectTransform)panel.transform;
            panelRect.sizeDelta = Vector2.zero;
            panelRect.anchorMin = new Vector2(0.58f, 0);
            panelRect.anchorMax = Vector2.one;
            SetLayout(panel.GetComponent<VerticalLayoutGroup>(), 14, 8);

            Set(canvas.gameObject.AddComponent<DemoLayout>(), ("_panel", panelRect), ("_minimap", minimap));
            var settings = canvas.gameObject.AddComponent<DemoSettings>();
            var info = canvas.gameObject.AddComponent<DemoInfo>();
            var controls = canvas.gameObject.AddComponent<DemoControls>();

            Text title = CreateText(panel.transform, "Title", "Camera Recorder", TextAnchor.MiddleLeft);
            title.fontStyle = FontStyle.Bold;
            title.fontSize = 24;
            SetHeight(title, 30);
            CreateSettings(panel.transform, settings);

            var row = new GameObject("Controls", typeof(HorizontalLayoutGroup));
            row.transform.SetParent(panel.transform, false);
            SetLayout(row.GetComponent<HorizontalLayoutGroup>(), 0, 8);
            SetHeight(row.GetComponent<HorizontalLayoutGroup>(), 44);
            Set(controls, ("_camera", camera), ("_settings", settings), ("_info", info),
                ("_start", CreateButton(row.transform, "Start", controls.StartRecording)),
                ("_pause", CreateButton(row.transform, "Pause", controls.PauseRecording)),
                ("_resume", CreateButton(row.transform, "Resume", controls.ResumeRecording)),
                ("_stop", CreateButton(row.transform, "Stop", controls.StopRecording)));
            CreateButton(row.transform, "Gallery", controls.OpenGallery);

            Text progress = CreateText(panel.transform, "Progress", "State: Idle", TextAnchor.UpperLeft);
            SetHeight(progress, 66);
            Text result = CreateText(panel.transform, "Result", "", TextAnchor.UpperLeft);
            result.fontSize = 15;
            SetHeight(result, 74);
            Set(info, ("_progress", progress), ("_result", result));
            return info;
        }

        /// <summary>The prefab from the package. It records on its own, with the settings in its Inspector.</summary>
        static void CreateRecordButton(Camera camera, DemoInfo info)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(RecordButtonCreator.Path);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            instance.name = "Record Button Prefab (works without code)";
            var recorder = instance.GetComponent<CameraRecorderBehaviour>();
            recorder.Camera = camera;
            recorder.Settings.FolderName = "CameraRecorder/Button";
            UnityEventTools.AddPersistentListener(recorder.OnCompleted, info.ShowFile);
            UnityEventTools.AddPersistentListener(recorder.OnFailed, info.ShowReason);
            PrefabUtility.RecordPrefabInstancePropertyModifications(recorder);

            // The prefab sits at the bottom of the screen, where this scene has its panel in portrait.
            var bar = (RectTransform)instance.GetComponentInChildren<RecordButton>().transform;
            bar.anchorMin = bar.anchorMax = bar.pivot = new Vector2(0, 1);
            bar.anchoredPosition = new Vector2(24, -80);
            PrefabUtility.RecordPrefabInstancePropertyModifications(bar);
        }

        static void CreateSettings(Transform panel, DemoSettings settings)
        {
            GameObject scroll = DefaultControls.CreateScrollView(Resources());
            scroll.name = "Settings";
            ClipWithoutStencil(scroll);
            scroll.transform.SetParent(panel, false);
            scroll.GetComponent<Image>().color = new Color(1, 1, 1, 0.05f);
            scroll.AddComponent<LayoutElement>().flexibleHeight = 1;
            var view = scroll.GetComponent<ScrollRect>();
            view.horizontal = false;
            view.scrollSensitivity = 20;
            Object.DestroyImmediate(view.horizontalScrollbar.gameObject);

            GameObject content = view.content.gameObject;
            SetLayout(content.AddComponent<VerticalLayoutGroup>(), 10, 6);
            content.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var group = scroll.AddComponent<CanvasGroup>();

            Transform parent = content.transform;
            Toggle allCameras = CreateToggle(parent, "Record the minimap too");
            Dropdown quality = CreateDropdown(parent, "Quality", "Low", "Medium", "High", "VeryHigh", "Custom");
            quality.SetValueWithoutNotify((int)RecorderQuality.High);
            Dropdown codec = CreateDropdown(parent, "Codec", "H.264", "HEVC (H.265)");
            InputField width = CreateField(parent, "Full width", "1920", InputField.ContentType.IntegerNumber);
            InputField height = CreateField(parent, "Full height", "1080", InputField.ContentType.IntegerNumber);
            Text result = CreateText(CreateRow(parent, "Video size"), "Value", "", TextAnchor.MiddleLeft);
            ShareWidth(result);
            InputField rate = CreateField(parent, "Frames per second", "30", InputField.ContentType.IntegerNumber);
            InputField video = CreateField(parent, "Video Mbit/s", "10.5", InputField.ContentType.DecimalNumber);
            InputField audio = CreateField(parent, "Sound kbit/s", "192", InputField.ContentType.IntegerNumber);
            Toggle sound = CreateToggle(parent, "Record game sound");
            Slider gameVolume = CreateSlider(parent, "Game volume");
            Toggle microphone = CreateToggle(parent, "Record microphone");
            microphone.isOn = false;
            Text hint = microphone.GetComponentInChildren<Text>(); // says when it does not work here
            hint.color = s_text;
            Slider microphoneVolume = CreateSlider(parent, "Microphone volume");
            InputField limit = CreateField(parent, "Time limit, s (0 = none)", "0", InputField.ContentType.DecimalNumber);
            InputField folder = CreateField(parent, "Folder", "CameraRecorder", InputField.ContentType.Standard);
            InputField file = CreateField(parent, "File name", "", InputField.ContentType.Standard);
            ((Text)file.placeholder).text = "date and time";
            Toggle save = CreateToggle(parent, "Save to Gallery");
            save.isOn = false;
            Text saveHint = save.GetComponentInChildren<Text>();
            saveHint.color = s_text;

            UnityEventTools.AddVoidPersistentListener(quality.onValueChanged, settings.ShowPreset);
            UnityEventTools.AddVoidPersistentListener(width.onValueChanged, settings.ShowPreset);
            UnityEventTools.AddVoidPersistentListener(height.onValueChanged, settings.ShowPreset);
            Set(settings, ("_group", group), ("_allCameras", allCameras), ("_quality", quality), ("_codec", codec), ("_width", width), ("_height", height),
                ("_result", result), ("_frameRate", rate), ("_videoBitrate", video), ("_audioBitrate", audio),
                ("_recordAudio", sound), ("_gameVolume", gameVolume), ("_recordMicrophone", microphone),
                ("_microphoneVolume", microphoneVolume), ("_microphoneHint", hint),
                ("_maxDuration", limit), ("_folderName", folder), ("_fileName", file),
                ("_saveToGallery", save), ("_galleryHint", saveHint));
        }

        // ---------------------------------------------------------------- Building blocks

        internal static Canvas CreateCanvas(string name, RenderMode mode)
        {
            var canvas = new GameObject(name, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster)).GetComponent<Canvas>();
            canvas.renderMode = mode;
            var scaler = canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand; // the shorter side is always 720 units
            scaler.referenceResolution = new Vector2(720, 720);
            return canvas;
        }

        /// <summary>A label on the left. Returns the parent for what goes on the right.</summary>
        internal static Transform CreateRow(Transform parent, string label)
        {
            var row = new GameObject(label, typeof(HorizontalLayoutGroup));
            row.transform.SetParent(parent, false);
            SetLayout(row.GetComponent<HorizontalLayoutGroup>(), 0, 8);
            SetHeight(row.GetComponent<HorizontalLayoutGroup>(), RowHeight);
            ShareWidth(CreateText(row.transform, "Label", label, TextAnchor.MiddleLeft));
            return row.transform;
        }

        internal static InputField CreateField(Transform parent, string label, string value, InputField.ContentType type)
        {
            var field = Add(CreateRow(parent, label), DefaultControls.CreateInputField(Resources())).GetComponent<InputField>();
            field.contentType = type;
            field.text = value;
            ((Text)field.placeholder).text = "";
            return field;
        }

        internal static Dropdown CreateDropdown(Transform parent, string label, params string[] options)
        {
            var dropdown = Add(CreateRow(parent, label), DefaultControls.CreateDropdown(Resources())).GetComponent<Dropdown>();
            ClipWithoutStencil(dropdown.gameObject);
            dropdown.ClearOptions();
            dropdown.AddOptions(new System.Collections.Generic.List<string>(options));
            return dropdown;
        }

        internal static Toggle CreateToggle(Transform parent, string label)
        {
            var toggle = Add(CreateRow(parent, label), DefaultControls.CreateToggle(Resources())).GetComponent<Toggle>();
            toggle.GetComponentInChildren<Text>().text = "";
            var box = (RectTransform)toggle.targetGraphic.transform;
            box.sizeDelta = new Vector2(26, 26);
            box.anchoredPosition = new Vector2(14, -RowHeight / 2);
            ((RectTransform)toggle.graphic.transform).sizeDelta = new Vector2(26, 26);
            return toggle;
        }

        internal static Slider CreateSlider(Transform parent, string label)
        {
            var slider = Add(CreateRow(parent, label), DefaultControls.CreateSlider(Resources())).GetComponent<Slider>();
            slider.maxValue = 2;
            slider.value = 1;
            return slider;
        }

        internal static Button CreateButton(Transform parent, string label, UnityAction onClick)
        {
            var button = Add(parent, DefaultControls.CreateButton(Resources())).GetComponent<Button>();
            button.name = label;
            button.GetComponentInChildren<Text>().text = label;
            UnityEventTools.AddPersistentListener(button.onClick, onClick);
            return button;
        }

        internal static GameObject Add(Transform parent, GameObject control)
        {
            control.transform.SetParent(parent, false);
            ShareWidth(control.transform);
            foreach (Text text in control.GetComponentsInChildren<Text>(true)) text.fontSize = FontSize;
            return control;
        }

        internal static Text CreateText(Transform parent, string name, string value, TextAnchor alignment)
        {
            var text = new GameObject(name, typeof(Text)).GetComponent<Text>();
            text.transform.SetParent(parent, false);
            text.font = UnityEngine.Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = FontSize;
            text.color = s_text;
            text.alignment = alignment;
            text.raycastTarget = false;
            text.text = value;
            return text;
        }

        /// <summary>
        /// Unity's scroll views clip with the stencil buffer. With URP that fails on overlay canvases as
        /// soon as a second camera draws to a part of the screen, such as a minimap.
        /// </summary>
        internal static void ClipWithoutStencil(GameObject root)
        {
            foreach (Mask mask in root.GetComponentsInChildren<Mask>(true))
            {
                GameObject item = mask.gameObject;
                Object.DestroyImmediate(mask);
                Object.DestroyImmediate(item.GetComponent<Image>()); // only for the stencil
                item.AddComponent<RectMask2D>();
            }
        }

        internal static void SetLayout(HorizontalOrVerticalLayoutGroup group, int padding, float spacing)
        {
            group.padding = new RectOffset(padding, padding, padding, padding);
            group.spacing = spacing;
            group.childControlWidth = group.childControlHeight = true;
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = group is HorizontalLayoutGroup;
        }

        internal static void SetHeight(Component item, float height)
        {
            var layout = item.gameObject.AddComponent<LayoutElement>();
            layout.minHeight = layout.preferredHeight = height;
            layout.flexibleHeight = 0;
        }

        /// <summary>All items of a row get the same width, whatever they contain.</summary>
        internal static void ShareWidth(Component item)
        {
            var layout = item.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = layout.preferredWidth = 0;
            layout.flexibleWidth = 1;
            layout.layoutPriority = 2; // input fields ask for the width of their text with priority 1
        }

        internal static void Stretch(RectTransform rect, Vector2 margin)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = margin;
            rect.offsetMax = -margin;
        }

        internal static void Set(Component script, params (string field, Object value)[] values)
        {
            var serialized = new SerializedObject(script);
            foreach ((string field, Object value) in values)
            {
                SerializedProperty property = serialized.FindProperty(field);
                if (property == null) throw new ArgumentException($"{script.GetType().Name} has no field {field}.");
                property.objectReferenceValue = value;
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        internal static DefaultControls.Resources Resources()
        {
            Sprite Load(string name) => AssetDatabase.GetBuiltinExtraResource<Sprite>($"UI/Skin/{name}.psd");
            return new DefaultControls.Resources
            {
                standard = Load("UISprite"),
                background = Load("Background"),
                inputField = Load("InputFieldBackground"),
                knob = Load("Knob"),
                checkmark = Load("Checkmark"),
                dropdown = Load("DropdownArrow"),
                mask = Load("UIMask")
            };
        }
    }
}
