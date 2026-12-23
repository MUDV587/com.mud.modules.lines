using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines.Tests
{
    /// <summary>
    /// Feature matrix across every backend: each feature renders something, and each parameter
    /// changes the result in the documented direction. Judged by pixel statistics, not by eye.
    /// </summary>
    public class BackendFeatureMatrixTests
    {
        private const int Size = 128;

        private static readonly GeometryStrategy[] Strategies =
        {
            GeometryStrategy.VertexExpansion,
            GeometryStrategy.CpuMesh,
            GeometryStrategy.Sdf2D,
            GeometryStrategy.ComputeExpansion,
        };

        private static LineStyle Style(float width = 20f, WidthMode widthMode = WidthMode.Pixel)
            => new LineStyle
            {
                color = Color.white,
                width = width,
                widthMode = widthMode,
                depthMode = DepthMode.Overlay,
                blendMode = LineBlendMode.Opaque,
            };

        // ---------------- feature availability ----------------

        [TestCaseSource(nameof(Strategies))]
        public void SolidLine_RendersExpectedWidth(GeometryStrategy strategy)
        {
            var tex = Render(strategy, new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f) }, Style(20f));
            try
            {
                Assert.Greater(Covered(tex), 0, "backend drew nothing");
                Bounds(tex, out int minX, out int maxX, out int minY, out int maxY);
                Assert.That(maxY - minY + 1, Is.InRange(17, 23), "20 px line thickness");
                Assert.That(maxX - minX + 1, Is.InRange(60, 72), "1 world unit = 64 px");
            }
            finally { Object.DestroyImmediate(tex); }
        }

        [TestCaseSource(nameof(Strategies))]
        public void DashedLine_HasDashesAndGaps(GeometryStrategy strategy)
        {
            var style = Style(10f);
            style.dashLength = 20f;
            style.gapLength = 20f;
            style.dashSpace = DashSpace.ScreenPixel;
            var tex = Render(strategy, new[] { new Vector3(-1f, 0f, 0f), new Vector3(1f, 0f, 0f) }, style);
            try
            {
                int y = Size / 2;
                Assert.Greater(tex.GetPixel(10, y).r, 0.5f, "dash centre at 10 px must be painted");
                Assert.Less(tex.GetPixel(30, y).r, 0.1f, "gap centre at 30 px must be empty");
                Assert.Less(tex.GetPixel(70, y).r, 0.1f, "gap centre at 70 px must be empty");
                int empty = 0;
                for (int x = 0; x < Size; x++) if (tex.GetPixel(x, y).r < 0.1f) empty++;
                Assert.That(empty, Is.InRange(40, 80), "dash 20 / gap 20 leaves about half the row empty");
            }
            finally { Object.DestroyImmediate(tex); }
        }

        [TestCaseSource(nameof(Strategies))]
        public void Caps_ButtSquareRound_ExtendAsDocumented(GeometryStrategy strategy)
        {
            // Endpoints at x = 32 and 96, half width 10 px.
            var texButt = Render(strategy, new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f) }, StyleWithCap(LineCapMode.Butt));
            var texSquare = Render(strategy, new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f) }, StyleWithCap(LineCapMode.Square));
            var texRound = Render(strategy, new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f) }, StyleWithCap(LineCapMode.Round));
            try
            {
                Bounds(texButt, out _, out int buttMaxX, out _, out _);
                Bounds(texSquare, out _, out int squareMaxX, out _, out _);
                Bounds(texRound, out _, out int roundMaxX, out _, out _);
                Assert.LessOrEqual(buttMaxX, 98, "butt cap stops at the endpoint");
                Assert.GreaterOrEqual(squareMaxX, 102, "square cap extends half a width");
                Assert.GreaterOrEqual(roundMaxX, 102, "round cap extends half a width");

                int aButt = Covered(texButt), aSquare = Covered(texSquare), aRound = Covered(texRound);
                Assert.Greater(aSquare, aRound, "square corner box covers more than the round end");
                Assert.Greater(aRound, aButt, "round end covers more than the flat cut");
            }
            finally
            {
                Object.DestroyImmediate(texButt); Object.DestroyImmediate(texSquare); Object.DestroyImmediate(texRound);
            }
        }

        [TestCaseSource(nameof(Strategies))]
        public void Joins_MiterBevelRound_AllRender(GeometryStrategy strategy)
        {
            var pts = new[] { new Vector3(-0.6f, 0.2f, 0f), new Vector3(0f, 0.6f, 0f), new Vector3(0.6f, 0.2f, 0f) };
            var miterTex = Render(strategy, pts, StyleWithJoin(LineJoinMode.Miter, miterLimit: 10f));
            var bevelTex = Render(strategy, pts, StyleWithJoin(LineJoinMode.Bevel, miterLimit: 10f));
            var roundTex = Render(strategy, pts, StyleWithJoin(LineJoinMode.Round, miterLimit: 10f));
            try
            {
                int aMiter = Covered(miterTex), aBevel = Covered(bevelTex), aRound = Covered(roundTex);
                Assert.Greater(aBevel, 0);
                Assert.Greater(aRound, 0);
                Assert.GreaterOrEqual(aMiter, aBevel, "miter fills at least the bevel area");
                Assert.GreaterOrEqual(aMiter, aRound, "miter fills at least the round area");
            }
            finally
            {
                Object.DestroyImmediate(miterTex); Object.DestroyImmediate(bevelTex); Object.DestroyImmediate(roundTex);
            }
        }

        [TestCaseSource(nameof(Strategies))]
        public void BevelJoin_ChordSpansHalfWidth(GeometryStrategy strategy)
        {
            if (strategy == GeometryStrategy.Sdf2D) Assert.Ignore("SDF approximates joins as round.");
            // V corner: c ~ 0.555, sn ~ 0.832, half width 8 px -> chord span ~ 13.3 px.
            // Sizing the join quad from hw*c*sn cut it to ~7.4 px (holes at the chord ends).
            var pts = new[] { new Vector3(-0.6f, 0.2f, 0f), new Vector3(0f, 0.6f, 0f), new Vector3(0.6f, 0.2f, 0f) };
            foreach (var widthMode in new[] { WidthMode.Pixel, WidthMode.World })
            {
                var style = StyleWithJoin(LineJoinMode.Bevel, miterLimit: 10f);
                if (widthMode == WidthMode.World) { style.widthMode = WidthMode.World; style.width = 0.25f; } // 8 px at 64 px/world
                var tex = Render(strategy, pts, style);
                try
                {
                    Bounds(tex, out _, out _, out _, out int maxY);
                    int y = Mathf.Max(0, maxY - 1);
                    int minX = Size, maxX = -1;
                    for (int x = 0; x < Size; x++)
                        if (tex.GetPixel(x, y).r > 0.5f) { if (x < minX) minX = x; if (x > maxX) maxX = x; }
                    int span = maxX - minX + 1;
                    // Lower bound: the chord ends must be inside. Upper bound: a wrong pixel half
                    // width (e.g. measured from the segment start) blows the join up.
                    Assert.That(span, Is.InRange(11, 20), widthMode + " bevel chord span");
                }
                finally { Object.DestroyImmediate(tex); }
            }
        }

        [TestCaseSource(nameof(Strategies))]
        public void MiterJoin_TipIsSolid(GeometryStrategy strategy)
        {
            if (strategy != GeometryStrategy.VertexExpansion && strategy != GeometryStrategy.ComputeExpansion)
                Assert.Ignore("Only the shared screen-space expansion is under test here.");
            // The two body halves each end with a 0.5-coverage AA edge at the miter point;
            // without a join fill the tip shows a 1 px seam.
            var pts = new[] { new Vector3(-0.6f, 0.2f, 0f), new Vector3(0f, 0.6f, 0f), new Vector3(0.6f, 0.2f, 0f) };
            var tex = Render(strategy, pts, StyleWithJoin(LineJoinMode.Miter, miterLimit: 10f));
            try
            {
                Bounds(tex, out _, out _, out _, out int maxY);
                Assert.Greater(tex.GetPixel(Size / 2, maxY - 2).r, 0.9f, "miter tip must be solid");
            }
            finally { Object.DestroyImmediate(tex); }
        }

        [TestCaseSource(nameof(Strategies))]
        public void ClosedLoop_HasNoSeamGap(GeometryStrategy strategy)
        {
            var square = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f),
            };
            var tex = Render(strategy, square, Style(8f), closed: true);
            try
            {
                // Seam, corners and edge midpoints must all be covered.
                var probes = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f), new Vector3(0f, -0.5f, 0f), new Vector3(0.5f, -0.5f, 0f),
                    new Vector3(0.5f, 0f, 0f), new Vector3(0.5f, 0.5f, 0f), new Vector3(0f, 0.5f, 0f),
                    new Vector3(-0.5f, 0.5f, 0f), new Vector3(-0.5f, 0f, 0f),
                };
                foreach (var w in probes)
                {
                    int px = Mathf.RoundToInt((w.x + 1f) * (Size / 2f));
                    int py = Mathf.RoundToInt((w.y + 1f) * (Size / 2f));
                    Assert.Greater(tex.GetPixel(px, py).r, 0.3f, $"closed loop has a hole at {w}");
                }
            }
            finally { Object.DestroyImmediate(tex); }
        }

        [TestCaseSource(nameof(Strategies))]
        public void LocalSpace_MatchesBakedWorld(GeometryStrategy strategy)
        {
            var local = new[]
            {
                new Vector3(-0.3f, -0.2f, 0f), new Vector3(0f, 0.3f, 0f), new Vector3(0.3f, -0.2f, 0f),
            };
            var m = Matrix4x4.TRS(new Vector3(0.1f, 0.05f, 0f), Quaternion.Euler(0f, 0f, 25f), new Vector3(1.4f, 1.4f, 1f));
            var baked = new Vector3[local.Length];
            for (int i = 0; i < local.Length; i++) baked[i] = m.MultiplyPoint3x4(local[i]);

            var viaLocal = Render(strategy, local, Style(0.2f, WidthMode.World), space: LineSpace.Local3D, localToWorld: m);
            var viaWorld = Render(strategy, baked, Style(0.2f, WidthMode.World));
            try
            {
                AssertSimilar(viaWorld, viaLocal, 0.03f, "Local3D must equal the baked world points");
            }
            finally
            {
                Object.DestroyImmediate(viaLocal); Object.DestroyImmediate(viaWorld);
            }
        }

        // ---------------- parameter responses ----------------

        [TestCaseSource(nameof(Strategies))]
        public void WidthParameter_ChangesStrokeWidth(GeometryStrategy strategy)
        {
            var thin = Render(strategy, new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f) }, Style(4f));
            var thick = Render(strategy, new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f) }, Style(12f));
            try
            {
                Bounds(thin, out _, out _, out int thinMinY, out int thinMaxY);
                Bounds(thick, out _, out _, out int thickMinY, out int thickMaxY);
                Assert.That(thinMaxY - thinMinY + 1, Is.InRange(2, 6));
                Assert.That(thickMaxY - thickMinY + 1, Is.InRange(10, 14));
            }
            finally
            {
                Object.DestroyImmediate(thin); Object.DestroyImmediate(thick);
            }
        }

        [TestCaseSource(nameof(Strategies))]
        public void GapParameter_ReducesFill(GeometryStrategy strategy)
        {
            var closeGap = Style(8f);
            closeGap.dashLength = 20f; closeGap.gapLength = 8f; closeGap.dashSpace = DashSpace.ScreenPixel;
            var wideGap = closeGap; wideGap.gapLength = 24f;
            var pts = new[] { new Vector3(-1f, 0f, 0f), new Vector3(1f, 0f, 0f) };
            var closeTex = Render(strategy, pts, closeGap);
            var wideTex = Render(strategy, pts, wideGap);
            try
            {
                float closeFill = Covered(closeTex) / (float)(Size * Size);
                float wideFill = Covered(wideTex) / (float)(Size * Size);
                Assert.Greater(closeFill, wideFill + 0.01f, "a wider gap must reduce the painted area");
            }
            finally
            {
                Object.DestroyImmediate(closeTex); Object.DestroyImmediate(wideTex);
            }
        }

        [TestCaseSource(nameof(Strategies))]
        public void MiterLimit_ClampsTheSpike(GeometryStrategy strategy)
        {
            var pts = new[] { new Vector3(-0.6f, 0.2f, 0f), new Vector3(0f, 0.6f, 0f), new Vector3(0.6f, 0.2f, 0f) };
            var clamped = Render(strategy, pts, StyleWithJoin(LineJoinMode.Miter, miterLimit: 1f));
            var full = Render(strategy, pts, StyleWithJoin(LineJoinMode.Miter, miterLimit: 10f));
            try
            {
                Assert.Greater(Covered(full), Covered(clamped), "raising the miter limit must extend the spike");
            }
            finally
            {
                Object.DestroyImmediate(clamped); Object.DestroyImmediate(full);
            }
        }

        [TestCaseSource(nameof(Strategies))]
        public void PixelWidth_StaysConstantWithDepth(GeometryStrategy strategy)
        {
            // Two horizontal lines at different depths, both 10 px wide.
            var style = Style(10f);
            var tex = RenderPolylines(strategy, new[]
            {
                new[] { new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f) },
                new[] { new Vector3(-0.5f, -0.5f, 2f), new Vector3(0.5f, -0.5f, 2f) },
            }, style, perspective: true, space: LineSpace.World3D);
            try
            {
                var runs = ColumnRuns(tex, Size / 2);
                Assert.AreEqual(2, runs.Count, "both lines must be visible");
                Assert.That(runs[0], Is.InRange(8, 12), "near line keeps its pixel width");
                Assert.That(runs[1], Is.InRange(8, 12), "far line keeps its pixel width");
            }
            finally { Object.DestroyImmediate(tex); }
        }

        [TestCaseSource(nameof(Strategies))]
        public void WorldWidth_ShrinksWithDepth(GeometryStrategy strategy)
        {
            var tex = RenderPolylines(strategy, new[]
            {
                new[] { new Vector3(-0.5f, 0.5f, 0f), new Vector3(0.5f, 0.5f, 0f) },
                new[] { new Vector3(-0.5f, -0.5f, 2f), new Vector3(0.5f, -0.5f, 2f) },
            }, Style(0.4f, WidthMode.World), perspective: true, space: LineSpace.World3D);
            try
            {
                var runs = ColumnRuns(tex, Size / 2);
                Assert.AreEqual(2, runs.Count, "both lines must be visible");
                Assert.Greater(runs[1], runs[0] + 1, "near line (runs[1]) must be wider in world units: " + string.Join(",", runs));
            }
            finally { Object.DestroyImmediate(tex); }
        }

        // ---------------- cross-backend parity ----------------

        [TestCaseSource(nameof(Strategies))]
        public void SolidLine_MatchesVertexExpansion(GeometryStrategy strategy)
        {
            if (strategy == GeometryStrategy.VertexExpansion) Assert.Ignore("reference backend");
            var pts = new[] { new Vector3(-0.7f, -0.2f, 0f), new Vector3(0f, 0.4f, 0f), new Vector3(0.7f, -0.2f, 0f) };
            var reference = Render(GeometryStrategy.VertexExpansion, pts, Style(12f));
            var actual = Render(strategy, pts, Style(12f));
            try
            {
                AssertSimilar(reference, actual, 0.02f, strategy + " differs from VertexExpansion");
            }
            finally
            {
                Object.DestroyImmediate(reference); Object.DestroyImmediate(actual);
            }
        }

        [TestCaseSource(nameof(Strategies))]
        public void DashedLine_FillMatchesVertexExpansion(GeometryStrategy strategy)
        {
            if (strategy == GeometryStrategy.VertexExpansion) Assert.Ignore("reference backend");
            var style = Style(8f);
            style.dashLength = 20f; style.gapLength = 20f; style.dashSpace = DashSpace.ScreenPixel;
            var pts = new[] { new Vector3(-1f, 0f, 0f), new Vector3(1f, 0f, 0f) };
            var reference = Render(GeometryStrategy.VertexExpansion, pts, style);
            var actual = Render(strategy, pts, style);
            try
            {
                float r = Covered(reference) / (float)(Size * Size);
                float a = Covered(actual) / (float)(Size * Size);
                Assert.That(Mathf.Abs(a - r), Is.LessThan(0.05f), $"dashed fill {a:F3} vs reference {r:F3}");
            }
            finally
            {
                Object.DestroyImmediate(reference); Object.DestroyImmediate(actual);
            }
        }

        [TestCaseSource(nameof(Strategies))]
        public void CoverageArea_MatchesVertexExpansion(GeometryStrategy strategy)
        {
            if (strategy == GeometryStrategy.VertexExpansion) Assert.Ignore("reference backend");
            // Stroke weight: the summed coverage must match the reference. An AA ramp that ends
            // at the geometric edge instead of centering on it loses ~0.5 px of width per side.
            var pts = new[] { new Vector3(-0.7f, -0.2f, 0f), new Vector3(0f, 0.4f, 0f), new Vector3(0.7f, -0.2f, 0f) };
            var reference = Render(GeometryStrategy.VertexExpansion, pts, Style(12f));
            var actual = Render(strategy, pts, Style(12f));
            try
            {
                float r = CoverageSum(reference), a = CoverageSum(actual);
                Assert.That(Mathf.Abs(a - r) / Mathf.Max(r, 1f), Is.LessThan(0.05f), $"coverage area {a:F0} vs reference {r:F0}");
            }
            finally
            {
                Object.DestroyImmediate(reference); Object.DestroyImmediate(actual);
            }
        }

        // ---------------- backend resource lifetime ----------------

        [Test]
        public void Compute_KeepsRenderingAfterStyleTableGrows()
        {
            // The GPU style table re-creates its buffer when it grows. Cached materials must be
            // rebound to the new buffer, or every later draw reads the disposed one and vanishes.
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsIndirectArgumentsBuffer)
                Assert.Ignore("Compute/indirect unsupported on this platform.");

            var camGO = new GameObject("StyleGrowthCam");
            RenderTexture rt = null;
            CommandBuffer cmd = null;
            var system = new LineRenderSystem();
            var prevActive = RenderTexture.active;
            try
            {
                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = new Vector3(0f, 0f, -5f);
                cam.transform.rotation = Quaternion.identity;
                cam.orthographic = true;
                cam.orthographicSize = 1f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.aspect = 1f;
                cam.pixelRect = new Rect(0, 0, Size, Size);

                system.PreferredStrategy = GeometryStrategy.ComputeExpansion;
                system.EnsureBackend();
                if (system.Backend == null || system.Backend.Strategy != GeometryStrategy.ComputeExpansion)
                    Assert.Ignore("Compute backend unavailable.");

                rt = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                cmd = new CommandBuffer { name = "StyleGrowth" };

                int DrawAndCount()
                {
                    cmd.Clear();
                    cmd.SetRenderTarget(rt);
                    cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
                    cmd.ClearRenderTarget(true, true, Color.black, 1f);
                    system.Render(cmd, cam);
                    Graphics.ExecuteCommandBuffer(cmd);

                    RenderTexture.active = rt;
                    var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false, false);
                    tex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false);
                    tex.Apply(false, false);
                    int n = 0;
                    for (int y = 0; y < Size; y++)
                        for (int x = 0; x < Size; x++)
                        {
                            var c = tex.GetPixel(x, y);
                            if (c.r > 0.1f || c.g > 0.1f || c.b > 0.1f) n++; // any non-black pixel
                        }
                    Object.DestroyImmediate(tex);
                    return n;
                }

                var style = Style(12f);
                var simple = new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f) };
                system.Clear();
                system.AddPolyline(new LinePolyline(simple, style, LineSpace.World2D));
                int baseline = DrawAndCount();
                Assert.Greater(baseline, 0, "baseline line must render");

                // Unique colors (the batch key ignores color) grow the style table to a new buffer.
                system.Clear();
                for (int i = 0; i < 600; i++)
                {
                    var s = style;
                    s.color = Color.HSVToRGB(i / 600f, 0.8f, 0.8f);
                    system.AddPolyline(new LinePolyline(simple, s, LineSpace.World2D));
                }
                Assert.Greater(DrawAndCount(), 0, "many-style batch must render");

                system.Clear();
                system.AddPolyline(new LinePolyline(simple, style, LineSpace.World2D));
                int after = DrawAndCount();
                Assert.GreaterOrEqual(after, baseline / 2, "Compute must keep rendering after the style table buffer was re-created");
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (cmd != null) cmd.Dispose();
                if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
                system.Dispose();
                Object.DestroyImmediate(camGO);
            }
        }

        // ---------------- helpers ----------------

        private static LineStyle StyleWithCap(LineCapMode cap)
        {
            var s = Style(20f);
            s.capMode = cap;
            return s;
        }

        private static LineStyle StyleWithJoin(LineJoinMode join, float miterLimit)
        {
            var s = Style(16f);
            s.joinMode = join;
            s.miterLimit = miterLimit;
            return s;
        }

        private static Texture2D Render(GeometryStrategy strategy, Vector3[] pts, LineStyle style,
            bool closed = false, LineSpace space = LineSpace.World2D, Matrix4x4 localToWorld = default,
            bool perspective = false)
            => RenderPolylines(strategy, new[] { pts }, style, closed, space, localToWorld, perspective);

        private static Texture2D RenderPolylines(GeometryStrategy strategy, Vector3[][] polylines, LineStyle style,
            bool closed = false, LineSpace space = LineSpace.World2D, Matrix4x4 localToWorld = default,
            bool perspective = false)
        {
            var camGO = new GameObject("MatrixCam");
            var system = new LineRenderSystem();
            RenderTexture rt = null;
            CommandBuffer cmd = null;
            var prevActive = RenderTexture.active;
            try
            {
                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = new Vector3(0f, 0f, -5f);
                cam.transform.rotation = Quaternion.identity;
                cam.orthographic = !perspective;
                cam.orthographicSize = 1f;
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.aspect = 1f;
                cam.pixelRect = new Rect(0, 0, Size, Size);

                system.PreferredStrategy = strategy;
                system.EnsureBackend();
                for (int i = 0; i < polylines.Length; i++)
                {
                    var poly = new LinePolyline(polylines[i], style, space, closed);
                    if (space == LineSpace.Local3D) poly.LocalToWorld = localToWorld;
                    system.AddPolyline(poly);
                }
                system.EnsureBackend(); // content may redirect the strategy (SDF + 3D pixel width)

                rt = RenderTexture.GetTemporary(Size, Size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                cmd = new CommandBuffer { name = "BackendFeatureMatrix" };
                cmd.SetRenderTarget(rt);
                cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
                cmd.ClearRenderTarget(true, true, Color.black, 1f);
                system.Render(cmd, cam);
                Graphics.ExecuteCommandBuffer(cmd);

                // A requested backend may redirect (e.g. SDF for 3D pixel width) or fall back.
                if (system.Backend == null || system.Backend.Strategy != strategy)
                    Assert.Ignore(strategy + " resolves to " + system.Backend?.Strategy + " on this platform.");

                RenderTexture.active = rt;
                var tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true);
                tex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false);
                tex.Apply(false, false);
                return tex;
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (cmd != null) cmd.Dispose();
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                system.Dispose();
                Object.DestroyImmediate(camGO);
            }
        }

        private static int Covered(Texture2D tex, float threshold = 0.5f)
        {
            int n = 0;
            for (int y = 0; y < tex.height; y++)
                for (int x = 0; x < tex.width; x++)
                    if (tex.GetPixel(x, y).r > threshold) n++;
            return n;
        }

        private static float CoverageSum(Texture2D tex)
        {
            float sum = 0f;
            for (int y = 0; y < tex.height; y++)
                for (int x = 0; x < tex.width; x++)
                    sum += tex.GetPixel(x, y).r;
            return sum;
        }

        private static void Bounds(Texture2D tex, out int minX, out int maxX, out int minY, out int maxY, float threshold = 0.5f)
        {
            minX = tex.width; maxX = -1; minY = tex.height; maxY = -1;
            for (int y = 0; y < tex.height; y++)
                for (int x = 0; x < tex.width; x++)
                    if (tex.GetPixel(x, y).r > threshold)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
        }

        // Lengths of the covered vertical runs on one column, top to bottom.
        private static System.Collections.Generic.List<int> ColumnRuns(Texture2D tex, int x, float threshold = 0.5f)
        {
            var runs = new System.Collections.Generic.List<int>();
            int run = 0;
            for (int y = 0; y < tex.height; y++)
            {
                if (tex.GetPixel(x, y).r > threshold) run++;
                else if (run > 0) { runs.Add(run); run = 0; }
            }
            if (run > 0) runs.Add(run);
            return runs;
        }

        // Coverage-shape parity: every pixel covered by one image must be covered within
        // 1 px by the other. Tolerates AA and tessellation differences, catches real shape bugs.
        private static void AssertSimilar(Texture2D expected, Texture2D actual, float maxMismatch, string message)
        {
            bool Covered(Texture2D t, int x, int y)
                => x >= 0 && y >= 0 && x < t.width && y < t.height && t.GetPixel(x, y).r > 0.5f;
            bool Near(Texture2D t, int x, int y)
            {
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (Covered(t, x + dx, y + dy)) return true;
                return false;
            }

            int bad = 0, coveredUnion = 0;
            for (int y = 0; y < expected.height; y++)
                for (int x = 0; x < expected.width; x++)
                {
                    bool e = Covered(expected, x, y);
                    bool a = Covered(actual, x, y);
                    if (e || a) coveredUnion++;
                    if (e == a) continue;
                    if ((e && !Near(actual, x, y)) || (a && !Near(expected, x, y))) bad++;
                }
            float rate = coveredUnion > 0 ? bad / (float)coveredUnion : 0f;
            if (bad > 0)
            {
                var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "opencode");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, "parity_expected.png"), expected.EncodeToPNG());
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, "parity_actual.png"), actual.EncodeToPNG());
            }
            Assert.LessOrEqual(rate, maxMismatch, $"{message}: {bad}/{coveredUnion} = {rate:P1}");
        }
    }
}
