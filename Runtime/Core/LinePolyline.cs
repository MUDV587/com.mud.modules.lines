using System;
using UnityEngine;

namespace MUD.Modules.Lines
{
    [Serializable]
    public sealed class LinePolyline
    {
        public Vector3[] Points;
        public bool Closed;
        public uint ObjectId;
        public LineStyle Style;
        public LineSpace Space;
        public Matrix4x4 LocalToWorld;

        public LinePolyline()
        {
            Points = Array.Empty<Vector3>();
            Closed = false;
            ObjectId = 0;
            Style = LineStyle.Default;
            Space = LineSpace.World3D;
            LocalToWorld = Matrix4x4.identity;
        }

        public LinePolyline(Vector3[] points, in LineStyle style, LineSpace space = LineSpace.World3D, bool closed = false, uint objectId = 0)
        {
            Points = points ?? Array.Empty<Vector3>();
            Style = style;
            Space = space;
            Closed = closed;
            ObjectId = objectId;
            LocalToWorld = Matrix4x4.identity;
        }

        public int PointCount => Points?.Length ?? 0;
        public bool IsValid => PointCount >= 2;
    }
}
