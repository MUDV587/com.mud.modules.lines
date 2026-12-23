using System.Collections.Generic;
using UnityEngine;

namespace MUD.Modules.Lines
{
    public static class LineObjectUtility
    {
        /// <summary>Destroy immediately in the editor, but defer in play mode (DestroyImmediate is editor-only semantics).</summary>
        public static void Destroy(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Object.Destroy(obj);
            else Object.DestroyImmediate(obj);
        }
    }

    /// <summary>
    /// Reuses Mesh instances across backend rebuilds without recycling a mesh that may still be
    /// in flight. A mesh returned during rebuild N is only reused at rebuild N+2: Scene and Game
    /// views can both rebuild in the same frame, and the first camera's command buffer may still
    /// be executing on the render thread when the second rebuild runs.
    /// shortcut: two generations cover two cameras per frame; hold longer if more cameras rebuild in one frame.
    /// </summary>
    internal sealed class LineResourcePool
    {
        private readonly List<Mesh> _freeMeshes = new List<Mesh>();
        private readonly List<Mesh> _meshesCurrent = new List<Mesh>();
        private readonly List<Mesh> _meshesPrevious = new List<Mesh>();

        /// <summary>Starts a rebuild: meshes returned two rebuilds ago become reusable.</summary>
        public void BeginRebuild()
        {
            _freeMeshes.AddRange(_meshesPrevious);
            _meshesPrevious.Clear();
            _meshesPrevious.AddRange(_meshesCurrent);
            _meshesCurrent.Clear();
        }

        public Mesh RentMesh()
        {
            int last = _freeMeshes.Count - 1;
            if (last < 0) return new Mesh();
            var mesh = _freeMeshes[last];
            _freeMeshes.RemoveAt(last);
            mesh.Clear(); // reset streams and index format before refilling
            return mesh;
        }

        public void ReturnMesh(Mesh mesh)
        {
            if (mesh != null) _meshesCurrent.Add(mesh);
        }

        public void Dispose()
        {
            Release(_freeMeshes);
            Release(_meshesCurrent);
            Release(_meshesPrevious);
        }

        private static void Release(List<Mesh> meshes)
        {
            for (int i = 0; i < meshes.Count; i++) LineObjectUtility.Destroy(meshes[i]);
            meshes.Clear();
        }
    }
}
