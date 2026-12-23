using NUnit.Framework;
using UnityEngine;
using MUD.Modules.Lines.Picking;

namespace MUD.Modules.Lines.Tests
{
    public class CpuScreenPickingTests
    {
        [Test]
        public void Pick_NearSegment_Hits()
        {
            var system = new LineRenderSystem();
            var style = LineStyle.Default;
            style.width = 4f;
            style.widthMode = WidthMode.Pixel;
            var poly = new LinePolyline(new[] { new Vector3(-1, 0, 5), new Vector3(1, 0, 5) }, style, LineSpace.World3D, false, 42);
            system.AddPolyline(poly);

            var camGO = new GameObject("TestCam");
            var cam = camGO.AddComponent<Camera>();
            cam.transform.position = Vector3.zero;
            cam.transform.rotation = Quaternion.identity;
            cam.fieldOfView = 60f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;
            cam.pixelRect = new Rect(0, 0, 1000, 1000);
            cam.aspect = 1f;

            var center = cam.WorldToScreenPoint(new Vector3(0, 0, 5));
            var provider = new CpuScreenPickingProvider(system);
            var req = new LinePickRequest { Camera = cam, ScreenPoint = new Vector2(center.x, center.y), TolerancePixels = 4f };
            bool hit = provider.TryPick(req, out var result);

            Assert.IsTrue(hit);
            Assert.AreEqual(42u, result.ObjectId);

            Object.DestroyImmediate(camGO);
            system.Dispose();
        }
    }
}
