using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using MUD.Modules.Lines.Picking;

namespace MUD.Modules.Lines.Tests
{
    public class GpuIdPickingTests
    {
        [Test]
        public void AsyncPick_MatchesSyncPick()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("AsyncGPUReadback unsupported on this platform.");

            var system = new LineRenderSystem();
            GpuIdPickingProvider provider = null;
            var camGO = new GameObject("GpuPickCam");
            try
            {
                var style = LineStyle.Default;
                style.width = 6f;
                style.widthMode = WidthMode.Pixel;
                style.depthMode = DepthMode.Overlay;
                system.AddPolyline(new LinePolyline(
                    new[] { new Vector3(-1, 0, 5), new Vector3(1, 0, 5) }, style, LineSpace.World3D, false, 7));

                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = Vector3.zero;
                cam.transform.rotation = Quaternion.identity;
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.pixelRect = new Rect(0, 0, 256, 256);
                cam.aspect = 1f;

                var center = cam.WorldToScreenPoint(Vector3.forward * 5f);
                var req = new LinePickRequest { Camera = cam, ScreenPoint = new Vector2(center.x, center.y) };

                provider = new GpuIdPickingProvider(system);
                Assert.IsTrue(provider.TryPick(req, out var syncHit), "sync pick must hit");
                Assert.AreEqual(7u, syncHit.ObjectId);

                Assert.IsTrue(provider.RequestPick(req), "async request must start");
                AsyncGPUReadback.WaitAllRequests();
                Assert.IsTrue(provider.TryCompletePick(out var asyncHit), "async readback must complete");
                Assert.IsTrue(asyncHit.Hit, "async pick must hit");
                Assert.AreEqual(syncHit.Handle, asyncHit.Handle, "sync and async picks must agree");
            }
            finally
            {
                provider?.Dispose();
                Object.DestroyImmediate(camGO);
                system.Dispose();
            }
        }
    }
}
