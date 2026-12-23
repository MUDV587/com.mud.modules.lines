using NUnit.Framework;
using UnityEngine;
using System.Text;
using System.IO;

namespace MUD.Modules.Lines.Tests.Editor
{
    public class LineBenchmarkTests
    {
        [Test]
        public void Benchmark_Rebuild_SmokeReport()
        {
            var sys = new LineRenderSystem();
            try
            {
                int[] counts = { 1000, 10000, 100000 };
                var sb = new StringBuilder();
                sb.AppendLine("# MUD.Modules.Lines Benchmark Report");
                sb.AppendLine();
                sb.AppendLine($"- Date: {System.DateTime.Now:yyyy-MM-dd HH:mm:ss}");
                sb.AppendLine($"- Unity: {Application.unityVersion}");
                sb.AppendLine($"- Platform: {Application.platform}");
                sb.AppendLine("- Mode: EditMode rebuild smoke (CPU-side backend rebuild, no GPU frame timing)");
                sb.AppendLine();
                sb.AppendLine("| Backend | Lines | Segments | Verts | Indices | Batches | Rebuild ms |");
                sb.AppendLine("|---|---:|---:|---:|---:|---:|---:|");

                var strategies = new[] { GeometryStrategy.CpuMesh, GeometryStrategy.VertexExpansion, GeometryStrategy.Sdf2D };
                foreach (var strategy in strategies)
                {
                    foreach (int count in counts)
                    {
                        sys.Clear();
                        for (int i = 0; i < count; i++)
                        {
                            float t = i / (float)count;
                            float y = -100f + 200f * t;
                            var style = LineStyle.Default;
                            style.width = 2f;
                            style.widthMode = WidthMode.Pixel;
                            style.depthMode = DepthMode.Overlay;
                            style.color = Color.Lerp(Color.cyan, Color.red, t);
                            sys.AddPolyline(new LinePolyline(new[] { new Vector3(-50f, y, 0), new Vector3(50f, y, 0) }, style, LineSpace.World2D));
                        }

                        sys.PreferredStrategy = strategy;
                        sys.EnsureBackend(null);
                        sys.RebuildIfDirty();
                        var s = sys.Stats;
                        sb.AppendLine($"| {strategy} | {count} | {s.SegmentCount} | {s.VertexCount} | {s.IndexCount} | {s.BatchCount} | {s.LastRebuildMs:F3} |");
                    }
                }

                sb.AppendLine();
                sb.AppendLine("## Notes");
                sb.AppendLine();
                sb.AppendLine("- This is a CPU-side rebuild smoke benchmark in EditMode; it does not measure GPU/RenderThread.");
                sb.AppendLine("- GS/Compute excluded from EditMode smoke unless explicitly supported in environment; validate on target platforms.");
                sb.AppendLine("- For formal validation, run on target platforms with Unity Profiler/FrameTiming and 1k/10k/100k workloads per backend.");
                sb.AppendLine("- Lifecycle audit: verify no leaked Mesh/Material/ComputeBuffer/GraphicsBuffer on Clear/Dispose/domain reload.");

                var outPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../Packages/com.mud.modules.lines/BenchmarkReport.md"));
                File.WriteAllText(outPath, sb.ToString());
                Assert.Pass($"Benchmark report written: {outPath}");
            }
            finally
            {
                sys.Dispose();
            }
        }
    }
}
