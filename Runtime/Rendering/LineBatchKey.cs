using System;
using System.Collections.Generic;
using UnityEngine;

namespace MUD.Modules.Lines
{
    /// <summary>
    /// Render-state key used to group segments into draw batches.
    /// Two segments share a batch iff they have identical blending, depth, queue,
    /// dash mode and XRay colors. Ordered by render queue for correct transparency.
    /// </summary>
    public readonly struct LineBatchKey : IEquatable<LineBatchKey>, IComparable<LineBatchKey>
    {
        public readonly LineBlendMode BlendMode;
        public readonly DepthMode DepthMode;
        public readonly int RenderQueueOffset;
        public readonly bool Dashed;
        public readonly Color XRayOccludedColor;
        public readonly Color XRayVisibleColor;

        public LineBatchKey(LineBlendMode blendMode, DepthMode depthMode, int renderQueueOffset, bool dashed, Color xrayOccluded, Color xrayVisible)
        {
            BlendMode = blendMode;
            DepthMode = depthMode;
            RenderQueueOffset = renderQueueOffset;
            Dashed = dashed;
            XRayOccludedColor = xrayOccluded;
            XRayVisibleColor = xrayVisible;
        }

        public static LineBatchKey FromStyle(in LineStyle style)
            => new LineBatchKey(style.blendMode, style.depthMode, style.renderQueueOffset, style.IsDashed, style.xrayOccludedColor, style.xrayVisibleColor);

        public bool Equals(LineBatchKey other)
            => BlendMode == other.BlendMode
               && DepthMode == other.DepthMode
               && RenderQueueOffset == other.RenderQueueOffset
               && Dashed == other.Dashed
               && XRayOccludedColor.Equals(other.XRayOccludedColor)
               && XRayVisibleColor.Equals(other.XRayVisibleColor);

        public override bool Equals(object obj) => obj is LineBatchKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = (int)BlendMode;
                h = h * 397 ^ (int)DepthMode;
                h = h * 397 ^ RenderQueueOffset;
                h = h * 397 ^ (Dashed ? 1 : 0);
                h = h * 397 ^ XRayOccludedColor.GetHashCode();
                h = h * 397 ^ XRayVisibleColor.GetHashCode();
                return h;
            }
        }

        /// <summary>Stable ordering for transparent rendering: lower queue first, then a deterministic tie-break.</summary>
        public int CompareTo(LineBatchKey other)
        {
            int c = RenderQueueOffset.CompareTo(other.RenderQueueOffset);
            if (c != 0) return c;
            c = ((int)BlendMode).CompareTo((int)other.BlendMode);
            if (c != 0) return c;
            c = ((int)DepthMode).CompareTo((int)other.DepthMode);
            if (c != 0) return c;
            c = Dashed.CompareTo(other.Dashed);
            if (c != 0) return c;
            return GetHashCode().CompareTo(other.GetHashCode());
        }
    }

    /// <summary>
    /// Groups record snapshots by batch key, sorted for transparent draw order. The dictionary and its
    /// lists are reused across rebuilds, so steady-state rebuilds allocate no grouping garbage.
    /// </summary>
    internal sealed class LineSnapshotGrouper
    {
        private readonly Dictionary<LineBatchKey, List<LineRenderSystem.PolylineRecord>> _groups =
            new Dictionary<LineBatchKey, List<LineRenderSystem.PolylineRecord>>();
        private readonly List<List<LineRenderSystem.PolylineRecord>> _pool = new List<List<LineRenderSystem.PolylineRecord>>();
        private readonly List<LineBatchKey> _sortedKeys = new List<LineBatchKey>();

        public List<LineBatchKey> SortedKeys => _sortedKeys;

        public List<LineRenderSystem.PolylineRecord> this[LineBatchKey key] => _groups[key];

        public void Group(List<LineRenderSystem.PolylineRecord> snapshots)
        {
            _pool.AddRange(_groups.Values);
            _groups.Clear();
            for (int i = 0; i < snapshots.Count; i++)
            {
                var p = snapshots[i].Polyline;
                if (p == null || !p.IsValid) continue;
                var key = LineBatchKey.FromStyle(p.Style);
                if (!_groups.TryGetValue(key, out var list))
                {
                    int last = _pool.Count - 1;
                    if (last >= 0) { list = _pool[last]; _pool.RemoveAt(last); list.Clear(); }
                    else list = new List<LineRenderSystem.PolylineRecord>(4);
                    _groups.Add(key, list);
                }
                list.Add(snapshots[i]);
            }
            _sortedKeys.Clear();
            _sortedKeys.AddRange(_groups.Keys);
            _sortedKeys.Sort();
        }

        public void Clear()
        {
            _groups.Clear();
            _pool.Clear();
            _sortedKeys.Clear();
        }
    }
}
