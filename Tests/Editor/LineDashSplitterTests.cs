using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace MUD.Modules.Lines.Tests
{
    public class LineDashSplitterTests
    {
        private static readonly Vector3[] Straight = { Vector3.zero, new Vector3(0.5f, 0, 0), new Vector3(1, 0, 0) };
        private static readonly float[] StraightArc = { 0f, 0.5f, 1f };

        [Test]
        public void Split_OpenPolyline_CutsAtDashBoundaries()
        {
            var outPts = new List<Vector3>();
            var runs = new List<LineDashSplitter.Run>();
            LineDashSplitter.Split(Straight, StraightArc, 1f, false, 0.2f, 0.2f, 0f, outPts, runs);

            Assert.AreEqual(3, runs.Count);
            Assert.AreEqual(0f, runs[0].Start, 1e-4f);
            Assert.AreEqual(0.2f, runs[0].End, 1e-4f);
            Assert.AreEqual(0.4f, runs[1].Start, 1e-4f);
            Assert.AreEqual(0.6f, runs[1].End, 1e-4f);
            Assert.AreEqual(0.8f, runs[2].Start, 1e-4f);
            Assert.AreEqual(1f, runs[2].End, 1e-4f);

            Assert.AreEqual(2, runs[0].PointCount);
            Assert.AreEqual(0f, outPts[runs[0].FirstPoint].x, 1e-4f);
            Assert.AreEqual(0.2f, outPts[runs[0].FirstPoint + 1].x, 1e-4f);
        }

        [Test]
        public void Split_WithOffset_ShiftsRuns()
        {
            var outPts = new List<Vector3>();
            var runs = new List<LineDashSplitter.Run>();
            LineDashSplitter.Split(Straight, StraightArc, 1f, false, 0.2f, 0.2f, 0.1f, outPts, runs);

            Assert.AreEqual(3, runs.Count);
            Assert.AreEqual(0.1f, runs[0].Start, 1e-4f);
            Assert.AreEqual(0.3f, runs[0].End, 1e-4f);
            Assert.AreEqual(0.9f, runs[2].Start, 1e-4f);
            Assert.AreEqual(1f, runs[2].End, 1e-4f);
        }

        [Test]
        public void Split_ReusedScratchArray_IgnoresPointsBeyondCount()
        {
            // A pooled scratch array keeps stale points from a previous, longer polyline.
            var scratch = new Vector3[5];
            scratch[0] = Vector3.zero;
            scratch[1] = new Vector3(0.5f, 0, 0);
            scratch[2] = new Vector3(1, 0, 0);
            scratch[3] = new Vector3(100, 100, 0);
            scratch[4] = new Vector3(200, 200, 0);
            var arc = new[] { 0f, 0.5f, 1f };
            var outPts = new List<Vector3>();
            var runs = new List<LineDashSplitter.Run>();

            LineDashSplitter.Split(scratch, 3, arc, 1f, false, 0f, 0f, 0f, outPts, runs);

            Assert.AreEqual(1, runs.Count);
            Assert.AreEqual(3, outPts.Count);
            Assert.Less(outPts[2].x, 2f, "Stale points past count must not leak into the run.");
        }

        [Test]
        public void Split_ReusedScratchArray_WithDashes_IgnoresPointsBeyondCount()
        {
            // Same scratch reuse, but through the dash walk (the no-dash path exits early).
            var scratch = new Vector3[5];
            scratch[0] = Vector3.zero;
            scratch[1] = new Vector3(0.5f, 0, 0);
            scratch[2] = new Vector3(1, 0, 0);
            scratch[3] = new Vector3(100, 100, 0);
            scratch[4] = new Vector3(200, 200, 0);
            var arc = new[] { 0f, 0.5f, 1f };
            var outPts = new List<Vector3>();
            var runs = new List<LineDashSplitter.Run>();

            LineDashSplitter.Split(scratch, 3, arc, 1f, false, 0.2f, 0.2f, 0f, outPts, runs);

            Assert.AreEqual(3, runs.Count);
            foreach (var p in outPts) Assert.LessOrEqual(p.x, 1f + 1e-4f, "Stale points past count must not leak into runs.");
        }

        [Test]
        public void Split_ClosedPolyline_StartsAtADashBoundary()
        {
            var pts = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) };
            var arc = new[] { 0f, 0.25f, 0.5f, 0.75f };
            var outPts = new List<Vector3>();
            var runs = new List<LineDashSplitter.Run>();
            // offset 0.5 starts the first dash at the corner (1,1).
            LineDashSplitter.Split(pts, arc, 1f, true, 0.3f, 0.3f, 0.5f, outPts, runs);

            Assert.AreEqual(2, runs.Count);
            Assert.AreEqual(0f, runs[0].Start, 1e-4f, "Closed loops are rotated onto a dash start.");
            Assert.AreEqual(new Vector3(1, 1, 0), outPts[runs[0].FirstPoint]);
            Assert.AreEqual(0.3f, runs[0].End - runs[0].Start, 1e-4f);
            Assert.AreEqual(0.3f, runs[1].End - runs[1].Start, 1e-4f);
        }
    }
}
