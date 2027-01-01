using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
#if SSCR_URP
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#endif

namespace SunShine.CameraRecorder.Tests
{
    public class CameraRigTests
    {
        readonly List<UnityEngine.Object> _objects = new List<UnityEngine.Object>();
        readonly List<Camera> _disabled = new List<Camera>();
        RenderTexture _target;
        CameraRig _rig;

        [SetUp]
        public void SetUp()
        {
            _target = Texture(64);
            foreach (Camera camera in Camera.allCameras) // of the open scene
            {
                camera.enabled = false;
                _disabled.Add(camera);
            }
        }

        [TearDown]
        public void TearDown()
        {
            _rig?.Dispose();
            _rig = null;
            foreach (UnityEngine.Object item in _objects)
                if (item != null) UnityEngine.Object.DestroyImmediate(item);
            _objects.Clear();
            foreach (Camera camera in _disabled)
                if (camera != null) camera.enabled = true;
            _disabled.Clear();
        }

        RenderTexture Texture(int size)
        {
            var texture = new RenderTexture(size, size, 24);
            texture.Create();
            _objects.Add(texture);
            return texture;
        }

        Camera NewCamera(Color color, float depth, Rect? viewport = null)
        {
            var item = new GameObject("Test " + depth);
            _objects.Add(item);
            Camera camera = item.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = color;
            camera.cullingMask = 0;
            camera.depth = depth;
            if (viewport.HasValue) camera.rect = viewport.Value;
            return camera;
        }

        /// <param name="x">From 0 to 1, from the left.</param>
        /// <param name="y">From 0 to 1, from the bottom.</param>
        Color ColorAt(float x, float y)
        {
            RenderTexture active = RenderTexture.active;
            RenderTexture.active = _target;
            var texture = new Texture2D(_target.width, _target.height);
            _objects.Add(texture);
            texture.ReadPixels(new Rect(0, 0, _target.width, _target.height), 0, 0);
            RenderTexture.active = active;
            return texture.GetPixel((int)(x * _target.width), (int)(y * _target.height));
        }

        static void AreSame(Color expected, Color actual) =>
            Assert.Less(Mathf.Abs(expected.r - actual.r) + Mathf.Abs(expected.g - actual.g) + Mathf.Abs(expected.b - actual.b), 0.05f,
                $"expected {expected}, but was {actual}");

        static RecorderErrorCode CodeOf(TestDelegate action) => Assert.Throws<RecorderException>(action).Code;

        [Test]
        public void CamerasAreDrawnByDepthAndInTheirViewport()
        {
            Camera game = NewCamera(Color.blue, 0);
            Camera map = NewCamera(Color.green, 1, new Rect(0.5f, 0.75f, 0.5f, 0.25f)); // top right
            _rig = CameraRig.Many(new[] { map, game });
            _rig.Render(_target);
            AreSame(Color.green, ColorAt(0.75f, 0.9f));
            AreSame(Color.blue, ColorAt(0.75f, 0.1f));
            AreSame(Color.blue, ColorAt(0.25f, 0.9f));
            Assert.AreEqual(new Rect(0.5f, 0.75f, 0.5f, 0.25f), map.rect);
            Assert.IsNull(map.targetTexture);
        }

        [Test]
        public void PartsWithoutACameraAreBlack()
        {
            _rig = CameraRig.Many(new[] { NewCamera(Color.green, 0, new Rect(0, 0, 0.5f, 1)) });
            _rig.Render(_target);
            AreSame(Color.green, ColorAt(0.25f, 0.5f));
            AreSame(Color.black, ColorAt(0.75f, 0.5f));
        }

        [Test]
        public void DisabledCameraIsLeftOutUntilItIsEnabled()
        {
            Camera game = NewCamera(Color.blue, 0);
            Camera top = NewCamera(Color.red, 1);
            _rig = CameraRig.Many(new[] { game, top });
            top.enabled = false;
            _rig.Render(_target);
            AreSame(Color.blue, ColorAt(0.5f, 0.5f));
            top.enabled = true;
            _rig.Render(_target);
            AreSame(Color.red, ColorAt(0.5f, 0.5f));
        }

        [Test]
        public void IsAliveUntilTheLastCameraIsDestroyed()
        {
            Camera first = NewCamera(Color.blue, 0), second = NewCamera(Color.red, 1);
            _rig = CameraRig.Many(new[] { first, second });
            UnityEngine.Object.DestroyImmediate(second.gameObject);
            Assert.IsTrue(_rig.IsAlive);
            _rig.Render(_target);
            AreSame(Color.blue, ColorAt(0.5f, 0.5f));
            UnityEngine.Object.DestroyImmediate(first.gameObject);
            Assert.IsFalse(_rig.IsAlive);
        }

        [Test]
        public void AllFindsCamerasThatAppearLater()
        {
            NewCamera(Color.blue, 0);
            _rig = CameraRig.All();
            for (int i = 1; i < 12; i++) NewCamera(Color.red, i); // more than the first buffer holds
            NewCamera(Color.green, 20);
            _rig.Render(_target);
            AreSame(Color.green, ColorAt(0.5f, 0.5f));
        }

        [Test]
        public void AllLeavesOutTexturesAndOtherDisplays()
        {
            NewCamera(Color.blue, 0);
            NewCamera(Color.red, 1).targetTexture = Texture(16);
            NewCamera(Color.red, 2).targetDisplay = 1;
            _rig = CameraRig.All();
            _rig.Render(_target);
            AreSame(Color.blue, ColorAt(0.5f, 0.5f));
        }

        [Test]
        public void EditorChoosesTheGameCameraWithoutATag()
        {
            Camera game = NewCamera(Color.blue, 0);
            NewCamera(Color.red, 5, new Rect(0, 0, 0.25f, 0.25f));
            NewCamera(Color.red, 6).clearFlags = CameraClearFlags.Depth;
            Assert.AreEqual(game, Editor.EditorCameras.Resolve(""));
            Camera top = NewCamera(Color.green, 1);
            Assert.AreEqual(top, Editor.EditorCameras.Resolve(""));
        }

        [Test]
        public void AllNeedsACamera() => Assert.AreEqual(RecorderErrorCode.InvalidSettings, CodeOf(() => CameraRig.All()));

        [Test]
        public void SomeCameraMustDrawToTheScreen()
        {
            Assert.AreEqual(RecorderErrorCode.InvalidSettings, CodeOf(() => CameraRig.Many(Array.Empty<Camera>())));
            Assert.AreEqual(RecorderErrorCode.InvalidSettings, CodeOf(() => CameraRig.Many(new Camera[] { null })));

            Camera camera = NewCamera(Color.red, 1);
            camera.targetTexture = Texture(16);
            LogAssert.Expect(LogType.Warning, new Regex("draws to a texture"));
            Assert.AreEqual(RecorderErrorCode.InvalidSettings, CodeOf(() => CameraRig.Many(new[] { camera })));
        }

        [Test]
        public void OneCameraIsRecordedEvenWhenItIsDisabledOrHasATexture()
        {
            Camera camera = NewCamera(Color.red, 0);
            RenderTexture own = Texture(16);
            camera.targetTexture = own;
            camera.enabled = false;
            _rig = CameraRig.One(camera);
            _rig.Render(_target);
            AreSame(Color.red, ColorAt(0.5f, 0.5f));
            Assert.AreEqual(own, camera.targetTexture);
        }

        [Test]
        public void CanvasesGetTheirScaleBack()
        {
            Camera camera = NewCamera(Color.blue, 0);
            var item = new GameObject("Canvas", typeof(Canvas));
            _objects.Add(item);
            Canvas canvas = item.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = camera;
            canvas.scaleFactor = 1.5f;
            _rig = CameraRig.One(camera);
            _rig.Render(_target);
            Assert.AreEqual(1.5f, canvas.scaleFactor);
        }

#if SSCR_URP
        [Test]
        public void OverlayCameraNeedsItsBase()
        {
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset)) Assert.Ignore("Needs URP.");
            Camera game = NewCamera(Color.blue, 0), overlay = NewCamera(Color.red, 1);
            overlay.GetUniversalAdditionalCameraData().renderType = CameraRenderType.Overlay;
            Assert.AreEqual(RecorderErrorCode.InvalidSettings, CodeOf(() => CameraRig.One(overlay)));
            Assert.AreEqual(RecorderErrorCode.InvalidSettings, CodeOf(() => CameraRig.Many(new[] { game, overlay })));

            game.GetUniversalAdditionalCameraData().cameraStack.Add(overlay);
            _rig = CameraRig.Many(new[] { game, overlay });
            _rig.Render(_target);
            AreSame(Color.blue, ColorAt(0.5f, 0.5f)); // an overlay camera has no background
            Assert.IsNull(overlay.targetTexture);
        }
#endif
    }
}
