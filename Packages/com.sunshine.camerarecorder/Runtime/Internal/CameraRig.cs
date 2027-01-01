using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
#if SSCR_URP
using UnityEngine.Rendering.Universal;
#endif

namespace SunShine.CameraRecorder
{
    /// <summary>
    /// Renders one or more cameras into one picture, in the same order and places as on the screen.
    /// </summary>
    internal sealed class CameraRig : IDisposable
    {
        const float CanvasSearchInterval = 1;

        /// <summary>A canvas of a recorded camera, and its own scale while the video is rendered.</summary>
        struct ScaledCanvas
        {
            public Canvas Canvas;
            public float Scale;
        }

        static readonly int s_source = Shader.PropertyToID("_SSCRSource");
        static readonly int s_part = Shader.PropertyToID("_SSCRPart");

        readonly Camera[] _chosen; // null for all cameras of the screen
        readonly bool _single;     // recorded as it is, also when it is disabled or has a texture
        Camera[] _cameras;
        int _count;

        readonly List<ScaledCanvas> _canvases = new List<ScaledCanvas>();
        Canvas[] _foundCanvases = Array.Empty<Canvas>();
        float _nextCanvasSearch;

        RenderTexture _part; // of a camera that covers a part of the picture
        Material _copyMaterial;
        CommandBuffer _commands;

        CameraRig(Camera[] chosen, bool single)
        {
            _chosen = chosen;
            _single = single;
            _cameras = new Camera[chosen?.Length ?? 8];
        }

        public static CameraRig One(Camera camera)
        {
            if (IsOverlay(camera))
                throw new RecorderException(RecorderErrorCode.InvalidSettings,
                    $"'{camera.name}' is an overlay camera of URP and cannot be recorded alone. Record the base camera that has it in its stack.");
            return new CameraRig(new[] { camera }, true);
        }

        public static CameraRig Many(IReadOnlyList<Camera> cameras)
        {
            var chosen = new List<Camera>();
            foreach (Camera camera in cameras)
                if (camera != null && !chosen.Contains(camera)) chosen.Add(camera);

            int usable = 0;
            foreach (Camera camera in chosen)
            {
                if (IsOverlay(camera))
                {
                    if (!IsInStackOf(camera, chosen))
                        throw new RecorderException(RecorderErrorCode.InvalidSettings,
                            $"'{camera.name}' is an overlay camera of URP. Choose the base camera that has it in its stack as well.");
                }
                else if (camera.targetTexture != null)
                    Debug.LogWarning($"[CameraRecorder] '{camera.name}' draws to a texture and not to the screen, so it is not " +
                                     "recorded itself. It is in the video where a recorded camera shows its texture.", camera);
                else usable++;
            }
            if (usable == 0)
                throw new RecorderException(RecorderErrorCode.InvalidSettings,
                    "None of the cameras draws to the screen, so there is nothing to record.");
            return new CameraRig(chosen.ToArray(), false);
        }

        public static CameraRig All()
        {
            var rig = new CameraRig(null, false);
            rig.Collect();
            if (rig._count == 0)
                throw new RecorderException(RecorderErrorCode.InvalidSettings, "There is no active camera to record.");
            return rig;
        }

        /// <summary>False when every chosen camera was destroyed.</summary>
        public bool IsAlive
        {
            get
            {
                if (_chosen == null) return true; // the next scene may bring new ones
                foreach (Camera camera in _chosen)
                    if (camera != null) return true;
                return false;
            }
        }

        public void Render(RenderTexture target)
        {
            Collect();
            RenderTexture active = RenderTexture.active;
            RenderTexture.active = target;
            GL.Clear(true, true, Color.black); // for what no camera covers
            RenderTexture.active = active;

            try
            {
                for (int i = 0; i < _count; i++) SetStackTarget(_cameras[i], target);
                ScaleCanvases(target);
                for (int i = 0; i < _count; i++) Render(_cameras[i], target);
            }
            finally
            {
                for (int i = 0; i < _count; i++) SetStackTarget(_cameras[i], null);
                RestoreCanvases();
                Array.Clear(_cameras, 0, _count); // does not keep cameras of an old scene
            }
        }

        public void Dispose()
        {
            _commands?.Release();
            _commands = null;
            Destroy(_part);
            Destroy(_copyMaterial);
            _part = null;
            _copyMaterial = null;
        }

        static void Destroy(UnityEngine.Object item)
        {
            if (item == null) return;
            if (item is RenderTexture texture) texture.Release();
            if (Application.isPlaying) UnityEngine.Object.Destroy(item);
            else UnityEngine.Object.DestroyImmediate(item);
        }

        // ---- Which cameras ----

        /// <summary>Puts the cameras of this frame into _cameras, in drawing order. Allocates nothing.</summary>
        void Collect()
        {
            int found;
            if (_chosen == null)
            {
                found = Camera.allCamerasCount;
                if (found > _cameras.Length) _cameras = new Camera[found * 2];
                found = Camera.GetAllCameras(_cameras);
            }
            else
            {
                found = _chosen.Length;
                Array.Copy(_chosen, _cameras, found);
            }

            _count = 0;
            for (int i = 0; i < found; i++)
            {
                Camera camera = _cameras[i];
                if (camera == null || !_single && !IsOnScreen(camera)) continue;
                int place = _count++;
                // Insertion sort. Cameras of the same depth keep their order.
                for (; place > 0 && _cameras[place - 1].depth > camera.depth; place--) _cameras[place] = _cameras[place - 1];
                _cameras[place] = camera;
            }
            if (_count < found) Array.Clear(_cameras, _count, found - _count);
        }

        bool IsOnScreen(Camera camera) =>
            camera.isActiveAndEnabled && camera.targetTexture == null && !IsOverlay(camera) &&
            (_chosen != null || camera.targetDisplay == 0 && camera.cameraType == CameraType.Game);

        // ---- Rendering ----

        void Render(Camera camera, RenderTexture target)
        {
            PrepareStack(camera);
            if (GraphicsSettings.currentRenderPipeline != null)
            {
                RenderTo(camera, target);
                return;
            }
            // With HDR or image effects, the built-in pipeline draws a small viewport over the whole
            // texture, and loses the background of a camera that keeps it when the texture has MSAA.
            Rect place = camera.rect;
            bool isPart = place.x > 0 || place.y > 0 || place.xMax < 1 || place.yMax < 1;
            bool keepsBackground = camera.clearFlags == CameraClearFlags.Depth || camera.clearFlags == CameraClearFlags.Nothing;
            if (isPart || keepsBackground && target.antiAliasing > 1) RenderPart(camera, target, place, keepsBackground);
            else RenderTo(camera, target);
        }

        static void RenderTo(Camera camera, RenderTexture target)
        {
            RenderTexture previous = camera.targetTexture;
            camera.targetTexture = target;
            try
            {
                camera.Render();
            }
            finally
            {
                camera.targetTexture = previous;
            }
        }

        void RenderPart(Camera camera, RenderTexture target, Rect place, bool keepsBackground)
        {
            int left = Mathf.Clamp(Mathf.RoundToInt(place.xMin * target.width), 0, target.width);
            int right = Mathf.Clamp(Mathf.RoundToInt(place.xMax * target.width), 0, target.width);
            int bottom = Mathf.Clamp(Mathf.RoundToInt(place.yMin * target.height), 0, target.height);
            int top = Mathf.Clamp(Mathf.RoundToInt(place.yMax * target.height), 0, target.height);
            int width = right - left, height = top - bottom;
            if (width < 1 || height < 1) return;

            if (_part == null) _part = new RenderTexture(target.descriptor) { name = "SSCR Camera Part" };
            int antiAliasing = keepsBackground ? 1 : target.antiAliasing;
            if (_part.width != width || _part.height != height || _part.antiAliasing != antiAliasing)
            {
                _part.Release();
                _part.width = width;
                _part.height = height;
                _part.antiAliasing = antiAliasing;
            }
            if (!_part.IsCreated()) _part.Create();
            if (_copyMaterial == null) _copyMaterial = new Material(Resources.Load<Shader>("SSCRCopy"));
            _commands ??= new CommandBuffer { name = "SSCR Camera Part" };

            if (keepsBackground)
                Copy(target, new Vector4((float)width / target.width, (float)height / target.height,
                    (float)left / target.width, (float)bottom / target.height), _part, new Rect(0, 0, width, height));

            camera.rect = new Rect(0, 0, 1, 1);
            try
            {
                RenderTo(camera, _part);
            }
            finally
            {
                camera.rect = place;
            }
            Copy(_part, new Vector4(1, 1, 0, 0), target, new Rect(left, bottom, width, height));
        }

        void Copy(RenderTexture source, Vector4 part, RenderTexture target, Rect place)
        {
            _commands.Clear();
            _commands.SetGlobalTexture(s_source, source);
            _commands.SetGlobalVector(s_part, part);
            _commands.SetRenderTarget(target);
            _commands.SetViewport(place);
            _commands.DrawProcedural(Matrix4x4.identity, _copyMaterial, 0, MeshTopology.Triangles, 3);
            Graphics.ExecuteCommandBuffer(_commands);
        }

        // ---- Canvases ----

        /// <summary>
        /// A Screen Space - Camera canvas takes its size in pixels from the camera. Without this, the
        /// UI would be too large in a video that is smaller than the screen, and too small in a larger one.
        /// </summary>
        void ScaleCanvases(RenderTexture target)
        {
            if (Screen.width < 1 || Screen.height < 1) return;
            float scale = Mathf.Min((float)target.width / Screen.width, (float)target.height / Screen.height);
            if (Mathf.Abs(scale - 1) < 0.001f) return;

            if (Time.unscaledTime >= _nextCanvasSearch)
            {
                // Not in every frame, because it allocates.
                _nextCanvasSearch = Time.unscaledTime + CanvasSearchInterval;
#pragma warning disable 618 // The replacement does not exist in Unity 2022.3.
                _foundCanvases = UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None);
#pragma warning restore 618
            }
            foreach (Canvas canvas in _foundCanvases)
            {
                if (canvas == null || !canvas.isActiveAndEnabled || !canvas.isRootCanvas ||
                    canvas.renderMode != RenderMode.ScreenSpaceCamera || !FollowsTarget(canvas.worldCamera)) continue;
                _canvases.Add(new ScaledCanvas { Canvas = canvas, Scale = canvas.scaleFactor });
                canvas.scaleFactor *= scale;
            }
        }

        bool FollowsTarget(Camera camera)
        {
            if (camera == null) return false;
            for (int i = 0; i < _count; i++)
            {
                if (_cameras[i] == camera) return true;
                List<Camera> stack = StackOf(_cameras[i]);
                if (stack != null && stack.Contains(camera)) return true;
            }
            return false;
        }

        void RestoreCanvases()
        {
            foreach (ScaledCanvas item in _canvases)
                if (item.Canvas != null) item.Canvas.scaleFactor = item.Scale;
            _canvases.Clear();
        }

        // ---- Camera stacks of URP ----

#if SSCR_URP
        static UniversalAdditionalCameraData UrpData(Camera camera) =>
            GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset &&
            camera.TryGetComponent(out UniversalAdditionalCameraData data) ? data : null;

        internal static bool IsOverlay(Camera camera)
        {
            UniversalAdditionalCameraData data = UrpData(camera);
            return data != null && data.renderType == CameraRenderType.Overlay;
        }

        static List<Camera> StackOf(Camera camera)
        {
            UniversalAdditionalCameraData data = UrpData(camera);
            return data != null && data.renderType == CameraRenderType.Base ? data.cameraStack : null;
        }
#else
        internal static bool IsOverlay(Camera camera) => false;
        static List<Camera> StackOf(Camera camera) => null;
#endif

        static bool IsInStackOf(Camera overlay, List<Camera> cameras)
        {
            foreach (Camera camera in cameras)
            {
                List<Camera> stack = StackOf(camera);
                if (stack != null && stack.Contains(overlay)) return true;
            }
            return false;
        }

        // The canvases of overlay cameras get the size of the video from this.
        static void SetStackTarget(Camera camera, RenderTexture target)
        {
            List<Camera> stack = StackOf(camera);
            if (stack == null) return;
            foreach (Camera overlay in stack)
            {
                if (overlay == null) continue;
                overlay.targetTexture = target;
                overlay.ResetAspect(); // URP sets it to that of the base camera in every frame
            }
        }

        /// <summary>
        /// URP draws overlay cameras with their base camera and leaves them out here. But this lays out
        /// their canvases for the video, which would be missing in it otherwise.
        /// </summary>
        static void PrepareStack(Camera camera)
        {
            List<Camera> stack = StackOf(camera);
            if (stack == null) return;
            foreach (Camera overlay in stack)
                if (overlay != null && overlay.isActiveAndEnabled) overlay.Render();
        }
    }
}
