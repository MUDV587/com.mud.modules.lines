# Line Demo

## Setup

1. Ensure the project uses URP (Unity 2022.3 / URP 14.x).
2. Add **MUD Line Render Feature** to your URP Renderer asset:
   - Select your URP Renderer asset.
   - Click `Add Renderer Feature`.
   - Choose `Line Render Feature`.
3. Import the sample from Package Manager / Samples, then open a scene in `Scenes/`.
4. Assign the line shaders to the feature's shader fields. `Shader.Find` works in the editor, but a shader nothing references is stripped from player builds.

## Scenes

Each scene locks one backend so it can be validated on its own (pages that backend does not support are hidden):

- `Scenes/LineFeatureDemo_VE.unity` - VertexExpansion (default).
- `Scenes/LineFeatureDemo_CPU.unity` - CpuMesh fallback.
- `Scenes/LineFeatureDemo_SDF.unity` - SDF (2D round-quality path).
- `Scenes/LineFeatureDemo_Compute.unity` - Compute indirect (experimental, needs compute + indirect draw).
- `Scenes/LineFeatureDemo.unity` - unlocked backend picker.

## Scripts

- `Scripts/LineFeatureDemo.cs` - scene-authored UGUI feature demo; switches pages and style controls in place.
- `Scripts/LineDemo.cs` - minimal `LineRenderSystem.Default` usage example.

## Feature Demo Pages

Every page exposes only the controls that affect it:

- **Basics** - 2D and 3D polylines, pixel vs world width.
- **Geometry** - caps (Butt / Square / Round), joins (Miter / Bevel / Round), closed polylines, local space.
- **Style** - dash length / gap / offset and Screen vs World dash space, blend modes, depth modes, XRay.
- **Interaction** - retained editing (add / update / remove / clear), CPU and GPU picking with tolerance, scissor.
- **Diagnostics** - backend matrix, resolver fallback, benchmark, render-texture compatibility.

Pages a locked backend does not support are hidden, so the SDF scene has no Joins page and no
backend picker.

## Screenshots

Screenshots of every page live in the package documentation: `Documentation~/docs/index.md`.

## Notes

- XRay draws a visible pass (`ZTest LEqual`, `xrayVisibleColor`) and an occluded pass (`ZTest Greater`, `xrayOccludedColor`).
- SDF joins are always round; miter/bevel styles are approximated there.
- Compute is an optional/approximate backend; when unsupported the resolver falls back to VertexExpansion/CpuMesh.
- For custom lines, use `LineRenderSystem.Default.AddPolyline(...)`.
