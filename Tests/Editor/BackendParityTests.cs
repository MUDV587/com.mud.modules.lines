using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines.Tests
{
    // The Compute backend must share its expansion with the canonical VertexExpansion backend,
    // so the same polyline through both must produce (nearly) the same pixels.
    public class BackendParityTests
    {
        private const int Size = 100;

        [Test]
        public void VertexExpansion_And_Compute_CoverageMatch()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsIndirectArgumentsBuffer)
                Assert.Ignore("Compute/indirect unsupported on this platform.");

            var camGO = new GameObject("ParityCam");
            RenderTexture rt = null;
            CommandBuffer cmd = null;
            var prevActive = RenderTexture.active;
            try
            {
                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = new Vector3(0, 0, -5);
                cam.transform.rotation = Quaternion.identity;
                cam.orthographic = true;
                cam.orthographicSize = 1f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.aspect = 1f;
                cam.pixelRect = new Rect(0, 0, Size, Size);

                var style = LineStyle.Default;
                style.color = Color.white;
                style.width = 20f;
                style.widthMode = WidthMode.Pixel;
                style.capMode = LineCapMode.Round;
                style.joinMode = LineJoinMode.Round;
                style.depthMode = DepthMode.Overlay;
                style.blendMode = LineBlendMode.Opaque;
                var pts = new[]
                {
                    new Vector3(-0.5f, 0f, 0f), new Vector3(-0.1f, 0.1f, 0f),
                    new Vector3(0.2f, -0.3f, 0f), new Vector3(0.5f, 0.2f, 0f),
                };

                Texture2D ve = RenderStrategy(GeometryStrategy.VertexExpansion, cam, pts, style, ref rt, ref cmd);
                Texture2D compute = RenderStrategy(GeometryStrategy.ComputeExpansion, cam, pts, style, ref rt, ref cmd);
                try
                {
                    int differing = 0, covered = 0;
                    float sumDiff = 0f;
                    var diffMap = new System.Text.StringBuilder();
                    for (int y = 0; y < Size; y++)
                    {
                        for (int x = 0; x < Size; x++)
                        {
                            float a = ve.GetPixel(x, y).r;
                            float b = compute.GetPixel(x, y).r;
                            if (Mathf.Max(a, b) > 0.1f) covered++;
                            float diff = Mathf.Abs(a - b);
                            sumDiff += diff;
                            if (diff > 0.25f) differing++;
                            diffMap.Append(diff > 0.25f ? 'X' : Mathf.Max(a, b) > 0.1f ? '#' : '.');
                        }
                        diffMap.Append('\n');
                    }
                    float meanDiff = sumDiff / (Size * Size);
                    Assert.Less(differing, Mathf.Max(10, covered * 0.02f),
                        $"VE and Compute must share one expansion. differing={differing} covered={covered} meanDiff={meanDiff:F4}\n{diffMap}");
                }
                finally
                {
                    Object.DestroyImmediate(ve);
                    Object.DestroyImmediate(compute);
                }
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (cmd != null) cmd.Dispose();
                if (rt != null) { rt.Release(); Object.DestroyImmediate(rt); }
                Object.DestroyImmediate(camGO);
            }
        }

        private static Texture2D RenderStrategy(GeometryStrategy strategy, Camera cam, Vector3[] pts, in LineStyle style,
            ref RenderTexture rt, ref CommandBuffer cmd)
        {
            var system = new LineRenderSystem();
            try
            {
                system.PreferredStrategy = strategy;
                system.EnsureBackend();
                Assert.AreEqual(strategy, system.Backend.Strategy, strategy + " backend unavailable.");

                system.AddPolyline(new LinePolyline(pts, style, LineSpace.World2D));
                if (rt == null) { rt = new RenderTexture(Size, Size, 24, RenderTextureFormat.ARGB32); rt.Create(); }
                if (cmd == null) cmd = new CommandBuffer { name = "BackendParity" };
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
                return tex;
            }
            finally
            {
                system.Dispose();
            }
        }
    }
}
