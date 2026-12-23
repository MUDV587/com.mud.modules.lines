using NUnit.Framework;
using UnityEngine;

namespace MUD.Modules.Lines.Tests
{
    public class LineRenderSystemTests
    {
        [Test]
        public void AddUpdateRemovePolyline_Works()
        {
            var system = new LineRenderSystem();
            var poly = new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default);
            var handle = system.AddPolyline(poly);

            Assert.IsTrue(handle.IsValid);
            Assert.IsTrue(system.TryGetPolyline(handle, out var got));
            Assert.AreEqual(2, got.Points.Length);

            var poly2 = new LinePolyline(new[] { Vector3.zero, Vector3.up }, LineStyle.Default);
            Assert.IsTrue(system.UpdatePolyline(handle, poly2));
            Assert.IsTrue(system.TryGetPolyline(handle, out var got2));
            Assert.AreEqual(Vector3.up, got2.Points[1]);

            Assert.IsTrue(system.RemovePolyline(handle));
            Assert.IsFalse(system.TryGetPolyline(handle, out _));
            system.Dispose();
        }

        [Test]
        public void ArcLength_Computed()
        {
            var system = new LineRenderSystem();
            var poly = new LinePolyline(new[] { Vector3.zero, new Vector3(3, 0, 0), new Vector3(3, 4, 0) }, LineStyle.Default);
            var handle = system.AddPolyline(poly);
            var records = system.GetPolylineRecords();
            Assert.AreEqual(1, records.Count);
            Assert.AreEqual(3, records[0].ArcLengths.Length);
            Assert.AreEqual(0f, records[0].ArcLengths[0], 1e-4f);
            Assert.AreEqual(3f, records[0].ArcLengths[1], 1e-4f);
            Assert.AreEqual(7f, records[0].ArcLengths[2], 1e-4f);
            system.RemovePolyline(handle);
            system.Dispose();
        }

        [Test]
        public void ArcLength_UsesLocalTransform_AndSkipsNonFinitePoints()
        {
            var system = new LineRenderSystem();
            var poly = new LinePolyline(new[] { Vector3.zero, new Vector3(3, 0, 0), new Vector3(3, 4, 0) }, LineStyle.Default, LineSpace.Local3D);
            poly.LocalToWorld = Matrix4x4.Scale(new Vector3(2, 2, 2));
            system.AddPolyline(poly);

            var nanPoly = new LinePolyline(new[] { Vector3.zero, new Vector3(float.NaN, 0, 0), Vector3.right }, LineStyle.Default);
            system.AddPolyline(nanPoly);

            var records = system.GetPolylineRecords();
            Assert.AreEqual(14f, records[0].ArcLengths[2], 1e-4f); // (3+4) * 2
            Assert.IsFalse(float.IsNaN(records[1].ArcLengths[2]));
            Assert.AreEqual(1f, records[1].ArcLengths[2], 1e-4f); // bad point contributes 0, next segment measured from last valid point
            system.Dispose();
        }

        [Test]
        public void InvalidHandle_ReturnsFalse()
        {
            var system = new LineRenderSystem();
            Assert.IsFalse(system.UpdatePolyline(LineHandle.Invalid, null));
            Assert.IsFalse(system.RemovePolyline(LineHandle.Invalid));
            Assert.IsFalse(system.TryGetPolyline(LineHandle.Invalid, out _));
            system.Dispose();
        }

        [Test]
        public void Clear_ResetsState()
        {
            var system = new LineRenderSystem();
            system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default));
            system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.up }, LineStyle.Default));
            Assert.AreEqual(2, system.GetPolylineRecords().Count);
            system.Clear();
            Assert.AreEqual(0, system.GetPolylineRecords().Count);
            system.Dispose();
        }

        [Test]
        public void ClosedPolyline_ArcLengthWraps()
        {
            var system = new LineRenderSystem();
            var pts = new[] { Vector3.zero, new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) };
            var poly = new LinePolyline(pts, LineStyle.Default, LineSpace.World2D, true);
            system.AddPolyline(poly);
            var records = system.GetPolylineRecords();
            Assert.AreEqual(1, records.Count);
            Assert.AreEqual(4, records[0].ArcLengths.Length);
            Assert.AreEqual(3f, records[0].ArcLengths[3], 1e-4f);
            system.Dispose();
        }

        [Test]
        public void AddPolyline_CopiesPoints_CallerMutationDoesNotLeakIn()
        {
            var system = new LineRenderSystem();
            try
            {
                var points = new[] { Vector3.zero, Vector3.right };
                var handle = system.AddPolyline(new LinePolyline(points, LineStyle.Default));

                points[1] = Vector3.up;

                Assert.IsTrue(system.TryGetPolyline(handle, out var stored));
                Assert.AreEqual(Vector3.right, stored.Points[1]);
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void TryGetPolyline_ReturnsCopy_MutatingItDoesNotChangeStoredData()
        {
            var system = new LineRenderSystem();
            try
            {
                var handle = system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default));
                Assert.IsTrue(system.TryGetPolyline(handle, out var first));
                first.Points[1] = Vector3.up;
                Assert.IsTrue(system.TryGetPolyline(handle, out var second));
                Assert.AreEqual(Vector3.right, second.Points[1]);
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void Clear_ResetsRenderStats()
        {
            var system = new LineRenderSystem();
            try
            {
                system.PreferredStrategy = GeometryStrategy.VertexExpansion;
                system.EnsureBackend(Shader.Find(LineMaterialFactory.ShaderVertexExpansionUrp));
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default, LineSpace.World2D));
                system.Render(new LineRenderPassContext());
                Assert.Greater(system.Stats.BatchCount, 0);

                system.Clear();
                system.Render(new LineRenderPassContext());

                Assert.AreEqual(0, system.Stats.BatchCount);
                Assert.AreEqual(0, system.Stats.VertexCount);
                Assert.AreEqual(0, system.Stats.IndexCount);
                Assert.AreEqual(0, system.Stats.PolylineCount);
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void VertexExpansionBackend_RebuildProducesStats()
        {
            var system = new LineRenderSystem();
            system.PreferredStrategy = GeometryStrategy.VertexExpansion;
            var style = LineStyle.Default;
            style.widthMode = WidthMode.Pixel;
            style.width = 4f;
            system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right, Vector3.up }, style, LineSpace.World2D));
            var shader = Shader.Find("MUD/Lines/LineVertexExpansionURP");
            Assert.NotNull(shader);
            system.EnsureBackend(shader);
            system.RebuildIfDirty();
            Assert.Greater(system.Stats.PolylineCount, 0);
            Assert.Greater(system.Stats.VertexCount, 0);
            Assert.Greater(system.Stats.BatchCount, 0);
            system.Dispose();
        }

        [Test]
        public void XRayStyle_RebuildDoesNotCrash()
        {
            var system = new LineRenderSystem();
            system.PreferredStrategy = GeometryStrategy.VertexExpansion;
            var style = LineStyle.Default;
            style.depthMode = DepthMode.XRay;
            style.blendMode = LineBlendMode.PremultipliedAlpha;
            system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.forward * 2 }, style, LineSpace.World3D));
            var shader = Shader.Find("MUD/Lines/LineVertexExpansionURP");
            Assert.NotNull(shader);
            system.EnsureBackend(shader);
            system.RebuildIfDirty();
            Assert.AreEqual(1, system.Stats.PolylineCount);
            system.Dispose();
        }

        [Test]
        public void CpuMeshBackend_RebuildProducesStats()
        {
            var system = new LineRenderSystem();
            system.PreferredStrategy = GeometryStrategy.CpuMesh;
            var style = LineStyle.Default;
            style.widthMode = WidthMode.Pixel;
            style.width = 4f;
            system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right, Vector3.up }, style, LineSpace.World2D));
            var shader = Shader.Find("MUD/Lines/LineURP");
            Assert.NotNull(shader);
            system.EnsureBackend(shader);
            system.RebuildIfDirty();
            Assert.Greater(system.Stats.PolylineCount, 0);
            Assert.Greater(system.Stats.VertexCount, 0);
            Assert.Greater(system.Stats.BatchCount, 0);
            system.Dispose();
        }
    }
}
