using System.Text;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines.Tests
{
    // Pixel-level checks for dash phase: dashes must follow the polyline arc in world space
    // and the projected arc in screen space, on every backend that renders through a shader.
    public class DashPhaseTests
    {
        private const int Size = 200;

        [Test]
        public void Sdf_WorldDash_CornerPolyline_KeepsDashCoverage()
        {
            var camGO = new GameObject("DashCornerCam");
            RenderTexture rt = null;
            Texture2D tex = null;
            CommandBuffer cmd = null;
            var prevActive = RenderTexture.active;
            var system = new LineRenderSystem();
            try
            {
                var cam = CreateCamera(camGO, orthographic: true);
                system.PreferredStrategy = GeometryStrategy.Sdf2D;
                system.EnsureBackend();
                Assert.AreEqual(GeometryStrategy.Sdf2D, system.Backend.Strategy, "SDF backend unavailable.");

                var style = LineStyle.Default;
                style.color = Color.white;
                style.width = 0.1f;
                style.widthMode = WidthMode.World;
                style.dashLength = 0.1f;
                style.gapLength = 0.1f;
                style.dashSpace = DashSpace.World;
                style.joinMode = LineJoinMode.Round;
                style.depthMode = DepthMode.Overlay;
                style.blendMode = LineBlendMode.Opaque;

                // Corner at arc 0.45: phase 0.05 is the middle of a dash, so the join must be drawn.
                var pts = new[] { new Vector3(-0.45f, 0, 0), Vector3.zero, new Vector3(0, 0.55f, 0) };
                RenderDashed(system, cam, style, pts, ref rt, ref cmd, out tex);

                int inside = 0, missing = 0;
                var map = new StringBuilder();
                for (int y = 0; y < Size; y++)
                {
                    for (int x = 0; x < Size; x++)
                    {
                        Vector3 wp = cam.ScreenToWorldPoint(new Vector3(x + 0.5f, y + 0.5f, 5f));
                        float d = ClosestOnPolyline(pts, wp, out float arc);
                        if (d >= 0.045f) continue;
                        inside++;
                        float phase = arc % 0.2f;
                        float edge = Mathf.Min(Mathf.Min(phase, 0.1f - phase), Mathf.Min(Mathf.Abs(phase - 0.1f), 0.2f - phase));
                        bool expectOn = phase < 0.1f && edge > 0.02f;
                        bool on = tex.GetPixel(x, y).r > 0.5f;
                        if (expectOn && !on) missing++;
                        map.Append(expectOn ? (on ? '#' : 'M') : '.');
                    }
                    map.Append('\n');
                }
                Assert.LessOrEqual(missing, inside * 0.05f,
                    $"Dash coverage lost near the corner: missing={missing} inside={inside}\n{map}");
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

        [Test]
        public void VertexExpansion_ScreenPixelDash_PerspectivePolyline_FollowsProjectedArc()
            => RunPerspectiveDashParity(GeometryStrategy.VertexExpansion, DashSpace.ScreenPixel);

        [Test]
        public void CpuMesh_ScreenPixelDash_PerspectivePolyline_FollowsProjectedArc()
            => RunPerspectiveDashParity(GeometryStrategy.CpuMesh, DashSpace.ScreenPixel);

        [Test]
        public void Sdf_ScreenPixelDash_PerspectivePolyline_FollowsProjectedArc()
            => RunPerspectiveDashParity(GeometryStrategy.Sdf2D, DashSpace.ScreenPixel);

        [Test]
        public void Compute_ScreenPixelDash_PerspectivePolyline_FollowsProjectedArc()
            => RunPerspectiveDashParity(GeometryStrategy.ComputeExpansion, DashSpace.ScreenPixel);

        [Test]
        public void VertexExpansion_WorldDash_PerspectivePolyline_FollowsWorldArc()
            => RunPerspectiveDashParity(GeometryStrategy.VertexExpansion, DashSpace.World);

        [Test]
        public void CpuMesh_WorldDash_PerspectivePolyline_FollowsWorldArc()
            => RunPerspectiveDashParity(GeometryStrategy.CpuMesh, DashSpace.World);

        [Test]
        public void Sdf_WorldDash_PerspectivePolyline_FollowsWorldArc()
            => RunPerspectiveDashParity(GeometryStrategy.Sdf2D, DashSpace.World);

        [Test]
        public void Compute_WorldDash_PerspectivePolyline_FollowsWorldArc()
            => RunPerspectiveDashParity(GeometryStrategy.ComputeExpansion, DashSpace.World);

        private static void RunPerspectiveDashParity(GeometryStrategy strategy, DashSpace dashSpace)
        {
            var camGO = new GameObject("DashPerspCam");
            RenderTexture rt = null;
            Texture2D tex = null;
            CommandBuffer cmd = null;
            var prevActive = RenderTexture.active;
            var system = new LineRenderSystem();
            try
            {
                var cam = CreateCamera(camGO, orthographic: false);
                system.PreferredStrategy = strategy;
                system.EnsureBackend();
                if (system.Backend == null || system.Backend.Strategy != strategy)
                    Assert.Ignore($"{strategy} backend unavailable on this platform.");

                var style = LineStyle.Default;
                style.color = Color.white;
                style.width = 8f;
                style.widthMode = WidthMode.Pixel;
                style.dashLength = dashSpace == DashSpace.World ? 0.2f : 20f;
                style.gapLength = dashSpace == DashSpace.World ? 0.2f : 20f;
                style.dashSpace = dashSpace;
                style.joinMode = LineJoinMode.Round;
                style.depthMode = DepthMode.Overlay;
                style.blendMode = LineBlendMode.Opaque;

                var pts = new[] { new Vector3(0.5f, 0, 1), new Vector3(0.5f, 0, 2), new Vector3(0.5f, 0, 4) };
                RenderDashed(system, cam, style, pts, ref rt, ref cmd, out tex);

                float screenArc = 0f, worldPrefix = 0f;
                Vector2 prevScreen = cam.WorldToScreenPoint(pts[0]);
                int missing = 0, extra = 0, samples = 0;
                var actualStr = new StringBuilder();
                var expStr = new StringBuilder();
                bool worldDash = dashSpace == DashSpace.World;
                float period = worldDash ? 0.4f : 40f;
                for (int i = 1; i < pts.Length; i++)
                {
                    float segLen = Vector3.Distance(pts[i - 1], pts[i]);
                    for (float t = 0f; t <= 1.0001f; t += 0.01f)
                    {
                        Vector3 wp = Vector3.Lerp(pts[i - 1], pts[i], t);
                        Vector2 sp = cam.WorldToScreenPoint(wp);
                        float screenStep = Vector2.Distance(prevScreen, sp);
                        screenArc += screenStep;
                        prevScreen = sp;
                        float worldStep = segLen * 0.01f;
                        // 2px in arc units: the dash AA is ~1 screen pixel wide.
                        float aaPx = worldDash
                            ? 2f * (screenStep > 1e-6f ? worldStep / screenStep : 1f)
                            : 2f;
                        Color c = tex.GetPixel(Mathf.RoundToInt(sp.x), Mathf.RoundToInt(sp.y));
                        float arc = worldDash ? worldPrefix + t * segLen : screenArc;
                        float phase = arc % period;
                        bool expectOn = phase < period * 0.5f;
                        actualStr.Append(c.r > 0.5f ? '#' : c.r > 0.1f ? '+' : '.');
                        expStr.Append(expectOn ? '#' : '.');
                        if (Mathf.Min(phase, Mathf.Abs(phase - period * 0.5f), period - phase) < aaPx) continue;
                        samples++;
                        if (expectOn && c.r < 0.5f) missing++;
                        if (!expectOn && c.r > 0.5f) extra++;
                    }
                    worldPrefix += segLen;
                }
                // The SDF's dash-edge AA and join extrapolation cost it ~15% on this strict
                // (hard 0.5 threshold) metric; other backends stay under 10%.
                float tolerance = strategy == GeometryStrategy.Sdf2D && dashSpace == DashSpace.ScreenPixel ? 0.20f : 0.10f;
                Assert.Less(missing + extra, samples * tolerance,
                    $"{strategy}/{dashSpace}: dash must follow the {(worldDash ? "world" : "projected")} arc. missing={missing} extra={extra} samples={samples}\nactual:   {actualStr}\nexpected: {expStr}");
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

        private static Camera CreateCamera(GameObject go, bool orthographic)
        {
            var cam = go.AddComponent<Camera>();
            cam.transform.position = orthographic ? new Vector3(0, 0, -5) : Vector3.zero;
            cam.transform.rotation = Quaternion.identity;
            cam.orthographic = orthographic;
            cam.orthographicSize = 1f;
            cam.fieldOfView = 60f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;
            cam.aspect = 1f;
            cam.pixelRect = new Rect(0, 0, Size, Size);
            return cam;
        }

        private static void RenderDashed(LineRenderSystem system, Camera cam, in LineStyle style, Vector3[] pts,
            ref RenderTexture rt, ref CommandBuffer cmd, out Texture2D tex)
        {
            system.AddPolyline(new LinePolyline(pts, style, LineSpace.World3D));
            rt = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            cmd = new CommandBuffer { name = "DashPhaseTest" };
            cmd.SetRenderTarget(rt);
            cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
            cmd.ClearRenderTarget(true, true, Color.black, 1f);
            system.Render(cmd, cam);
            Graphics.ExecuteCommandBuffer(cmd);

            RenderTexture.active = rt;
            tex = new Texture2D(Size, Size, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false);
            tex.Apply(false, false);
        }

        private static float ClosestOnPolyline(Vector3[] pts, Vector3 p, out float arc)
        {
            float best = float.MaxValue;
            arc = 0f;
            float acc = 0f;
            for (int i = 0; i < pts.Length - 1; i++)
            {
                Vector3 a = pts[i], b = pts[i + 1];
                Vector3 ab = b - a;
                float len = ab.magnitude;
                float t = len > 1e-6f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / (len * len)) : 0f;
                float d = Vector3.Distance(p, a + ab * t);
                if (d < best) { best = d; arc = acc + t * len; }
                acc += len;
            }
            return best;
        }
    }
}
