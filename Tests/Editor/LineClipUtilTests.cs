using NUnit.Framework;
using UnityEngine;

namespace MUD.Modules.Lines.Editor.Tests
{
    public class LineClipUtilTests
    {
        [Test]
        public void WorldUnitsPerPixel_Perspective_UsesViewDepthNotDistance()
        {
            var go = new GameObject("WorldUnitsPerPixelCam");
            try
            {
                var cam = go.AddComponent<Camera>();
                cam.orthographic = false;
                cam.fieldOfView = 60f;
                cam.transform.position = Vector3.zero;
                cam.transform.rotation = Quaternion.identity;
                cam.pixelRect = new Rect(0, 0, 100, 100);
                cam.aspect = 1f;

                float onAxis = LineClipUtil.WorldUnitsPerPixel(cam, new Vector3(0, 0, 10));
                float offAxis = LineClipUtil.WorldUnitsPerPixel(cam, new Vector3(100, 0, 10));
                Assert.AreEqual(onAxis, offAxis, 1e-5f, "Off-axis points at the same view depth share pixel scale.");
                Assert.Greater(onAxis, 0f);
                Assert.AreEqual(onAxis * 2f, LineClipUtil.WorldUnitsPerPixel(cam, new Vector3(0, 0, 20)), 1e-5f);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void TryGetScreenSegment_CrossingNear_ReturnsWorldParameterRange()
        {
            var go = new GameObject("ClipSegmentCam");
            try
            {
                var cam = go.AddComponent<Camera>();
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.transform.position = Vector3.zero;
                cam.transform.rotation = Quaternion.identity;
                cam.pixelRect = new Rect(0, 0, 100, 100);
                cam.aspect = 1f;

                bool ok = LineClipUtil.TryGetScreenSegment(cam,
                    new Vector3(1, 0, -5), new Vector3(1, 0, 5),
                    out _, out _, out float t0, out float t1);
                Assert.IsTrue(ok);
                // near + 0.001 = 0.101: t = (0.101 - (-5)) / 10
                Assert.AreEqual(0.5101f, t0, 1e-3f);
                Assert.AreEqual(1f, t1, 1e-5f);

                Assert.IsFalse(LineClipUtil.TryGetScreenSegment(cam,
                    new Vector3(1, 0, -5), new Vector3(2, 0, -1),
                    out _, out _, out _, out _));
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void ClipSegmentHomogeneous_FullyBehindNear_ReturnsFalse()
        {
            // Simple orthographic-like projection: identity-ish, near at z=0 in clip
            var proj = Matrix4x4.identity; // clip.z = world.z, nearClipValue=0 means behind when z<0
            var w0 = new Vector3(0, 0, -1);
            var w1 = new Vector3(1, 0, -2);
            float a0 = 0f, a1 = 1f;
            bool visible = LineClipUtil.ClipSegmentHomogeneous(proj, ref w0, ref w1, ref a0, ref a1, 0f);
            Assert.IsFalse(visible);
        }

        [Test]
        public void ClipSegmentHomogeneous_FullyInFront_Unchanged()
        {
            var proj = Matrix4x4.identity;
            var w0 = new Vector3(0, 0, 1);
            var w1 = new Vector3(1, 0, 2);
            float a0 = 0f, a1 = 10f;
            var e0 = w0; var e1 = w1;
            bool visible = LineClipUtil.ClipSegmentHomogeneous(proj, ref w0, ref w1, ref a0, ref a1, 0f);
            Assert.IsTrue(visible);
            Assert.AreEqual(e0, w0);
            Assert.AreEqual(e1, w1);
            Assert.AreEqual(0f, a0, 1e-5f);
            Assert.AreEqual(10f, a1, 1e-5f);
        }

        [Test]
        public void ClipSegmentHomogeneous_CrossingNear_ClipsAndInterpolatesArc()
        {
            var proj = Matrix4x4.identity; // clip.z = z
            var w0 = new Vector3(0, 0, -1); // behind
            var w1 = new Vector3(0, 0, 1);  // front
            float a0 = 0f, a1 = 10f;
            bool visible = LineClipUtil.ClipSegmentHomogeneous(proj, ref w0, ref w1, ref a0, ref a1, 0f);
            Assert.IsTrue(visible);
            Assert.GreaterOrEqual(w0.z, -1e-5f);
            Assert.AreEqual(1f, w1.z, 1e-5f);
            Assert.AreEqual(5f, a0, 1e-4f);
            Assert.AreEqual(10f, a1, 1e-4f);
        }
    }
}
