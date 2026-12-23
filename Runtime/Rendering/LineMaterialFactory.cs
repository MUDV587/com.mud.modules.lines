using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines
{
    /// <summary>
    /// Single source of truth for line material setup: blending, depth, queue, style table, tint, viewport.
    /// Every backend builds materials through here so rendering stays consistent and concise.
    /// </summary>
    /// <summary>
    /// One Material (plus its XRay occluded twin) per batch key, reused across rebuilds.
    /// Materials live until the owning backend is disposed; draw-time state (viewport, style
    /// table binding) is refreshed on every draw, so reuse is safe after a rebuild.
    /// </summary>
    internal sealed class LineMaterialCache : IDisposable
    {
        private struct Entry { public Material Visible; public Material Occluded; }

        private readonly Shader _shader;
        private readonly LineStyleTable _styleTable;
        private readonly Dictionary<LineBatchKey, Entry> _cache = new Dictionary<LineBatchKey, Entry>();

        public LineMaterialCache(Shader shader, LineStyleTable styleTable)
        {
            _shader = shader;
            _styleTable = styleTable;
        }

        public void Get(in LineBatchKey key, out Material visible, out Material occluded)
        {
            if (_cache.TryGetValue(key, out var entry))
            {
                visible = entry.Visible;
                occluded = entry.Occluded;
                return;
            }
            visible = LineMaterialFactory.Create(_shader, "MUD.Line.Mat", key, _styleTable);
            occluded = key.DepthMode == DepthMode.XRay
                ? LineMaterialFactory.CreateOccluded(_shader, "MUD.Line.Occluded", key, _styleTable)
                : null;
            _cache.Add(key, new Entry { Visible = visible, Occluded = occluded });
        }

        public void Dispose()
        {
            foreach (var entry in _cache.Values)
            {
                LineObjectUtility.Destroy(entry.Visible);
                LineObjectUtility.Destroy(entry.Occluded);
            }
            _cache.Clear();
        }
    }

    public static class LineMaterialFactory
    {
        public const string ShaderLineUrp = "MUD/Lines/LineURP";
        public const string ShaderVertexExpansionUrp = "MUD/Lines/LineVertexExpansionURP";
        public const string ShaderSdfUrp = "MUD/Lines/LineSdfURP";
        public const string ShaderComputeRenderUrp = "MUD/Lines/LineComputeRenderURP";
        public const string ShaderIdUrp = "MUD/Lines/LineIdURP";

        public const int BaseTransparentQueue = (int)RenderQueue.Transparent;

        public const string PidSrcBlend = "_SrcBlend";
        public const string PidDstBlend = "_DstBlend";
        public const string PidZTest = "_ZTest";
        public const string PidZWrite = "_ZWrite";
        public const string PidCull = "_Cull";
        public const string PidViewportSize = "_ViewportSize";
        public const string PidColorTint = "_ColorTint";
        public const string PidUseStyleTable = "_UseStyleTable";
        public const string PidStyleTable = "_StyleTable";
        public const string PidPremultiplyColor = "_PremultiplyColor";
        public const string KeywordDashed = "_LINE_DASHED";

        public static Material Create(Shader shader, string name, in LineBatchKey key, LineStyleTable styleTable)
        {
            var mat = new Material(shader) { name = name };
            ApplyMaterialState(mat, key.BlendMode, key.DepthMode, key.RenderQueueOffset);
            SetDashed(mat, key.Dashed);
            if (key.DepthMode == DepthMode.XRay)
            {
                mat.SetFloat(PidZTest, (float)CompareFunction.LessEqual);
                SetColorTint(mat, key.XRayVisibleColor);
            }
            else
            {
                SetColorTint(mat, Color.white);
            }
            BindStyleTable(mat, styleTable);
            return mat;
        }

        /// <summary>XRay occluded pass uses its own material because CommandBuffer draws share material state.</summary>
        public static Material CreateOccluded(Shader shader, string name, in LineBatchKey key, LineStyleTable styleTable)
        {
            var mat = Create(shader, name, key, styleTable);
            mat.SetFloat(PidZTest, (float)CompareFunction.Greater);
            SetColorTint(mat, key.XRayOccludedColor);
            return mat;
        }

        public static void ApplyMaterialState(Material mat, LineBlendMode blendMode, DepthMode depthMode, int renderQueueOffset = 0)
        {
            (BlendMode src, BlendMode dst) = BlendFactors(blendMode);
            mat.SetFloat(PidSrcBlend, (float)src);
            mat.SetFloat(PidDstBlend, (float)dst);

            switch (depthMode)
            {
                case DepthMode.Overlay:
                case DepthMode.XRay:
                    mat.SetFloat(PidZTest, (float)CompareFunction.Always);
                    break;
                default:
                    mat.SetFloat(PidZTest, (float)CompareFunction.LessEqual);
                    break;
            }

            mat.SetFloat(PidZWrite, 0f);
            mat.SetFloat(PidCull, (float)CullMode.Off);
            // Straight-alpha input is converted to premultiplied in the shader, so blending is always One/OneMinusSrcAlpha.
            mat.SetFloat(PidPremultiplyColor, blendMode == LineBlendMode.StraightAlpha ? 1f : 0f);
            mat.renderQueue = BaseTransparentQueue + renderQueueOffset;
        }

        public static (BlendMode src, BlendMode dst) BlendFactors(LineBlendMode blendMode) => blendMode switch
        {
            // StraightAlpha is converted to premultiplied in the shader.
            LineBlendMode.PremultipliedAlpha or LineBlendMode.StraightAlpha => (BlendMode.One, BlendMode.OneMinusSrcAlpha),
            LineBlendMode.Additive => (BlendMode.One, BlendMode.One),
            LineBlendMode.Opaque => (BlendMode.One, BlendMode.Zero),
            _ => throw new NotSupportedException($"LineBlendMode.{blendMode} is not supported."),
        };

        public static void SetDashed(Material mat, bool dashed)
        {
            if (dashed) mat.EnableKeyword(KeywordDashed);
            else mat.DisableKeyword(KeywordDashed);
        }

        public static void SetColorTint(Material mat, Color tint) => mat.SetColor(PidColorTint, tint);
        public static void SetViewport(Material mat, Vector4 viewport) => mat.SetVector(PidViewportSize, viewport);

        public static void BindStyleTable(Material mat, LineStyleTable styleTable)
        {
            bool has = styleTable != null && styleTable.Buffer != null;
            mat.SetFloat(PidUseStyleTable, has ? 1f : 0f);
            if (has) mat.SetBuffer(PidStyleTable, styleTable.Buffer);
        }

        /// <summary>Draws the visible pass, preceded by the occluded pass when occludedMaterial is given.</summary>
        public static void DrawMesh(CommandBuffer cmd, Mesh mesh, Material material, Material occludedMaterial,
            Vector4 viewport, LineStyleTable styleTable, ref int drawCalls)
        {
            if (mesh == null || material == null) return;

            if (occludedMaterial != null)
            {
                SetViewport(occludedMaterial, viewport);
                BindStyleTable(occludedMaterial, styleTable);
                cmd.DrawMesh(mesh, Matrix4x4.identity, occludedMaterial, 0, 0);
                drawCalls++;
            }

            SetViewport(material, viewport);
            BindStyleTable(material, styleTable);
            cmd.DrawMesh(mesh, Matrix4x4.identity, material, 0, 0);
            drawCalls++;
        }
    }
}
