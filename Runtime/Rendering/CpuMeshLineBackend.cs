using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines
{
    /// <summary>
    /// Compatibility fallback backend. Expands geometry on the CPU into world-space quads with
    /// mitered corners and separate bevel/round join fills, renders with
    /// <see cref="LineMaterialFactory.ShaderLineUrp"/>.
    /// Note: widthMode=Pixel and DashSpace.ScreenPixel are baked at rebuild time using
    /// <see cref="LineRenderSystem.CameraHint"/>, so rebuild when the camera moves;
    /// <see cref="VertexExpansionLineBackend"/> keeps these stable in-shader.
    /// </summary>
    public sealed class CpuMeshLineBackend : ILineRenderBackend
    {
        private sealed class DrawBatch
        {
            public Mesh Mesh;
            public Material Material;
            public Material OccludedMaterial;
        }

        private const int JoinNone = -1;
        private const int JoinMiter = 0;
        private const int JoinBevel = 1;
        private const int JoinRound = 2;

        private readonly List<DrawBatch> _batches = new List<DrawBatch>();
        private readonly LineSnapshotGrouper _grouper = new LineSnapshotGrouper();
        private readonly LineResourcePool _resources = new LineResourcePool();
        private readonly List<Vector3> _vertices = new List<Vector3>(1024);
        private readonly List<Color> _colors = new List<Color>(1024);
        private readonly List<Vector4> _uv0 = new List<Vector4>(1024); // x=edge, y=arcLength, z=halfWidth, w=widthMode
        private readonly List<Vector4> _uv1 = new List<Vector4>(1024); // dash
        private readonly List<Vector4> _uv2 = new List<Vector4>(1024); // x=styleIndex, y=arcInScreen, z=arcA, w=arcB
        private readonly List<Vector4> _uv3 = new List<Vector4>(1024); // segment start (A)
        private readonly List<Vector4> _uv4 = new List<Vector4>(1024); // segment end (B)
        private readonly List<int> _indices = new List<int>(2048);
        private Shader _shader;
        private LineMaterialCache _materials;
        private readonly LineStyleTable _styleTable = new LineStyleTable();

        // Per-polyline scratch (reused across rebuilds).
        private Vector3[] _pts = Array.Empty<Vector3>();
        private Vector3[] _segNrm = Array.Empty<Vector3>();
        private int[] _joinMode = Array.Empty<int>();
        private Vector3[] _joinMiter = Array.Empty<Vector3>();
        private float[] _joinDenom = Array.Empty<float>();
        private float[] _joinInner = Array.Empty<float>();
        private float[] _worldArcs = Array.Empty<float>();
        private bool _cameraDependent;
        private bool _cameraBaked;

        public string Name => "CPU Mesh";
        public GeometryStrategy Strategy => GeometryStrategy.CpuMesh;
        public LineCapabilities Capabilities =>
            LineCapabilities.PixelWidth | LineCapabilities.WorldWidth | LineCapabilities.AnalyticAA |
            LineCapabilities.RoundCap | LineCapabilities.RoundJoin | LineCapabilities.DashedLine |
            LineCapabilities.DepthTest | LineCapabilities.XRay | LineCapabilities.PickingId | LineCapabilities.LocalTransform;

        public bool RequiresCameraBake => _cameraBaked;
        public void Initialize(in LineBackendContext context)
        {
            _shader = context.LineShader != null ? context.LineShader : Shader.Find(LineMaterialFactory.ShaderLineUrp);
            if (_shader == null)
                throw new InvalidOperationException($"Line shader not found. Expected '{LineMaterialFactory.ShaderLineUrp}'.");
            if (!_shader.isSupported) throw new NotSupportedException($"Shader '{_shader.name}' is not supported on this platform.");
            _materials?.Dispose();
            _materials = new LineMaterialCache(_shader, _styleTable);
        }

        public void Rebuild(LineRenderSystem system)
        {
            _resources.BeginRebuild();
            ClearBatches();
            _styleTable.Clear();
            _cameraDependent = false;
            var snapshots = system.GetRecordSnapshots();
            if (snapshots.Count == 0) { _cameraBaked = false; system.Stats.UploadedBytes += _styleTable.EnsureUploaded(); return; }

            for (int i = 0; i < snapshots.Count; i++)
            {
                var p = snapshots[i].Polyline;
                if (p != null && p.IsValid) _styleTable.AddOrGet(p.Style);
            }
            _grouper.Group(snapshots);
            system.Stats.UploadedBytes += _styleTable.EnsureUploaded();

            var keys = _grouper.SortedKeys;
            for (int i = 0; i < keys.Count; i++) BuildBatch(keys[i], _grouper[keys[i]], system.CameraHint);
            _cameraBaked = _cameraDependent;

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
            var vp = new Vector4(Mathf.Max(1, context.CameraPixelWidth), Mathf.Max(1, context.CameraPixelHeight), 0, 0);
            for (int i = 0; i < _batches.Count; i++)
            {
                var b = _batches[i];
                if (b.Mesh == null || b.Material == null) continue;
                int dc = system.Stats.DrawCalls;
                LineMaterialFactory.DrawMesh(cmd, b.Mesh, b.Material, b.OccludedMaterial, vp, _styleTable, ref dc);
                system.Stats.DrawCalls = dc;
            }
            if (context.HasScissorRect) cmd.DisableScissorRect();
        }

        public void Dispose()
        {
            ClearBatches();
            _materials?.Dispose();
            _materials = null;
            _resources.Dispose();
            _styleTable.Dispose();
            _pts = Array.Empty<Vector3>(); _segNrm = Array.Empty<Vector3>();
            _joinMode = Array.Empty<int>(); _joinMiter = Array.Empty<Vector3>();
            _joinDenom = Array.Empty<float>(); _joinInner = Array.Empty<float>(); _worldArcs = Array.Empty<float>();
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
            _vertices.Clear(); _colors.Clear(); _uv0.Clear(); _uv1.Clear(); _uv2.Clear(); _uv3.Clear(); _uv4.Clear(); _indices.Clear();

            for (int i = 0; i < records.Count; i++) AppendPolyline(records[i], camera);
            if (_vertices.Count == 0) return;

            var mesh = _resources.RentMesh();
            mesh.name = "MUD.Line.CpuMesh";
            mesh.indexFormat = _vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(_vertices);
            mesh.SetColors(_colors);
            mesh.SetUVs(0, _uv0);
            mesh.SetUVs(1, _uv1);
            mesh.SetUVs(2, _uv2);
            mesh.SetUVs(3, _uv3);
            mesh.SetUVs(4, _uv4);
            mesh.SetTriangles(_indices, 0);
            mesh.RecalculateBounds();
            var b = mesh.bounds;
            b.Expand(Mathf.Max(b.extents.magnitude * 0.01f, 0.5f));
            mesh.bounds = b;

            _materials.Get(key, out var mat, out var occluded);
            _batches.Add(new DrawBatch { Mesh = mesh, Material = mat, OccludedMaterial = occluded });
        }

        private void AppendPolyline(in LineRenderSystem.PolylineRecord snapshot, Camera camera)
        {
            var poly = snapshot.Polyline;
            var points = poly.Points;
            if (points == null || points.Length < 2) return;

            int n = points.Length;
            Matrix4x4 m = poly.Space == LineSpace.Local3D ? poly.LocalToWorld : Matrix4x4.identity;
            bool is2D = poly.Space == LineSpace.World2D;
            int segCount = poly.Closed ? n : n - 1;
            var style = poly.Style;
            if (!is2D || style.widthMode == WidthMode.Pixel ||
                (style.IsDashed && style.dashSpace == DashSpace.ScreenPixel)) _cameraDependent = true;
            float baseHalfWidth = Mathf.Max(style.width, 0.01f) * 0.5f;
            float widthMode = style.widthMode == WidthMode.Pixel ? 0f : 1f;
            float miterLimit = Mathf.Max(style.miterLimit, 1f);
            Vector4 dash = new Vector4(style.dashLength, style.gapLength, style.dashOffset, (float)style.dashSpace);
            int styleIndex = _styleTable.AddOrGet(style);

            if (_pts.Length < n)
            {
                _pts = new Vector3[n]; _joinMode = new int[n]; _joinMiter = new Vector3[n];
                _joinDenom = new float[n]; _joinInner = new float[n]; _worldArcs = new float[n];
            }
            if (_segNrm.Length < segCount) _segNrm = new Vector3[segCount];

            float hwAt(Vector3 worldPos) => style.widthMode == WidthMode.Pixel && camera != null
                ? baseHalfWidth * LineClipUtil.WorldUnitsPerPixel(camera, worldPos)
                : baseHalfWidth;

            for (int i = 0; i < n; i++)
            {
                Vector3 p = m.MultiplyPoint3x4(points[i]);
                if (is2D) p.z = 0f;
                _pts[i] = p;
                _worldArcs[i] = i == 0 ? 0f : _worldArcs[i - 1] + Vector3.Distance(_pts[i - 1], p);
            }

            // Segment normals (camera-facing in 3D, planar in 2D). Same convention in both modes:
            // n = cross(dir, axis) so joins can use one orientation rule.
            for (int s = 0; s < segCount; s++)
            {
                int i1 = (s + 1) % n;
                Vector3 d = _pts[i1] - _pts[s];
                float l = d.magnitude;
                _segNrm[s] = l > 1e-7f ? ComputeNormal(d / l, is2D, camera, (_pts[s] + _pts[i1]) * 0.5f) : Vector3.zero;
            }

            // Effective join mode + miter data per vertex.
            for (int i = 0; i < n; i++)
            {
                _joinMode[i] = JoinNone; _joinMiter[i] = Vector3.zero; _joinDenom[i] = 1f; _joinInner[i] = 1f;
                bool isJoin = poly.Closed || (i > 0 && i < n - 1);
                if (!isJoin) continue;
                int ip = (i - 1 + n) % n;
                int inx = (i + 1) % n;
                Vector3 d0 = _pts[i] - _pts[ip];
                Vector3 d1 = _pts[inx] - _pts[i];
                float l0 = d0.magnitude, l1 = d1.magnitude;
                if (l0 < 1e-6f || l1 < 1e-6f) continue;
                d0 /= l0; d1 /= l1;
                int prevSeg = (i - 1 + segCount) % segCount;
                int nextSeg = i % segCount;
                Vector3 nPrev = _segNrm[prevSeg], nNext = _segNrm[nextSeg];
                Vector3 miter = nPrev + nNext;
                float ml = miter.magnitude;
                float denom = ml > 1e-5f ? Vector3.Dot(miter / ml, nPrev) : 0f;
                bool validMiter = ml > 1e-5f && denom > 0.05f;
                Vector3 axis = is2D ? Vector3.forward : (_pts[i] - (camera != null ? camera.transform.position : Vector3.zero));
                float turn = Vector3.Dot(Vector3.Cross(d0, d1), axis);
                float inner = turn > 0f ? -1f : 1f;

                if (style.joinMode == LineJoinMode.Miter)
                {
                    if (!validMiter) { _joinMode[i] = JoinBevel; continue; }
                    float ratio = 1f / Mathf.Max(denom, 1e-4f);
                    if (ratio <= miterLimit) { _joinMode[i] = JoinMiter; _joinMiter[i] = miter / ml; _joinDenom[i] = denom; _joinInner[i] = inner; }
                    else _joinMode[i] = JoinBevel;
                }
                else if (style.joinMode == LineJoinMode.Bevel) _joinMode[i] = JoinBevel;
                else _joinMode[i] = JoinRound;

                if (_joinMode[i] != JoinMiter)
                {
                    _joinMiter[i] = ml > 1e-5f ? miter / ml : nNext;
                    _joinDenom[i] = Mathf.Max(denom, 0.05f);
                    _joinInner[i] = inner;
                }
            }

            // Screen-pixel dashes need the cumulative screen arc; bake it when the camera is known.
            float[] screenArcs = null; Vector2[] screenPts = null;
            bool arcInScreen = style.IsDashed && style.dashSpace == DashSpace.ScreenPixel &&
                               LineClipUtil.TryComputeScreenArcs(camera, SlicePts(n), out screenArcs, out screenPts);
            float arcFlag = arcInScreen ? 1f : 0f;

            float ArcAt(int idx) => arcInScreen ? screenArcs[idx] : _worldArcs[idx];

            // 1) Body geometry. Pure miter/butt segments are one quad; segments touching a
            // bevel/round join are split into two half quads so the inner miter and outer flat
            // corners meet without overlapping.
            for (int i = 0; i < segCount; i++)
            {
                int i0 = i, i1 = (i + 1) % n;
                Vector3 p0 = _pts[i0], p1 = _pts[i1];
                Vector3 dir = p1 - p0;
                float len = dir.magnitude;
                if (len < 1e-5f) continue;
                dir /= len;

                float arc0 = ArcAt(i0);
                float arc1 = arcInScreen
                    ? arc0 + Vector2.Distance(screenPts[i0], screenPts[i1])
                    : arc0 + len;

                Vector3 origP0 = p0, origP1 = p1;
                if (!is2D && !LineClipUtil.ClipSegmentNearPlane(camera, ref p0, ref p1, ref arc0, ref arc1)) continue;
                bool clippedStart = (p0 - origP0).sqrMagnitude > 1e-8f;
                bool clippedEnd = (p1 - origP1).sqrMagnitude > 1e-8f;

                Vector3 nrm = _segNrm[i];
                float hw0 = hwAt(p0), hw1 = hwAt(p1);

                bool split = IsBevelOrRound(_joinMode[i0]) || IsBevelOrRound(_joinMode[i1]);
                if (!split)
                {
                    Vector3 aLeft = p0 + CornerOffset(i0, +1f, nrm, hw0);
                    Vector3 aRight = p0 + CornerOffset(i0, -1f, nrm, hw0);
                    Vector3 bLeft = p1 + CornerOffset(i1, +1f, nrm, hw1);
                    Vector3 bRight = p1 + CornerOffset(i1, -1f, nrm, hw1);
                    AddQuad(aRight, aLeft, bLeft, bRight, style.color, arc0, arc1, (hw0 + hw1) * 0.5f, widthMode, dash, styleIndex, arcFlag, p0, p1);
                }
                else
                {
                    for (int half = 0; half < 2; half++)
                    {
                        float side = half == 0 ? 1f : -1f;
                        Vector3 aEdge = p0 + CornerOffset(i0, side, nrm, hw0);
                        Vector3 bEdge = p1 + CornerOffset(i1, side, nrm, hw1);
                        AddHalfQuad(p0, aEdge, p1, bEdge, side, style.color, arc0, arc1, (hw0 + hw1) * 0.5f, widthMode, dash, styleIndex, arcFlag, p0, p1);
                    }
                }

                // Caps for endpoints of non-closed polylines.
                if (!poly.Closed && style.capMode != LineCapMode.Butt)
                {
                    bool isRound = style.capMode == LineCapMode.Round;
                    if (i == 0 && !clippedStart)
                    {
                        if (isRound) AddRoundCap(p0, -dir, nrm, hw0, style.color, arc0, widthMode, dash, styleIndex, arcFlag, p0, p1);
                        else AddSquareCap(p0, -dir, nrm, hw0, style.color, arc0, widthMode, dash, styleIndex, arcFlag, p0, p1);
                    }
                    if (i == segCount - 1 && !clippedEnd)
                    {
                        if (isRound) AddRoundCap(p1, dir, nrm, hw1, style.color, arc1, widthMode, dash, styleIndex, arcFlag, p0, p1);
                        else AddSquareCap(p1, dir, nrm, hw1, style.color, arc1, widthMode, dash, styleIndex, arcFlag, p0, p1);
                    }
                }
            }

            // 2) Outer join fills for bevel / round joins (miter needs no fill; quads meet at miter line).
            for (int i = 0; i < n; i++)
            {
                int mode = _joinMode[i];
                if (mode != JoinBevel && mode != JoinRound) continue;
                int ip = (i - 1 + n) % n, inx = (i + 1) % n;
                Vector3 p = _pts[i];
                if ((p - _pts[ip]).sqrMagnitude < 1e-10f || (_pts[inx] - p).sqrMagnitude < 1e-10f) continue;
                int prevSeg = (i - 1 + segCount) % segCount;
                int nextSeg = i % segCount;
                Vector3 nPrev = _segNrm[prevSeg], nNext = _segNrm[nextSeg];
                float hw = hwAt(p);
                float outer = -_joinInner[i];
                Vector3 dirPrev = (nPrev * outer).normalized;
                Vector3 dirNext = (nNext * outer).normalized;
                if (dirPrev.sqrMagnitude < 1e-8f || dirNext.sqrMagnitude < 1e-8f) continue;
                Vector3 o0 = p + dirPrev * hw;
                Vector3 o1 = p + dirNext * hw;
                float arc = ArcAt(i);
                Vector3 segA = _pts[ip], segB = p;
                if (mode == JoinRound)
                    AddRoundJoin(p, o0, o1, dirPrev, dirNext, hw, style.color, arc, widthMode, dash, styleIndex, arcFlag, segA, segB);
                else
                    AddTri(p, o0, o1, style.color, arc, hw, widthMode, dash, styleIndex, arcFlag, segA, segB);
            }
        }

        private Vector3[] SlicePts(int count)
        {
            if (_pts.Length == count) return _pts;
            var copy = new Vector3[count];
            Array.Copy(_pts, copy, count);
            return copy;
        }

        private static bool IsBevelOrRound(int mode) => mode == JoinBevel || mode == JoinRound;

        private Vector3 CornerOffset(int vertex, float side, Vector3 segNrm, float hw)
        {
            int mode = _joinMode[vertex];
            if (mode == JoinNone) return segNrm * (side * hw);
            if (mode == JoinMiter) return _joinMiter[vertex] * (hw / _joinDenom[vertex]) * side;
            if (Mathf.Abs(side - _joinInner[vertex]) < 0.5f)
                return _joinMiter[vertex] * (hw / _joinDenom[vertex]) * side;
            return segNrm * (side * hw);
        }

        private static Vector3 ComputeNormal(Vector3 dir, bool is2D, Camera camera, Vector3 midpoint)
        {
            if (is2D) return new Vector3(dir.y, -dir.x, 0f);
            if (camera != null)
            {
                Vector3 viewDir = camera.orthographic
                    ? camera.transform.forward
                    : midpoint - camera.transform.position;
                Vector3 n = Vector3.Cross(dir, viewDir);
                if (n.sqrMagnitude > 1e-10f) return n.normalized;
            }
            if (Mathf.Abs(dir.z) > 0.999f && Mathf.Abs(dir.x) < 0.01f && Mathf.Abs(dir.y) < 0.01f)
                return new Vector3(dir.y, -dir.x, 0f);
            Vector3 up = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            Vector3 fallback = Vector3.Cross(dir, up);
            return fallback.sqrMagnitude > 1e-10f ? fallback.normalized : Vector3.up;
        }

        private void AddRoundJoin(Vector3 center, Vector3 a, Vector3 b, Vector3 na, Vector3 nb, float radius, Color color, float arc, float widthMode, Vector4 dash, int styleIndex, float arcFlag, Vector3 segA, Vector3 segB)
        {
            float angle = Mathf.Atan2(Vector3.Cross(na, nb).magnitude, Mathf.Clamp(Vector3.Dot(na, nb), -1f, 1f));
            int steps = Mathf.Clamp(Mathf.CeilToInt(angle / (Mathf.PI / 16f)), 2, 16);
            Vector3 prev = a;
            for (int i = 1; i <= steps; i++)
            {
                Vector3 dir = Vector3.Slerp(na, nb, i / (float)steps).normalized;
                Vector3 p = center + dir * radius;
                AddTri(center, prev, p, color, arc, radius, widthMode, dash, styleIndex, arcFlag, segA, segB);
                prev = p;
            }
        }

        private void AddTri(Vector3 a, Vector3 b, Vector3 c, Color color, float arc, float halfWidth, float widthMode, Vector4 dash, int styleIndex, float arcFlag, Vector3 segA, Vector3 segB)
        {
            int start = _vertices.Count;
            // a is the joint, b/c are on the rim: the edge coordinate gives the fill its AA ramp
            // (a constant 0 made every join fill hard-edged).
            Vector4 uv0Center = new Vector4(0, arc, halfWidth, widthMode), uv0Rim = new Vector4(1, arc, halfWidth, widthMode);
            Vector4 si = new Vector4(styleIndex, arcFlag, arc, arc);
            Vector4 sa = new Vector4(segA.x, segA.y, segA.z, 0), sb = new Vector4(segB.x, segB.y, segB.z, 0);
            _vertices.Add(a); _colors.Add(color); _uv0.Add(uv0Center); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _vertices.Add(b); _colors.Add(color); _uv0.Add(uv0Rim); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _vertices.Add(c); _colors.Add(color); _uv0.Add(uv0Rim); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
        }

        private void AddQuad(Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3, Color color, float arc0, float arc1, float halfWidth, float widthMode, Vector4 dash, int styleIndex, float arcFlag, Vector3 segA, Vector3 segB)
        {
            int start = _vertices.Count;
            Vector4 si = new Vector4(styleIndex, arcFlag, arc0, arc1);
            Vector4 sa = new Vector4(segA.x, segA.y, segA.z, 0), sb = new Vector4(segB.x, segB.y, segB.z, 0);
            _vertices.Add(v0); _colors.Add(color); _uv0.Add(new Vector4(-1, arc0, halfWidth, widthMode)); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _vertices.Add(v1); _colors.Add(color); _uv0.Add(new Vector4(1, arc0, halfWidth, widthMode)); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _vertices.Add(v2); _colors.Add(color); _uv0.Add(new Vector4(1, arc1, halfWidth, widthMode)); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _vertices.Add(v3); _colors.Add(color); _uv0.Add(new Vector4(-1, arc1, halfWidth, widthMode)); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
            _indices.Add(start); _indices.Add(start + 2); _indices.Add(start + 3);
        }

        private void AddHalfQuad(Vector3 center0, Vector3 edge0, Vector3 center1, Vector3 edge1, float side, Color color, float arc0, float arc1, float halfWidth, float widthMode, Vector4 dash, int styleIndex, float arcFlag, Vector3 segA, Vector3 segB)
        {
            int start = _vertices.Count;
            Vector4 si = new Vector4(styleIndex, arcFlag, arc0, arc1);
            Vector4 sa = new Vector4(segA.x, segA.y, segA.z, 0), sb = new Vector4(segB.x, segB.y, segB.z, 0);
            _vertices.Add(center0); _colors.Add(color); _uv0.Add(new Vector4(0, arc0, halfWidth, widthMode)); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _vertices.Add(edge0); _colors.Add(color); _uv0.Add(new Vector4(side, arc0, halfWidth, widthMode)); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _vertices.Add(edge1); _colors.Add(color); _uv0.Add(new Vector4(side, arc1, halfWidth, widthMode)); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _vertices.Add(center1); _colors.Add(color); _uv0.Add(new Vector4(0, arc1, halfWidth, widthMode)); _uv1.Add(dash); _uv2.Add(si); _uv3.Add(sa); _uv4.Add(sb);
            _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
            _indices.Add(start); _indices.Add(start + 2); _indices.Add(start + 3);
        }

        private void AddRoundCap(Vector3 center, Vector3 outwardDir, Vector3 normal, float halfWidth, Color color, float arc, float widthMode, Vector4 dash, int styleIndex, float arcFlag, Vector3 segA, Vector3 segB)
        {
            const int steps = 6;
            Vector3 side = normal * halfWidth;
            Vector3 prev = center + side, prevOpp = center - side;
            for (int i = 1; i <= steps; i++)
            {
                float ang = i / (float)steps * Mathf.PI * 0.5f;
                float s = Mathf.Sin(ang), c = Mathf.Cos(ang);
                Vector3 offset = normal * (c * halfWidth) + outwardDir * (s * halfWidth);
                Vector3 p = center + offset, pOpp = center - normal * (c * halfWidth) + outwardDir * (s * halfWidth);
                AddQuad(prevOpp, prev, p, pOpp, color, arc, arc, halfWidth, widthMode, dash, styleIndex, arcFlag, segA, segB);
                prev = p; prevOpp = pOpp;
            }
        }

        private void AddSquareCap(Vector3 center, Vector3 outwardDir, Vector3 normal, float halfWidth, Color color, float arc, float widthMode, Vector4 dash, int styleIndex, float arcFlag, Vector3 segA, Vector3 segB)
        {
            Vector3 side = normal * halfWidth, ext = outwardDir * halfWidth;
            AddQuad(center - side, center + side, center + side + ext, center - side + ext, color, arc, arc, halfWidth, widthMode, dash, styleIndex, arcFlag, segA, segB);
        }
    }
}
