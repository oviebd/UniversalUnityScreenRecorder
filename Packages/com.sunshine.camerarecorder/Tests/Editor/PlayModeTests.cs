using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace SunShine.CameraRecorder.Tests
{
    public sealed class PlayModeTests
    {
        [UnityTest]
        public IEnumerator DriverDoesNotOutlivePlayMode()
        {
            yield return new EnterPlayMode();
            RecorderDriver.Add(new CameraRecorder(new RecorderSettings()));
            Assert.AreEqual(1, Resources.FindObjectsOfTypeAll<RecorderDriver>().Length);
            yield return new ExitPlayMode();
            Assert.AreEqual(0, Resources.FindObjectsOfTypeAll<RecorderDriver>().Length);
        }
    }
}
