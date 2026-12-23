using NUnit.Framework;
using UnityEngine;

namespace MUD.Modules.Lines.Tests.Editor
{
    public class LineBackendSelectionTests
    {
        [Test]
        public void PreferredStrategy_Change_SwitchesBackend()
        {
            var system = new LineRenderSystem();
            try
            {
                system.PreferredStrategy = GeometryStrategy.VertexExpansion;
                system.EnsureBackend();
                var first = system.Backend;

                system.PreferredStrategy = GeometryStrategy.CpuMesh;
                system.EnsureBackend();

                Assert.AreEqual(GeometryStrategy.CpuMesh, system.Backend.Strategy);
                Assert.AreNotSame(first, system.Backend);
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void LineStyle_EqualValues_HaveEqualHash()
        {
            var a = LineStyle.Default;
            var b = LineStyle.Default;
            Assert.IsTrue(a.Equals(b));
            Assert.AreEqual(a.GetHashCode(), b.GetHashCode());
        }

        [Test]
        public void BatchKey_SortsByRenderQueue()
        {
            var low = new LineBatchKey(LineBlendMode.PremultipliedAlpha, DepthMode.Overlay, 0, false, Color.white, Color.white);
            var high = new LineBatchKey(LineBlendMode.PremultipliedAlpha, DepthMode.Overlay, 10, false, Color.white, Color.white);
            Assert.Less(low.CompareTo(high), 0);
            Assert.Greater(high.CompareTo(low), 0);
        }

        [Test]
        public void StyleTable_EnsureUploaded_ReportsBytesOnce()
        {
            var table = new LineStyleTable();
            try
            {
                table.AddOrGet(LineStyle.Default);
                int first = table.EnsureUploaded();
                if (table.Buffer == null) Assert.Ignore("Structured buffers unsupported on this platform.");
                Assert.AreEqual(GpuLineStyle.Stride, first);
                Assert.AreEqual(0, table.EnsureUploaded(), "No change => no upload.");
            }
            finally
            {
                table.Dispose();
            }
        }
    }
}
