using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines
{
    public struct LineBackendContext
    {
        public Shader LineShader;
        public ComputeShader CullComputeShader;
        public ILinePlatformCapabilities Capabilities;
    }

    public struct LineRenderPassContext
    {
        public ScriptableRenderContext RenderContext;
        public CommandBuffer CommandBuffer;
        public Camera Camera;
        public int CameraPixelWidth;
        public int CameraPixelHeight;
        public Matrix4x4 ViewMatrix;
        public Matrix4x4 ProjectionMatrix;
        public bool HasScissorRect;
        public Rect ScissorRectPixel;
    }

    public interface ILineRenderBackend : IDisposable
    {
        string Name { get; }
        GeometryStrategy Strategy { get; }
        /// <summary>Descriptive metadata for tools and tests; the resolver does not select on it.</summary>
        LineCapabilities Capabilities { get; }
        /// <summary>True when pixel widths or near-plane clipping are baked into vertices at rebuild time.</summary>
        bool RequiresCameraBake { get; }
        void Initialize(in LineBackendContext context);
        void Rebuild(LineRenderSystem system);
        void Render(in LineRenderPassContext context, LineRenderSystem system);
    }
}
