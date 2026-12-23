using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace MUD.Modules.Lines.Tests
{
    public class LineLeakAuditTests
    {
        [Test]
        public void RebuildAndDisposeCycles_DoNotThrow()
        {
            var system = new LineRenderSystem();
            try
            {
                for (int cycle = 0; cycle < 20; cycle++)
                {
                    for (int i = 0; i < 50; i++)
                    {
                        var pts = new[] { new Vector3(i, 0, 0), new Vector3(i, 1, 0), new Vector3(i + 1, 1, 0) };
                        system.AddPolyline(new LinePolyline(pts, LineStyle.Default, LineSpace.World2D));
                    }
                    system.RebuildIfDirty();
                    system.Clear();
                    system.RebuildIfDirty();
                }
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void BackendDispose_ReleasesPooledResources()
        {
            var system = new LineRenderSystem();
            var backend = new CpuMeshLineBackend();
            try
            {
                var shader = Shader.Find(LineMaterialFactory.ShaderLineUrp);
                Assert.NotNull(shader);
                backend.Initialize(new LineBackendContext { LineShader = shader });
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default, LineSpace.World2D));
                backend.Rebuild(system); // creates meshes + materials
                var batches = (System.Collections.IList)typeof(CpuMeshLineBackend)
                    .GetField("_batches", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(backend);
                var material = (Material)batches[0].GetType()
                    .GetField("Material", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(batches[0]);
                Assert.NotNull(material);
                backend.Rebuild(system); // returns meshes to the pending generation
                backend.Rebuild(system); // releases the oldest generation
                backend.Dispose();

                Assert.IsTrue(material == null, "Dispose must destroy cached materials.");
                var pool = typeof(CpuMeshLineBackend)
                    .GetField("_resources", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(backend);
                foreach (var field in pool.GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    var list = field.GetValue(pool) as System.Collections.IList;
                    if (list != null) Assert.AreEqual(0, list.Count, field.Name + " must be empty after Dispose.");
                }
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void StyleTable_UploadAfterClear_Works()
        {
            var table = new LineStyleTable();
            try
            {
                table.AddOrGet(LineStyle.Default);
                table.EnsureUploaded();
                Assert.IsNotNull(table.Buffer);
                table.Clear();
                table.EnsureUploaded(); // should not throw; buffer released when empty
                Assert.IsNull(table.Buffer);
            }
            finally
            {
                table.Dispose();
            }
        }

        [Test]
        public void BackendParity_RebuildSmoke_DoesNotThrow()
        {
            var system = new LineRenderSystem();
            try
            {
                var style = LineStyle.Default;
                style.width = 2f;
                system.AddPolyline(new LinePolyline(new[] { new Vector3(0,0,0), new Vector3(1,0,0), new Vector3(1,1,0) }, style, LineSpace.World2D, false, 1));
                system.AddPolyline(new LinePolyline(new[] { new Vector3(0,0,1), new Vector3(0,1,1), new Vector3(1,1,1), new Vector3(0,0,1) }, style, LineSpace.World3D, true, 2));
                system.RebuildIfDirty();

                RebuildBackend(new CpuMeshLineBackend(), system);
                RebuildBackend(new VertexExpansionLineBackend(), system);
                RebuildBackend(new SdfLineBackend(), system);
                TryRebuildBackend(new ComputeLineBackend(), system);
            }
            finally { system.Dispose(); }
        }

        private static void RebuildBackend(ILineRenderBackend backend, LineRenderSystem system)
        {
            var ctx = new LineBackendContext();
            backend.Initialize(in ctx);
            backend.Rebuild(system);
            backend.Dispose();
        }

        private static void TryRebuildBackend(ILineRenderBackend backend, LineRenderSystem system)
        {
            try { RebuildBackend(backend, system); }
            catch (System.NotSupportedException) { backend.Dispose(); }
            catch (System.InvalidOperationException) { backend.Dispose(); }
        }

        [Test]
        public void BackendParity_StyleMatrix_NoThrow()
        {
            var system = new LineRenderSystem();
            try
            {
                var baseStyle = LineStyle.Default;
                baseStyle.width = 3f;
                var dashed = baseStyle; dashed.dashLength = 2f; dashed.gapLength = 1f; dashed.dashOffset = 0.5f;
                var xray = baseStyle; xray.depthMode = DepthMode.XRay; xray.xrayOccludedColor = Color.red; xray.xrayVisibleColor = Color.green;
                var additive = baseStyle; additive.blendMode = LineBlendMode.Additive;
                system.AddPolyline(new LinePolyline(new[] { new Vector3(0,0,0), new Vector3(1,0,0), new Vector3(2,1,0) }, baseStyle, LineSpace.World2D, false, 1));
                system.AddPolyline(new LinePolyline(new[] { new Vector3(0,0,0), new Vector3(0,1,0), new Vector3(1,1,0), new Vector3(0,0,0) }, dashed, LineSpace.World3D, true, 2));
                system.AddPolyline(new LinePolyline(new[] { new Vector3(0,0,0), new Vector3(1,1,1) }, xray, LineSpace.World3D, false, 3));
                system.AddPolyline(new LinePolyline(new[] { new Vector3(0,0,0), new Vector3(1,0,0) }, additive, LineSpace.World2D, false, 4));
                system.RebuildIfDirty();

                AssertBackendStats(new CpuMeshLineBackend(), system);
                AssertBackendStats(new VertexExpansionLineBackend(), system);
                AssertBackendStats(new SdfLineBackend(), system);
                TryAssertBackendStats(new ComputeLineBackend(), system);
            }
            finally { system.Dispose(); }
        }

        private static void AssertBackendStats(ILineRenderBackend backend, LineRenderSystem system)
        {
            var ctx = new LineBackendContext();
            backend.Initialize(in ctx);
            backend.Rebuild(system);
            Assert.Greater(system.Stats.VertexCount, 0, backend.Name + " vertices");
            Assert.Greater(system.Stats.BatchCount, 0, backend.Name + " batches");
            backend.Dispose();
        }

        private static void TryAssertBackendStats(ILineRenderBackend backend, LineRenderSystem system)
        {
            try { AssertBackendStats(backend, system); }
            catch (System.NotSupportedException) { backend.Dispose(); }
            catch (System.InvalidOperationException) { backend.Dispose(); }
        }

        [Test]
        public void BackendParity_BatchGrouping_ByState()
        {
            var system = new LineRenderSystem();
            try
            {
                var s1 = LineStyle.Default; s1.blendMode = LineBlendMode.PremultipliedAlpha; s1.depthMode = DepthMode.Overlay;
                var s2 = LineStyle.Default; s2.blendMode = LineBlendMode.Additive; s2.depthMode = DepthMode.Overlay;
                var s3 = LineStyle.Default; s3.blendMode = LineBlendMode.PremultipliedAlpha; s3.depthMode = DepthMode.DepthTest;
                var s4 = LineStyle.Default; s4.blendMode = LineBlendMode.PremultipliedAlpha; s4.depthMode = DepthMode.XRay; s4.xrayOccludedColor = Color.red; s4.xrayVisibleColor = Color.green;
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, s1, LineSpace.World2D));
                system.AddPolyline(new LinePolyline(new[] { Vector3.up, Vector3.one }, s2, LineSpace.World2D));
                system.AddPolyline(new LinePolyline(new[] { Vector3.forward, Vector3.one }, s3, LineSpace.World3D));
                system.AddPolyline(new LinePolyline(new[] { Vector3.back, Vector3.one }, s4, LineSpace.World3D));
                system.RebuildIfDirty();

                AssertBatchGrouping(new CpuMeshLineBackend(), system, 4);
                AssertBatchGrouping(new VertexExpansionLineBackend(), system, 4);
                AssertBatchGrouping(new SdfLineBackend(), system, 4);
                TryAssertBatchGrouping(new ComputeLineBackend(), system, 4);
            }
            finally { system.Dispose(); }
        }

        private static void AssertBatchGrouping(ILineRenderBackend backend, LineRenderSystem system, int minBatches)
        {
            var ctx = new LineBackendContext();
            backend.Initialize(in ctx);
            backend.Rebuild(system);
            Assert.GreaterOrEqual(system.Stats.BatchCount, minBatches, backend.Name + " batch grouping");
            backend.Dispose();
        }

        private static void TryAssertBatchGrouping(ILineRenderBackend backend, LineRenderSystem system, int minBatches)
        {
            try { AssertBatchGrouping(backend, system, minBatches); }
            catch (System.NotSupportedException) { backend.Dispose(); }
            catch (System.InvalidOperationException) { backend.Dispose(); }
        }
    }
}