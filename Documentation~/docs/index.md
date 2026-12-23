# MUD.Modules.Lines

Unity URP 2D/3D 折线渲染包：可切换后端（VertexExpansion / CpuMesh / SDF / Compute）、解析 AA、帽子与拐角、虚线和 CPU/GPU 拾取。

![2D Basic](images/demo-2d-basic.png)

## 亮点

- 保留式 handle API：`AddPolyline` / `UpdatePolyline` / `RemovePolyline`，系统持有数据副本
- 四个可切换后端，不支持时按 Resolver 策略回退
- 像素宽度 / 世界宽度，2D 与 3D
- 帽子（Butt / Square / Round）、拐角（Miter / Bevel / Round）、闭合折线、Local3D 变换
- 虚线：屏幕像素 / 世界单位（SDF 在 CPU 按弧长切分）
- 深度：Overlay / DepthTest / XRay 双 pass
- CPU 屏幕空间拾取与 GPU ID 拾取（同步 / 异步）
- URP `LineRenderFeature` 接入

## Demo 页面

以下截图来自 `Samples~/LineDemo`，默认 VertexExpansion 后端，按导航顺序排列。

**2D Basic**

![2D Basic](images/demo-2d-basic.png)

**3D Basic**

![3D Basic](images/demo-3d-basic.png)

**Pixel vs World Width**

![Pixel vs World Width](images/demo-width.png)

**Caps**

![Caps](images/demo-caps.png)

**Joins**

![Joins](images/demo-joins.png)

**Closed Polyline**

![Closed Polyline](images/demo-closed.png)

**Local Space**

![Local Space](images/demo-local.png)

**Dash**

![Dash](images/demo-dash.png)

**Blend Modes**

![Blend Modes](images/demo-blend.png)

**Depth Modes**

![Depth Modes](images/demo-depth.png)

**XRay**

![XRay](images/demo-xray.png)

**Retained Editing**

![Retained Editing](images/demo-editing.png)

**Picking**

![Picking](images/demo-picking.png)

**Scissor**

![Scissor](images/demo-scissor.png)

**Backend Matrix**

![Backend Matrix](images/demo-backend.png)

**Resolver Fallback**

![Resolver Fallback](images/demo-resolver.png)

**Benchmark**

![Benchmark](images/demo-bench.png)

**RT Compat**

![RT Compat](images/demo-compat.png)

## Package

- **Name**: `com.mud.modules.lines`
- **Unity**: 2022.3 LTS+
- **Pipeline**: URP 14
- **License**: MIT
