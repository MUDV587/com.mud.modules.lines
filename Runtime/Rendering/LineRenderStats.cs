namespace MUD.Modules.Lines
{
    public struct LineRenderStats
    {
        public int BatchCount;
        public int PolylineCount;
        public int SegmentCount;
        public int VertexCount;
        public int IndexCount;
        public int DrawCalls;
        public int RebuildCount;
        public long UploadedBytes;
        public double LastRebuildMs;

        public void ResetFrame()
        {
            DrawCalls = 0;
            UploadedBytes = 0;
        }
    }
}
