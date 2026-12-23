using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines
{
    /// <summary>
    /// Compute culling + indirect draw backend. CPU uploads one segment per polyline edge;
    /// the GPU culls segments and the render shader expands screen-space bodies (mitered corners,
    /// split halves for bevel/round joins), join fills and caps.
    /// </summary>
    public sealed class ComputeLineBackend : ILineRenderBackend
    {
        private struct GpuSegment
        {
            public Vector3 a; public float arcFlag;       // 0=world/style arcs, 1=arcs already in screen pixels
            public Vector3 b; public float styleIndex;
            public Vector4 color;
            public Vector4 widthArc; // halfW,widthMode,arcA,arcB
            public Vector4 dash;
            public Vector4 extra0;   // prev.xyz, joinModeAtA (0 none,1 miter,2 bevel,3 round)
            public Vector4 extra1;   // next.xyz, joinModeAtB
            public Vector4 extra2;   // capMode,hasPrev,hasNext,isClosed
            public static int Stride => sizeof(float) * 32;
        }

        private sealed class DrawBatch
        {
            public ComputeBuffer SegmentBuffer;
            public ComputeBuffer VisibleBuffer;
            public ComputeBuffer ArgsBuffer;
            public Material Material;
            public Material OccludedMaterial;
            public MaterialPropertyBlock Properties;
            public int SegmentCount;
            public int VertexCount;
            public float MiterPadding;
            public DepthMode DepthMode;
        }

        private readonly List<DrawBatch> _batches = new List<DrawBatch>();
        private readonly List<DrawBatch> _retiredBatches = new List<DrawBatch>();
        private readonly LineSnapshotGrouper _grouper = new LineSnapshotGrouper();
        private readonly List<GpuSegment> _tmpSegments = new List<GpuSegment>(1024);
        private readonly Vector4[] _planeVecs = new Vector4[6];
        private readonly Plane[] _planes = new Plane[6];
        private ComputeShader _cullShader;
        private int _cullKernel = -1;
        private Shader _renderShader;
        private LineMaterialCache _materials;
        private readonly LineStyleTable _styleTable = new LineStyleTable();
        private Vector3[] _pts = Array.Empty<Vector3>();
        private int[] _joinModes = Array.Empty<int>();
        private int _tmpMaxVerts;
        private float _tmpMaxMiter;
        private bool _screenDashBaked;
        private bool _screenDashUsed;

        private const int JoinNone = 0;
        private const int JoinMiter = 1;
        private const int JoinBevel = 2;
        private const int JoinRound = 3;



        public string Name => "Compute/Indirect";
        public GeometryStrategy Strategy => GeometryStrategy.ComputeExpansion;
        public LineCapabilities Capabilities =>
            LineCapabilities.PixelWidth | LineCapabilities.WorldWidth | LineCapabilities.AnalyticAA |
            LineCapabilities.RoundCap | LineCapabilities.RoundJoin | LineCapabilities.DashedLine |
            LineCapabilities.DepthTest | LineCapabilities.XRay | LineCapabilities.PickingId | LineCapabilities.LocalTransform |
            LineCapabilities.ComputeCulling | LineCapabilities.IndirectDraw;

        public bool RequiresCameraBake => _screenDashBaked;

        public void Initialize(in LineBackendContext context)
        {
            if (!SystemInfo.supportsComputeShaders) throw new NotSupportedException("Compute shaders not supported.");
            if (!SystemInfo.supportsIndirectArgumentsBuffer) throw new NotSupportedException("Indirect args buffer not supported.");

            // LineComputeCull.compute lives in Runtime/Resources so this also works in player builds.
            _cullShader = context.CullComputeShader != null ? context.CullComputeShader : Resources.Load<ComputeShader>("LineComputeCull");
            if (_cullShader == null) throw new InvalidOperationException("LineComputeCull compute shader not found.");
            _cullKernel = _cullShader.FindKernel("CullSegments");
            _renderShader = context.LineShader != null ? context.LineShader : Shader.Find(LineMaterialFactory.ShaderComputeRenderUrp);
            if (_renderShader == null) throw new InvalidOperationException("Compute render shader not found.");
            if (!_renderShader.isSupported) throw new NotSupportedException($"Shader '{_renderShader.name}' is not supported on this platform.");
            _materials?.Dispose();
            _materials = new LineMaterialCache(_renderShader, _styleTable);
        }

        public void Rebuild(LineRenderSystem system)
        {
            ClearBatches();
            _styleTable.Clear();
            _screenDashUsed = false;
            var snapshots = system.GetRecordSnapshots();
            if (snapshots.Count == 0) { _screenDashBaked = false; system.Stats.UploadedBytes += _styleTable.EnsureUploaded(); UpdateStats(system); return; }

            for (int i = 0; i < snapshots.Count; i++)
            {
                var p = snapshots[i].Polyline;
                if (p != null && p.IsValid) _styleTable.AddOrGet(p.Style);
            }
            _grouper.Group(snapshots);
            system.Stats.UploadedBytes += _styleTable.EnsureUploaded();
            var keys = _grouper.SortedKeys;
            for (int i = 0; i < keys.Count; i++) BuildBatch(keys[i], _grouper[keys[i]], system.CameraHint);
            _screenDashBaked = _screenDashUsed;
            UpdateStats(system);
        }

        private void BuildBatch(LineBatchKey key, List<LineRenderSystem.PolylineRecord> records, Camera camera)
        {
            _tmpSegments.Clear();
            _tmpMaxVerts = 0;
            _tmpMaxMiter = 1f;
            for (int i = 0; i < records.Count; i++) AppendPolyline(records[i], camera);
            if (_tmpSegments.Count == 0) return;
            int count = _tmpSegments.Count;
            int vertexCount = Mathf.Max(_tmpMaxVerts, 6);
            var segBuf = new ComputeBuffer(count, GpuSegment.Stride, ComputeBufferType.Structured);
            segBuf.SetData(_tmpSegments, 0, 0, count);
            var visBuf = new ComputeBuffer(count, sizeof(uint), ComputeBufferType.Append);
            var argsBuf = new ComputeBuffer(1, sizeof(uint) * 4, ComputeBufferType.IndirectArguments);
            argsBuf.SetData(new uint[4] { (uint)vertexCount, 0, 0, 0 });
            _materials.Get(key, out var mat, out var occluded);
            var props = new MaterialPropertyBlock();
            props.SetBuffer("_Segments", segBuf);
            props.SetBuffer("_VisibleIndices", visBuf);
            _batches.Add(new DrawBatch
            {
                SegmentBuffer = segBuf, VisibleBuffer = visBuf, ArgsBuffer = argsBuf,
                Material = mat, OccludedMaterial = occluded, Properties = props,
                SegmentCount = count, VertexCount = vertexCount, MiterPadding = Mathf.Max(12f, _tmpMaxMiter), DepthMode = key.DepthMode,
            });
        }

        private void AppendPolyline(in LineRenderSystem.PolylineRecord snapshot, Camera camera)
        {
            var p = snapshot.Polyline; if (p?.Points == null || p.Points.Length < 2) return;
            int n = p.Points.Length;
            Matrix4x4 m = p.Space == LineSpace.Local3D ? p.LocalToWorld : Matrix4x4.identity;
            bool is2D = p.Space == LineSpace.World2D;
            int segCount = p.Closed ? n : n - 1;
            var style = p.Style; int styleIndex = _styleTable.AddOrGet(style);
            float halfW = Mathf.Max(style.width, 0.01f) * 0.5f;
            float widthMode = style.widthMode == WidthMode.Pixel ? 0f : 1f;
            float miterLimit = Mathf.Max(style.miterLimit, 1f);
            Vector4 dash = new Vector4(style.dashLength, style.gapLength, style.dashOffset, (float)style.dashSpace);

            if (_pts.Length < n) { _pts = new Vector3[n]; _joinModes = new int[n]; }
            for (int i = 0; i < n; i++)
            {
                Vector3 w = m.MultiplyPoint3x4(p.Points[i]); if (is2D) w.z = 0f; _pts[i] = w;
            }

            // Effective join per vertex (same rule as the vertex shrinkage: local geometry, camera independent).
            for (int i = 0; i < n; i++)
            {
                _joinModes[i] = JoinNone;
                bool isJoin = p.Closed || (i > 0 && i < n - 1);
                if (!isJoin) continue;
                int ip = (i - 1 + n) % n, inx = (i + 1) % n;
                Vector3 d0 = _pts[i] - _pts[ip], d1 = _pts[inx] - _pts[i];
                float l0 = d0.magnitude, l1 = d1.magnitude;
                if (l0 < 1e-6f || l1 < 1e-6f) continue;
                d0 /= l0; d1 /= l1;
                if (style.joinMode == LineJoinMode.Miter)
                {
                    float dot = Mathf.Clamp(Vector3.Dot(d0, d1), -1f, 1f);
                    float cosHalf = Mathf.Sqrt(Mathf.Max(0f, (1f + dot) * 0.5f));
                    float ratio = cosHalf > 1e-4f ? 1f / cosHalf : float.MaxValue;
                    if (ratio <= miterLimit)
                    {
                        _joinModes[i] = JoinMiter;
                        _tmpMaxMiter = Mathf.Max(_tmpMaxMiter, ratio);
                    }
                    else _joinModes[i] = JoinBevel;
                }
                else if (style.joinMode == LineJoinMode.Bevel) _joinModes[i] = JoinBevel;
                else _joinModes[i] = JoinRound;
            }

            // Screen-pixel dashes need the cumulative screen arc; bake it when the camera is known.
            float[] screenArcs = null; Vector2[] screenPts = null;
            bool arcInScreen = false;
            if (style.IsDashed && style.dashSpace == DashSpace.ScreenPixel)
            {
                _screenDashUsed = true;
                var worldPts = new Vector3[n]; Array.Copy(_pts, worldPts, n);
                arcInScreen = LineClipUtil.TryComputeScreenArcs(camera, worldPts, out screenArcs, out screenPts);
            }
            float arcFlag = arcInScreen ? 1f : 0f;

            var arcLengths = snapshot.ArcLengths;
            float ArcAt(int idx) => arcInScreen ? screenArcs[idx]
                : (arcLengths != null && idx < arcLengths.Length ? arcLengths[idx] : 0f);

            for (int s = 0; s < segCount; s++)
            {
                int i0 = s; int i1 = (s + 1) % n;
                Vector3 p0 = _pts[i0]; Vector3 p1 = _pts[i1];
                float arc0 = ArcAt(i0);
                float arc1 = arcInScreen ? arc0 + Vector2.Distance(screenPts[i0], screenPts[i1]) : arc0 + Vector3.Distance(p0, p1);

                int prevIdx = i0 - 1; bool hasPrev = false;
                int nextIdx = i1 + 1; bool hasNext = false;
                if (p.Closed) { prevIdx = (i0 - 1 + n) % n; nextIdx = (i1 + 1) % n; hasPrev = n > 2; hasNext = n > 2; }
                else { hasPrev = prevIdx >= 0; hasNext = nextIdx < n; }
                Vector3 prev = hasPrev ? _pts[prevIdx] : p0;
                Vector3 next = hasNext ? _pts[nextIdx] : p1;
                int modeA = hasPrev ? _joinModes[i0] : JoinNone;
                int modeB = hasNext ? _joinModes[i1] : JoinNone;

                _tmpSegments.Add(new GpuSegment
                {
                    a = p0, arcFlag = arcFlag, b = p1, styleIndex = styleIndex, color = style.color,
                    widthArc = new Vector4(halfW, widthMode, arc0, arc1), dash = dash,
                    extra0 = new Vector4(prev.x, prev.y, prev.z, modeA),
                    extra1 = new Vector4(next.x, next.y, next.z, modeB),
                    extra2 = new Vector4((float)style.capMode, hasPrev ? 1f : 0f, hasNext ? 1f : 0f, p.Closed ? 1f : 0f),
                });

                _tmpMaxVerts = Mathf.Max(_tmpMaxVerts, VertexCountFor(modeA, modeB, style.capMode, hasPrev, hasNext, p.Closed));
            }
        }

        // Must mirror the slot layout in LineComputeRenderURP.shader: six vertices per quad.
        private static int VertexCountFor(int modeA, int modeB, LineCapMode capMode, bool hasPrev, bool hasNext, bool closed)
        {
            int count = (modeA >= JoinBevel || modeB >= JoinBevel) ? 12 : 6;
            if (hasPrev) count += modeA >= JoinMiter ? 6 : 0;
            else if (!closed && capMode != LineCapMode.Butt) count += 6;
            if (hasNext) count += modeB >= JoinMiter ? 6 : 0;
            else if (!closed && capMode != LineCapMode.Butt) count += 6;
            return count;
        }

        public void Render(in LineRenderPassContext context, LineRenderSystem system)
        {
            if (context.CommandBuffer == null || _batches.Count == 0) return;
            var cmd = context.CommandBuffer; var camera = context.Camera; if (camera == null) return;
            if (context.HasScissorRect) cmd.EnableScissorRect(context.ScissorRectPixel);
            GeometryUtility.CalculateFrustumPlanes(camera, _planes);
            for (int i = 0; i < 6; i++) _planeVecs[i] = new Vector4(_planes[i].normal.x, _planes[i].normal.y, _planes[i].normal.z, _planes[i].distance);
            var vp = new Vector4(Mathf.Max(1, context.CameraPixelWidth), Mathf.Max(1, context.CameraPixelHeight), 0, 0);
            // Screen-pixel widths/offsets are in pixels; _CullPadding.x is the conservative world-space
            // size of one pixel at the far plane so thick pixel lines are not culled while still on screen.
            float worldPerPixel;
            if (camera.orthographic) worldPerPixel = 2f * camera.orthographicSize / Mathf.Max(1f, vp.y);
            else
            {
                float p11 = Mathf.Abs(camera.projectionMatrix.m11);
                worldPerPixel = p11 > 1e-6f ? 2f * camera.farClipPlane / (Mathf.Max(1f, vp.y) * p11) : 0f;
            }
            for (int bi = 0; bi < _batches.Count; bi++)
            {
                var b = _batches[bi]; if (b.Material == null || b.SegmentBuffer == null) continue;
                // Record all cull state into the CommandBuffer: shared ComputeShader/Material state is read at execution time.
                cmd.SetBufferCounterValue(b.VisibleBuffer, 0);
                cmd.SetComputeBufferParam(_cullShader, _cullKernel, "_Segments", b.SegmentBuffer);
                cmd.SetComputeBufferParam(_cullShader, _cullKernel, "_VisibleIndices", b.VisibleBuffer);
                cmd.SetComputeVectorArrayParam(_cullShader, "_FrustumPlanes", _planeVecs);
                cmd.SetComputeVectorParam(_cullShader, "_CullPadding", new Vector4(worldPerPixel, b.MiterPadding, 0f, 0f));
                cmd.SetComputeIntParam(_cullShader, "_SegmentCount", b.SegmentCount);
                int groups = Mathf.CeilToInt(b.SegmentCount / 64f); cmd.DispatchCompute(_cullShader, _cullKernel, groups, 1, 1);
                cmd.CopyCounterValue(b.VisibleBuffer, b.ArgsBuffer, sizeof(uint));
                b.Properties.SetVector(LineMaterialFactory.PidViewportSize, vp);
                // The style table buffer is re-created when it grows; cached materials would keep
                // pointing at the disposed one. Rebind like the other backends do every draw.
                LineMaterialFactory.BindStyleTable(b.Material, _styleTable);
                if (b.OccludedMaterial != null)
                {
                    LineMaterialFactory.BindStyleTable(b.OccludedMaterial, _styleTable);
                    cmd.DrawProceduralIndirect(Matrix4x4.identity, b.OccludedMaterial, 0, MeshTopology.Triangles, b.ArgsBuffer, 0, b.Properties);
                    system.Stats.DrawCalls++;
                }
                cmd.DrawProceduralIndirect(Matrix4x4.identity, b.Material, 0, MeshTopology.Triangles, b.ArgsBuffer, 0, b.Properties);
                system.Stats.DrawCalls++;
            }
            if (context.HasScissorRect) cmd.DisableScissorRect();
        }

        public void Dispose()
        {
            DisposeBatches(_retiredBatches);
            DisposeBatches(_batches);
            _materials?.Dispose();
            _materials = null;
            _styleTable.Dispose();
            _pts = Array.Empty<Vector3>(); _joinModes = Array.Empty<int>();
        }

        private void ClearBatches()
        {
            // Keep the previous rebuild's GPU resources alive for one more rebuild: another camera
            // may still be drawing them on the render thread. See LineResourcePool.
            DisposeBatches(_retiredBatches);
            _retiredBatches.AddRange(_batches);
            _batches.Clear();
        }

        private static void DisposeBatches(List<DrawBatch> batches)
        {
            for (int i = 0; i < batches.Count; i++)
            {
                var b = batches[i];
                b.SegmentBuffer?.Dispose();
                b.VisibleBuffer?.Dispose();
                b.ArgsBuffer?.Dispose();
            }
            batches.Clear();
        }

        private void UpdateStats(LineRenderSystem system)
        {
            system.Stats.BatchCount = _batches.Count;
            int verts = 0; for (int i = 0; i < _batches.Count; i++) verts += _batches[i].SegmentCount * _batches[i].VertexCount;
            system.Stats.VertexCount = verts; system.Stats.IndexCount = verts;
        }
    }
}
