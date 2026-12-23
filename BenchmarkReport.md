# MUD.Modules.Lines Benchmark Report

- Date: 2026-12-23 16:23:05
- Unity: 2022.3.62f3
- Platform: WindowsEditor
- Mode: EditMode rebuild smoke (CPU-side backend rebuild, no GPU frame timing)

| Backend | Lines | Segments | Verts | Indices | Batches | Rebuild ms |
|---|---:|---:|---:|---:|---:|---:|
| CpuMesh | 1000 | 1000 | 4000 | 6000 | 1 | 4.579 |
| CpuMesh | 10000 | 10000 | 40000 | 60000 | 1 | 50.544 |
| CpuMesh | 100000 | 100000 | 400000 | 600000 | 1 | 707.317 |
| VertexExpansion | 1000 | 1000 | 4000 | 6000 | 1 | 5.015 |
| VertexExpansion | 10000 | 10000 | 40000 | 60000 | 1 | 57.277 |
| VertexExpansion | 100000 | 100000 | 400000 | 600000 | 1 | 889.201 |
| Sdf2D | 1000 | 1000 | 4000 | 6000 | 1 | 5.919 |
| Sdf2D | 10000 | 10000 | 40000 | 60000 | 1 | 69.283 |
| Sdf2D | 100000 | 100000 | 400000 | 600000 | 1 | 1190.175 |

## Notes

- This is a CPU-side rebuild smoke benchmark in EditMode; it does not measure GPU/RenderThread.
- GS/Compute excluded from EditMode smoke unless explicitly supported in environment; validate on target platforms.
- For formal validation, run on target platforms with Unity Profiler/FrameTiming and 1k/10k/100k workloads per backend.
- Lifecycle audit: verify no leaked Mesh/Material/ComputeBuffer/GraphicsBuffer on Clear/Dispose/domain reload.
