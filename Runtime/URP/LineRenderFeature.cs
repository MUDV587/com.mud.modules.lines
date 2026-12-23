using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace MUD.Modules.Lines.URP
{
    public sealed class LineRenderFeature : ScriptableRendererFeature
    {
        [System.Serializable]
        public class Settings
        {
            public RenderPassEvent renderPassEvent = RenderPassEvent.AfterRenderingTransparents;

            [Header("Shaders (assign in the Renderer asset)")]
            public Shader cpuShader;
            public Shader vertexExpansionShader;
            public Shader sdfShader;
            public Shader computeShader;
            public ComputeShader computeCullShader;

            [Header("Backend")]
            public GeometryStrategy preferredStrategy = GeometryStrategy.VertexExpansion;
            public bool renderSceneView = true;
            public bool renderGameView = true;
        }

        public Settings settings = new Settings();
        private LineRenderPass _pass;

        public override void Create()
        {
            _pass = new LineRenderPass(settings)
            {
                renderPassEvent = settings.renderPassEvent,
            };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var cameraType = renderingData.cameraData.cameraType;
            bool allowed = (cameraType == CameraType.Game && settings.renderGameView)
                           || (cameraType == CameraType.SceneView && settings.renderSceneView)
                           || cameraType == CameraType.Reflection;
            if (!allowed) return;

            _pass.Setup(settings);
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.Dispose();
            _pass = null;
        }

        private sealed class LineRenderPass : ScriptableRenderPass
        {
            private Settings _settings;
            private readonly ProfilingSampler _profilingSampler = new ProfilingSampler("MUD Line Render");

            public LineRenderPass(Settings settings)
            {
                _settings = settings;
            }

            public void Setup(Settings settings)
            {
                _settings = settings;
                renderPassEvent = settings.renderPassEvent;
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                var camera = renderingData.cameraData.camera;
                if (camera == null) return;

                var system = LineRenderSystem.Default;
                system.SeedStrategyFromFeature(_settings.preferredStrategy);
                Shader shader = SelectShader(system.PreferredStrategy);
                system.EnsureBackend(shader, _settings.computeCullShader);

                var cmd = CommandBufferPool.Get("MUD.LineRender");
                using (new ProfilingScope(cmd, _profilingSampler))
                {
                    var passCtx = new LineRenderPassContext
                    {
                        RenderContext = context,
                        CommandBuffer = cmd,
                        Camera = camera,
                        CameraPixelWidth = camera.scaledPixelWidth > 0 ? camera.scaledPixelWidth : (camera.pixelWidth > 0 ? camera.pixelWidth : Screen.width),
                        CameraPixelHeight = camera.scaledPixelHeight > 0 ? camera.scaledPixelHeight : (camera.pixelHeight > 0 ? camera.pixelHeight : Screen.height),
                        ViewMatrix = camera.worldToCameraMatrix,
                        ProjectionMatrix = camera.projectionMatrix,
                    };
                    system.Render(passCtx);
                }

                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
            }

            private Shader SelectShader(GeometryStrategy strategy) => strategy switch
            {
                GeometryStrategy.CpuMesh => _settings.cpuShader,
                GeometryStrategy.Sdf2D => _settings.sdfShader,
                GeometryStrategy.ComputeExpansion => _settings.computeShader,
                _ => _settings.vertexExpansionShader,
            };

            public void Dispose() { }
        }
    }
}
