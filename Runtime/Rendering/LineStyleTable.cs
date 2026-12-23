using System;
using System.Collections.Generic;
using UnityEngine;

namespace MUD.Modules.Lines
{
    /// <summary>
    /// GPU-friendly packed line style. 96 bytes, aligned for StructuredBuffer.
    /// </summary>
    public struct GpuLineStyle
    {
        public Vector4 Color;           // rgba
        public Vector4 Dash;            // x=dashLen, y=gapLen, z=offset, w=dashSpace
        public Vector4 XRayOccluded;    // rgba
        public Vector4 XRayVisible;     // rgba
        public float Width;
        public float WidthMode;         // 0=pixel,1=world
        public float MiterLimit;
        public float RenderQueueOffset;
        public float CapMode;
        public float JoinMode;
        public float DepthMode;
        public float BlendMode;

        public static int Stride => sizeof(float) * 24; // 96 bytes

        public static GpuLineStyle FromStyle(in LineStyle s)
        {
            return new GpuLineStyle
            {
                Color = s.color,
                Dash = new Vector4(s.dashLength, s.gapLength, s.dashOffset, (float)s.dashSpace),
                XRayOccluded = s.xrayOccludedColor,
                XRayVisible = s.xrayVisibleColor,
                Width = Mathf.Max(0.01f, s.width),
                WidthMode = s.widthMode == MUD.Modules.Lines.WidthMode.Pixel ? 0f : 1f,
                MiterLimit = Mathf.Max(1f, s.miterLimit),
                RenderQueueOffset = s.renderQueueOffset,
                CapMode = (float)s.capMode,
                JoinMode = (float)s.joinMode,
                DepthMode = (float)s.depthMode,
                BlendMode = (float)s.blendMode,
            };
        }
    }

    /// <summary>
    /// Builds and manages a GPU style table buffer. Styles are deduplicated by equality.
    /// </summary>
    public sealed class LineStyleTable : IDisposable
    {
        private readonly List<LineStyle> _styles = new List<LineStyle>();
        private readonly Dictionary<LineStyle, int> _lookup = new Dictionary<LineStyle, int>();
        private GraphicsBuffer _buffer;
        private GpuLineStyle[] _gpuData;
        private bool _dirty;
        private bool _bufferUnsupported;

        public int Count => _styles.Count;
        public GraphicsBuffer Buffer => _buffer;

        public int AddOrGet(in LineStyle style)
        {
            if (_lookup.TryGetValue(style, out int idx)) return idx;
            idx = _styles.Count;
            _styles.Add(style);
            _lookup.Add(style, idx);
            _dirty = true;
            return idx;
        }

        public void Clear()
        {
            _styles.Clear();
            _lookup.Clear();
            _dirty = true;
        }

        // Returns bytes uploaded this call (count * stride); 0 when nothing changed or the buffer is unsupported.
        public int EnsureUploaded()
        {
            if (_bufferUnsupported) return 0;
            if (!_dirty && _buffer != null) return 0;
            if (_styles.Count == 0)
            {
                ReleaseBuffer();
                _dirty = false;
                return 0;
            }

            if (_gpuData == null || _gpuData.Length < _styles.Count)
                _gpuData = new GpuLineStyle[Mathf.NextPowerOfTwo(Mathf.Max(4, _styles.Count))];

            for (int i = 0; i < _styles.Count; i++)
                _gpuData[i] = GpuLineStyle.FromStyle(_styles[i]);

            int needed = _gpuData.Length;
            try
            {
                if (_buffer == null || _buffer.count != needed)
                {
                    ReleaseBuffer();
                    _buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, needed, GpuLineStyle.Stride);
                }
                _buffer.SetData(_gpuData, 0, 0, _styles.Count);
            }
            catch (Exception)
            {
                // Structured buffers are unavailable on some GLES/WebGL targets: fall back to per-vertex style.
                ReleaseBuffer();
                _bufferUnsupported = true;
                _dirty = false;
                return 0;
            }
            _dirty = false;
            return _styles.Count * GpuLineStyle.Stride;
        }

        public void Dispose()
        {
            ReleaseBuffer();
            _styles.Clear();
            _lookup.Clear();
            _gpuData = null;
        }

        private void ReleaseBuffer()
        {
            _buffer?.Dispose();
            _buffer = null;
        }
    }
}
