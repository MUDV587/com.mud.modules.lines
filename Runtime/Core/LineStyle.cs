using System;
using UnityEngine;

namespace MUD.Modules.Lines
{
    [Serializable]
    public struct LineStyle : IEquatable<LineStyle>
    {
        public Color color;
        public float width;
        public WidthMode widthMode;
        public LineCapMode capMode;
        public LineJoinMode joinMode;
        public DepthMode depthMode;
        public LineBlendMode blendMode;
        public float dashLength;
        public float gapLength;
        public float dashOffset;
        public DashSpace dashSpace;
        public float miterLimit;
        public int renderQueueOffset;
        public Color xrayOccludedColor;
        public Color xrayVisibleColor;

        public static LineStyle Default => new LineStyle
        {
            color = Color.white,
            width = 2f,
            widthMode = WidthMode.Pixel,
            capMode = LineCapMode.Butt,
            joinMode = LineJoinMode.Miter,
            depthMode = DepthMode.DepthTest,
            blendMode = LineBlendMode.PremultipliedAlpha,
            dashLength = 0f,
            gapLength = 0f,
            dashOffset = 0f,
            dashSpace = DashSpace.ScreenPixel,
            miterLimit = 4f,
            renderQueueOffset = 0,
            xrayOccludedColor = new Color(1f, 0.3f, 0.3f, 0.35f),
            xrayVisibleColor = Color.white,
        };

        public bool IsDashed => dashLength > 0f && gapLength > 0f;

        public bool Equals(LineStyle other)
        {
            // Exact equality: must agree with GetHashCode so LineStyle can key a Dictionary (e.g. LineStyleTable).
            return color.Equals(other.color)
                   && width == other.width
                   && widthMode == other.widthMode
                   && capMode == other.capMode
                   && joinMode == other.joinMode
                   && depthMode == other.depthMode
                   && blendMode == other.blendMode
                   && dashLength == other.dashLength
                   && gapLength == other.gapLength
                   && dashOffset == other.dashOffset
                   && dashSpace == other.dashSpace
                   && miterLimit == other.miterLimit
                   && renderQueueOffset == other.renderQueueOffset
                   && xrayOccludedColor.Equals(other.xrayOccludedColor)
                   && xrayVisibleColor.Equals(other.xrayVisibleColor);
        }

        public override bool Equals(object obj) => obj is LineStyle other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + color.GetHashCode();
                hash = hash * 31 + width.GetHashCode();
                hash = hash * 31 + (int)widthMode;
                hash = hash * 31 + (int)capMode;
                hash = hash * 31 + (int)joinMode;
                hash = hash * 31 + (int)depthMode;
                hash = hash * 31 + (int)blendMode;
                hash = hash * 31 + dashLength.GetHashCode();
                hash = hash * 31 + gapLength.GetHashCode();
                hash = hash * 31 + dashOffset.GetHashCode();
                hash = hash * 31 + (int)dashSpace;
                hash = hash * 31 + miterLimit.GetHashCode();
                hash = hash * 31 + renderQueueOffset;
                hash = hash * 31 + xrayOccludedColor.GetHashCode();
                hash = hash * 31 + xrayVisibleColor.GetHashCode();
                return hash;
            }
        }
    }
}
