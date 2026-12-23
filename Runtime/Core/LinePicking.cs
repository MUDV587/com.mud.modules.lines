using UnityEngine;

namespace MUD.Modules.Lines
{
    public struct LinePickRequest
    {
        public Camera Camera;
        public Vector2 ScreenPoint;
        public float TolerancePixels;
        public uint MaskObjectId; // 0 means any
    }

    public struct LineHitResult
    {
        public bool Hit;
        public uint ObjectId;
        public int BatchId;
        public int SegmentIndex;
        public float DistancePixels;
        public float T;
        public Vector3 WorldPoint;
        public LineHandle Handle;

        public static LineHitResult Miss => default;
    }

    public interface ILinePickingProvider
    {
        bool TryPick(in LinePickRequest request, out LineHitResult hit);
    }
}
