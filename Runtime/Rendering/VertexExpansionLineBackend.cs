using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines
{
    /// <summary>
    /// Canonical, recommended backend. CPU uploads points + adjacency + style;
    /// the vertex shader expands to screen-space geometry. Line bodies are non-overlapping
    /// mitered/plain quads, joins and caps are separate small SDF primitives, and dashes are
    /// evaluated on cumulative arc length with corner-locked phase. See <c>LineVertexExpansionURP.shader</c>.
    /// </summary>
    public sealed class VertexExpansionLineBackend : ILineRenderBackend
    {
        private sealed class DrawBatch
        {
            public Mesh Mesh;
            public Material Material;
            public Material OccludedMaterial; // XRay: ZTest Greater pass, baked occluded tint
        }

        // Primitive types stored in uv5.w.
        private const float PrimBody = 0f;
        private const float PrimJoin = 1f;
        private const float PrimCap = 2f;

        // Effective join modes per polyline vertex.
        private const int JoinNone = -1;
        private const int JoinMiter = 0;
        private const int JoinBevel = 1;
        private const int JoinRound = 2;

        private readonly List<DrawBatch> _batches = new List<DrawBatch>();
        private readonly LineSnapshotGrouper _grouper = new LineSnapshotGrouper();
        private readonly LineResourcePool _resources = new LineResourcePool();

        // Per-vertex streams. NOTE: "normals" carries primitive's second point (body: endpoint B,
        // cap: the other endpoint; join: unused) — aOS = first point.
        private readonly List<Vector3> _endpointA = new List<Vector3>(1024);
        private readonly List<Vector3> _endpointB = new List<Vector3>(1024);
        private readonly List<Color> _colors = new List<Color>(1024);
        private readonly List<Vector4> _uv0 = new List<Vector4>(1024); // body: side, endpointT, halfWidth, widthMode; piece: cornerU, cornerV, halfWidth, widthMode
        private readonly List<Vector4> _uv1 = new List<Vector4>(1024); // arcA(or corner arc), arcB, dashLen, gapLen
        private readonly List<Vector4> _uv2 = new List<Vector4>(1024); // dashOffset, dashSpace, miterLimit, unused
        private readonly List<Vector4> _uv3 = new List<Vector4>(1024); // prev.xyz, hasPrev
        private readonly List<Vector4> _uv4 = new List<Vector4>(1024); // next.xyz, hasNext
        private readonly List<Vector4> _uv5 = new List<Vector4>(1024); // x=styleIndex, y=arcInScreen, z=flag(miter/shape/capMode), w=primType
        private readonly List<int> _indices = new List<int>(2048);

        private Vector3[] _pts = Array.Empty<Vector3>();
        private int[] _joinModes = Array.Empty<int>();
        private float[] _screenArcs = Array.Empty<float>();
        private Vector2[] _screenPts = Array.Empty<Vector2>();

        private Shader _shader;
        private LineMaterialCache _materials;
        private readonly LineStyleTable _styleTable = new LineStyleTable();
        // True when the last rebuild baked screen-space dash arcs (camera-dependent geometry).
        private bool _screenDashBaked;
        private bool _screenDashUsed;

        public string Name => "Vertex Expansion";
        public GeometryStrategy Strategy => GeometryStrategy.VertexExpansion;
        public LineCapabilities Capabilities =>
            LineCapabilities.PixelWidth | LineCapabilities.WorldWidth | LineCapabilities.AnalyticAA |
            LineCapabilities.RoundCap | LineCapabilities.RoundJoin | LineCapabilities.DashedLine |
            LineCapabilities.DepthTest | LineCapabilities.XRay | LineCapabilities.PickingId | LineCapabilities.LocalTransform;

        // Screen-space dashes need exact cumulative screen arc lengths, which only the CPU can
        // integrate; everything else stays camera-independent.
        public bool RequiresCameraBake => _screenDashBaked;

        public void Initialize(in LineBackendContext context)
        {
            _shader = context.LineShader != null ? context.LineShader : Shader.Find(LineMaterialFactory.ShaderVertexExpansionUrp);
            if (_shader == null) throw new InvalidOperationException("Line vertex expansion shader not found.");
            if (!_shader.isSupported) throw new NotSupportedException($"Shader '{_shader.name}' is not supported on this platform.");
            _materials?.Dispose();
            _materials = new LineMaterialCache(_shader, _styleTable);
        }

        public void Rebuild(LineRenderSystem system)
        {
            _resources.BeginRebuild();
            ClearBatches();
            _styleTable.Clear();
            _screenDashUsed = false;
            var snapshots = system.GetRecordSnapshots();
            if (snapshots.Count == 0) { _screenDashBaked = false; system.Stats.UploadedBytes += _styleTable.EnsureUploaded(); return; }

            for (int i = 0; i < snapshots.Count; i++)
            {
                var p = snapshots[i].Polyline;
                if (p != null && p.IsValid) _styleTable.AddOrGet(p.Style); // register every style before upload
            }
            _grouper.Group(snapshots);
            system.Stats.UploadedBytes += _styleTable.EnsureUploaded();

            var keys = _grouper.SortedKeys;
            for (int i = 0; i < keys.Count; i++) BuildBatch(keys[i], _grouper[keys[i]], system.CameraHint);
            _screenDashBaked = _screenDashUsed;

            system.Stats.BatchCount = _batches.Count;
            int verts = 0, inds = 0;
            for (int i = 0; i < _batches.Count; i++) { verts += _batches[i].Mesh.vertexCount; inds += (int)_batches[i].Mesh.GetIndexCount(0); }
            system.Stats.VertexCount = verts;
            system.Stats.IndexCount = inds;
        }

        public void Render(in LineRenderPassContext context, LineRenderSystem system)
        {
            if (context.CommandBuffer == null) return;
            var cmd = context.CommandBuffer;
            if (context.HasScissorRect) cmd.EnableScissorRect(context.ScissorRectPixel);
            var vp = new Vector4(Mathf.Max(1, context.CameraPixelWidth), Mathf.Max(1, context.CameraPixelHeight), 0f, 0f);

            DrawBatches(cmd, system, vp, _batches);

            if (context.HasScissorRect) cmd.DisableScissorRect();
        }

        public void Dispose() { ClearBatches(); _materials?.Dispose(); _materials = null; _resources.Dispose(); _styleTable.Dispose(); _pts = Array.Empty<Vector3>(); _joinModes = Array.Empty<int>(); _screenArcs = Array.Empty<float>(); _screenPts = Array.Empty<Vector2>(); }

        // ------------------------------------------------------------------ internals

        private void DrawBatches(CommandBuffer cmd, LineRenderSystem system, Vector4 vp, List<DrawBatch> batches)
        {
            for (int i = 0; i < batches.Count; i++)
            {
                var b = batches[i];
                if (b.Mesh == null || b.Material == null) continue;

                int dc = system.Stats.DrawCalls;
                LineMaterialFactory.DrawMesh(cmd, b.Mesh, b.Material, b.OccludedMaterial, vp, _styleTable, ref dc);
                system.Stats.DrawCalls = dc;
            }
        }

        private void ClearBatches()
        {
            for (int i = 0; i < _batches.Count; i++)
            {
                var b = _batches[i];
                _resources.ReturnMesh(b.Mesh);
            }
            _batches.Clear();
        }

        private void BuildBatch(LineBatchKey key, List<LineRenderSystem.PolylineRecord> records, Camera camera)
        {
            ClearStreams();
            for (int i = 0; i < records.Count; i++) AppendPolyline(records[i], camera);
            if (_endpointA.Count == 0) return;

            var mesh = _resources.RentMesh();
            mesh.name = "MUD.Line.VertexExpansion";
            mesh.indexFormat = _endpointA.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(_endpointA);
            mesh.SetNormals(_endpointB);
            mesh.SetColors(_colors);
            mesh.SetUVs(0, _uv0);
            mesh.SetUVs(1, _uv1);
            mesh.SetUVs(2, _uv2);
            mesh.SetUVs(3, _uv3);
            mesh.SetUVs(4, _uv4);
            mesh.SetUVs(5, _uv5);
            mesh.SetTriangles(_indices, 0);
            mesh.bounds = ComputeBounds();

            _materials.Get(key, out var mat, out var occluded);
            _batches.Add(new DrawBatch { Mesh = mesh, Material = mat, OccludedMaterial = occluded });
        }

        private Bounds ComputeBounds()
        {
            // Positions store endpoint A, "normals" store the second point. Bounds must include both.
            var min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            var max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int i = 0; i < _endpointA.Count; i++)
            {
                var a = _endpointA[i]; var b = _endpointB[i];
                min = Vector3.Min(min, a); min = Vector3.Min(min, b);
                max = Vector3.Max(max, a); max = Vector3.Max(max, b);
            }
            var bounds = new Bounds(); bounds.SetMinMax(min, max);
            bounds.Expand(Mathf.Max(bounds.extents.magnitude * 0.05f, 2f));
            return bounds;
        }

        private void ClearStreams()
        {
            _endpointA.Clear(); _endpointB.Clear(); _colors.Clear();
            _uv0.Clear(); _uv1.Clear(); _uv2.Clear(); _uv3.Clear(); _uv4.Clear(); _uv5.Clear(); _indices.Clear();
        }

        private void AppendPolyline(in LineRenderSystem.PolylineRecord snapshot, Camera camera)
        {
            var poly = snapshot.Polyline;
            var points = poly.Points;
            if (points == null || points.Length < 2) return;
            int n = points.Length;

            Matrix4x4 m = poly.Space == LineSpace.Local3D ? poly.LocalToWorld : Matrix4x4.identity;
            bool is2D = poly.Space == LineSpace.World2D;
            if (_pts.Length < n) _pts = new Vector3[n];
            if (_joinModes.Length < n) _joinModes = new int[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 p = m.MultiplyPoint3x4(points[i]);
                if (is2D) p.z = 0f;
                _pts[i] = p;
            }

            int segCount = poly.Closed ? n : n - 1;
            var style = poly.Style;
            float halfWidth = Mathf.Max(style.width, 0.01f) * 0.5f;
            float widthMode = style.widthMode == WidthMode.Pixel ? 0f : 1f;
            Vector4 dashParams = new Vector4(style.dashLength, style.gapLength, style.dashOffset, (float)style.dashSpace);
            int styleIndex = _styleTable.AddOrGet(style);

            // Effective join per vertex, decided in local/render space so geometry does not depend on the camera.
            float miterLimit = Mathf.Max(style.miterLimit, 1f);
            for (int i = 0; i < n; i++)
            {
                bool isJoin = poly.Closed || (i > 0 && i < n - 1);
                if (!isJoin) { _joinModes[i] = JoinNone; continue; }
                int ip = (i - 1 + n) % n;
                int inx = (i + 1) % n;
                Vector3 d0 = _pts[i] - _pts[ip];
                Vector3 d1 = _pts[inx] - _pts[i];
                float l0 = d0.magnitude, l1 = d1.magnitude;
                if (l0 < 1e-6f || l1 < 1e-6f) { _joinModes[i] = JoinNone; continue; }
                d0 /= l0; d1 /= l1;
                float dot = Mathf.Clamp(Vector3.Dot(d0, d1), -1f, 1f);
                if (style.joinMode == LineJoinMode.Miter)
                {
                    float cosHalf = Mathf.Sqrt(Mathf.Max(0f, (1f + dot) * 0.5f));
                    float ratio = cosHalf > 1e-4f ? 1f / cosHalf : float.MaxValue;
                    _joinModes[i] = ratio <= miterLimit ? JoinMiter : JoinBevel;
                }
                else if (style.joinMode == LineJoinMode.Bevel)
                {
                    _joinModes[i] = JoinBevel;
                }
                else
                {
                    _joinModes[i] = JoinRound;
                }
            }

            // Screen-space dashes need the true cumulative screen arc; the vertex shader cannot
            // integrate it across segments, so bake it here when the camera is known.
            float[] screenArcs = null;
            Vector2[] screenPts = null;
            if (style.IsDashed && style.dashSpace == DashSpace.ScreenPixel)
            {
                // Mark camera-dependent even when no camera is available yet, so a later camera
                // change triggers a rebuild with baked screen arcs.
                _screenDashUsed = true;
                screenArcs = ComputeScreenArcs(points, m, is2D, camera, out screenPts);
            }
            bool arcInScreen = screenArcs != null;

            var arcLengths = snapshot.ArcLengths;
            float ArcAt(int idx)
            {
                if (arcInScreen) return screenArcs[idx];
                if (arcLengths != null && idx < arcLengths.Length) return arcLengths[idx];
                return 0f;
            }

            // 1) Body quads. Segments touching a bevel/round join (or a miter-limit fallback) are split
            // along the centerline so the inner corner can use the shared inner miter point without overlap.
            // Pure miter/butt segments stay one quad per segment (4 vertices).
            for (int i = 0; i < segCount; i++)
            {
                int i0 = i;
                int i1 = (i + 1) % n;
                Vector3 p0 = _pts[i0];
                Vector3 p1 = _pts[i1];
                float segLen = Vector3.Distance(p0, p1);
                if (segLen < 1e-5f) continue;

                float arc0 = ArcAt(i0);
                float arc1 = arcInScreen
                    ? arc0 + Vector2.Distance(screenPts[i0], screenPts[i1])
                    : arc0 + segLen;

                int ip = (i0 - 1 + n) % n;
                int inx = (i1 + 1) % n;
                int mode0 = _joinModes[i0];
                int mode1 = _joinModes[i1];
                bool hasStartJoin = mode0 != JoinNone;
                bool hasEndJoin = mode1 != JoinNone;
                Vector3 prev = (poly.Closed || i0 > 0) ? _pts[ip] : p0;
                Vector3 next = (poly.Closed || i1 < n - 1) ? _pts[inx] : p1;
                Vector4 uv3 = hasStartJoin ? new Vector4(prev.x, prev.y, prev.z, 1f) : Vector4.zero;
                Vector4 uv4 = hasEndJoin ? new Vector4(next.x, next.y, next.z, 1f) : Vector4.zero;
                float arcFlag = arcInScreen ? 1f : 0f;
                float flag0 = JoinFlag(mode0);
                float flag1 = JoinFlag(mode1);
                Vector4 uv2 = new Vector4(dashParams.z, dashParams.w, miterLimit, 0f);
                Vector4 uv1 = new Vector4(arc0, arc1, dashParams.x, dashParams.y);

                bool needsSplit = (mode0 == JoinBevel || mode0 == JoinRound || mode1 == JoinBevel || mode1 == JoinRound);
                if (!needsSplit)
                {
                    int start = _endpointA.Count;
                    AddVert(p0, p1, style.color, new Vector4(-1f, 0f, halfWidth, widthMode), uv1, uv2, uv3, uv4,
                        new Vector4(styleIndex, arcFlag, flag0, PrimBody));
                    AddVert(p0, p1, style.color, new Vector4(1f, 0f, halfWidth, widthMode), uv1, uv2, uv3, uv4,
                        new Vector4(styleIndex, arcFlag, flag0, PrimBody));
                    AddVert(p0, p1, style.color, new Vector4(1f, 1f, halfWidth, widthMode), uv1, uv2, uv3, uv4,
                        new Vector4(styleIndex, arcFlag, flag1, PrimBody));
                    AddVert(p0, p1, style.color, new Vector4(-1f, 1f, halfWidth, widthMode), uv1, uv2, uv3, uv4,
                        new Vector4(styleIndex, arcFlag, flag1, PrimBody));
                    _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
                    _indices.Add(start); _indices.Add(start + 2); _indices.Add(start + 3);
                }
                else
                {
                    // Left half (side 0..+1) and right half (side 0..-1): share the centerline edge.
                    for (int half = 0; half < 2; half++)
                    {
                        float edgeSide = half == 0 ? 1f : -1f;
                        int start = _endpointA.Count;
                        AddVert(p0, p1, style.color, new Vector4(0f, 0f, halfWidth, widthMode), uv1, uv2, uv3, uv4,
                            new Vector4(styleIndex, arcFlag, flag0, PrimBody));
                        AddVert(p0, p1, style.color, new Vector4(edgeSide, 0f, halfWidth, widthMode), uv1, uv2, uv3, uv4,
                            new Vector4(styleIndex, arcFlag, flag0, PrimBody));
                        AddVert(p0, p1, style.color, new Vector4(edgeSide, 1f, halfWidth, widthMode), uv1, uv2, uv3, uv4,
                            new Vector4(styleIndex, arcFlag, flag1, PrimBody));
                        AddVert(p0, p1, style.color, new Vector4(0f, 1f, halfWidth, widthMode), uv1, uv2, uv3, uv4,
                            new Vector4(styleIndex, arcFlag, flag1, PrimBody));
                        _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
                        _indices.Add(start); _indices.Add(start + 2); _indices.Add(start + 3);
                    }
                }
            }

            // 2) Join pieces fill the wedge between the two outer edges. The miter wedge is not
            // covered by the segment quads (their outer edges only meet at the miter point), so
            // it needs a piece too, otherwise a thin notch shows inside every sharp corner.
            float dashSpace = dashParams.w;
            for (int i = 0; i < n; i++)
            {
                int mode = _joinModes[i];
                if (mode == JoinNone) continue;
                int ip = (i - 1 + n) % n;
                int inx = (i + 1) % n;
                Vector3 prev = _pts[ip], cur = _pts[i], next = _pts[inx];
                if ((cur - prev).sqrMagnitude < 1e-10f || (next - cur).sqrMagnitude < 1e-10f) continue;

                float arcFlag = arcInScreen ? 1f : 0f;
                float shape = mode == JoinRound ? 1f : (mode == JoinMiter ? 2f : 0f);
                Vector4 uv3 = new Vector4(prev.x, prev.y, prev.z, 1f);
                Vector4 uv4 = new Vector4(next.x, next.y, next.z, 1f);
                Vector4 uv2 = new Vector4(dashParams.z, dashParams.w, miterLimit, 0f);
                float arc = ArcAt(i);

                int start = _endpointA.Count;
                AddVert(cur, Vector3.zero, style.color, new Vector4(0f, -1f, halfWidth, widthMode), new Vector4(arc, 0f, dashParams.x, dashParams.y),
                    uv2, uv3, uv4, new Vector4(styleIndex, arcFlag, shape, PrimJoin));
                AddVert(cur, Vector3.zero, style.color, new Vector4(0f, 1f, halfWidth, widthMode), new Vector4(arc, 0f, dashParams.x, dashParams.y),
                    uv2, uv3, uv4, new Vector4(styleIndex, arcFlag, shape, PrimJoin));
                AddVert(cur, Vector3.zero, style.color, new Vector4(1f, 1f, halfWidth, widthMode), new Vector4(arc, 0f, dashParams.x, dashParams.y),
                    uv2, uv3, uv4, new Vector4(styleIndex, arcFlag, shape, PrimJoin));
                AddVert(cur, Vector3.zero, style.color, new Vector4(1f, -1f, halfWidth, widthMode), new Vector4(arc, 0f, dashParams.x, dashParams.y),
                    uv2, uv3, uv4, new Vector4(styleIndex, arcFlag, shape, PrimJoin));
                _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
                _indices.Add(start); _indices.Add(start + 2); _indices.Add(start + 3);
            }

            // 3) Cap pieces for open ends (square / round); butt needs no piece.
            if (!poly.Closed && style.capMode != LineCapMode.Butt)
            {
                float arcFlag = arcInScreen ? 1f : 0f;
                float capCode = (float)style.capMode;
                Vector4 uv2 = new Vector4(dashParams.z, dashParams.w, miterLimit, 0f);
                // Start cap.
                if (Vector3.Distance(_pts[0], _pts[1]) > 1e-5f)
                    EmitCap(_pts[0], _pts[1], style, halfWidth, widthMode, ArcAt(0), dashParams, uv2, styleIndex, arcFlag, capCode);
                // End cap.
                if (segCount >= 1 && Vector3.Distance(_pts[n - 1], _pts[n - 2]) > 1e-5f)
                    EmitCap(_pts[n - 1], _pts[n - 2], style, halfWidth, widthMode, ArcAt(n - 1), dashParams, uv2, styleIndex, arcFlag, capCode);
            }
        }

        private void EmitCap(Vector3 p, Vector3 other, in LineStyle style, float halfWidth, float widthMode, float arc,
            Vector4 dashParams, Vector4 uv2, int styleIndex, float arcFlag, float capCode)
        {
            int start = _endpointA.Count;
            Vector4 uv1 = new Vector4(arc, 0f, dashParams.x, dashParams.y);
            Vector4 uv5 = new Vector4(styleIndex, arcFlag, capCode, PrimCap);
            AddVert(p, other, style.color, new Vector4(0f, -1f, halfWidth, widthMode), uv1, uv2, Vector4.zero, Vector4.zero, uv5);
            AddVert(p, other, style.color, new Vector4(0f, 1f, halfWidth, widthMode), uv1, uv2, Vector4.zero, Vector4.zero, uv5);
            AddVert(p, other, style.color, new Vector4(1f, 1f, halfWidth, widthMode), uv1, uv2, Vector4.zero, Vector4.zero, uv5);
            AddVert(p, other, style.color, new Vector4(1f, -1f, halfWidth, widthMode), uv1, uv2, Vector4.zero, Vector4.zero, uv5);
            _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
            _indices.Add(start); _indices.Add(start + 2); _indices.Add(start + 3);
        }

        // Cumulative screen-space arc length per point, into reused scratch arrays (valid until the
        // next call). Returns null (shader falls back to a per-segment scale approximation) when
        // there is no camera or a point is behind the near plane.
        private float[] ComputeScreenArcs(Vector3[] points, Matrix4x4 m, bool is2D, Camera camera, out Vector2[] screenPoints)
        {
            screenPoints = null;
            if (camera == null || points == null) return null;
            int n = points.Length;
            if (_screenArcs.Length < n)
            {
                _screenArcs = new float[n];
                _screenPts = new Vector2[n];
            }
            float near = Mathf.Max(camera.nearClipPlane, 1e-4f);
            for (int i = 0; i < n; i++)
            {
                Vector3 w = m.MultiplyPoint3x4(points[i]);
                if (is2D) w.z = 0f;
                Vector3 s = camera.WorldToScreenPoint(w);
                if (s.z < near) return null;
                _screenPts[i] = new Vector2(s.x, s.y);
                _screenArcs[i] = i == 0 ? 0f : _screenArcs[i - 1] + Vector2.Distance(_screenPts[i - 1], _screenPts[i]);
            }
            screenPoints = _screenPts;
            return _screenArcs;
        }

        private static float JoinFlag(int mode) => mode == JoinMiter ? 1f : (mode == JoinBevel || mode == JoinRound) ? 2f : 0f;

        private void AddVert(Vector3 a, Vector3 b, Color color, Vector4 uv0, Vector4 uv1, Vector4 uv2, Vector4 uv3, Vector4 uv4, Vector4 uv5)
        {
            _endpointA.Add(a);
            _endpointB.Add(b);
            _colors.Add(color);
            _uv0.Add(uv0);
            _uv1.Add(uv1);
            _uv2.Add(uv2);
            _uv3.Add(uv3);
            _uv4.Add(uv4);
            _uv5.Add(uv5);
        }
    }
}
