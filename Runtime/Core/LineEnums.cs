using System;

namespace MUD.Modules.Lines
{
    public enum LineSpace
    {
        World3D = 0,
        Local3D = 1,
        World2D = 2,
        ScreenPixel = 3,
        Canvas = 4,
    }

    public enum WidthMode
    {
        Pixel = 0,
        World = 1,
    }

    public enum DashSpace
    {
        World = 0,
        ScreenPixel = 1,
    }

    public enum DepthMode
    {
        Overlay = 0,
        DepthTest = 1,
        XRay = 2,
    }

    public enum LineBlendMode
    {
        PremultipliedAlpha = 0,
        StraightAlpha = 1,
        Additive = 2,
        Opaque = 3,
        Custom = 4,
    }

    public enum LineCapMode
    {
        Butt = 0,
        Square = 1,
        Round = 2,
    }

    public enum LineJoinMode
    {
        Miter = 0,
        Bevel = 1,
        Round = 2,
    }

    public enum GeometryStrategy
    {
        CpuMesh = 0,
        VertexExpansion = 1,
        /// <summary>Removed backend; kept so serialized enum values stay stable. Resolves as unsupported.</summary>
        [Obsolete("The geometry shader backend was removed; this value only keeps serialized data stable.")]
        GeometryShader = 2,
        ComputeExpansion = 3,
        Sdf2D = 4,
    }

    public enum LineCapabilityStatus
    {
        Supported = 0,
        Emulated = 1,
        Unsupported = 2,
        RequiresFeature = 3,
        ProbeFailed = 4,
    }

    public enum ResolverMode
    {
        Strict = 0,
        Fallback = 1,
    }

    [Flags]
    public enum LineCapabilities
    {
        None = 0,
        PixelWidth = 1 << 0,
        WorldWidth = 1 << 1,
        AnalyticAA = 1 << 2,
        SdfShape = 1 << 3,
        RoundCap = 1 << 4,
        RoundJoin = 1 << 5,
        DashedLine = 1 << 6,
        DepthTest = 1 << 7,
        XRay = 1 << 8,
        ComputeCulling = 1 << 9,
        IndirectDraw = 1 << 10,
        PickingId = 1 << 11,
        LocalTransform = 1 << 12,
    }
}
