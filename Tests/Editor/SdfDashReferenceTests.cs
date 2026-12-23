using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines.Tests
{
    /// <summary>
    /// Per-pixel reference for the SDF dash coverage: compares the rendered stroke with the
    /// ideal (constant screen width, dash phase from the projected arc).
    /// </summary>
    public class SdfDashReferenceTests
    {
        [Test]
        public void DemoScale_Curve_MatchesIdealDash()
        {
            // The demo's Dash page curve at its real scale: 1080px, ortho 5, 120 segments.
            var pts = new Vector3[121];
            for (int i = 0; i <= 120; i++)
            {
                float t = i / 120f;
                pts[i] = new Vector3(-5f + t * 10f, 2.5f + Mathf.Sin(t * Mathf.PI * 4f) * 1.5f, 0f);
            }
            RunCase(pts, false, resolution: 1080, orthoSize: 5f);
        }

        [Test]
        public void StraightMultiSegment_MatchesIdealDash() => RunCase(
            new[]
            {
                new Vector3(-2f, 0f, 0f), new Vector3(-1f, 0f, 0f), Vector3.zero,
                new Vector3(1f, 0f, 0f), new Vector3(2f, 0f, 0f),
            }, false);

        [Test]
        public void DenseShortSegments_MatchesIdealDash()
        {
            var pts = new Vector3[41];
            for (int i = 0; i < pts.Length; i++) pts[i] = new Vector3(-1f + i * 0.05f, 0f, 0f);
            RunCase(pts, false);
        }

        [Test]
        public void WideLineShortDashWideGap_MatchesIdealDash()
        {
            // The configuration where merged dashes were reported: gap (33) wider than the line (24.8).
            var pts = new Vector3[81];
            for (int i = 0; i < pts.Length; i++) pts[i] = new Vector3(-2f + i * 0.05f, 0f, 0f);
            RunCase(pts, false, width: 24.8f, dash: 12f, gap: 33f);
        }

        [Test]
        public void GentleCurve_MatchesIdealDash()
        {
            var pts = new Vector3[61];
            for (int i = 0; i < pts.Length; i++)
            {
                float t = i / 60f;
                pts[i] = new Vector3(-2f + t * 4f, Mathf.Sin(t * Mathf.PI * 2f) * 0.8f, 0f);
            }
            RunCase(pts, false);
        }

        [Test]
        public void SharpCorner_MatchesIdealDash() => RunCase(
            new[] { new Vector3(-1.5f, 0f, 0f), Vector3.zero, new Vector3(0.2f, 1.5f, 0f) }, false);

        [Test]
        public void ClosedLoop_MatchesIdealDash() => RunCase(
            new[]
            {
                new Vector3(-1.2f, -1.2f, 0f), new Vector3(1.2f, -1.2f, 0f),
                new Vector3(1.2f, 1.2f, 0f), new Vector3(-1.2f, 1.2f, 0f),
            }, true);

        [Test]
        public void WideLineNarrowGap_GapCentresStayEmpty()
        {
            // Reported case: line wider than the gap (15.02 vs 8), dense points (10 px).
            // Butt caps must cut at the dash boundary, so the gap centres have to be empty.
            var pts = new Vector3[41];
            for (int i = 0; i < pts.Length; i++) pts[i] = new Vector3(-2f + i * 0.1f, 0f, 0f);
            RunCase(pts, false, width: 15.02f, dash: 30.07f, gap: 8f, assertGapCentres: true);
        }

        [Test]
        public void RoundCap_ReachesHalfWidthIntoGap()
        {
            // Round caps extend half a width past the dash end, and no further.
            var pts = new Vector3[41];
            for (int i = 0; i < pts.Length; i++) pts[i] = new Vector3(-2f + i * 0.1f, 0f, 0f);
            RunCase(pts, false, gap: 30f, capMode: LineCapMode.Round, assertGapCentres: true, assertCapReach: true);
        }

        [Test]
        public void SharpCornerNarrowGap_GapCentresStayEmpty() => RunCase(
            new[] { new Vector3(-2f, 0f, 0f), new Vector3(-1.75f, 0f, 0f), new Vector3(-1.75f, 1f, 0f) },
            false, width: 15.02f, dash: 30.07f, gap: 8f, assertGapCentres: true);

        private static void RunCase(Vector3[] pts, bool closed, float width = 15.02f, float dash = 30.07f, float gap = 8f,
            int resolution = 400, float orthoSize = 2f, bool assertGapCentres = false,
            LineCapMode capMode = LineCapMode.Butt, bool assertCapReach = false)
        {
            var camGO = new GameObject("ReferenceCam");
            var system = new LineRenderSystem();
            RenderTexture rt = null;
            CommandBuffer cmd = null;
            Texture2D tex = null;
            var prevActive = RenderTexture.active;
            try
            {
                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = new Vector3(0, 0, -5);
                cam.transform.rotation = Quaternion.identity;
                cam.orthographic = true;
                cam.orthographicSize = orthoSize;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.aspect = 1f;
                cam.pixelRect = new Rect(0, 0, resolution, resolution);

                system.PreferredStrategy = GeometryStrategy.Sdf2D;
                system.EnsureBackend();
                Assert.AreEqual(GeometryStrategy.Sdf2D, system.Backend?.Strategy, "SDF backend unavailable.");

                var style = new LineStyle
                {
                    color = Color.white,
                    width = width,
                    widthMode = WidthMode.Pixel,
                    dashLength = dash,
                    gapLength = gap,
                    dashSpace = DashSpace.ScreenPixel,
                    capMode = capMode,
                    joinMode = LineJoinMode.Miter,
                    depthMode = DepthMode.Overlay,
                    blendMode = LineBlendMode.Opaque,
                };
                system.AddPolyline(new LinePolyline(pts, style, LineSpace.World2D, closed));

                rt = new RenderTexture(resolution, resolution, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                rt.Create();
                cmd = new CommandBuffer { name = "SdfDashReference" };
                cmd.SetRenderTarget(rt);
                cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
                cmd.ClearRenderTarget(true, true, Color.black, 1f);
                system.Render(cmd, cam);
                Graphics.ExecuteCommandBuffer(cmd);

                RenderTexture.active = rt;
                tex = new Texture2D(resolution, resolution, TextureFormat.RGBA32, false, true);
                tex.ReadPixels(new Rect(0, 0, resolution, resolution), 0, 0, false);
                tex.Apply(false, false);

                // Projected polyline with cumulative screen arc.
                int n = pts.Length;
                var screen = new Vector2[closed ? n + 1 : n];
                for (int i = 0; i < n; i++) screen[i] = cam.WorldToScreenPoint(pts[i]);
                if (closed) screen[n] = screen[0];
                var arc = new float[screen.Length];
                for (int i = 1; i < screen.Length; i++) arc[i] = arc[i - 1] + Vector2.Distance(screen[i - 1], screen[i]);

                if (assertGapCentres)
                {
                    float period = style.dashLength + style.gapLength;
                    float totalArc = arc[arc.Length - 1];
                    float capExt = style.capMode == LineCapMode.Butt ? 0f : style.width * 0.5f;
                    var sb = new System.Text.StringBuilder();
                    bool firstGap = true;
                    for (float a = style.dashLength + style.gapLength * 0.5f; a < totalArc; a += period)
                    {
                        Vector2 sp = PointAtArc(screen, arc, a);
                        int px = Mathf.Clamp(Mathf.RoundToInt(sp.x), 0, resolution - 1);
                        int py = Mathf.Clamp(Mathf.RoundToInt(sp.y), 0, resolution - 1);
                        Color c = tex.GetPixel(px, py);
                        sb.Append($"({px},{py}) arc={a:F1} rgba=({c.r:F2},{c.g:F2},{c.b:F2},{c.a:F2})\n");
                        if (style.gapLength * 0.5f > capExt + 1f)
                            Assert.LessOrEqual(c.r, 0.01f, "Gap centre must be empty:\n" + sb);
                        if (assertCapReach && firstGap)
                        {
                            // 5 px past the dash end: inside a round cap (half width 7.51), outside a butt cut.
                            Vector2 probe = PointAtArc(screen, arc, a - style.gapLength * 0.5f + 5f);
                            int qx = Mathf.Clamp(Mathf.RoundToInt(probe.x), 0, resolution - 1);
                            int qy = Mathf.Clamp(Mathf.RoundToInt(probe.y), 0, resolution - 1);
                            Assert.Greater(tex.GetPixel(qx, qy).r, 0.5f, $"Cap must reach 5 px past the dash end at ({qx},{qy})");
                        }
                        firstGap = false;
                    }
                }

                float halfW = style.width * 0.5f;
                int considered = 0, mismatched = 0;
                var map = new System.Text.StringBuilder();
                for (int y = 0; y < resolution; y++)
                {
                    for (int x = 0; x < resolution; x++)
                    {
                        Vector2 pixel = new Vector2(x + 0.5f, y + 0.5f);
                        float dist = DistanceToPolyline(screen, pixel, arc, out float pixelArc);
                        float phase = pixelArc % (style.dashLength + style.gapLength);
                        float edge = Mathf.Min(phase, Mathf.Abs(phase - style.dashLength),
                            style.dashLength + style.gapLength - phase);
                        bool clearlyInside = dist < halfW - 1f;
                        bool clearlyOutside = dist > halfW + 1f;
                        if (!clearlyInside && !clearlyOutside) continue; // AA band
                        if (edge < 1f) continue;                         // dash AA band
                        bool ideal = clearlyInside && phase < style.dashLength;
                        bool actual = tex.GetPixel(x, y).r > 0.5f;
                        considered++;
                        if (ideal != actual) mismatched++;
                        map.Append(ideal == actual ? (ideal ? '#' : '.') : (ideal ? 'M' : 'E'));
                    }
                    map.Append('\n');
                }
                float rate = considered > 0 ? mismatched / (float)considered : 0f;
                Assert.LessOrEqual(rate, 0.02f,
                    $"Mismatch {mismatched}/{considered} = {rate:P1} (limit 2%)\n{map}");
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (tex != null) Object.DestroyImmediate(tex);
                if (cmd != null) cmd.Dispose();
                if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
                system.Dispose();
                Object.DestroyImmediate(camGO);
            }
        }

        private static Vector2 PointAtArc(Vector2[] screen, float[] arc, float a)
        {
            for (int i = 0; i < arc.Length - 1; i++)
            {
                if (arc[i + 1] >= a)
                {
                    float span = arc[i + 1] - arc[i];
                    return Vector2.Lerp(screen[i], screen[i + 1], span > 1e-6f ? (a - arc[i]) / span : 0f);
                }
            }
            return screen[screen.Length - 1];
        }

        private static float DistanceToPolyline(Vector2[] screen, Vector2 p, float[] arc, out float pixelArc)
        {
            float best = float.MaxValue;
            pixelArc = 0f;
            for (int i = 0; i < screen.Length - 1; i++)
            {
                Vector2 a = screen[i], b = screen[i + 1];
                Vector2 ab = b - a;
                float len2 = Vector2.Dot(ab, ab);
                float t = len2 > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2) : 0f;
                float d = Vector2.Distance(p, a + ab * t);
                if (d < best) { best = d; pixelArc = arc[i] + t * (arc[i + 1] - arc[i]); }
            }
            return best;
        }
    }
}
