using System;

namespace MUD.Modules.Lines
{
    /// <summary>Stable id of a polyline in a <see cref="LineRenderSystem"/>. Ids are never reused.</summary>
    [Serializable]
    public readonly struct LineHandle : IEquatable<LineHandle>
    {
        public readonly int Id;

        public static LineHandle Invalid => new LineHandle(0);

        public LineHandle(int id)
        {
            Id = id;
        }

        public bool IsValid => Id > 0;

        public bool Equals(LineHandle other) => Id == other.Id;
        public override bool Equals(object obj) => obj is LineHandle other && Equals(other);
        public override int GetHashCode() => Id;
        public override string ToString() => IsValid ? $"LineHandle({Id})" : "LineHandle(Invalid)";
        public static bool operator ==(LineHandle left, LineHandle right) => left.Equals(right);
        public static bool operator !=(LineHandle left, LineHandle right) => !left.Equals(right);
    }
}
