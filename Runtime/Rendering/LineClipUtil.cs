using UnityEngine;

namespace MUD.Modules.Lines
{
    public static class LineClipUtil
    {
        /// <summary>World units covered by one screen pixel at the given world position.</summary>
        public static float WorldUnitsPerPixel(Camera camera, Vector3 worldPosition)
        {
            if (camera == null) return 0.01f;
            int pixelHeight = camera.scaledPixelHeight > 0 ? camera.scaledPixelHeight : (camera.pixelHeight > 0 ? camera.pixelHeight : Screen.height);
            pixelHeight = Mathf.Max(1, pixelHeight);
            if (camera.orthographic)
                return 2f * camera.orthographicSize / pixelHeight;
            // Perspective scale depends on view-space depth along the camera forward axis, not on
            // Euclidean distance (off-axis points are farther but at the same depth scale).
            float depth = Mathf.Max(0.01f, Vector3.Dot(worldPosition - camera.transform.position, camera.transform.forward));
            return 2f * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * depth / pixelHeight;
        }

        /// <summary>Clip a world segment to the camera near plane and project it to screen pixels.
        /// t0/t1 map the clipped endpoints back to the original world segment (0..1).</summary>
        public static bool TryGetScreenSegment(Camera cam, Vector3 w0, Vector3 w1,
            out Vector2 s0, out Vector2 s1, out float t0, out float t1)
        {
            s0 = default; s1 = default; t0 = 0f; t1 = 1f;
            if (cam == null) return false;
            Vector3 v0 = cam.worldToCameraMatrix.MultiplyPoint3x4(w0);
            Vector3 v1 = cam.worldToCameraMatrix.MultiplyPoint3x4(w1);
            float near = cam.nearClipPlane + 0.001f;
            // Camera space: forward is -z in Unity
            float z0 = -v0.z;
            float z1 = -v1.z;
            if (z0 < near && z1 < near) return false;
            if (z0 < near)
            {
                float t = (near - z0) / (z1 - z0);
                v0 = Vector3.Lerp(v0, v1, t); t0 = t;
            }
            else if (z1 < near)
            {
                float t = (near - z0) / (z1 - z0);
                v1 = Vector3.Lerp(v0, v1, t); t1 = t;
            }
            Vector3 sp0 = cam.WorldToScreenPoint(cam.cameraToWorldMatrix.MultiplyPoint(v0));
            Vector3 sp1 = cam.WorldToScreenPoint(cam.cameraToWorldMatrix.MultiplyPoint(v1));
            s0 = new Vector2(sp0.x, sp0.y);
            s1 = new Vector2(sp1.x, sp1.y);
            return true;
        }

        /// <summary>Cumulative screen-space arc length per world point. Returns false when there is no
        /// camera or any point is behind the near plane (caller falls back to world arcs).</summary>
        public static bool TryComputeScreenArcs(Camera camera, Vector3[] worldPoints, out float[] arcs, out Vector2[] screenPoints)
            => TryComputeScreenArcs(camera, worldPoints, worldPoints?.Length ?? 0, out arcs, out screenPoints);

        /// <summary>Same as above for the first <paramref name="count"/> points of a reused scratch array.</summary>
        public static bool TryComputeScreenArcs(Camera camera, Vector3[] worldPoints, int count, out float[] arcs, out Vector2[] screenPoints)
        {
            arcs = null; screenPoints = null;
            if (camera == null || worldPoints == null || count <= 0) return false;
            float near = Mathf.Max(camera.nearClipPlane, 1e-4f);
            var pts = new Vector2[count];
            for (int i = 0; i < count; i++)
            {
                Vector3 s = camera.WorldToScreenPoint(worldPoints[i]);
                if (s.z < near) return false;
                pts[i] = new Vector2(s.x, s.y);
            }
            var acc = new float[count];
            for (int i = 1; i < count; i++) acc[i] = acc[i - 1] + Vector2.Distance(pts[i - 1], pts[i]);
            arcs = acc; screenPoints = pts;
            return true;
        }

        /// <summary>
        /// Clip segment against camera near plane in view space. Returns false if fully clipped.
        /// Arc lengths are interpolated.
        /// </summary>
        public static bool ClipSegmentNearPlane(Camera camera, ref Vector3 w0, ref Vector3 w1, ref float arc0, ref float arc1)
        {
            if (camera == null) return true;
            Vector3 v0 = camera.worldToCameraMatrix.MultiplyPoint3x4(w0);
            Vector3 v1 = camera.worldToCameraMatrix.MultiplyPoint3x4(w1);
            // Unity view space: forward is -Z. Near plane at z = -near.
            float n = -camera.nearClipPlane;
            bool behind0 = v0.z > n;
            bool behind1 = v1.z > n;
            if (behind0 && behind1) return false;
            if (behind0 != behind1)
            {
                float t = (n - v0.z) / (v1.z - v0.z);
                t = Mathf.Clamp01(t);
                Vector3 vc = Vector3.Lerp(v0, v1, t);
                Vector3 wc = camera.cameraToWorldMatrix.MultiplyPoint3x4(vc);
                float ac = Mathf.Lerp(arc0, arc1, t);
                if (behind0) { w0 = wc; arc0 = ac; } else { w1 = wc; arc1 = ac; }
            }
            return true;
        }

        /// <summary>
        /// Clip in clip space using homogeneous near plane (UNITY_NEAR_CLIP_VALUE aware).
        /// Returns false if fully clipped. Interpolates world positions and arc.
        /// </summary>
        public static bool ClipSegmentHomogeneous(Matrix4x4 viewProj, ref Vector3 w0, ref Vector3 w1, ref float arc0, ref float arc1, float nearClipValue = 0f)
        {
            Vector4 c0 = viewProj * new Vector4(w0.x, w0.y, w0.z, 1f);
            Vector4 c1 = viewProj * new Vector4(w1.x, w1.y, w1.z, 1f);
            float d0 = c0.z - nearClipValue * c0.w;
            float d1 = c1.z - nearClipValue * c1.w;
            if (d0 < 0f && d1 < 0f) return false;
            if (d0 < 0f || d1 < 0f)
            {
                float t = d0 / (d0 - d1);
                t = Mathf.Clamp01(t);
                Vector3 wc = Vector3.Lerp(w0, w1, t);
                float ac = Mathf.Lerp(arc0, arc1, t);
                if (d0 < 0f) { w0 = wc; arc0 = ac; } else { w1 = wc; arc1 = ac; }
            }
            return true;
        }
    }
}
