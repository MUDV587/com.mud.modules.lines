using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines.Picking
{
    /// <summary>
    /// GPU ID picking. Renders polylines into an ID RT and reads back the pixel.
    /// Supports sync TryPick and async RequestPick/TryCompletePick (AsyncGPUReadback).
    /// After GPU hit, refines segment/t/distance on CPU for the hit polyline.
    /// </summary>
    public sealed class GpuIdPickingProvider : ILinePickingProvider, IDisposable
    {
        private struct PendingPick
        {
            public bool Active;
            public AsyncGPUReadbackRequest Request;
            public int W;
            public int Px, Py, Rx, Ry, Tw, Th;
            public Camera Camera;
            public Vector2 ScreenPoint;
            public uint MaskObjectId;
            public List<LineRenderSystem.PolylineRecord> Records;
        }

        private readonly LineRenderSystem _system;
        private Shader _idShader;
        private Material _idMaterial;
        private readonly List<Mesh> _tempMeshes = new List<Mesh>();
        private readonly List<(uint handle, float dist)> _syncCandidates = new List<(uint handle, float dist)>(9);
        private readonly List<(uint handle, float dist)> _asyncCandidates = new List<(uint handle, float dist)>(9);
        private readonly List<Vector3> _polyVerts = new List<Vector3>(256);
        private readonly List<int> _polyTris = new List<int>(384);
        private readonly MaterialPropertyBlock _mpb = new MaterialPropertyBlock();
        private Texture2D _readTex;
        private PendingPick _pending;
        private RenderTexture _cachedRt;
        private int _cachedW, _cachedH;
        private int _lastRenderedVersion = -1;
        private Matrix4x4 _lastView, _lastProj;

        public bool IsSupported => _idShader != null || Shader.Find("MUD/Lines/LineIdURP") != null;
        public bool HasPendingPick => _pending.Active;

        public GpuIdPickingProvider(LineRenderSystem system = null)
        {
            _system = system ?? LineRenderSystem.Default;
        }

        public bool TryPick(in LinePickRequest request, out LineHitResult hit)
        {
            hit = LineHitResult.Miss;
            if (!RenderPick(request, out int px, out int py, out var records)) return false;
            var prevActive = RenderTexture.active;
            try
            {
                RenderTexture.active = _cachedRt;
                int tw = 3, th = 3;
                int rx = Mathf.Clamp(px - 1, 0, _cachedRt.width - tw);
                int ry = Mathf.Clamp(py - 1, 0, _cachedRt.height - th);
                EnsureReadTex(tw, th);
                _readTex.ReadPixels(new Rect(rx, ry, tw, th), 0, 0, false);
                _readTex.Apply(false, false);
                int cx = px - rx, cy = py - ry;
                var candidates = _syncCandidates;
                candidates.Clear();
                for (int y = 0; y < th; y++)
                for (int x = 0; x < tw; x++)
                {
                    var c = _readTex.GetPixel(x, y);
                    uint hid = DecodeId(c);
                    if (hid == 0) continue;
                    float d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                    candidates.Add((hid, d));
                }
                // Try by distance until the mask matches: the nearest pixel may belong to another object.
                candidates.Sort((a, b) => a.dist.CompareTo(b.dist));
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (ResolveHit(candidates[i].handle, -1, request, records, out hit)) return true;
                }
                return false;
            }
            finally
            {
                RenderTexture.active = prevActive;
                CleanupTemp();
            }
        }

        /// <summary>Async pick request. Poll TryCompletePick until it returns true.</summary>
        public bool RequestPick(in LinePickRequest request)
        {
            if (_pending.Active) return false;
            if (!RenderPick(request, out int px, out int py, out var records)) return false;
            int tw = 3, th = 3;
            int rx = Mathf.Clamp(px - 1, 0, _cachedRt.width - tw);
            int ry = Mathf.Clamp(py - 1, 0, _cachedRt.height - th);
            _pending = new PendingPick
            {
                Active = true,
                W = _cachedW,
                Px = px, Py = py, Rx = rx, Ry = ry, Tw = tw, Th = th,
                Camera = request.Camera,
                ScreenPoint = request.ScreenPoint,
                MaskObjectId = request.MaskObjectId,
                Records = records,
                Request = AsyncGPUReadback.Request(_cachedRt, 0, TextureFormat.RGBA32)
            };
            return true;
        }

        public bool TryCompletePick(out LineHitResult hit)
        {
            hit = LineHitResult.Miss;
            if (!_pending.Active) return true;
            if (!_pending.Request.done) return false;
            try
            {
                if (_pending.Request.hasError) return true;
                var data = _pending.Request.GetData<Color32>();
                var candidates = _asyncCandidates;
                candidates.Clear();
                int w = _pending.W;
                int cx = _pending.Px - _pending.Rx, cy = _pending.Py - _pending.Ry;
                for (int y = 0; y < _pending.Th; y++)
                for (int x = 0; x < _pending.Tw; x++)
                {
                    int px = _pending.Rx + x; int py = _pending.Ry + y;
                    int idx = py * w + px;
                    if (idx < 0 || idx >= data.Length) continue;
                    var c32 = data[idx];
                    uint id = (uint)c32.r | ((uint)c32.g << 8) | ((uint)c32.b << 16) | ((uint)c32.a << 24);
                    if (id == 0) continue;
                    float d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                    candidates.Add((id, d));
                }
                candidates.Sort((a, b) => a.dist.CompareTo(b.dist));
                var req = new LinePickRequest { Camera = _pending.Camera, ScreenPoint = _pending.ScreenPoint, MaskObjectId = _pending.MaskObjectId };
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (ResolveHit(candidates[i].handle, -1, req, _pending.Records, out hit)) break;
                }
                return true;
            }
            finally
            {
                ReleasePending();
            }
        }

        public void CancelPending()
        {
            if (!_pending.Active) return;
            // Dropping the request does not stop the GPU copy; wait before the caller reuses/releases the RT.
            if (!_pending.Request.done) _pending.Request.WaitForCompletion();
            ReleasePending();
        }

        private bool RenderPick(in LinePickRequest request, out int px, out int py, out List<LineRenderSystem.PolylineRecord> records)
        {
            px = 0; py = 0; records = null;
            var camera = request.Camera;
            if (camera == null) return false;
            EnsureMaterial();
            if (_idMaterial == null) return false;
            int w = camera.scaledPixelWidth > 0 ? camera.scaledPixelWidth : (camera.pixelWidth > 0 ? camera.pixelWidth : Screen.width);
            int h = camera.scaledPixelHeight > 0 ? camera.scaledPixelHeight : (camera.pixelHeight > 0 ? camera.pixelHeight : Screen.height);
            if (w <= 0 || h <= 0) return false;

            EnsureRt(w, h);
            px = Mathf.Clamp(Mathf.RoundToInt(request.ScreenPoint.x), 0, w - 1);
            py = Mathf.Clamp(Mathf.RoundToInt(request.ScreenPoint.y), 0, h - 1);
            int ver = _system.Version;
            var view = camera.worldToCameraMatrix; var proj = camera.projectionMatrix;
            if (_cachedRt != null && _lastRenderedVersion == ver && _cachedW == w && _cachedH == h && _lastView == view && _lastProj == proj)
            {
                records = _system.GetPolylineRecords();
                return true;
            }
            // Do not overwrite the RT while an async readback of it may still be in flight.
            if (_pending.Active && !_pending.Request.done) _pending.Request.WaitForCompletion();
            var cmd = new CommandBuffer { name = "MUD.Line.GpuIdPick" };
            cmd.SetRenderTarget(_cachedRt);
            cmd.SetViewProjectionMatrices(view, proj);
            cmd.ClearRenderTarget(true, true, Color.clear, 1f);
            records = _system.GetPolylineRecords();
            BuildAndDraw(cmd, records, camera);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Dispose();
            _lastRenderedVersion = ver; _lastView = view; _lastProj = proj;
            return true;
        }

        private void EnsureRt(int w, int h)
        {
            if (_cachedRt != null && _cachedW == w && _cachedH == h) return;
            // A pending async readback may still be reading this RT: finish it before releasing the texture.
            CancelPending();
            if (_cachedRt != null) { _cachedRt.Release(); LineObjectUtility.Destroy(_cachedRt); }
            // Linear RT: sRGB conversion would corrupt the raw encoded id bytes.
            _cachedRt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { name = "MUD.Line.IdPick.RT" };
            _cachedRt.Create();
            _cachedW = w; _cachedH = h;
            _lastRenderedVersion = -1; // new RT has no content: force the next pick to re-render
        }

        private void EnsureReadTex(int w, int h)
        {
            if (_readTex != null && _readTex.width == w && _readTex.height == h) return;
            if (_readTex != null) LineObjectUtility.Destroy(_readTex);
            _readTex = new Texture2D(w, h, TextureFormat.RGBA32, false, false) { name = "MUD.Line.IdPick.Read" };
        }

        private bool ResolveHit(uint handleId, int segIdx, in LinePickRequest request, List<LineRenderSystem.PolylineRecord> records, out LineHitResult hit)
        {
            hit = LineHitResult.Miss;
            if (handleId == 0 || records == null) return false;
            for (int i = 0; i < records.Count; i++)
            {
                var r = records[i];
                if ((uint)r.Handle.Id != handleId) continue;
                if (request.MaskObjectId != 0 && (r.Polyline?.ObjectId ?? 0) != request.MaskObjectId) continue;
                hit = new LineHitResult { Hit = true, ObjectId = r.Polyline?.ObjectId ?? 0, BatchId = r.Handle.Id, Handle = r.Handle, SegmentIndex = segIdx };
                RefineHit(request, r, segIdx, ref hit);
                return true;
            }
            return false;
        }

        private static void RefineHit(in LinePickRequest request, LineRenderSystem.PolylineRecord rec, int hintedSeg, ref LineHitResult hit)
        {
            var cam = request.Camera; var poly = rec.Polyline;
            if (cam == null || poly?.Points == null || poly.Points.Length < 2) return;
            Matrix4x4 m = poly.Space == LineSpace.Local3D ? poly.LocalToWorld : Matrix4x4.identity;
            bool is2D = poly.Space == LineSpace.World2D;
            int segCount = poly.Closed ? poly.Points.Length : poly.Points.Length - 1;
            float bestDist = float.MaxValue; int bestSeg = -1; float bestT = 0; Vector3 bestWp = default;
            Vector2 sp = request.ScreenPoint;
            // Prefer hinted segment, but scan all for robust t/dist (cheap)
            for (int i = 0; i < segCount; i++)
            {
                int i0 = i; int i1 = (i + 1) % poly.Points.Length;
                Vector3 w0 = m.MultiplyPoint3x4(poly.Points[i0]); Vector3 w1 = m.MultiplyPoint3x4(poly.Points[i1]);
                if (is2D) { w0.z = 0; w1.z = 0; }
                if (!LineClipUtil.TryGetScreenSegment(cam, w0, w1, out Vector2 s0, out Vector2 s1, out float tWorld0, out float tWorld1))
                    continue;
                float d = DistancePointToSegment(sp, s0, s1, out float tSeg);
                if (d < bestDist)
                {
                    float t = Mathf.Lerp(tWorld0, tWorld1, tSeg);
                    bestDist = d; bestSeg = i; bestT = t; bestWp = Vector3.Lerp(w0, w1, t);
                }
            }
            if (bestSeg >= 0) { hit.SegmentIndex = bestSeg; hit.DistancePixels = bestDist; hit.T = bestT; hit.WorldPoint = bestWp; }
            else if (hintedSeg >= 0) hit.SegmentIndex = hintedSeg;
        }

        private static float DistancePointToSegment(Vector2 p, Vector2 a, Vector2 b, out float t)
        {
            Vector2 ab = b - a; float len2 = Vector2.Dot(ab, ab);
            if (len2 < 1e-6f) { t = 0; return Vector2.Distance(p, a); }
            t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
            return Vector2.Distance(p, a + ab * t);
        }

        private void EnsureMaterial()
        {
            if (_idMaterial != null) return;
            _idShader = Shader.Find("MUD/Lines/LineIdURP");
#if UNITY_EDITOR
            if (_idShader == null)
            {
                var guids = UnityEditor.AssetDatabase.FindAssets("LineIdURP t:Shader");
                if (guids.Length > 0) _idShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(UnityEditor.AssetDatabase.GUIDToAssetPath(guids[0]));
            }
#endif
            if (_idShader != null) _idMaterial = new Material(_idShader) { name = "MUD.Line.IdPick.Mat" };
        }

        private void BuildAndDraw(CommandBuffer cmd, List<LineRenderSystem.PolylineRecord> records, Camera camera)
        {
            CleanupTemp();
            for (int i = 0; i < records.Count; i++)
            {
                var rec = records[i]; var poly = rec.Polyline;
                if (poly?.Points == null || poly.Points.Length < 2) continue;
                Matrix4x4 m = poly.Space == LineSpace.Local3D ? poly.LocalToWorld : Matrix4x4.identity;
                bool is2D = poly.Space == LineSpace.World2D;
                int segCount = poly.Closed ? poly.Points.Length : poly.Points.Length - 1;
                float baseHalfW = Mathf.Max(poly.Style.width, 0.01f) * 0.5f;
                uint handleId = (uint)rec.Handle.Id;
                // All segments of one polyline share the same id color and depth state: one mesh and one draw.
                _polyVerts.Clear(); _polyTris.Clear();
                for (int s = 0; s < segCount; s++)
                {
                    int i0 = s; int i1 = (s + 1) % poly.Points.Length;
                    Vector3 p0 = m.MultiplyPoint3x4(poly.Points[i0]); Vector3 p1 = m.MultiplyPoint3x4(poly.Points[i1]);
                    if (is2D) { p0.z = 0; p1.z = 0; }
                    Vector3 dir = p1 - p0; float len = dir.magnitude; if (len < 1e-6f) continue; dir /= len;
                    float hw = baseHalfW;
                    if (poly.Style.widthMode == WidthMode.Pixel && camera != null)
                        hw *= LineClipUtil.WorldUnitsPerPixel(camera, (p0 + p1) * 0.5f);
                    Vector3 nrm = is2D ? new Vector3(-dir.y, dir.x, 0) : ComputeBillboardNormal(dir, camera, (p0 + p1) * 0.5f);
                    Vector3 side = nrm * hw;
                    int v = _polyVerts.Count;
                    _polyVerts.Add(p0 - side); _polyVerts.Add(p0 + side); _polyVerts.Add(p1 + side); _polyVerts.Add(p1 - side);
                    _polyTris.Add(v); _polyTris.Add(v + 1); _polyTris.Add(v + 2);
                    _polyTris.Add(v); _polyTris.Add(v + 2); _polyTris.Add(v + 3);
                }
                if (_polyVerts.Count == 0) continue;
                var mesh = new Mesh { name = "MUD.Line.IdPick.Poly" };
                mesh.indexFormat = _polyVerts.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
                mesh.SetVertices(_polyVerts);
                mesh.SetTriangles(_polyTris, 0);
                mesh.RecalculateBounds();
                _tempMeshes.Add(mesh);
                _mpb.Clear();
                _mpb.SetColor("_PickIdColor", EncodeId(handleId));
                _mpb.SetFloat("_ZTest", (float)(poly.Style.depthMode == DepthMode.DepthTest ? CompareFunction.LessEqual : CompareFunction.Always));
                cmd.DrawMesh(mesh, Matrix4x4.identity, _idMaterial, 0, 0, _mpb);
            }
        }

        private static Vector3 ComputeBillboardNormal(Vector3 dir, Camera camera, Vector3 midpoint)
        {
            if (camera != null)
            {
                Vector3 viewDir = camera.orthographic
                    ? camera.transform.forward
                    : midpoint - camera.transform.position;
                Vector3 n = Vector3.Cross(dir, viewDir);
                if (n.sqrMagnitude > 1e-10f) return n.normalized;
            }
            Vector3 fallback = Vector3.Cross(dir, Mathf.Abs(Vector3.Dot(dir, Vector3.up)) > 0.95f ? Vector3.forward : Vector3.up);
            return fallback.sqrMagnitude > 1e-10f ? fallback.normalized : Vector3.up;
        }

        private static Color EncodeId(uint handleId)
        {
            // Full 32-bit handle id; segment index is resolved on the CPU in RefineHit.
            return new Color(((handleId >> 0) & 0xFF) / 255f, ((handleId >> 8) & 0xFF) / 255f, ((handleId >> 16) & 0xFF) / 255f, ((handleId >> 24) & 0xFF) / 255f);
        }

        private static uint DecodeId(Color c)
        {
            var c32 = (Color32)c;
            return (uint)c32.r | ((uint)c32.g << 8) | ((uint)c32.b << 16) | ((uint)c32.a << 24);
        }

        private void ReleasePending()
        {
            // _cachedRt is owned by provider, do not release here
            _pending = default;
            CleanupTemp();
        }

        private void CleanupTemp()
        {
            for (int i = 0; i < _tempMeshes.Count; i++) if (_tempMeshes[i] != null) LineObjectUtility.Destroy(_tempMeshes[i]);
            _tempMeshes.Clear();
        }

        public void Dispose()
        {
            CancelPending();
            CleanupTemp();
            if (_cachedRt != null) { _cachedRt.Release(); LineObjectUtility.Destroy(_cachedRt); _cachedRt = null; }
            if (_readTex != null) { LineObjectUtility.Destroy(_readTex); _readTex = null; }
            if (_idMaterial != null) LineObjectUtility.Destroy(_idMaterial);
            _idMaterial = null;
        }
    }
}
