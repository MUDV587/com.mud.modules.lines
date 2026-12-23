using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace MUD.Modules.Lines.Tests
{
    public class LineContractTests
    {
        [Test]
        public void AddPolyline_ScreenPixelSpace_ThrowsNotSupported()
        {
            var system = new LineRenderSystem();
            try
            {
                var poly = new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default, LineSpace.ScreenPixel);
                Assert.Throws<NotSupportedException>(() => system.AddPolyline(poly));
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void AddPolyline_CanvasSpace_ThrowsNotSupported()
        {
            var system = new LineRenderSystem();
            try
            {
                var poly = new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default, LineSpace.Canvas);
                Assert.Throws<NotSupportedException>(() => system.AddPolyline(poly));
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void UpdatePolyline_UnsupportedSpace_ThrowsAndKeepsOldPolyline()
        {
            var system = new LineRenderSystem();
            try
            {
                var original = new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default);
                var handle = system.AddPolyline(original);
                var bad = new LinePolyline(new[] { Vector3.zero, Vector3.up }, LineStyle.Default, LineSpace.Canvas);

                Assert.Throws<NotSupportedException>(() => system.UpdatePolyline(handle, bad));
                Assert.IsTrue(system.TryGetPolyline(handle, out var kept));
                CollectionAssert.AreEqual(original.Points, kept.Points);
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void LineMaterialFactory_CustomBlendMode_ThrowsNotSupported()
        {
            Assert.Throws<NotSupportedException>(() => LineMaterialFactory.BlendFactors(LineBlendMode.Custom));
        }

        [Test]
        public void Render_KeepsUploadedBytesFromRebuild()
        {
            var system = new LineRenderSystem();
            try
            {
                system.PreferredStrategy = GeometryStrategy.VertexExpansion;
                system.EnsureBackend();
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default, LineSpace.World2D));
                system.Render(new LineRenderPassContext());

                Assert.Greater(system.Stats.UploadedBytes, 0);
                Assert.AreEqual(1, system.Stats.RebuildCount);
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void GpuPickId_RoundTripsFull32BitHandleId()
        {
            var providerType = typeof(MUD.Modules.Lines.Picking.GpuIdPickingProvider);
            var encode = providerType.GetMethod("EncodeId", BindingFlags.NonPublic | BindingFlags.Static);
            var decode = providerType.GetMethod("DecodeId", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(encode);
            Assert.NotNull(decode);

            foreach (uint id in new[] { 1u, 0xFFFFFu, 0x100000u, 0x12345678u, 0xFFFFFFFFu })
            {
                var color = (Color)encode.Invoke(null, new object[] { id });
                uint decoded = (uint)decode.Invoke(null, new object[] { color });
                Assert.AreEqual(id, decoded, "handle id 0x" + id.ToString("X8"));
            }
        }

        [Test]
        public void CameraBakeBackends_DeclareWhetherCameraChangesInvalidateGeometry()
        {
            Assert.IsFalse(new VertexExpansionLineBackend().RequiresCameraBake);
            Assert.IsFalse(new ComputeLineBackend().RequiresCameraBake);
            Assert.IsFalse(new CpuMeshLineBackend().RequiresCameraBake);
            Assert.IsFalse(new SdfLineBackend().RequiresCameraBake);
        }

        [Test]
        public void CpuAndSdfBackends_RequireCameraBakeOnlyForCameraDependentContent()
        {
            var system = new LineRenderSystem();
            var cpu = new CpuMeshLineBackend();
            var sdf = new SdfLineBackend();
            try
            {
                var cpuShader = Shader.Find(LineMaterialFactory.ShaderLineUrp);
                var sdfShader = Shader.Find(LineMaterialFactory.ShaderSdfUrp);
                Assert.NotNull(cpuShader);
                Assert.NotNull(sdfShader);
                var cpuCtx = new LineBackendContext { LineShader = cpuShader };
                var sdfCtx = new LineBackendContext { LineShader = sdfShader };
                cpu.Initialize(in cpuCtx);
                sdf.Initialize(in sdfCtx);

                var worldStyle = LineStyle.Default;
                worldStyle.widthMode = WidthMode.World;
                var handle = system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, worldStyle, LineSpace.World2D));
                cpu.Rebuild(system);
                sdf.Rebuild(system);
                Assert.IsFalse(cpu.RequiresCameraBake, "2D world-width CPU geometry is camera independent.");
                Assert.IsFalse(sdf.RequiresCameraBake, "2D world-width SDF geometry is camera independent.");

                var pixelStyle = worldStyle;
                pixelStyle.widthMode = WidthMode.Pixel;
                system.UpdatePolyline(handle, new LinePolyline(new[] { Vector3.zero, Vector3.right }, pixelStyle, LineSpace.World2D));
                cpu.Rebuild(system);
                sdf.Rebuild(system);
                Assert.IsTrue(cpu.RequiresCameraBake);
                Assert.IsTrue(sdf.RequiresCameraBake);
            }
            finally
            {
                cpu.Dispose();
                sdf.Dispose();
                system.Dispose();
            }
        }

        [Test]
        public void Render_CameraChange_RebuildsOnlyCameraBakedBackends()
        {
            var cameraObjectA = new GameObject("CameraA");
            var cameraObjectB = new GameObject("CameraB");
            var system = new LineRenderSystem();
            try
            {
                var cameraA = cameraObjectA.AddComponent<Camera>();
                var cameraB = cameraObjectB.AddComponent<Camera>();

                var bakedBackend = new CameraProbeBackend { RequiresCameraBake = true };
                system.SetBackend(bakedBackend, default);
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default));
                system.Render(new LineRenderPassContext { Camera = cameraA, CameraPixelWidth = 100, CameraPixelHeight = 100 });
                Assert.AreEqual(1, bakedBackend.Rebuilds);
                system.Render(new LineRenderPassContext { Camera = cameraB, CameraPixelWidth = 100, CameraPixelHeight = 100 });
                Assert.AreEqual(2, bakedBackend.Rebuilds);

                var shaderBackend = new CameraProbeBackend { RequiresCameraBake = false };
                system.SetBackend(shaderBackend, default);
                system.AddPolyline(new LinePolyline(new[] { Vector3.up, Vector3.one }, LineStyle.Default));
                system.Render(new LineRenderPassContext { Camera = cameraA, CameraPixelWidth = 200, CameraPixelHeight = 200 });
                Assert.AreEqual(1, shaderBackend.Rebuilds);
                system.Render(new LineRenderPassContext { Camera = cameraB, CameraPixelWidth = 300, CameraPixelHeight = 300 });
                Assert.AreEqual(1, shaderBackend.Rebuilds);
            }
            finally
            {
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObjectA);
                UnityEngine.Object.DestroyImmediate(cameraObjectB);
            }
        }

        [Test]
        public void Render_ProjectionChange_RebuildsOnlyCameraBakedBackends()
        {
            var cameraObject = new GameObject("ProjectionCamera");
            var system = new LineRenderSystem();
            try
            {
                var camera = cameraObject.AddComponent<Camera>();
                camera.fieldOfView = 60f;
                var bakedBackend = new CameraProbeBackend { RequiresCameraBake = true };
                system.SetBackend(bakedBackend, default);
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default));
                system.Render(new LineRenderPassContext { Camera = camera, CameraPixelWidth = 100, CameraPixelHeight = 100 });
                Assert.AreEqual(1, bakedBackend.Rebuilds);

                camera.fieldOfView = 75f;
                system.Render(new LineRenderPassContext { Camera = camera, CameraPixelWidth = 100, CameraPixelHeight = 100 });
                Assert.AreEqual(2, bakedBackend.Rebuilds);

                var shaderBackend = new CameraProbeBackend { RequiresCameraBake = false };
                system.SetBackend(shaderBackend, default);
                system.AddPolyline(new LinePolyline(new[] { Vector3.up, Vector3.one }, LineStyle.Default));
                system.Render(new LineRenderPassContext { Camera = camera, CameraPixelWidth = 100, CameraPixelHeight = 100 });
                Assert.AreEqual(1, shaderBackend.Rebuilds);

                camera.fieldOfView = 60f;
                system.Render(new LineRenderPassContext { Camera = camera, CameraPixelWidth = 100, CameraPixelHeight = 100 });
                Assert.AreEqual(1, shaderBackend.Rebuilds);
            }
            finally
            {
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void SdfPreferred_With3DPixelWidth_ResolvesToVertexExpansion()
        {
            var system = new LineRenderSystem();
            bool prevIgnore = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            try
            {
                system.PreferredStrategy = GeometryStrategy.Sdf2D;
                var style = LineStyle.Default;
                style.widthMode = WidthMode.Pixel;
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.forward }, style, LineSpace.World3D));
                system.EnsureBackend();
                Assert.NotNull(system.Backend);
                Assert.AreEqual(GeometryStrategy.VertexExpansion, system.Backend.Strategy,
                    "3D pixel-width content must not use the world-space SDF ribbon.");
            }
            finally
            {
                LogAssert.ignoreFailingMessages = prevIgnore;
                system.Dispose();
            }
        }

        [Test]
        public void SdfPreferred_With2DPixelWidth_StaysSdf()
        {
            var system = new LineRenderSystem();
            try
            {
                system.PreferredStrategy = GeometryStrategy.Sdf2D;
                var style = LineStyle.Default;
                style.widthMode = WidthMode.Pixel;
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, style, LineSpace.World2D));
                system.EnsureBackend();
                Assert.NotNull(system.Backend);
                Assert.AreEqual(GeometryStrategy.Sdf2D, system.Backend.Strategy);
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void EnsureBackend_ShaderChange_RebuildsBackend()
        {
            var system = new LineRenderSystem();
            try
            {
                system.PreferredStrategy = GeometryStrategy.CpuMesh;
                var shaderA = Shader.Find(LineMaterialFactory.ShaderLineUrp);
                var shaderB = Shader.Find(LineMaterialFactory.ShaderVertexExpansionUrp);
                Assert.NotNull(shaderA);
                Assert.NotNull(shaderB);

                system.EnsureBackend(shaderA);
                var first = system.Backend;
                Assert.NotNull(first);

                system.EnsureBackend(shaderA);
                Assert.AreSame(first, system.Backend, "Unchanged shader must not rebuild.");

                system.EnsureBackend(shaderB);
                Assert.AreNotSame(first, system.Backend, "A different shader must rebuild the backend.");
            }
            finally
            {
                system.Dispose();
            }
        }

        [Test]
        public void Materials_AreReusedAcrossRebuilds()
        {
            var system = new LineRenderSystem();
            var backend = new CpuMeshLineBackend();
            try
            {
                backend.Initialize(new LineBackendContext { LineShader = Shader.Find(LineMaterialFactory.ShaderLineUrp) });
                var handle = system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, LineStyle.Default, LineSpace.World2D));
                backend.Rebuild(system);
                var first = FirstBatchMaterial(backend);
                Assert.NotNull(first);

                system.UpdatePolyline(handle, new LinePolyline(new[] { Vector3.zero, Vector3.up }, LineStyle.Default, LineSpace.World2D));
                backend.Rebuild(system);

                Assert.AreSame(first, FirstBatchMaterial(backend),
                    "Unchanged batch state must reuse the Material instead of recreating it.");
            }
            finally
            {
                backend.Dispose();
                system.Dispose();
            }
        }

        [Test]
        public void MultiCameraRebuild_KeepsThePreviousCameraResourcesAlive()
        {
            var cameraObjectA = new GameObject("CameraA");
            var cameraObjectB = new GameObject("CameraB");
            var system = new LineRenderSystem();
            try
            {
                var cameraA = cameraObjectA.AddComponent<Camera>();
                var cameraB = cameraObjectB.AddComponent<Camera>();
                var backend = new CpuMeshLineBackend();
                system.SetBackend(backend, new LineBackendContext { LineShader = Shader.Find(LineMaterialFactory.ShaderLineUrp) });
                var style = LineStyle.Default;
                style.widthMode = WidthMode.Pixel; // camera-baked: every camera change rebuilds
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, style, LineSpace.World2D));

                RenderCamera(system, cameraA, 100);
                var meshA = FirstBatchMesh(backend);
                var materialA = FirstBatchMaterial(backend);

                RenderCamera(system, cameraB, 200);
                Assert.AreNotSame(meshA, FirstBatchMesh(backend),
                    "The second camera in the same frame must not refill the mesh the first camera may still be drawing.");
                Assert.IsTrue(materialA != null, "The first camera's material must stay alive until its draw commands are done.");

                RenderCamera(system, cameraA, 100);
                RenderCamera(system, cameraB, 200);
                Assert.AreSame(meshA, FirstBatchMesh(backend), "Pooled meshes must be reused once their generation has drained.");
            }
            finally
            {
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObjectA);
                UnityEngine.Object.DestroyImmediate(cameraObjectB);
            }
        }

        [Test]
        public void Backends_DeclareXRayAndSdfCapabilities()
        {
            LineCapabilities xray = LineCapabilities.DepthTest | LineCapabilities.XRay;
            Assert.AreEqual(xray, new CpuMeshLineBackend().Capabilities & xray);
            Assert.AreEqual(xray, new VertexExpansionLineBackend().Capabilities & xray);
            Assert.AreEqual(xray, new ComputeLineBackend().Capabilities & xray);
            var sdf = new SdfLineBackend().Capabilities;
            Assert.AreEqual(xray | LineCapabilities.SdfShape | LineCapabilities.LocalTransform,
                sdf & (xray | LineCapabilities.SdfShape | LineCapabilities.LocalTransform));
        }

        [Test]
        public void CpuMeshBackend_XRayBatch_UsesDistinctOccludedAndVisibleMaterials()
        {
            var system = new LineRenderSystem();
            var backend = new CpuMeshLineBackend();
            try
            {
                var style = LineStyle.Default;
                style.depthMode = DepthMode.XRay;
                style.xrayOccludedColor = Color.red;
                style.xrayVisibleColor = Color.green;
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, style, LineSpace.World2D));
                var ctx = new LineBackendContext { LineShader = Shader.Find(LineMaterialFactory.ShaderLineUrp) };
                Assert.NotNull(ctx.LineShader);
                backend.Initialize(in ctx);
                backend.Rebuild(system);

                var batches = (System.Collections.IList)typeof(CpuMeshLineBackend)
                    .GetField("_batches", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(backend);
                Assert.AreEqual(1, batches.Count);
                var batch = batches[0];
                var batchType = batch.GetType();
                var occludedField = batchType.GetField("OccludedMaterial", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(occludedField, "XRay batches must own a separate occluded material.");
                var visible = (Material)batchType.GetField("Material", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(batch);
                var occluded = (Material)occludedField.GetValue(batch);
                Assert.NotNull(occluded);
                Assert.AreNotSame(visible, occluded);
                Assert.AreEqual((float)UnityEngine.Rendering.CompareFunction.LessEqual, visible.GetFloat(LineMaterialFactory.PidZTest));
                Assert.AreEqual((float)UnityEngine.Rendering.CompareFunction.Greater, occluded.GetFloat(LineMaterialFactory.PidZTest));
                Assert.AreEqual(Color.green, visible.GetColor(LineMaterialFactory.PidColorTint));
                Assert.AreEqual(Color.red, occluded.GetColor(LineMaterialFactory.PidColorTint));
            }
            finally
            {
                backend.Dispose();
                system.Dispose();
            }
        }

        [Test]
        public void ComputeBackend_SortsBatchesByRenderQueue()
        {
            var system = new LineRenderSystem();
            var backend = new ComputeLineBackend();
            try
            {
                var ctx = new LineBackendContext { LineShader = Shader.Find(LineMaterialFactory.ShaderComputeRenderUrp) };
                Assert.NotNull(ctx.LineShader);
                try { backend.Initialize(in ctx); }
                catch (NotSupportedException) { Assert.Ignore("Compute shaders unsupported on this platform."); }

                var high = LineStyle.Default;
                high.depthMode = DepthMode.Overlay;
                high.renderQueueOffset = 10;
                var low = LineStyle.Default;
                low.depthMode = DepthMode.Overlay;
                low.renderQueueOffset = 0;
                system.AddPolyline(new LinePolyline(new[] { Vector3.zero, Vector3.right }, high, LineSpace.World2D));
                system.AddPolyline(new LinePolyline(new[] { Vector3.up, Vector3.one }, low, LineSpace.World2D));
                backend.Rebuild(system);

                var batches = (System.Collections.IList)typeof(ComputeLineBackend)
                    .GetField("_batches", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(backend);
                Assert.AreEqual(2, batches.Count);
                var materialField = batches[0].GetType().GetField("Material", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                int firstQueue = ((Material)materialField.GetValue(batches[0])).renderQueue;
                int secondQueue = ((Material)materialField.GetValue(batches[1])).renderQueue;
                Assert.Less(firstQueue, secondQueue);
            }
            finally
            {
                backend.Dispose();
                system.Dispose();
            }
        }

        [Test]
        public void EnsureBackend_TotalFailure_DoesNotRetryOrLogEveryCall()
        {
            var system = new LineRenderSystem();
            var fakeShader = Shader.Find("Hidden/InternalErrorShader");
            Assert.NotNull(fakeShader);
            int warnings = 0;
            Application.LogCallback handler = (condition, stackTrace, type) =>
            {
                if (type == LogType.Warning || type == LogType.Error) warnings++;
            };
            bool prevIgnore = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            Application.logMessageReceived += handler;
            try
            {
                system.PreferredStrategy = GeometryStrategy.CpuMesh;
                system.EnsureBackend(fakeShader);
                int afterFirst = warnings;
                Assert.Greater(afterFirst, 0, "First failure should be reported.");
                Assert.IsTrue(system.Backend == null);

                system.EnsureBackend(fakeShader);
                Assert.AreEqual(afterFirst, warnings, "Repeated EnsureBackend after failure must not retry/log.");
            }
            finally
            {
                Application.logMessageReceived -= handler;
                LogAssert.ignoreFailingMessages = prevIgnore;
                system.Dispose();
            }
        }

        [Test]
        public void SdfPixelWidth_JointVertices_ShareTheSameHalfWidth()
        {
            var cameraObject = new GameObject("SdfWidthCamera");
            var system = new LineRenderSystem();
            try
            {
                var camera = CreateTestCamera(cameraObject, new Vector3(0f, 0f, -10f));
                var backend = InitializeSdfBackend(system);
                var style = LineStyle.Default;
                style.width = 8f;
                style.widthMode = WidthMode.Pixel;
                style.joinMode = LineJoinMode.Round; // no miter piece: this test checks segment vertex widths
                var points = new[] { new Vector3(-1f, 0f, 0f), new Vector3(0f, 0f, 2f), new Vector3(1f, 0f, 5f) };
                system.AddPolyline(new LinePolyline(points, style, LineSpace.World3D));
                RenderWithCamera(system, camera);

                var uv0 = ReadUvs(GetSdfMesh(backend), 0);
                // Four vertices per segment: end joint of segment 0 vs start joint of segment 1.
                Assert.AreEqual(uv0[2].z, uv0[4].z, 1e-5f, "Both segments must agree on the half width at the shared joint.");
                Assert.AreEqual(uv0[3].z, uv0[5].z, 1e-5f, "Both segments must agree on the half width at the shared joint.");
            }
            finally
            {
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void SdfMiterJoin_ExtendsBeyondTheRoundJoin()
        {
            var camGO = new GameObject("SdfMiterCam");
            var system = new LineRenderSystem();
            RenderTexture rt = null;
            Texture2D miterTex = null;
            Texture2D roundTex = null;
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
                    Assert.Ignore("SDF backend unavailable.");

                var points = new[] { new Vector3(-0.5f, 0, 0), Vector3.zero, new Vector3(0, 0.5f, 0) };
                var style = LineStyle.Default;
                style.width = 20f;
                style.widthMode = WidthMode.Pixel;
                style.joinMode = LineJoinMode.Miter;
                style.capMode = LineCapMode.Butt;
                style.depthMode = DepthMode.Overlay;
                style.blendMode = LineBlendMode.Opaque;

                miterTex = RenderLineToTexture(system, cam, points, style, ref rt, ref cmd);
                var roundStyle = style;
                roundStyle.joinMode = LineJoinMode.Round;
                roundTex = RenderLineToTexture(system, cam, points, roundStyle, ref rt, ref cmd);

                // 12px out along the outer bisector: past the round join (half width 10px),
                // inside the miter (10px * sqrt(2) = 14.1px).
                Assert.Greater(miterTex.GetPixel(58, 41).r, 0.5f, "Miter join must fill the wedge beyond the round join.");
                Assert.Less(roundTex.GetPixel(58, 41).r, 0.1f, "Round join must not reach past the half width.");
            }
            finally
            {
                RenderTexture.active = prevActive;
                if (miterTex != null) UnityEngine.Object.DestroyImmediate(miterTex);
                if (roundTex != null) UnityEngine.Object.DestroyImmediate(roundTex);
                if (cmd != null) cmd.Dispose();
                if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(camGO);
            }
        }

        private static Texture2D RenderLineToTexture(LineRenderSystem system, Camera cam, Vector3[] points, in LineStyle style,
            ref RenderTexture rt, ref CommandBuffer cmd)
        {
            system.Clear();
            system.AddPolyline(new LinePolyline(points, style, LineSpace.World2D));
            if (rt == null) { rt = new RenderTexture(100, 100, 24, RenderTextureFormat.ARGB32); rt.Create(); }
            if (cmd == null) cmd = new CommandBuffer { name = "SdfMiterTest" };
            cmd.Clear();
            cmd.SetRenderTarget(rt);
            cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
            cmd.ClearRenderTarget(true, true, Color.black, 1f);
            system.Render(cmd, cam);
            Graphics.ExecuteCommandBuffer(cmd);
            RenderTexture.active = rt;
            var tex = new Texture2D(100, 100, TextureFormat.RGBA32, false, false);
            tex.ReadPixels(new Rect(0, 0, 100, 100), 0, 0, false);
            tex.Apply(false, false);
            return tex;
        }

        [Test]
        public void VertexExpansion_MiterJoin_FillsTheWedge()
        {
            var camGO = new GameObject("VeMiterCam");
            var system = new LineRenderSystem();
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

                system.PreferredStrategy = GeometryStrategy.VertexExpansion;
                system.EnsureBackend();
                if (system.Backend == null || system.Backend.Strategy != GeometryStrategy.VertexExpansion)
                    Assert.Ignore("Vertex expansion backend unavailable.");

                var points = new[] { new Vector3(-0.5f, 0, 0), Vector3.zero, new Vector3(0, 0.5f, 0) };
                var style = LineStyle.Default;
                style.width = 20f;
                style.widthMode = WidthMode.Pixel;
                style.joinMode = LineJoinMode.Miter;
                style.capMode = LineCapMode.Butt;
                style.depthMode = DepthMode.Overlay;
                style.blendMode = LineBlendMode.Opaque;

                tex = RenderLineToTexture(system, cam, points, style, ref rt, ref cmd);
                // 12px out along the outer bisector: inside the miter (14.1px), the wedge
                // between the two outer edges used to be a hole.
                Assert.Greater(tex.GetPixel(58, 41).r, 0.5f, "Miter join must fill the wedge between the outer edges.");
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
        public void Sdf3DSolidButtCaps_AddsNoDiscs()
        {
            var cameraObject = new GameObject("SdfDiscCamera");
            var system = new LineRenderSystem();
            try
            {
                var camera = CreateTestCamera(cameraObject, new Vector3(0f, 0f, -10f));
                var backend = InitializeSdfBackend(system);
                var style = LineStyle.Default;
                style.width = 2f;
                style.widthMode = WidthMode.World;
                style.capMode = LineCapMode.Butt;
                style.joinMode = LineJoinMode.Round; // no extra miter piece: this test checks caps/discs
                var points = new[] { Vector3.zero, new Vector3(1f, 0f, 0f), new Vector3(1f, 1f, 0f) };
                system.AddPolyline(new LinePolyline(points, style, LineSpace.World3D));
                RenderWithCamera(system, camera);

                var mesh = GetSdfMesh(backend);
                Assert.AreEqual(8, mesh.vertexCount);
                Assert.AreEqual(12, mesh.triangles.Length);
                Assert.AreEqual(0, DiscVertexIndices(mesh).Count, "Joints are covered by the min-SDF union; butt caps need no disc.");
            }
            finally
            {
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void Sdf3DSolidRoundCaps_AddsEndpointDiscs()
        {
            var cameraObject = new GameObject("SdfDiscCamera");
            var system = new LineRenderSystem();
            try
            {
                var camera = CreateTestCamera(cameraObject, new Vector3(0f, 0f, -10f));
                var backend = InitializeSdfBackend(system);
                var style = LineStyle.Default;
                style.width = 4f;
                style.widthMode = WidthMode.Pixel;
                style.capMode = LineCapMode.Round;
                style.joinMode = LineJoinMode.Round; // no extra miter piece: this test checks caps/discs
                var points = new[] { Vector3.zero, new Vector3(1f, 0f, 0f), new Vector3(1f, 1f, 0f) };
                system.AddPolyline(new LinePolyline(points, style, LineSpace.World3D));
                RenderWithCamera(system, camera);

                var mesh = GetSdfMesh(backend);
                Assert.AreEqual(16, mesh.vertexCount);
                var discIndices = DiscVertexIndices(mesh);
                Assert.AreEqual(8, discIndices.Count, "Round caps add exactly two endpoint discs.");
                for (int group = 0; group < discIndices.Count; group += 4)
                {
                    var disc = discIndices[group];
                    var vertices = ReadVertices(mesh);
                    var center = DiscCenter(vertices, disc);
                    var expectedPoint = default(Vector3);
                    float best = float.MaxValue;
                    foreach (var p in points)
                    {
                        float d = Vector3.Distance(p, center);
                        if (d < best) { best = d; expectedPoint = p; }
                    }
                    Assert.Less(best, 1e-4f, "Each disc must be centered on a polyline vertex.");
                    float halfW = style.width * 0.5f * LineClipUtil.WorldUnitsPerPixel(camera, expectedPoint);
                    AssertDisc(mesh, discIndices, group, camera, expectedPoint, halfW);
                }
            }
            finally
            {
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void Sdf3DClosedSolid_AddsNoDiscs()
        {
            var cameraObject = new GameObject("SdfDiscCamera");
            var system = new LineRenderSystem();
            try
            {
                var camera = CreateTestCamera(cameraObject, new Vector3(0f, 0f, -10f));
                var backend = InitializeSdfBackend(system);
                var style = LineStyle.Default;
                style.width = 2f;
                style.widthMode = WidthMode.World;
                style.capMode = LineCapMode.Butt;
                style.joinMode = LineJoinMode.Round; // no extra miter piece: this test checks discs
                var points = new[] { Vector3.zero, new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f) };
                system.AddPolyline(new LinePolyline(points, style, LineSpace.World3D, true));
                RenderWithCamera(system, camera);

                var mesh = GetSdfMesh(backend);
                Assert.AreEqual(12, mesh.vertexCount);
                Assert.AreEqual(0, DiscVertexIndices(mesh).Count, "A closed polyline has no endpoints and needs no discs.");
            }
            finally
            {
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void Sdf2DSolid_DoesNotAddDiscs()
        {
            var cameraObject = new GameObject("SdfDiscCamera");
            var system = new LineRenderSystem();
            try
            {
                var camera = CreateTestCamera(cameraObject, new Vector3(0f, 0f, -10f));
                var backend = InitializeSdfBackend(system);
                var style = LineStyle.Default;
                style.width = 2f;
                style.widthMode = WidthMode.World;
                style.capMode = LineCapMode.Round;
                style.joinMode = LineJoinMode.Round; // no extra miter piece: this test checks discs
                var points = new[] { Vector3.zero, new Vector3(1f, 0f, 0f), new Vector3(1f, 1f, 0f) };
                system.AddPolyline(new LinePolyline(points, style, LineSpace.World2D));
                RenderWithCamera(system, camera);

                var mesh = GetSdfMesh(backend);
                Assert.AreEqual(8, mesh.vertexCount);
                Assert.AreEqual(0, DiscVertexIndices(mesh).Count);
            }
            finally
            {
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void Sdf3DDashed_DoesNotAddDiscs()
        {
            var cameraObject = new GameObject("SdfDiscCamera");
            var system = new LineRenderSystem();
            try
            {
                var camera = CreateTestCamera(cameraObject, new Vector3(0f, 0f, -10f));
                var backend = InitializeSdfBackend(system);
                var style = LineStyle.Default;
                style.width = 2f;
                style.widthMode = WidthMode.World;
                style.capMode = LineCapMode.Round;
                style.dashLength = 1f;
                style.gapLength = 1f;
                var points = new[] { Vector3.zero, new Vector3(1f, 0f, 0f), new Vector3(1f, 1f, 0f) };
                system.AddPolyline(new LinePolyline(points, style, LineSpace.World3D));
                RenderWithCamera(system, camera);

                var mesh = GetSdfMesh(backend);
                Assert.Greater(mesh.vertexCount, 8, "Dashes are split into several runs on the CPU.");
                Assert.AreEqual(0, DiscVertexIndices(mesh).Count);
            }
            finally
            {
                system.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        private static Camera CreateTestCamera(GameObject cameraObject, Vector3 position)
        {
            var camera = cameraObject.AddComponent<Camera>();
            camera.transform.position = position;
            camera.fieldOfView = 60f;
            return camera;
        }

        private static SdfLineBackend InitializeSdfBackend(LineRenderSystem system)
        {
            var backend = new SdfLineBackend();
            var context = new LineBackendContext { LineShader = Shader.Find(LineMaterialFactory.ShaderSdfUrp) };
            Assert.NotNull(context.LineShader);
            backend.Initialize(in context);
            system.SetBackend(backend, default);
            return backend;
        }

        private static void RenderWithCamera(LineRenderSystem system, Camera camera)
        {
            system.Render(new LineRenderPassContext { Camera = camera, CameraPixelWidth = 100, CameraPixelHeight = 100 });
        }

        private static Mesh GetSdfMesh(SdfLineBackend backend)
        {
            var batches = (System.Collections.IList)typeof(SdfLineBackend)
                .GetField("_batches", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(backend);
            Assert.AreEqual(1, batches.Count);
            var batch = batches[0];
            return (Mesh)batch.GetType().GetField("Mesh", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(batch);
        }

        private static List<Vector3> ReadVertices(Mesh mesh)
        {
            var vertices = new List<Vector3>();
            mesh.GetVertices(vertices);
            return vertices;
        }

        private static List<Vector4> ReadUvs(Mesh mesh, int channel)
        {
            var uvs = new List<Vector4>();
            mesh.GetUVs(channel, uvs);
            return uvs;
        }

        private static List<int> DiscVertexIndices(Mesh mesh)
        {
            var uv7 = ReadUvs(mesh, 7);
            var indices = new List<int>();
            for (int i = 0; i < uv7.Count; i++)
                if (uv7[i].z > 0.5f) indices.Add(i);
            return indices;
        }

        private static Vector3 DiscCenter(List<Vector3> vertices, int start)
        {
            return (vertices[start] + vertices[start + 1] + vertices[start + 2] + vertices[start + 3]) * 0.25f;
        }

        private static void AssertDisc(Mesh mesh, List<int> discIndices, int group, Camera camera, Vector3 expectedCenter, float expectedHalfWidth)
        {
            var vertices = ReadVertices(mesh);
            var uv0 = ReadUvs(mesh, 0);
            var uv1 = ReadUvs(mesh, 1);
            var uv7 = ReadUvs(mesh, 7);
            int start = discIndices[group];
            AssertVectorClose(expectedCenter, DiscCenter(vertices, start), 1e-4f);
            Assert.AreEqual(expectedHalfWidth, uv0[start].z, 1e-4f);
            float expectedExtent = expectedHalfWidth + 2f * LineClipUtil.WorldUnitsPerPixel(camera, expectedCenter);
            Assert.AreEqual(expectedExtent, uv1[start].x, 1e-4f);
            Assert.Greater(uv7[start].z, 0.5f);
            var forward = camera.transform.forward;
            for (int k = 0; k < 4; k++)
            {
                int idx = start + k;
                Assert.Less(Mathf.Abs(Vector3.Dot(vertices[idx] - expectedCenter, forward)), 1e-4f, "Disc quad must face the camera.");
                Assert.AreNotEqual(Vector3.zero, vertices[idx] - expectedCenter, "Disc quad must have non-zero area.");
            }
        }

        private static void AssertVectorClose(Vector3 expected, Vector3 actual, float tolerance)
        {
            Assert.Less(Vector3.Distance(expected, actual), tolerance, $"Expected {expected}, got {actual}.");
        }

        private static void RenderCamera(LineRenderSystem system, Camera camera, int pixelSize)
        {
            system.Render(new LineRenderPassContext
            {
                Camera = camera,
                CameraPixelWidth = pixelSize,
                CameraPixelHeight = pixelSize,
            });
        }

        private static Mesh FirstBatchMesh(ILineRenderBackend backend)
        {
            var batch = FirstBatch(backend);
            return (Mesh)batch.GetType().GetField("Mesh", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(batch);
        }

        private static Material FirstBatchMaterial(ILineRenderBackend backend)
        {
            var batch = FirstBatch(backend);
            return (Material)batch.GetType().GetField("Material", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(batch);
        }

        private static object FirstBatch(ILineRenderBackend backend)
        {
            var batches = (System.Collections.IList)backend.GetType()
                .GetField("_batches", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(backend);
            Assert.Greater(batches.Count, 0);
            return batches[0];
        }

        private sealed class CameraProbeBackend : ILineRenderBackend
        {
            public bool RequiresCameraBake { get; set; }
            public int Rebuilds;
            public string Name => "Camera Probe";
            public GeometryStrategy Strategy => GeometryStrategy.CpuMesh;
            public LineCapabilities Capabilities => LineCapabilities.None;
            public void Initialize(in LineBackendContext context) { }
            public void Rebuild(LineRenderSystem system) { Rebuilds++; }
            public void Render(in LineRenderPassContext context, LineRenderSystem system) { }
            public void Dispose() { }
        }
    }
}
