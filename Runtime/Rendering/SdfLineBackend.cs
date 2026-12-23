using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines
{
    /// <summary>
    /// 2D SDF line backend. Per-segment quads with join SDF (round joins via min with adjacent segments),
    /// closed wrap, cap handling, and dash continuity.
    /// </summary>
    public sealed class SdfLineBackend : ILineRenderBackend
    {
        private sealed class DrawBatch
        {
            public Mesh Mesh;
            public Material Material;
            public Material OccludedMaterial;
        }

        private readonly List<DrawBatch> _batches = new List<DrawBatch>();
        private readonly LineSnapshotGrouper _grouper = new LineSnapshotGrouper();
        private readonly LineResourcePool _resources = new LineResourcePool();
        private readonly List<Vector3> _runPoints = new List<Vector3>(1024);
        private readonly List<LineDashSplitter.Run> _runs = new List<LineDashSplitter.Run>(64);
        private readonly List<Vector3> _vertices = new List<Vector3>(1024);
        private readonly List<Color> _colors = new List<Color>(1024);
        private readonly List<Vector4> _uv0 = new List<Vector4>(1024); // localX, localY, halfWidth, widthMode
        private readonly List<Vector4> _uv1 = new List<Vector4>(1024); // segLen, arcStart, dashLen, gapLen
        private readonly List<Vector4> _uv2 = new List<Vector4>(1024); // dashOffset, dashSpace, styleIndex, capMode
        private readonly List<Vector4> _uv3 = new List<Vector4>(1024); // prevA.xyz, hasPrev
        private readonly List<Vector4> _uv4 = new List<Vector4>(1024); // prevB.xyz, hasNext
        private readonly List<Vector4> _uv5 = new List<Vector4>(1024); // nextA.xyz, isClosed
        private readonly List<Vector4> _uv6 = new List<Vector4>(1024); // nextB.xyz, 0
        private readonly List<Vector4> _uv7 = new List<Vector4>(1024); // run start/end plane distance, piece type, 0
        private readonly List<int> _indices = new List<int>(2048);
        private Shader _shader;
        private LineMaterialCache _materials;
        private readonly LineStyleTable _styleTable = new LineStyleTable();
        private Vector3[] _worldPts = Array.Empty<Vector3>();
        private bool _cameraDependent;
        private bool _cameraBaked;
        // Boundary planes of the dash run being emitted (world space, normals point into the run).
        private Vector3 _runStartPoint, _runStartDir, _runEndPoint, _runEndDir;
        private bool _runHasCapPlanes;

        public string Name => "SDF 2D";
        public GeometryStrategy Strategy => GeometryStrategy.Sdf2D;
        public LineCapabilities Capabilities =>
            LineCapabilities.PixelWidth | LineCapabilities.WorldWidth | LineCapabilities.AnalyticAA |
            LineCapabilities.SdfShape | LineCapabilities.RoundCap | LineCapabilities.RoundJoin |
            LineCapabilities.DashedLine | LineCapabilities.DepthTest | LineCapabilities.XRay |
            LineCapabilities.PickingId | LineCapabilities.LocalTransform;

        public bool RequiresCameraBake => _cameraBaked;

        public void Initialize(in LineBackendContext context)
        {
            _shader = context.LineShader != null ? context.LineShader : Shader.Find(LineMaterialFactory.ShaderSdfUrp);
            if (_shader == null) throw new InvalidOperationException("SDF shader not found.");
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
            system.Stats.VertexCount = verts; system.Stats.IndexCount = inds;
        }

        public void Render(in LineRenderPassContext context, LineRenderSystem system)
        {
            if (context.CommandBuffer == null) return;
            var cmd = context.CommandBuffer;
            if (context.HasScissorRect) cmd.EnableScissorRect(context.ScissorRectPixel);
            var vp = new Vector4(Mathf.Max(1, context.CameraPixelWidth), Mathf.Max(1, context.CameraPixelHeight), 0f, 0f);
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

        public void Dispose() { ClearBatches(); _materials?.Dispose(); _materials = null; _resources.Dispose(); _styleTable.Dispose(); }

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
            _vertices.Clear(); _colors.Clear(); _uv0.Clear(); _uv1.Clear(); _uv2.Clear(); _uv3.Clear(); _uv4.Clear(); _uv5.Clear(); _uv6.Clear(); _uv7.Clear(); _indices.Clear();
            for (int i = 0; i < records.Count; i++) AppendPolyline(records[i], camera);
            if (_vertices.Count == 0) return;
            var mesh = _resources.RentMesh();
            mesh.name = "MUD.Line.Sdf";
            mesh.indexFormat = _vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(_vertices); mesh.SetColors(_colors); mesh.SetUVs(0, _uv0); mesh.SetUVs(1, _uv1); mesh.SetUVs(2, _uv2); mesh.SetUVs(3, _uv3); mesh.SetUVs(4, _uv4); mesh.SetUVs(5, _uv5); mesh.SetUVs(6, _uv6); mesh.SetUVs(7, _uv7);
            mesh.SetTriangles(_indices, 0); mesh.RecalculateBounds();
            var _b = mesh.bounds; _b.Expand(Mathf.Max(_b.extents.magnitude * 0.05f, 10.0f)); mesh.bounds = _b;
            _materials.Get(key, out var mat, out var occluded);
            _batches.Add(new DrawBatch { Mesh = mesh, Material = mat, OccludedMaterial = occluded });
        }

        private void AppendPolyline(in LineRenderSystem.PolylineRecord snapshot, Camera camera)
        {
            var poly = snapshot.Polyline; var points = poly.Points;
            if (points == null || points.Length < 2) return;
            Matrix4x4 m = poly.Space == LineSpace.Local3D ? poly.LocalToWorld : Matrix4x4.identity;
            bool is2D = poly.Space == LineSpace.World2D;
            int n = points.Length;
            var style = poly.Style;
            if (!is2D || style.widthMode == WidthMode.Pixel) _cameraDependent = true;
            float halfW = Mathf.Max(style.width, 0.01f) * 0.5f;
            float widthMode = style.widthMode == WidthMode.Pixel ? 0f : 1f;
            int styleIndex = _styleTable.AddOrGet(style);

            if (_worldPts.Length < n) _worldPts = new Vector3[n];
            for (int k = 0; k < n; k++)
            {
                Vector3 w = m.MultiplyPoint3x4(points[k]);
                if (is2D) w.z = 0f;
                _worldPts[k] = w;
            }

            // Dash arc: screen pixels when requested and available, otherwise world units.
            float[] arc = snapshot.ArcLengths;
            float total = snapshot.TotalLength;
            if (style.IsDashed && style.dashSpace == DashSpace.ScreenPixel && camera != null
                && LineClipUtil.TryComputeScreenArcs(camera, _worldPts, n, out var screenArcs, out var screenPts))
            {
                arc = screenArcs;
                total = screenArcs[n - 1] + (poly.Closed ? Vector2.Distance(screenPts[n - 1], screenPts[0]) : 0f);
            }
            if (arc == null || arc.Length < n) return;

            _runPoints.Clear();
            _runs.Clear();
            LineDashSplitter.Split(_worldPts, n, arc, total, poly.Closed,
                style.dashLength, style.gapLength, style.dashOffset, _runPoints, _runs);

            bool wholeLoop = poly.Closed && _runs.Count == 1
                             && _runs[0].Start <= 1e-4f && _runs[0].End >= total - 1e-4f;
            for (int r = 0; r < _runs.Count; r++)
                EmitRun(_runPoints, _runs[r], style, styleIndex, widthMode, halfW, is2D, camera, wholeLoop);
        }

        private void EmitRun(List<Vector3> pts, in LineDashSplitter.Run run, in LineStyle style, int styleIndex,
            float widthMode, float halfW, bool is2D, Camera camera, bool closedLoop)
        {
            int first = run.FirstPoint;
            int count = run.PointCount;
            _runHasCapPlanes = !closedLoop;
            if (_runHasCapPlanes)
            {
                _runStartPoint = pts[first];
                _runEndPoint = pts[first + count - 1];
                Vector3 startDir = pts[first + 1] - _runStartPoint;
                Vector3 endDir = _runEndPoint - pts[first + count - 2];
                _runStartDir = startDir.sqrMagnitude > 1e-12f ? startDir.normalized : Vector3.right;
                _runEndDir = endDir.sqrMagnitude > 1e-12f ? endDir.normalized : _runStartDir;
            }
            for (int i = 0; i < count - 1; i++)
            {
                Vector3 p0 = pts[first + i];
                Vector3 p1 = pts[first + i + 1];
                Vector3 origP0 = p0, origP1 = p1;
                float dummyA = 0f, dummyB = 1f;
                if (!is2D && !LineClipUtil.ClipSegmentNearPlane(camera, ref p0, ref p1, ref dummyA, ref dummyB)) continue;
                bool clippedStart = (p0 - origP0).sqrMagnitude > 1e-8f;
                bool clippedEnd = (p1 - origP1).sqrMagnitude > 1e-8f;
                Vector3 dir = p1 - p0;
                float len = dir.magnitude;
                if (len < 1e-6f) continue;
                dir /= len;
                Vector3 normal = ComputeNormal(dir, is2D, camera, (p0 + p1) * 0.5f);

                // A whole closed loop repeats its first point at the end, so the cyclic index
                // space is count-1 and the wrap neighbors are available for the first/last segment.
                int loopCount = count - 1;
                bool hasPrev = closedLoop ? loopCount > 2 : i > 0;
                bool hasNext = closedLoop ? loopCount > 2 : i < count - 2;
                if (clippedStart) hasPrev = false;
                if (clippedEnd) hasNext = false;
                Vector3 prevA = p0, prevB = p0, nextA = p1, nextB = p1;
                if (hasPrev) prevA = pts[first + (closedLoop ? (i - 1 + loopCount) % loopCount : i - 1)];
                if (hasNext) nextB = pts[first + (closedLoop ? (i + 2) % loopCount : i + 2)];

                float halfWp0 = halfW, halfWp1 = halfW, pxPerWorld0 = 1f, pxPerWorld1 = 1f;
                if (camera != null)
                {
                    float wupp0 = Mathf.Max(LineClipUtil.WorldUnitsPerPixel(camera, p0), 1e-6f);
                    float wupp1 = Mathf.Max(LineClipUtil.WorldUnitsPerPixel(camera, p1), 1e-6f);
                    pxPerWorld0 = 1f / wupp0;
                    pxPerWorld1 = 1f / wupp1;
                    if (style.widthMode == WidthMode.Pixel)
                    {
                        halfWp0 = halfW * wupp0;
                        halfWp1 = halfW * wupp1;
                    }
                }
                AddSdfQuad(p0, p1, dir, normal, len, halfWp0, halfWp1, pxPerWorld0, pxPerWorld1,
                    widthMode, style, styleIndex, prevA, prevB, nextA, nextB, hasPrev, hasNext, closedLoop);

                // Miter join: the union SDF only gives a round join, so fill the wedge between the
                // two outer offset lines as its own primitive. Emitted at the segment end only,
                // so each joint gets exactly one piece (the closed wrap is the last segment's end).
                if (style.joinMode == LineJoinMode.Miter && hasNext)
                {
                    float miterLimit = Mathf.Max(style.miterLimit, 1f);
                    if (MiterRatio(p0, p1, nextB) <= miterLimit)
                        AddSdfMiterJoin(p1, p0, nextB, style, styleIndex,
                            style.widthMode == WidthMode.Pixel ? halfW : halfW * pxPerWorld1);
                }

                // Round caps at run ends are camera-facing discs in 3D (the ribbon end is flat).
                // Dashed runs rely on the shader's in-plane round cap instead of a disc per dash end.
                if (!is2D && camera != null && !style.IsDashed && style.capMode == LineCapMode.Round)
                {
                    if (i == 0 && !clippedStart)
                        AddSdfDisc(p0, camera, style.widthMode == WidthMode.Pixel ? halfW * LineClipUtil.WorldUnitsPerPixel(camera, p0) : halfW, widthMode, style, styleIndex);
                    if (i == count - 2 && !clippedEnd)
                        AddSdfDisc(p1, camera, style.widthMode == WidthMode.Pixel ? halfW * LineClipUtil.WorldUnitsPerPixel(camera, p1) : halfW, widthMode, style, styleIndex);
                }
            }
        }

        /// <summary>Miter length in units of the half width (1 / cos(half angle)).</summary>
        private static float MiterRatio(Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 d0 = b - a, d1 = c - b;
            float l0 = d0.magnitude, l1 = d1.magnitude;
            if (l0 < 1e-6f || l1 < 1e-6f) return float.MaxValue;
            float dot = Mathf.Clamp(Vector3.Dot(d0 / l0, d1 / l1), -1f, 1f);
            float cosHalf = Mathf.Sqrt(Mathf.Max(0f, (1f + dot) * 0.5f));
            return cosHalf > 1e-4f ? 1f / cosHalf : float.MaxValue;
        }

        // One quad per miter joint; the vertex shader builds the wedge in screen space.
        private void AddSdfMiterJoin(Vector3 joint, Vector3 prev, Vector3 next, in LineStyle style, int styleIndex, float halfWpx)
        {
            int start = _vertices.Count;
            for (int k = 0; k < 4; k++)
            {
                float cornerU = k >= 2 ? 1f : 0f;
                float cornerV = (k == 0 || k == 3) ? -1f : 1f;
                _vertices.Add(joint);
                _colors.Add(style.color);
                _uv0.Add(new Vector4(cornerU, cornerV, halfWpx, 0f));
                _uv1.Add(Vector4.zero);
                _uv2.Add(new Vector4(0f, 0f, styleIndex, 0f));
                _uv3.Add(new Vector4(prev.x, prev.y, prev.z, 1f));
                _uv4.Add(new Vector4(next.x, next.y, next.z, 1f));
                _uv5.Add(Vector4.zero);
                _uv6.Add(Vector4.zero);
                _uv7.Add(new Vector4(0f, 0f, 2f, 0f));
            }
            _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
            _indices.Add(start); _indices.Add(start + 2); _indices.Add(start + 3);
        }

        private void AddSdfDisc(Vector3 center, Camera camera, float halfW, float widthMode, in LineStyle style, int styleIndex)
        {
            float ext = halfW + 2f * LineClipUtil.WorldUnitsPerPixel(camera, center);
            Vector3 rx = camera.transform.right * ext;
            Vector3 uy = camera.transform.up * ext;
            int start = _vertices.Count;
            _vertices.Add(center - rx - uy); _vertices.Add(center - rx + uy);
            _vertices.Add(center + rx + uy); _vertices.Add(center + rx - uy);
            for (int i = 0; i < 4; i++) _colors.Add(style.color);
            _uv0.Add(new Vector4(-1f, -1f, halfW, widthMode)); _uv0.Add(new Vector4(-1f, 1f, halfW, widthMode));
            _uv0.Add(new Vector4(1f, 1f, halfW, widthMode)); _uv0.Add(new Vector4(1f, -1f, halfW, widthMode));
            Vector4 uv1 = new Vector4(ext, 0f, 0f, 0f);
            Vector4 uv2 = new Vector4(style.dashOffset, (float)style.dashSpace, styleIndex, (float)style.capMode);
            Vector4 uv7 = new Vector4(0f, 0f, 1f, 0f);
            for (int i = 0; i < 4; i++)
            {
                _uv1.Add(uv1); _uv2.Add(uv2);
                _uv3.Add(Vector4.zero); _uv4.Add(Vector4.zero); _uv5.Add(Vector4.zero); _uv6.Add(Vector4.zero); _uv7.Add(uv7);
            }
            _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
            _indices.Add(start); _indices.Add(start + 2); _indices.Add(start + 3);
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
                // Near edge-on the cross product direction is numerically unstable and flips
                // between adjacent segments, which shows as a lobe/notch at the silhouette.
                // Fade toward a stable lateral direction as the segment turns into the view axis.
                Vector3 stable = Vector3.Cross(dir, camera.transform.up);
                if (stable.sqrMagnitude < 1e-6f) stable = Vector3.Cross(dir, camera.transform.right);
                float viewMag = Mathf.Max(viewDir.magnitude, 1e-6f);
                float k = Mathf.Clamp01(n.magnitude / (viewMag * 0.25f));
                if (k < 1f && stable.sqrMagnitude > 1e-6f && n.sqrMagnitude > 1e-10f)
                    n = Vector3.Slerp(stable.normalized, n.normalized, k);
                if (n.sqrMagnitude > 1e-10f) return n.normalized;
            }
            Vector3 up = Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up;
            Vector3 fallback = Vector3.Cross(dir, up);
            return fallback.sqrMagnitude > 1e-10f ? fallback.normalized : Vector3.up;
        }

        private void AddSdfQuad(Vector3 p0, Vector3 p1, Vector3 dir, Vector3 n, float segLen, float halfW0, float halfW1, float pxPerWorld0, float pxPerWorld1, float widthMode, in LineStyle style, int styleIndex,
            Vector3 prevA, Vector3 prevB, Vector3 nextA, Vector3 nextB, bool hasPrev, bool hasNext, bool closed)
        {
            // The union reaches at most ~halfW past the segment (round join/cap), plus 2px for AA.
            float pad0 = halfW0 + 2f / Mathf.Max(pxPerWorld0, 1e-4f);
            float pad1 = halfW1 + 2f / Mathf.Max(pxPerWorld1, 1e-4f);
            float pad = Mathf.Max(pad0, pad1);
            Vector3 ext = dir * pad;
            Vector3 side0 = n * (halfW0 + pad0);
            Vector3 side1 = n * (halfW1 + pad1);
            Vector3 v0 = p0 - ext - side0; Vector3 v1 = p0 - ext + side0; Vector3 v2 = p1 + ext + side1; Vector3 v3 = p1 + ext - side1;
            int start = _vertices.Count;
            _vertices.Add(v0); _vertices.Add(v1); _vertices.Add(v2); _vertices.Add(v3);
            _colors.Add(style.color); _colors.Add(style.color); _colors.Add(style.color); _colors.Add(style.color);

            float x0 = -pad / Mathf.Max(segLen, 1e-5f); float x1 = 1f + pad / Mathf.Max(segLen, 1e-5f);
            float y0 = 1f + pad0 / Mathf.Max(halfW0, 1e-5f);
            float y1 = 1f + pad1 / Mathf.Max(halfW1, 1e-5f);
            _uv0.Add(new Vector4(x0, -y0, halfW0, widthMode)); _uv0.Add(new Vector4(x0, y0, halfW0, widthMode));
            _uv0.Add(new Vector4(x1, y1, halfW1, widthMode)); _uv0.Add(new Vector4(x1, -y1, halfW1, widthMode));

            Vector4 uv1 = new Vector4(segLen, 0f, 0f, 0f);
            _uv1.Add(uv1); _uv1.Add(uv1); _uv1.Add(uv1); _uv1.Add(uv1);
            Vector4 uv2 = new Vector4(0f, 0f, styleIndex, (float)style.capMode);
            _uv2.Add(uv2); _uv2.Add(uv2); _uv2.Add(uv2); _uv2.Add(uv2);

            // Neighbor endpoints stay in world space so every quad measures the same 3D distances
            // and the ownership tie-break matches across rotated 3D ribbons.
            Vector4 uv3 = new Vector4(prevA.x, prevA.y, prevA.z, hasPrev ? 1f : 0f);
            Vector4 uv4 = new Vector4(prevB.x, prevB.y, prevB.z, hasNext ? 1f : 0f);
            Vector4 uv5 = new Vector4(nextA.x, nextA.y, nextA.z, closed ? 1f : 0f);
            Vector4 uv6a = new Vector4(nextB.x, nextB.y, nextB.z, pxPerWorld0);
            Vector4 uv6b = new Vector4(nextB.x, nextB.y, nextB.z, pxPerWorld1);
            _uv3.Add(uv3); _uv3.Add(uv3); _uv3.Add(uv3); _uv3.Add(uv3);
            _uv4.Add(uv4); _uv4.Add(uv4); _uv4.Add(uv4); _uv4.Add(uv4);
            _uv5.Add(uv5); _uv5.Add(uv5); _uv5.Add(uv5); _uv5.Add(uv5);
            _uv6.Add(uv6a); _uv6.Add(uv6a); _uv6.Add(uv6b); _uv6.Add(uv6b);
            // xy: signed distance of each corner to the run's start/end boundary planes
            // (affine in world space, so the fragment interpolation is exact).
            Vector4 CapPlane(Vector3 v) => _runHasCapPlanes
                ? new Vector4(Vector3.Dot(v - _runStartPoint, _runStartDir),
                              Vector3.Dot(v - _runEndPoint, -_runEndDir), 0f, 0f)
                : new Vector4(1e9f, 1e9f, 0f, 0f);
            _uv7.Add(CapPlane(v0)); _uv7.Add(CapPlane(v1)); _uv7.Add(CapPlane(v2)); _uv7.Add(CapPlane(v3));

            _indices.Add(start); _indices.Add(start + 1); _indices.Add(start + 2);
            _indices.Add(start); _indices.Add(start + 2); _indices.Add(start + 3);
        }

    }
}
