using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using MUD.Modules.Lines.Picking;

namespace MUD.Modules.Lines.Tests
{
    public class LineCorrectnessTests
    {
        [Test]
        public void EnsureBackend_Fallback_UsesShaderCompatibleWithFallbackBackend()
        {
            var system = new LineRenderSystem();
            var fakeShader = Shader.Find("Hidden/InternalErrorShader");
            Assert.NotNull(fakeShader);
            bool prevIgnore = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            try
            {
                system.PreferredStrategy = GeometryStrategy.VertexExpansion;
                system.EnsureBackend(fakeShader);

                Assert.NotNull(system.Backend, "CPU fallback should still initialize with the CPU line shader.");
                Assert.AreEqual(GeometryStrategy.CpuMesh, system.Backend.Strategy);
                var shaderField = typeof(CpuMeshLineBackend).GetField("_shader", BindingFlags.NonPublic | BindingFlags.Instance);
                var shader = (Shader)shaderField.GetValue(system.Backend);
                Assert.AreEqual(LineMaterialFactory.ShaderLineUrp, shader.name);
            }
            finally
            {
                LogAssert.ignoreFailingMessages = prevIgnore;
                system.Dispose();
            }
        }

        [Test]
        public void BackendInitialize_ExplicitShader_TakesPrecedence()
        {
            var fakeShader = Shader.Find("Hidden/InternalErrorShader");
            Assert.NotNull(fakeShader);

            var sdf = new SdfLineBackend();
            try
            {
                var ctx = new LineBackendContext { LineShader = fakeShader };
                Assert.Throws<NotSupportedException>(() => sdf.Initialize(in ctx));
            }
            finally { sdf.Dispose(); }

            var compute = new ComputeLineBackend();
            try
            {
                if (SystemInfo.supportsComputeShaders)
                {
                    var ctx = new LineBackendContext { LineShader = fakeShader };
                    Assert.Throws<NotSupportedException>(() => compute.Initialize(in ctx));
                }
            }
            finally { compute.Dispose(); }
        }

        [Test]
        public void ComputeBackend_MultipleBatches_CullUsesPerBatchParameters()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsIndirectArgumentsBuffer)
                Assert.Ignore("Compute/indirect unsupported on this platform.");

            var system = new LineRenderSystem();
            var backend = new ComputeLineBackend();
            var camGO = new GameObject("ComputeCullTestCam");
            RenderTexture rt = null;
            CommandBuffer cmd = null;
            try
            {
                var ctx = new LineBackendContext { LineShader = Shader.Find(LineMaterialFactory.ShaderComputeRenderUrp) };
                Assert.NotNull(ctx.LineShader);
                backend.Initialize(in ctx);

                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = new Vector3(0, 0, -5);
                cam.transform.rotation = Quaternion.identity;
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.aspect = 1f;
                cam.pixelRect = new Rect(0, 0, 64, 64);

                var styleA = LineStyle.Default;
                styleA.depthMode = DepthMode.Overlay;
                styleA.renderQueueOffset = 0;
                var styleB = LineStyle.Default;
                styleB.depthMode = DepthMode.Overlay;
                styleB.renderQueueOffset = 10;
                system.AddPolyline(new LinePolyline(new[] { new Vector3(-1, 0, 0), new Vector3(1, 0, 0) }, styleA, LineSpace.World2D));
                system.AddPolyline(new LinePolyline(new[] { new Vector3(-1, 0.5f, 0), new Vector3(1, 0.5f, 0) }, styleB, LineSpace.World2D));
                backend.Rebuild(system);

                rt = new RenderTexture(64, 64, 16);
                rt.Create();
                cmd = new CommandBuffer { name = "ComputeCullContractTest" };
                cmd.SetRenderTarget(rt);
                backend.Render(new LineRenderPassContext
                {
                    CommandBuffer = cmd,
                    Camera = cam,
                    CameraPixelWidth = 64,
                    CameraPixelHeight = 64,
                }, system);
                Graphics.ExecuteCommandBuffer(cmd);

                var batches = (IList)typeof(ComputeLineBackend)
                    .GetField("_batches", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(backend);
                Assert.AreEqual(2, batches.Count);
                uint[] args = new uint[4];
                for (int i = 0; i < batches.Count; i++)
                {
                    var argsBuffer = (ComputeBuffer)batches[i].GetType()
                        .GetField("ArgsBuffer", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(batches[i]);
                    argsBuffer.GetData(args);
                    Assert.AreEqual(6u, args[0], "Batch " + i + " vertex count per instance.");
                    Assert.AreEqual(1u, args[1], "Batch " + i + " must cull only its own segment.");
                }
            }
            finally
            {
                if (cmd != null) cmd.Dispose();
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                backend.Dispose();
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }

        [Test]
        public void CpuScreenPicking_WorldWidth_UsesSegmentDepthForTolerance()
        {
            var system = new LineRenderSystem();
            var camGO = new GameObject("WorldWidthPickCam");
            try
            {
                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = Vector3.zero;
                cam.transform.rotation = Quaternion.identity;
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 1000f;
                cam.pixelRect = new Rect(0, 0, 1000, 1000);
                cam.aspect = 1f;

                var style = LineStyle.Default;
                style.width = 1f;
                style.widthMode = WidthMode.World;
                // Line 100 units away: ~0.5 world half-width is ~4.3 px; not hundreds of px.
                var poly = new LinePolyline(new[] { new Vector3(-1, 0, 100), new Vector3(1, 0, 100) }, style, LineSpace.World3D, false, 7);
                system.AddPolyline(poly);

                var center = cam.WorldToScreenPoint(new Vector3(0, 0, 100));
                var provider = new CpuScreenPickingProvider(system);
                var farReq = new LinePickRequest
                {
                    Camera = cam,
                    ScreenPoint = new Vector2(center.x, center.y + 200f),
                    TolerancePixels = 4f,
                };
                Assert.IsFalse(provider.TryPick(farReq, out _), "A click 200 px away from a distant thin line must miss.");

                var nearReq = new LinePickRequest
                {
                    Camera = cam,
                    ScreenPoint = new Vector2(center.x, center.y + 2f),
                    TolerancePixels = 4f,
                };
                Assert.IsTrue(provider.TryPick(nearReq, out var hit));
                Assert.AreEqual(7u, hit.ObjectId);
            }
            finally
            {
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }

        [Test]
        public void GpuIdPicking_PixelWidthLine_UsesScreenWidthForHitArea()
        {
            var system = new LineRenderSystem();
            var camGO = new GameObject("GpuPickPixelWidthCam");
            MUD.Modules.Lines.Picking.GpuIdPickingProvider provider = null;
            try
            {
                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = Vector3.zero;
                cam.transform.rotation = Quaternion.identity;
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.pixelRect = new Rect(0, 0, 100, 100);
                cam.aspect = 1f;

                var style = LineStyle.Default;
                style.width = 2f;
                style.widthMode = WidthMode.Pixel;
                var poly = new LinePolyline(new[] { new Vector3(-1, 0, 5), new Vector3(1, 0, 5) }, style, LineSpace.World3D, false, 9);
                system.AddPolyline(poly);
                provider = new MUD.Modules.Lines.Picking.GpuIdPickingProvider(system);
                if (!provider.IsSupported) Assert.Ignore("LineIdURP shader not available in this environment.");

                var center = cam.WorldToScreenPoint(new Vector3(0, 0, 5));
                var nearReq = new LinePickRequest { Camera = cam, ScreenPoint = new Vector2(center.x, center.y) };
                Assert.IsTrue(provider.TryPick(nearReq, out var hit), "Click on the line should hit.");
                Assert.AreEqual(9u, hit.ObjectId);

                var farReq = new LinePickRequest { Camera = cam, ScreenPoint = new Vector2(center.x, center.y + 10f) };
                Assert.IsFalse(provider.TryPick(farReq, out _), "A 2px-wide line must not be pickable 10px away.");
            }
            finally
            {
                provider?.Dispose();
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }

        [Test]
        public void GpuIdPicking_MaskFallsBackToOtherCandidatesInTile()
        {
            var system = new LineRenderSystem();
            var camGO = new GameObject("GpuPickMaskCam");
            GpuIdPickingProvider provider = null;
            try
            {
                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = new Vector3(0, 0, -5);
                cam.transform.rotation = Quaternion.identity;
                cam.orthographic = true;
                cam.orthographicSize = 1f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.pixelRect = new Rect(0, 0, 100, 100);
                cam.aspect = 1f;

                var targetStyle = LineStyle.Default;
                targetStyle.width = 10f;
                targetStyle.widthMode = WidthMode.Pixel;
                targetStyle.depthMode = DepthMode.Overlay;
                // Wide target line first, 1px occluder at the queried pixel drawn on top.
                system.AddPolyline(new LinePolyline(new[] { new Vector3(-0.5f, 0.01f, 0f), new Vector3(0.5f, 0.01f, 0f) }, targetStyle, LineSpace.World2D, false, 42));
                var occluderStyle = targetStyle;
                occluderStyle.width = 1f;
                system.AddPolyline(new LinePolyline(new[] { new Vector3(0f, 0.01f, 0f), new Vector3(0.02f, 0.01f, 0f) }, occluderStyle, LineSpace.World2D, false, 7));

                provider = new GpuIdPickingProvider(system);
                if (!provider.IsSupported) Assert.Ignore("LineIdURP shader not available in this environment.");

                var query = new Vector2(50.2f, 50.2f);
                Assert.IsTrue(provider.TryPick(new LinePickRequest { Camera = cam, ScreenPoint = query }, out var topHit));
                Assert.AreEqual(7u, topHit.ObjectId, "Unmasked pick should resolve the topmost id.");
                Assert.IsTrue(provider.TryPick(new LinePickRequest { Camera = cam, ScreenPoint = query, MaskObjectId = 42 }, out var hit));
                Assert.AreEqual(42u, hit.ObjectId, "Masked pick must skip the occluder and resolve the target candidate.");
            }
            finally
            {
                provider?.Dispose();
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }

        [Test]
        public void ComputeBackend_PixelWidthJoin_StaysScreenSized()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsIndirectArgumentsBuffer)
                Assert.Ignore("Compute/indirect unsupported on this platform.");

            var system = new LineRenderSystem();
            var backend = new ComputeLineBackend();
            var camGO = new GameObject("ComputeJoinPixelCam");
            RenderTexture rt = null;
            Texture2D tex = null;
            CommandBuffer cmd = null;
            var prevActive = RenderTexture.active;
            try
            {
                var ctx = new LineBackendContext { LineShader = Shader.Find(LineMaterialFactory.ShaderComputeRenderUrp) };
                Assert.NotNull(ctx.LineShader);
                backend.Initialize(in ctx);

                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = new Vector3(0, 0, -5);
                cam.transform.rotation = Quaternion.identity;
                cam.orthographic = true;
                cam.orthographicSize = 1f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.aspect = 1f;
                cam.pixelRect = new Rect(0, 0, 100, 100);

                var style = LineStyle.Default;
                style.color = Color.white;
                style.width = 2f;
                style.widthMode = WidthMode.Pixel;
                style.joinMode = LineJoinMode.Miter;
                style.depthMode = DepthMode.Overlay;
                style.blendMode = LineBlendMode.Opaque;
                // Right-angle corner at (0,0), miter points into (+x,-y).
                system.AddPolyline(new LinePolyline(new[] { new Vector3(-0.5f, 0, 0), Vector3.zero, new Vector3(0, 0.5f, 0) }, style, LineSpace.World2D));
                backend.Rebuild(system);

                rt = new RenderTexture(100, 100, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                cmd = new CommandBuffer { name = "ComputeJoinPixelTest" };
                cmd.SetRenderTarget(rt);
                cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
                cmd.ClearRenderTarget(true, true, Color.black, 1f);
                backend.Render(new LineRenderPassContext
                {
                    CommandBuffer = cmd,
                    Camera = cam,
                    CameraPixelWidth = 100,
                    CameraPixelHeight = 100,
                }, system);
                Graphics.ExecuteCommandBuffer(cmd);

                RenderTexture.active = rt;
                tex = new Texture2D(100, 100, TextureFormat.RGBA32, false, false);
                tex.ReadPixels(new Rect(0, 0, 100, 100), 0, 0, false);
                tex.Apply(false, false);
                // (75,12) is ~0.5 world units (~25px) from the corner, inside the old world-sized miter triangle.
                var farPixel = tex.GetPixel(75, 12);
                Assert.Less(farPixel.r, 0.1f, "Pixel-width miter join must not scale as world units.");
                // The vertical segment body at (0, 0.25) is ~50px above the corner.
                var bodyPixel = tex.GetPixel(50, 62);
                Assert.Greater(bodyPixel.r, 0.5f, "Line body should render.");
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
                if (cmd != null) cmd.Dispose();
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                backend.Dispose();
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }

        [Test]
        public void SdfBackend_ButtAndSquareCaps_MatchStyleExtents()
        {
            var system = new LineRenderSystem();
            var camGO = new GameObject("SdfCapCam");
            RenderTexture rt = null;
            Texture2D tex = null;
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
                cam.pixelRect = new Rect(0, 0, 100, 100);

                system.PreferredStrategy = GeometryStrategy.Sdf2D;
                system.EnsureBackend();
                if (system.Backend == null || system.Backend.Strategy != GeometryStrategy.Sdf2D)
                    Assert.Ignore("SDF shader/backend unavailable.");

                var baseStyle = LineStyle.Default;
                baseStyle.color = Color.white;
                baseStyle.width = 20f;
                baseStyle.widthMode = WidthMode.Pixel;
                baseStyle.capMode = LineCapMode.Butt;
                baseStyle.depthMode = DepthMode.Overlay;
                baseStyle.blendMode = LineBlendMode.Opaque;
                var points = new[] { new Vector3(0, 0, 0), new Vector3(0.5f, 0, 0) };

                rt = new RenderTexture(100, 100, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                cmd = new CommandBuffer { name = "SdfCapTest" };
                tex = new Texture2D(100, 100, TextureFormat.RGBA32, false, false);

                // Butt: half width is 10px = 0.2 world; x = -0.1 world (screen 45) must be outside.
                system.AddPolyline(new LinePolyline(points, baseStyle, LineSpace.World2D));
                cmd.SetRenderTarget(rt);
                cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
                cmd.ClearRenderTarget(true, true, Color.black, 1f);
                system.Render(cmd, cam);
                Graphics.ExecuteCommandBuffer(cmd);
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, 100, 100), 0, 0, false);
                tex.Apply(false, false);
                Assert.Less(tex.GetPixel(45, 50).r, 0.1f, "Butt cap must stop at the endpoint.");
                Assert.Greater(tex.GetPixel(55, 50).r, 0.5f, "Line body should render.");

                // Square: extends 10px past endpoint (world -0.2); screen 35 (world -0.3) must be outside.
                system.Clear();
                var squareStyle = baseStyle;
                squareStyle.capMode = LineCapMode.Square;
                system.AddPolyline(new LinePolyline(points, squareStyle, LineSpace.World2D));
                cmd.Clear();
                cmd.SetRenderTarget(rt);
                cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
                cmd.ClearRenderTarget(true, true, Color.black, 1f);
                system.Render(cmd, cam);
                Graphics.ExecuteCommandBuffer(cmd);
                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, 100, 100), 0, 0, false);
                tex.Apply(false, false);
                Assert.Less(tex.GetPixel(35, 50).r, 0.1f, "Square cap must not extend twice the half width.");
                Assert.Greater(tex.GetPixel(42, 58).r, 0.5f, "Square cap corner region should render.");
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
                if (cmd != null) cmd.Dispose();
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }

        [Test]
        public void ComputeBackend_World2DPixelCap_RendersInPlane()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsIndirectArgumentsBuffer)
                Assert.Ignore("Compute/indirect unsupported on this platform.");

            var system = new LineRenderSystem();
            var backend = new ComputeLineBackend();
            var camGO = new GameObject("ComputeCapCam");
            RenderTexture rt = null;
            Texture2D tex = null;
            CommandBuffer cmd = null;
            var prevActive = RenderTexture.active;
            try
            {
                var ctx = new LineBackendContext { LineShader = Shader.Find(LineMaterialFactory.ShaderComputeRenderUrp) };
                Assert.NotNull(ctx.LineShader);
                backend.Initialize(in ctx);

                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = new Vector3(0, 0, -5);
                cam.transform.rotation = Quaternion.identity;
                cam.orthographic = true;
                cam.orthographicSize = 1f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.aspect = 1f;
                cam.pixelRect = new Rect(0, 0, 100, 100);

                var style = LineStyle.Default;
                style.color = Color.white;
                style.width = 20f;
                style.widthMode = WidthMode.Pixel;
                style.capMode = LineCapMode.Square;
                style.depthMode = DepthMode.Overlay;
                style.blendMode = LineBlendMode.Opaque;
                // End at screen x=75.5 so the 10px cap ends at 85.5, across the center of pixel 85.
                system.AddPolyline(new LinePolyline(new[] { new Vector3(0, 0, 0), new Vector3(0.51f, 0, 0) }, style, LineSpace.World2D));
                backend.Rebuild(system);

                rt = new RenderTexture(100, 100, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                cmd = new CommandBuffer { name = "ComputeCapTest" };
                cmd.SetRenderTarget(rt);
                cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
                cmd.ClearRenderTarget(true, true, Color.black, 1f);
                backend.Render(new LineRenderPassContext
                {
                    CommandBuffer = cmd,
                    Camera = cam,
                    CameraPixelWidth = 100,
                    CameraPixelHeight = 100,
                }, system);
                Graphics.ExecuteCommandBuffer(cmd);

                RenderTexture.active = rt;
                tex = new Texture2D(100, 100, TextureFormat.RGBA32, false, false);
                tex.ReadPixels(new Rect(0, 0, 100, 100), 0, 0, false);
                tex.Apply(false, false);
                Assert.Greater(tex.GetPixel(44, 52).r, 0.5f, "Square cap must render in the 2D plane, not sideways.");
                Assert.Greater(tex.GetPixel(62, 50).r, 0.5f, "Line body should render.");
                Assert.AreEqual(0.5f, tex.GetPixel(85, 50).r, 0.2f, "Square cap outer edge should have an analytic AA ramp.");
                Assert.Less(tex.GetPixel(86, 50).r, 0.05f, "Square cap AA must not extend past the padded edge.");
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
                if (cmd != null) cmd.Dispose();
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                backend.Dispose();
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }

        [Test]
        public void ComputeBackend_WorldWidthJoin_UsesWorldProjectedWidth()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsIndirectArgumentsBuffer)
                Assert.Ignore("Compute/indirect unsupported on this platform.");

            var system = new LineRenderSystem();
            var backend = new ComputeLineBackend();
            var camGO = new GameObject("ComputeWorldJoinCam");
            RenderTexture rt = null;
            Texture2D tex = null;
            CommandBuffer cmd = null;
            var prevActive = RenderTexture.active;
            try
            {
                var ctx = new LineBackendContext { LineShader = Shader.Find(LineMaterialFactory.ShaderComputeRenderUrp) };
                Assert.NotNull(ctx.LineShader);
                backend.Initialize(in ctx);

                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = new Vector3(0, 0, -5);
                cam.transform.rotation = Quaternion.identity;
                cam.orthographic = true;
                cam.orthographicSize = 1f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.aspect = 1f;
                cam.pixelRect = new Rect(0, 0, 100, 100);

                var style = LineStyle.Default;
                style.color = Color.white;
                style.width = 0.4f;
                style.widthMode = WidthMode.World;
                style.capMode = LineCapMode.Butt;
                style.joinMode = LineJoinMode.Miter;
                style.depthMode = DepthMode.Overlay;
                style.blendMode = LineBlendMode.Opaque;
                system.AddPolyline(new LinePolyline(new[]
                {
                    new Vector3(-0.5f, 0f, 0f), new Vector3(0f, 0f, 0f), new Vector3(0f, 0.5f, 0f)
                }, style, LineSpace.World2D));
                backend.Rebuild(system);

                rt = new RenderTexture(100, 100, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                cmd = new CommandBuffer { name = "ComputeWorldJoinTest" };
                cmd.SetRenderTarget(rt);
                cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
                cmd.ClearRenderTarget(true, true, Color.black, 1f);
                backend.Render(new LineRenderPassContext
                {
                    CommandBuffer = cmd,
                    Camera = cam,
                    CameraPixelWidth = 100,
                    CameraPixelHeight = 100,
                }, system);
                Graphics.ExecuteCommandBuffer(cmd);

                RenderTexture.active = rt;
                tex = new Texture2D(100, 100, TextureFormat.RGBA32, false, false);
                tex.ReadPixels(new Rect(0, 0, 100, 100), 0, 0, false);
                tex.Apply(false, false);
                Assert.Greater(tex.GetPixel(57, 45).r, 0.5f, "World-width miter join must use world projected width.");
                Assert.Greater(tex.GetPixel(50, 62).r, 0.5f, "Vertical world-width body must render with nonzero width.");
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
                if (cmd != null) cmd.Dispose();
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                backend.Dispose();
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }

        [Test]
        public void FeatureStrategySeed_DoesNotMarkStrategyExplicit()
        {
            var system = new LineRenderSystem();
            try
            {
                system.SeedStrategyFromFeature(GeometryStrategy.CpuMesh);
                Assert.IsFalse(system.StrategyExplicit);
                Assert.AreEqual(GeometryStrategy.CpuMesh, system.PreferredStrategy);

                system.SeedStrategyFromFeature(GeometryStrategy.VertexExpansion);
                Assert.IsFalse(system.StrategyExplicit);
                Assert.AreEqual(GeometryStrategy.VertexExpansion, system.PreferredStrategy);

                system.PreferredStrategy = GeometryStrategy.CpuMesh;
                Assert.IsTrue(system.StrategyExplicit);

                system.SeedStrategyFromFeature(GeometryStrategy.Sdf2D);
                Assert.AreEqual(GeometryStrategy.CpuMesh, system.PreferredStrategy,
                    "Feature seeding must not override an explicit strategy.");
            }
            finally
            {
                system.Dispose();
            }
        }
        [Test]
        public void VertexExpansion_SubPixelWidth_BodyCoverageMatchesWidth()
        {
            var system = new LineRenderSystem();
            var camGO = new GameObject("VeSubPixelCam");
            RenderTexture rt = null;
            Texture2D tex = null;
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
                cam.pixelRect = new Rect(0, 0, 100, 100);

                var style = LineStyle.Default;
                style.color = Color.white;
                style.width = 0.2f;
                style.widthMode = WidthMode.Pixel;
                style.capMode = LineCapMode.Butt;
                style.depthMode = DepthMode.Overlay;
                style.blendMode = LineBlendMode.Opaque;
                // Row 50 center is screen y=50.5 (world y=0.01).
                system.AddPolyline(new LinePolyline(new[] { new Vector3(-0.5f, 0.01f, 0f), new Vector3(0.5f, 0.01f, 0f) }, style, LineSpace.World2D));
                system.PreferredStrategy = GeometryStrategy.VertexExpansion;
                system.EnsureBackend();
                if (system.Backend == null || system.Backend.Strategy != GeometryStrategy.VertexExpansion)
                    Assert.Ignore("Vertex expansion backend unavailable.");

                rt = new RenderTexture(100, 100, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                cmd = new CommandBuffer { name = "VeSubPixelTest" };
                cmd.SetRenderTarget(rt);
                cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
                cmd.ClearRenderTarget(true, true, Color.black, 1f);
                system.Render(cmd, cam);
                Graphics.ExecuteCommandBuffer(cmd);

                RenderTexture.active = rt;
                tex = new Texture2D(100, 100, TextureFormat.RGBA32, false, false);
                tex.ReadPixels(new Rect(0, 0, 100, 100), 0, 0, false);
                tex.Apply(false, false);
                float center = tex.GetPixel(50, 50).r;
                Assert.AreEqual(0.2f, center, 0.08f, "A 0.2px line should cover about 0.2 of the center pixel, not clamp to 0.5+.");
                Assert.Less(tex.GetPixel(50, 49).r, 0.05f);
                Assert.Less(tex.GetPixel(50, 51).r, 0.05f);
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (tex != null) UnityEngine.Object.DestroyImmediate(tex);
                if (cmd != null) cmd.Dispose();
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }

        [Test]
        public void VertexExpansion_ScreenDash_BakesContinuousScreenArc()
        {
            var system = new LineRenderSystem();
            var camGO = new GameObject("VeScreenDashCam");
            var cmd = new CommandBuffer { name = "VeScreenDashTest" };
            try
            {
                var cam = camGO.AddComponent<Camera>();
                cam.transform.position = new Vector3(0, 0, -10);
                cam.transform.rotation = Quaternion.identity;
                cam.orthographic = false;
                cam.fieldOfView = 60f;
                cam.nearClipPlane = 0.1f;
                cam.farClipPlane = 100f;
                cam.aspect = 1f;
                cam.pixelRect = new Rect(0, 0, 200, 200);

                var style = LineStyle.Default;
                style.width = 4f;
                style.widthMode = WidthMode.Pixel;
                style.dashLength = 12f;
                style.gapLength = 8f;
                style.dashSpace = DashSpace.ScreenPixel;
                style.depthMode = DepthMode.Overlay;
                var pts = new Vector3[11];
                for (int i = 0; i < 11; i++) pts[i] = new Vector3(-4f + i * 0.8f, -2f, 0f);
                system.AddPolyline(new LinePolyline(pts, style, LineSpace.World2D));

                system.PreferredStrategy = GeometryStrategy.VertexExpansion;
                system.EnsureBackend();
                if (system.Backend == null || system.Backend.Strategy != GeometryStrategy.VertexExpansion)
                    Assert.Ignore("Vertex expansion backend unavailable.");
                system.Render(cmd, cam);

                var batches = (IList)typeof(VertexExpansionLineBackend)
                    .GetField("_batches", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(system.Backend);
                Assert.AreEqual(1, batches.Count);
                var batch = batches[0];
                var mesh = (Mesh)batch.GetType().GetField("Mesh").GetValue(batch);
                var uv1 = new List<Vector4>();
                var uv5 = new List<Vector4>();
                mesh.GetUVs(1, uv1);
                mesh.GetUVs(5, uv5);
                // Join pieces are interleaved with the body quads; keep only body vertices.
                var body = new List<int>();
                for (int i = 0; i < uv5.Count; i++)
                    if (uv5[i].w < 0.5f) body.Add(i);
                Assert.AreEqual(40, body.Count, "10 segments x 4 body vertices.");

                float expectedTotal = 0f;
                for (int i = 1; i < pts.Length; i++)
                    expectedTotal += Vector2.Distance(cam.WorldToScreenPoint(pts[i - 1]), cam.WorldToScreenPoint(pts[i]));

                for (int seg = 0; seg < 10; seg++)
                {
                    int v = body[seg * 4];
                    Assert.AreEqual(1f, uv5[v].y, "Screen arcs must be baked when a camera is available.");
                    if (seg > 0)
                        Assert.AreEqual(uv1[body[seg * 4 - 4]].y, uv1[v].x, 1e-3f,
                            "Screen arc must be continuous across segment boundaries (no dash phase jump).");
                    float segScreen = Vector2.Distance(cam.WorldToScreenPoint(pts[seg]), cam.WorldToScreenPoint(pts[seg + 1]));
                    Assert.AreEqual(segScreen, uv1[v].y - uv1[v].x, 0.01f,
                        "Each segment arc must equal its projected screen length.");
                }
                Assert.AreEqual(expectedTotal, uv1[body[36]].y, 0.01f, "Total arc must equal the projected polyline length.");
            }
            finally
            {
                cmd.Dispose();
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }
    }
}
