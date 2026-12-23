using System.Collections.Generic;
using UnityEngine;

namespace MUD.Modules.Lines.Picking
{
    public sealed class CpuScreenPickingProvider : ILinePickingProvider
    {
        private readonly LineRenderSystem _system;

        public CpuScreenPickingProvider(LineRenderSystem system)
        {
            _system = system;
        }

        public bool TryPick(in LinePickRequest request, out LineHitResult hit)
        {
            hit = LineHitResult.Miss;
            if (_system == null || request.Camera == null) return false;

            Camera cam = request.Camera;
            Vector2 screenPoint = request.ScreenPoint;
            float bestDist = float.PositiveInfinity;
            LineHitResult best = LineHitResult.Miss;

            List<LineRenderSystem.PolylineRecord> records = _system.GetPolylineRecords();
            for (int r = 0; r < records.Count; r++)
            {
                var rec = records[r];
                var poly = rec.Polyline;
                if (poly == null || !poly.IsValid) continue;
                if (request.MaskObjectId != 0 && poly.ObjectId != request.MaskObjectId) continue;

                Matrix4x4 m = poly.Space == LineSpace.Local3D ? poly.LocalToWorld : Matrix4x4.identity;
                bool is2D = poly.Space == LineSpace.World2D;
                int segCount = poly.Closed ? poly.Points.Length : poly.Points.Length - 1;
                float baseTolerance = Mathf.Max(request.TolerancePixels, 0f) + 1f;

                for (int i = 0; i < segCount; i++)
                {
                    int i0 = i;
                    int i1 = (i + 1) % poly.Points.Length;

                    Vector3 w0 = m.MultiplyPoint3x4(poly.Points[i0]);
                    Vector3 w1 = m.MultiplyPoint3x4(poly.Points[i1]);
                    if (is2D) { w0.z = 0f; w1.z = 0f; }

                    if (!LineClipUtil.TryGetScreenSegment(cam, w0, w1, out Vector2 s0, out Vector2 s1, out float tWorld0, out float tWorld1))
                        continue;

                    float tolerance = baseTolerance + HalfWidthPixels(poly.Style, cam, (w0 + w1) * 0.5f);
                    float dist = DistancePointToSegment(screenPoint, s0, s1, out float tSeg);
                    if (dist > tolerance) continue;
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        // tSeg is on the (possibly near-clipped) screen segment; map back to world-segment t.
                        float tWorld = Mathf.Lerp(tWorld0, tWorld1, tSeg);
                        best = new LineHitResult
                        {
                            Hit = true,
                            ObjectId = poly.ObjectId,
                            BatchId = rec.Handle.Id,
                            SegmentIndex = i,
                            DistancePixels = dist,
                            T = tWorld,
                            WorldPoint = Vector3.Lerp(w0, w1, tWorld),
                            Handle = rec.Handle,
                        };
                    }
                }
            }

            hit = best;
            return best.Hit;
        }

        private static float HalfWidthPixels(in LineStyle style, Camera cam, Vector3 worldPosition)
        {
            float halfWidth = Mathf.Max(style.width, 0f) * 0.5f;
            if (style.widthMode == WidthMode.Pixel) return halfWidth;
            float worldPerPixel = LineClipUtil.WorldUnitsPerPixel(cam, worldPosition);
            return worldPerPixel > 1e-8f ? halfWidth / worldPerPixel : 0f;
        }

        private static float DistancePointToSegment(Vector2 p, Vector2 a, Vector2 b, out float t)
        {
            Vector2 ab = b - a;
            float len2 = Vector2.Dot(ab, ab);
            if (len2 < 1e-6f) { t = 0f; return Vector2.Distance(p, a); }
            t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2);
            return Vector2.Distance(p, a + ab * t);
        }
    }
}
