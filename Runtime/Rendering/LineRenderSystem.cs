using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace MUD.Modules.Lines
{
    public sealed class LineRenderSystem : IDisposable
    {
        private sealed class Record
        {
            public LineHandle Handle;
            public LinePolyline Polyline;
            public float[] ArcLengths; // length per point, same count as points
            public float TotalLength;
            public bool Dirty;
        }

        private readonly Dictionary<int, Record> _records = new Dictionary<int, Record>();
        private readonly List<Record> _recordList = new List<Record>();
        private readonly List<PolylineRecord> _snapshotCache = new List<PolylineRecord>();
        private int _nextId = 1;
        private bool _dirty = true;
        private int _version = 1;
        private ILineRenderBackend _backend;
        private readonly ILinePlatformCapabilities _capabilities;
        private ResolverMode _resolverMode = ResolverMode.Fallback;
        private GeometryStrategy _preferredStrategy = GeometryStrategy.VertexExpansion;
        private bool _pendingRebuildBackend;
        private bool _backendResolveFailed;
        private Shader _failedBackendShader;
        private ComputeShader _failedCullShader;
        private Shader _activeShader;
        private ComputeShader _activeCullShader;
        private GeometryStrategy? _activeStrategy;
        private int _statsFrame = -1;
        private int _contentScanVersion = -1;
        private bool _has3DPixelContent;
        private Camera _bakedCamera;
        private int _bakedPixelWidth;
        private int _bakedPixelHeight;
        private Matrix4x4 _bakedViewMatrix;
        private Matrix4x4 _bakedProjectionMatrix;
        private CapabilityProbeResult _probeCompute;
        private CapabilityProbeResult _probeIndirect;
        private bool _hasProbeCompute;
        private bool _hasProbeIndirect;
        private static LineRenderSystem _default;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            if (_default != null)
            {
                try { _default.Dispose(); } catch { /* domain reload / editor teardown */ }
                _default = null;
            }
        }

        public LineRenderStats Stats;
        public ResolverMode ResolverMode { get => _resolverMode; set => _resolverMode = value; }

        /// <summary>
        /// Preferred rendering strategy. Setting a new value marks the backend for re-creation;
        /// <see cref="EnsureBackend(Shader)"/> rebuilds it on the next call. No-op if unchanged.
        /// </summary>
        /// <summary>True once anyone set <see cref="PreferredStrategy"/>; renderer features must not override it.</summary>
        public bool StrategyExplicit { get; private set; }

        public GeometryStrategy PreferredStrategy
        {
            get => _preferredStrategy;
            set
            {
                StrategyExplicit = true;
                if (_preferredStrategy == value) return;
                ApplyPreferredStrategy(value);
            }
        }

        // Renderer feature seeding does not count as an explicit user override, so feature settings can still change.
        public void SeedStrategyFromFeature(GeometryStrategy strategy)
        {
            if (StrategyExplicit || _preferredStrategy == strategy) return;
            ApplyPreferredStrategy(strategy);
        }

        private void ApplyPreferredStrategy(GeometryStrategy strategy)
        {
            _preferredStrategy = strategy;
            _pendingRebuildBackend = true;
            _backendResolveFailed = false;
            _dirty = true; _version++;
        }
        public ILineRenderBackend Backend => _backend;
        public ILinePlatformCapabilities Capabilities => _capabilities;
        public bool IsDirty => _dirty;
        public int Version => _version;
        public Camera CameraHint { get; private set; }
        public bool HasScissorRect { get; set; }
        public Rect ScissorRectPixel { get; set; }

        public static LineRenderSystem Default => _default ??= new LineRenderSystem();

        public LineRenderSystem(ILinePlatformCapabilities capabilities = null)
        {
            _capabilities = capabilities ?? new DefaultLinePlatformCapabilities();
        }

        public LineHandle AddPolyline(LinePolyline polyline)
        {
            ValidatePolyline(polyline);
            int id = _nextId++;
            var handle = new LineHandle(id);
            var record = new Record
            {
                Handle = handle,
                Polyline = CopyPolyline(polyline),
                Dirty = true,
            };
            ComputeArcLengths(record);
            _records.Add(id, record);
            _recordList.Add(record);
            _dirty = true; _version++;
            return handle;
        }

        public bool UpdatePolyline(LineHandle handle, LinePolyline polyline)
        {
            if (!TryGetRecord(handle, out var record) || polyline == null) return false;
            ValidatePolyline(polyline);
            record.Polyline = CopyPolyline(polyline);
            record.Dirty = true;
            ComputeArcLengths(record);
            _dirty = true; _version++;
            return true;
        }

        public bool RemovePolyline(LineHandle handle)
        {
            if (!TryGetRecord(handle, out var record)) return false;
            _records.Remove(handle.Id);
            _recordList.Remove(record);
            _dirty = true; _version++;
            return true;
        }

        public void Clear()
        {
            _records.Clear();
            _recordList.Clear();
            _dirty = true; _version++;
        }

        public bool TryGetPolyline(LineHandle handle, out LinePolyline polyline)
        {
            if (TryGetRecord(handle, out var record))
            {
                polyline = CopyPolyline(record.Polyline);
                return true;
            }
            polyline = null;
            return false;
        }

        /// <summary>Reused snapshot list: valid until the next call, for synchronous consumption.</summary>
        internal List<PolylineRecord> GetRecordSnapshots()
        {
            // Reused across rebuilds: backends consume the snapshots synchronously during Rebuild.
            _snapshotCache.Clear();
            for (int i = 0; i < _recordList.Count; i++)
            {
                var r = _recordList[i];
                _snapshotCache.Add(new PolylineRecord
                {
                    Handle = r.Handle,
                    Polyline = r.Polyline,
                    ArcLengths = r.ArcLengths,
                    TotalLength = r.TotalLength,
                });
            }
            return _snapshotCache;
        }

        public void SetBackend(ILineRenderBackend backend, in LineBackendContext context)
        {
            var old = _backend;
            _pendingRebuildBackend = false;
            _backendResolveFailed = false;
            if (backend == null)
            {
                _backend = null;
                old?.Dispose();
                return;
            }

            try
            {
                backend.Initialize(context);
                _backend = backend;
                _dirty = true; _version++;
                old?.Dispose();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[MUD.Modules.Lines] Failed to initialize backend '{backend.Name}': {ex.Message}\n{ex}");
                backend.Dispose();
                if (_resolverMode == ResolverMode.Strict)
                    throw;
                // Fallback: keep old backend
                if (old == null)
                    Debug.LogWarning("[MUD.Modules.Lines] No previous backend to keep after initialization failure.");
            }
        }

        // Probes are cached: platform capabilities don't change during a session.
        private static CapabilityProbeResult ProbeCapability(ref CapabilityProbeResult cached, ref bool hasCache, Func<CapabilityProbeResult> probe)
        {
            if (!hasCache)
            {
                cached = probe();
                hasCache = true;
            }
            return cached;
        }

        public void EnsureBackend(Shader shader = null, ComputeShader cullComputeShader = null)
        {
            // A shader swap in the Renderer asset must rebuild too, not just a strategy change.
            // SDF is the 2D quality path: a 3D pixel-width line has no stable world-space ribbon,
            // so that content resolves to the canonical screen-space backend instead.
            var strategy = _preferredStrategy;
            if (strategy == GeometryStrategy.Sdf2D && Has3DPixelWidthContent())
            {
                strategy = GeometryStrategy.VertexExpansion;
                if (_activeStrategy != strategy)
                    Debug.LogWarning("[MUD.Modules.Lines] SDF does not support 3D pixel-width lines; using VertexExpansion.");
            }

            if (_backend != null && !_pendingRebuildBackend && _activeStrategy == strategy
                && shader == _activeShader && cullComputeShader == _activeCullShader) return;
            // Remember a total failure for the same inputs so the render feature does not
            // retry construction and spam warnings every frame. Strategy changes retry.
            if (_backend == null && !_pendingRebuildBackend && _backendResolveFailed
                && _failedBackendShader == shader && _failedCullShader == cullComputeShader) return;
            _pendingRebuildBackend = false;
            _activeShader = shader;
            _activeCullShader = cullComputeShader;
            _activeStrategy = strategy;
            // The caller's shader belongs to the preferred strategy; a redirected strategy resolves its own.
            Shader requestedShader = strategy == _preferredStrategy ? shader : null;
            var caps = _capabilities;

            Shader Resolve(Shader explicitShader, string shaderName)
            {
                if (explicitShader != null) return explicitShader;
                var found = Shader.Find(shaderName);
                if (found == null) Debug.LogWarning($"[MUD.Modules.Lines] Shader '{shaderName}' not found; assign it in the Renderer asset.");
                return found;
            }

            if (strategy == GeometryStrategy.VertexExpansion)
            {
                var veShader = Resolve(requestedShader, LineMaterialFactory.ShaderVertexExpansionUrp);
                var veCtx = new LineBackendContext { LineShader = veShader, Capabilities = caps };
                try
                {
                    SetBackend(new VertexExpansionLineBackend(), veCtx);
                    if (_backend != null) return;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[MUD.Modules.Lines] VertexExpansion backend unavailable, falling back to CPU mesh. {ex.Message}");
                    if (_resolverMode == ResolverMode.Strict) throw;
                }
            }

            if (strategy == GeometryStrategy.ComputeExpansion)
            {
                var computeProbe = ProbeCapability(ref _probeCompute, ref _hasProbeCompute, caps.ProbeCompute);
                var indirectProbe = ProbeCapability(ref _probeIndirect, ref _hasProbeIndirect, caps.ProbeIndirectDraw);
                if (!computeProbe.Supported || !indirectProbe.Supported)
                {
                    var reason = !computeProbe.Supported ? computeProbe.Reason : indirectProbe.Reason;
                    Debug.LogWarning($"[MUD.Modules.Lines] Compute backend skipped: {reason}");
                }
                else
                {
                    var cShader = Resolve(requestedShader, LineMaterialFactory.ShaderComputeRenderUrp);
                    var cCtx = new LineBackendContext { LineShader = cShader, CullComputeShader = cullComputeShader, Capabilities = caps };
                    try
                    {
                        SetBackend(new ComputeLineBackend(), cCtx);
                        if (_backend != null) return;
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[MUD.Modules.Lines] Compute backend unavailable, falling back. {ex.Message}");
                        if (_resolverMode == ResolverMode.Strict) throw;
                    }
                }
            }

            if (strategy == GeometryStrategy.Sdf2D)
            {
                var sdfShader = Resolve(requestedShader, LineMaterialFactory.ShaderSdfUrp);
                var sdfCtx = new LineBackendContext { LineShader = sdfShader, Capabilities = caps };
                try
                {
                    SetBackend(new SdfLineBackend(), sdfCtx);
                    if (_backend != null) return;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[MUD.Modules.Lines] SDF backend unavailable, falling back to CPU mesh. {ex.Message}");
                    if (_resolverMode == ResolverMode.Strict) throw;
                }
            }

            // Only the preferred strategy may consume the caller's explicit shader; fallbacks use their own shader.
            var cpuShader = Resolve(strategy == GeometryStrategy.CpuMesh ? requestedShader : null, LineMaterialFactory.ShaderLineUrp);
            var cpuCtx = new LineBackendContext { LineShader = cpuShader, Capabilities = caps };
            SetBackend(new CpuMeshLineBackend(), cpuCtx);
            if (_backend == null)
            {
                _backendResolveFailed = true;
                _failedBackendShader = shader;
                _failedCullShader = cullComputeShader;
            }
        }

        public void RebuildIfDirty()
        {
            if (!_dirty || _backend == null) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // Backends may bail out early (empty scene); reset here so stale counts never survive.
            Stats.BatchCount = 0;
            Stats.VertexCount = 0;
            Stats.IndexCount = 0;
            _backend.Rebuild(this);
            // NOTE: backends add uploaded bytes to Stats.UploadedBytes via _styleTable.EnsureUploaded()
            sw.Stop();
            Stats.LastRebuildMs = sw.Elapsed.TotalMilliseconds;
            for (int i = 0; i < _recordList.Count; i++) _recordList[i].Dirty = false;
            // NOTE: UploadedBytes is accumulated by backends during Rebuild (StyleTable etc.)
            Stats.RebuildCount++;
            Stats.PolylineCount = _recordList.Count;
            Stats.SegmentCount = CountSegments();
            _dirty = false;
        }

        public void Render(in LineRenderPassContext context)
        {
            if (_backend == null) return;

            // Camera-dependent geometry is baked at rebuild time only for backends that require it
            // (CPU mesh / SDF pixel widths and near-plane clipping, screen-space dash arcs); shader-
            // expanded backends keep pixel width in the shader and must not rebuild when the camera
            // moves or a viewport resizes.
            var viewMatrix = context.ViewMatrix;
            if (context.Camera != null && viewMatrix == default(Matrix4x4)) viewMatrix = context.Camera.worldToCameraMatrix;
            var projectionMatrix = context.ProjectionMatrix;
            if (context.Camera != null && projectionMatrix == default(Matrix4x4)) projectionMatrix = context.Camera.projectionMatrix;
            if (context.Camera != _bakedCamera
                || context.CameraPixelWidth != _bakedPixelWidth
                || context.CameraPixelHeight != _bakedPixelHeight
                || viewMatrix != _bakedViewMatrix
                || projectionMatrix != _bakedProjectionMatrix)
            {
                _bakedCamera = context.Camera;
                _bakedPixelWidth = context.CameraPixelWidth;
                _bakedPixelHeight = context.CameraPixelHeight;
                _bakedViewMatrix = viewMatrix;
                _bakedProjectionMatrix = projectionMatrix;
                if (_backend.RequiresCameraBake) _dirty = true;
            }

            CameraHint = context.Camera;
            // Per-frame counters, reset once per frame: several cameras render in the same frame
            // and each must add to the same totals.
            if (_statsFrame != Time.frameCount)
            {
                _statsFrame = Time.frameCount;
                Stats.ResetFrame();
            }
            RebuildIfDirty();
            var ctx = context;
            if (HasScissorRect && !ctx.HasScissorRect) { ctx.HasScissorRect = true; ctx.ScissorRectPixel = ScissorRectPixel; }
            _backend.Render(ctx, this);
        }

        public void Render(CommandBuffer cmd, Camera camera)
        {
            if (camera == null) return;
            var ctx = new LineRenderPassContext
            {
                CommandBuffer = cmd,
                Camera = camera,
                CameraPixelWidth = camera.scaledPixelWidth > 0 ? camera.scaledPixelWidth : (camera.pixelWidth > 0 ? camera.pixelWidth : Screen.width),
                CameraPixelHeight = camera.scaledPixelHeight > 0 ? camera.scaledPixelHeight : (camera.pixelHeight > 0 ? camera.pixelHeight : Screen.height),
                ViewMatrix = camera.worldToCameraMatrix,
                ProjectionMatrix = camera.projectionMatrix,
            };
            Render(ctx);
        }

        public void Dispose()
        {
            _backend?.Dispose();
            _backend = null;
            _records.Clear();
            _recordList.Clear();
            _snapshotCache.Clear();
        }

        /// <summary>Read-only view of one stored polyline. Do not mutate the polyline or its arrays.</summary>
        public struct PolylineRecord
        {
            public LineHandle Handle;
            public LinePolyline Polyline;
            public float[] ArcLengths;
            public float TotalLength;
        }

        public List<PolylineRecord> GetPolylineRecords() => new List<PolylineRecord>(GetRecordSnapshots());

        /// <summary>The system owns its data: callers never share the stored instance or its arrays.</summary>
        private static LinePolyline CopyPolyline(LinePolyline source)
        {
            var copy = new LinePolyline(
                source.Points != null ? (Vector3[])source.Points.Clone() : Array.Empty<Vector3>(),
                source.Style,
                source.Space,
                source.Closed,
                source.ObjectId);
            copy.LocalToWorld = source.LocalToWorld;
            return copy;
        }

        private static void ValidatePolyline(LinePolyline polyline)
        {
            if (polyline == null) throw new ArgumentNullException(nameof(polyline));
            if (polyline.Space != LineSpace.World3D
                && polyline.Space != LineSpace.Local3D
                && polyline.Space != LineSpace.World2D)
            {
                throw new NotSupportedException($"LineSpace.{polyline.Space} is not supported.");
            }
        }

        private bool TryGetRecord(LineHandle handle, out Record record)
        {
            record = null;
            if (!handle.IsValid) return false;
            return _records.TryGetValue(handle.Id, out record);
        }

        /// <summary>True when any valid 3D polyline asks for screen-pixel width. Cached per content version.</summary>
        private bool Has3DPixelWidthContent()
        {
            if (_contentScanVersion == _version) return _has3DPixelContent;
            _contentScanVersion = _version;
            _has3DPixelContent = false;
            for (int i = 0; i < _recordList.Count; i++)
            {
                var p = _recordList[i].Polyline;
                if (p == null || !p.IsValid || p.Space == LineSpace.World2D) continue;
                if (p.Style.widthMode == WidthMode.Pixel) { _has3DPixelContent = true; break; }
            }
            return _has3DPixelContent;
        }

        private int CountSegments()
        {
            int count = 0;
            for (int i = 0; i < _recordList.Count; i++)
            {
                var p = _recordList[i].Polyline;
                if (p?.Points == null || p.Points.Length < 2) continue;
                count += p.Closed ? p.Points.Length : p.Points.Length - 1;
            }
            return count;
        }

        private static void ComputeArcLengths(Record record)
        {
            var p = record.Polyline;
            if (p?.Points == null || p.Points.Length == 0)
            {
                record.ArcLengths = Array.Empty<float>();
                record.TotalLength = 0f;
                return;
            }

            // Arc lengths live in the same space the backends render in: local transform applied, 2D flattened.
            Matrix4x4 m = p.Space == LineSpace.Local3D ? p.LocalToWorld : Matrix4x4.identity;
            bool is2D = p.Space == LineSpace.World2D;
            var points = p.Points;
            var lengths = new float[points.Length];
            float total = 0f;
            Vector3 prev = ToRenderSpace(points[0], m, is2D);
            for (int i = 1; i < points.Length; i++)
            {
                Vector3 cur = ToRenderSpace(points[i], m, is2D);
                if (!IsFinite(cur)) cur = prev; // skip bad point without poisoning later lengths
                total += SafeDistance(prev, cur);
                lengths[i] = total;
                prev = cur;
            }
            if (p.Closed && points.Length > 1)
                total += SafeDistance(prev, ToRenderSpace(points[0], m, is2D));

            record.ArcLengths = lengths;
            record.TotalLength = total;
        }

        private static Vector3 ToRenderSpace(Vector3 point, Matrix4x4 matrix, bool is2D)
        {
            Vector3 p = matrix.MultiplyPoint3x4(point);
            if (is2D) p.z = 0f;
            return p;
        }

        private static float SafeDistance(Vector3 a, Vector3 b)
        {
            float d = Vector3.Distance(a, b);
            return float.IsNaN(d) || float.IsInfinity(d) ? 0f : d;
        }

        private static bool IsFinite(Vector3 v)
            => !float.IsNaN(v.x) && !float.IsInfinity(v.x)
               && !float.IsNaN(v.y) && !float.IsInfinity(v.y)
               && !float.IsNaN(v.z) && !float.IsInfinity(v.z);
    }
}
