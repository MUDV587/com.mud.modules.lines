using System.Collections.Generic;
using UnityEngine;
using MUD.Modules.Lines;
using MUD.Modules.Lines.Picking;

namespace MUD.Modules.Lines.Samples
{
    [ExecuteAlways]
    public class LineDemo : MonoBehaviour
    {
        [Header("Demo")]
        public bool rebuildOnUpdate = false;
        public bool showPicking = true;

        private readonly List<LineHandle> _handles = new List<LineHandle>();
        private CpuScreenPickingProvider _picker;
        private Camera _cam;

        private void OnEnable()
        {
            Rebuild();
        }

        private void OnDisable()
        {
            Clear();
        }

        private void Update()
        {
            if (rebuildOnUpdate) Rebuild();
            if (showPicking && Application.isPlaying) DoPick();
        }

        [ContextMenu("Rebuild Demo")]
        public void Rebuild()
        {
            Clear();
            var system = LineRenderSystem.Default;
            system.PreferredStrategy = GeometryStrategy.VertexExpansion;
            _picker = new CpuScreenPickingProvider(system);

            // 2D grid-like lines (World2D)
            var gridStyle = LineStyle.Default;
            gridStyle.color = new Color(0.7f, 0.7f, 0.7f, 1f);
            gridStyle.width = 1.5f;
            gridStyle.widthMode = WidthMode.Pixel;
            gridStyle.depthMode = DepthMode.Overlay;
            gridStyle.blendMode = LineBlendMode.PremultipliedAlpha;
            for (int i = -5; i <= 5; i++)
            {
                _handles.Add(system.AddPolyline(new LinePolyline(
                    new[] { new Vector3(-5, i, 0), new Vector3(5, i, 0) },
                    gridStyle, LineSpace.World2D, false, (uint)(100 + i + 5))));
                _handles.Add(system.AddPolyline(new LinePolyline(
                    new[] { new Vector3(i, -5, 0), new Vector3(i, 5, 0) },
                    gridStyle, LineSpace.World2D, false, (uint)(200 + i + 5))));
            }

            // 2D dashed polyline
            var dashStyle = LineStyle.Default;
            dashStyle.color = new Color(1f, 0.6f, 0.1f, 1f);
            dashStyle.width = 3f;
            dashStyle.widthMode = WidthMode.Pixel;
            dashStyle.dashLength = 12f;
            dashStyle.gapLength = 8f;
            dashStyle.dashSpace = DashSpace.ScreenPixel;
            dashStyle.depthMode = DepthMode.Overlay;
            _handles.Add(system.AddPolyline(new LinePolyline(
                new[] { new Vector3(-4, -3, 0), new Vector3(-2, -1, 0), new Vector3(0, -3, 0), new Vector3(2, -1, 0), new Vector3(4, -3, 0) },
                dashStyle, LineSpace.World2D, false, 300)));

            // 3D pixel-width polyline
            var line3D = LineStyle.Default;
            line3D.color = new Color(0.2f, 0.8f, 1f, 1f);
            line3D.width = 4f;
            line3D.widthMode = WidthMode.Pixel;
            line3D.capMode = LineCapMode.Round;
            line3D.joinMode = LineJoinMode.Miter;
            line3D.depthMode = DepthMode.DepthTest;
            _handles.Add(system.AddPolyline(new LinePolyline(
                new[] { new Vector3(-2, 0, -2), new Vector3(-2, 2, -2), new Vector3(2, 2, 2), new Vector3(2, 0, 2) },
                line3D, LineSpace.World3D, false, 400)));

            // 3D world-width line
            var worldWidth = LineStyle.Default;
            worldWidth.color = new Color(0.4f, 1f, 0.4f, 0.9f);
            worldWidth.width = 0.1f;
            worldWidth.widthMode = WidthMode.World;
            worldWidth.depthMode = DepthMode.DepthTest;
            worldWidth.blendMode = LineBlendMode.PremultipliedAlpha;
            _handles.Add(system.AddPolyline(new LinePolyline(
                new[] { new Vector3(-3, 0.1f, 0), new Vector3(3, 0.1f, 0) },
                worldWidth, LineSpace.World3D, false, 500)));

            // Additive overlay
            var additive = LineStyle.Default;
            additive.color = new Color(1f, 0.2f, 0.2f, 1f);
            additive.width = 6f;
            additive.widthMode = WidthMode.Pixel;
            additive.depthMode = DepthMode.Overlay;
            additive.blendMode = LineBlendMode.Additive;
            _handles.Add(system.AddPolyline(new LinePolyline(
                new[] { new Vector3(0, -4, 0), new Vector3(0, 4, 0) },
                additive, LineSpace.World2D, false, 600)));
        }

        private void Clear()
        {
            var system = LineRenderSystem.Default;
            for (int i = 0; i < _handles.Count; i++) system.RemovePolyline(_handles[i]);
            _handles.Clear();
        }

        private void DoPick()
        {
            if (_picker == null) _picker = new CpuScreenPickingProvider(LineRenderSystem.Default);
            _cam = _cam != null ? _cam : Camera.main;
            if (_cam == null) return;
            if (!Input.GetMouseButtonDown(0)) return;
            var req = new LinePickRequest
            {
                Camera = _cam,
                ScreenPoint = Input.mousePosition,
                TolerancePixels = 6f,
            };
            if (_picker.TryPick(req, out var hit))
            {
                Debug.Log($"[LineDemo] Hit objectId={hit.ObjectId} handle={hit.Handle} seg={hit.SegmentIndex} dist={hit.DistancePixels:F2}px t={hit.T:F2} world={hit.WorldPoint}");
            }
        }

        private void OnGUI()
        {
            if (!showPicking) return;
            var s = LineRenderSystem.Default.Stats;
            GUI.Label(new Rect(10, 10, 500, 20), $"Lines: polys={s.PolylineCount} segs={s.SegmentCount} verts={s.VertexCount} draws={s.DrawCalls} rebuilds={s.RebuildCount}");
            GUI.Label(new Rect(10, 30, 500, 20), "Click a line in Play mode to test CPU picking (see Console).");
        }
    }
}
