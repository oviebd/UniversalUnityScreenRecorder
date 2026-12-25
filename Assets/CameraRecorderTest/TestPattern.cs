using UnityEngine;

namespace SunShine.CameraRecorder.TestApp
{
    /// <summary>
    /// A 16:9 picture that makes recording mistakes visible. One unit is 108 pixels at 1080p.
    /// Tools/verify_recording.py knows these positions; change both together.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class TestPattern : MonoBehaviour
    {
        public Shader UnlitShader;

        public Camera Camera { get; private set; }

        /// <summary>White bar that TestSound shows together with each beep.</summary>
        public GameObject Flash { get; private set; }

        Transform _mover;
        TextMesh _timer;
        int _shownTenths = -1;

        void Awake()
        {
            Camera = new GameObject("Test Camera").AddComponent<Camera>();
            Camera.gameObject.AddComponent<AudioListener>();
            Camera.transform.position = new Vector3(0, 0, -10);
            Camera.orthographic = true;
            Camera.orthographicSize = 5;
            Camera.clearFlags = CameraClearFlags.SolidColor;
            Camera.backgroundColor = new Color32(20, 24, 40, 255);

            AddPatch("Red", -6, new Color32(255, 0, 0, 255));
            AddPatch("Green", -2, new Color32(0, 255, 0, 255));
            AddPatch("Blue", 2, new Color32(0, 0, 255, 255));
            AddPatch("Gray", 6, new Color32(128, 128, 128, 255));

            Flash = AddQuad("Flash", new Vector3(0, 2.6f, 0), new Vector3(3, 1, 1), Color.white).gameObject;
            Flash.SetActive(false);

            AddText("TOP LEFT", new Vector3(-8.6f, 4.8f, 0), TextAnchor.UpperLeft);
            _timer = AddText("0.0", new Vector3(0, -4.6f, 0), TextAnchor.LowerCenter);
            _mover = AddQuad("Mover", new Vector3(0, -2.5f, 0), Vector3.one, new Color32(255, 200, 0, 255));
        }

        void Update()
        {
            float time = Time.time;
            _mover.position = new Vector3(Mathf.PingPong(time * 4, 16) - 8, -2.5f, 0);

            int tenths = (int)(time * 10);
            if (tenths == _shownTenths) return;
            _shownTenths = tenths;
            _timer.text = (tenths / 10f).ToString("0.0");
        }

        void AddPatch(string patchName, float x, Color32 color) =>
            AddQuad(patchName, new Vector3(x, 0.5f, 0), new Vector3(2, 2, 1), color);

        Transform AddQuad(string quadName, Vector3 position, Vector3 scale, Color32 color)
        {
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Destroy(quad.GetComponent<Collider>());
            quad.name = quadName;
            quad.transform.position = position;
            quad.transform.localScale = scale;
            quad.GetComponent<MeshRenderer>().sharedMaterial = new Material(UnlitShader) { color = color };
            return quad.transform;
        }

        static TextMesh AddText(string text, Vector3 position, TextAnchor anchor)
        {
            var holder = new GameObject(text);
            holder.transform.position = position;
            var mesh = holder.AddComponent<TextMesh>();
            mesh.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            mesh.fontSize = 96;
            mesh.characterSize = 0.1f;
            mesh.anchor = anchor;
            mesh.text = text;
            holder.GetComponent<MeshRenderer>().sharedMaterial = mesh.font.material;
            return mesh;
        }
    }
}
