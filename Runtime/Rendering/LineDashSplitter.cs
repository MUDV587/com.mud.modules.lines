using System;
using System.Collections.Generic;
using UnityEngine;

namespace MUD.Modules.Lines
{
    /// <summary>
    /// Splits a polyline into dash runs on the CPU so backends can render plain sub-polylines
    /// instead of approximating a global dash phase per fragment.
    /// </summary>
    public static class LineDashSplitter
    {
        public struct Run
        {
            public float Start;    // arc units
            public float End;
            public int FirstPoint; // into the output point list
            public int PointCount;
        }

        /// <summary>
        /// Appends the dash runs of the polyline to <paramref name="outPoints"/> / <paramref name="outRuns"/>.
        /// <paramref name="arc"/> holds the cumulative length per point and <paramref name="total"/> the full
        /// length (including the closing segment for closed polylines).
        /// </summary>
        public static void Split(Vector3[] points, float[] arc, float total, bool closed,
            float dashLength, float gapLength, float offset,
            List<Vector3> outPoints, List<Run> outRuns)
            => Split(points, points?.Length ?? 0, arc, total, closed, dashLength, gapLength, offset, outPoints, outRuns);

        /// <summary>Same as above for the first <paramref name="count"/> points of a reused scratch array.</summary>
        public static void Split(Vector3[] points, int count, float[] arc, float total, bool closed,
            float dashLength, float gapLength, float offset,
            List<Vector3> outPoints, List<Run> outRuns)
        {
            outPoints.Clear();
            outRuns.Clear();
            if (points == null || count < 2 || arc == null || total <= 1e-6f) return;

            if (dashLength <= 0f || gapLength <= 0f)
            {
                for (int i = 0; i < count; i++) outPoints.Add(points[i]);
                // Repeat the first point so a closed loop still has its wrap segment.
                if (closed) outPoints.Add(points[0]);
                outRuns.Add(new Run { Start = 0f, End = total, FirstPoint = 0, PointCount = outPoints.Count });
                return;
            }

            float period = dashLength + gapLength;
            // Closed loops start at the first dash boundary, so no run is cut by the seam.
            float phase0 = closed ? offset - Mathf.Floor(offset / period) * period : 0f;

            Vector3[] walkPoints = points;
            float[] walkArc = arc;
            float walkTotal = total;
            int walkCount = count; // points may be a reused scratch array longer than the polyline
            if (closed)
            {
                BuildRotated(points, count, arc, total, phase0, out walkPoints, out walkArc);
                walkTotal = total;
                walkCount = walkPoints.Length;
            }

            Vector3 PointAt(int i) => walkPoints[i];
            float ArcAt(int i) => walkArc[i];

            Vector3 Interp(int seg, float a)
            {
                float a0 = ArcAt(seg), a1 = ArcAt(seg + 1);
                float t = a1 - a0 > 1e-6f ? Mathf.Clamp01((a - a0) / (a1 - a0)) : 0f;
                return Vector3.Lerp(PointAt(seg), PointAt(seg + 1), t);
            }

            // Closed loops were rotated onto a dash boundary, so their walk starts at phase 0.
            float walkOffset = closed ? 0f : offset;
            int k = Mathf.FloorToInt((-walkOffset) / period) - 1;
            for (; ; k++)
            {
                float rawStart = walkOffset + k * period;
                if (rawStart >= walkTotal) break;
                float rs = Mathf.Max(0f, rawStart);
                float re = Mathf.Min(walkTotal, rawStart + dashLength);
                if (re - rs <= 1e-6f) continue;

                int first = outPoints.Count;
                int seg = 0;
                while (seg < walkCount - 2 && ArcAt(seg + 1) <= rs) seg++;
                outPoints.Add(Interp(seg, rs));
                while (seg < walkCount - 1 && ArcAt(seg + 1) < re)
                {
                    seg++;
                    if (ArcAt(seg) > rs) outPoints.Add(PointAt(seg));
                }
                outPoints.Add(Interp(seg, re));

                int pointCount = outPoints.Count - first;
                if (pointCount >= 2)
                    outRuns.Add(new Run { Start = rs, End = re, FirstPoint = first, PointCount = pointCount });
                else
                    outPoints.RemoveRange(first, pointCount);
            }
        }

        // Cyclic point list rotated so index 0 sits at arc <paramref name="startArc"/>, ending back at it at arc total.
        private static void BuildRotated(Vector3[] points, int n, float[] arc, float total, float startArc,
            out Vector3[] rotatedPoints, out float[] rotatedArc)
        {
            var pts = new List<Vector3>(n + 2);
            var ar = new List<float>(n + 2);

            float ArcCyclic(int j) => arc[j % n] + (j / n) * total;
            Vector3 PtCyclic(int j) => points[j % n];

            int seg = 0;
            while (seg < 2 * n - 2 && ArcCyclic(seg + 1) < startArc) seg++;
            float a0 = ArcCyclic(seg), a1 = ArcCyclic(seg + 1);
            float t = a1 - a0 > 1e-6f ? Mathf.Clamp01((startArc - a0) / (a1 - a0)) : 0f;
            Vector3 start = Vector3.Lerp(PtCyclic(seg), PtCyclic(seg + 1), t);
            pts.Add(start);
            ar.Add(0f);
            for (int j = seg + 1; j <= seg + n; j++)
            {
                float a = ArcCyclic(j) - startArc;
                if (a <= 1e-6f || a >= total - 1e-6f) continue;
                pts.Add(PtCyclic(j));
                ar.Add(a);
            }
            pts.Add(start);
            ar.Add(total);

            rotatedPoints = pts.ToArray();
            rotatedArc = ar.ToArray();
        }
    }
}
