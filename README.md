# MUD.Modules.Lines

Unity URP 2D/3D 线条渲染模块。

## 预览

![2D Basic](Documentation~/docs/images/demo-2d-basic.png)
![Dash](Documentation~/docs/images/demo-dash.png)
![Joins](Documentation~/docs/images/demo-joins.png)

全部页面截图与说明见 `Documentation~/docs/index.md`。

## 1. 范围与状态

- Unity 2022.3.62f3 / URP 14.0.12
- 主路径：Retained Handle API、`VertexExpansion`（默认推荐）、`CpuMesh` 回退、`Sdf2D`（2D 高质量可选）、URP `LineRenderFeature`、CPU 屏幕空间拾取
- 实验/可选：`Compute/Indirect`、`GpuIdPickingProvider`；不承诺与 VE 像素级一致，必要时回退 VE/CPU
- 不在范围：HDRP / Built-in 真实管线适配；XR/移动端动态分辨率实机验收

## 2. 快速使用

```csharp
using MUD.Modules.Lines;
using UnityEngine;

var sys = LineRenderSystem.Default;
sys.PreferredStrategy = GeometryStrategy.VertexExpansion; // 可选

var style = LineStyle.Default;
style.width = 3f;
style.widthMode = WidthMode.Pixel;
style.capMode = LineCapMode.Round;
style.joinMode = LineJoinMode.Miter;
style.depthMode = DepthMode.DepthTest;
style.blendMode = LineBlendMode.PremultipliedAlpha;

var handle = sys.AddPolyline(new LinePolyline(
    new[] { new Vector3(0, 0, 0), new Vector3(1, 1, 0), new Vector3(2, 0, 0) },
    style,
    LineSpace.World3D));

// 更新
sys.UpdatePolyline(handle, new LinePolyline(points, style, LineSpace.World3D));
// 删除
sys.RemovePolyline(handle);
```

URP 接入：在 URP Renderer Asset 中添加 `Line Render Feature`，并给它的 Shader 字段赋值（`cpuShader` / `vertexExpansionShader` / `sdfShader` / `computeShader` / `computeCullShader`）。运行时是通过 `Shader.Find` 取 shader 的：不赋值时编辑器里能跑，但打包后未被子资源引用的 shader 会被剥离，线就不显示了。

## 3. 核心语义

### 3.1 坐标/空间

- `LineSpace.World2D`：世界 2D 线，z 规范化为 0
- `LineSpace.World3D`：世界 3D 线
- `LineSpace.Local3D`：使用 `LocalToWorld` 变换
- `LineSpace.ScreenPixel` / `Canvas` 当前不支持，传入会抛出 `NotSupportedException`
- 系统持有自己的数据副本：提交（Add/Update）与取出（TryGet/快照）都会复制 `LinePolyline`，之后修改调用方对象不会影响已提交内容

### 3.2 宽度

- `WidthMode.Pixel`：屏幕像素宽度，VE/Compute 在着色器中保持屏幕空间尺寸
- `WidthMode.World`：世界宽度，随相机距离/透视变化
- CPU/SDF 会在重建时按相机烘焙像素宽度；仅当内容依赖相机时才随相机或视口变化触发重建

### 3.3 Cap / Join

- Cap：`Butt` / `Square` / `Round`
- Join：`Miter` / `Bevel` / `Round`
- `miterLimit` 按 `LineStyle.miterLimit`（下限 1.0）生效：超过限制时回退为 Bevel（VE/CPU/Compute）；SDF 后端统一按 Round Join 近似
- VE 与 Compute 共用同一套展开与解析覆盖率（`LineExpansion.hlsl`），SDF 能力声明包含 `RoundCap | RoundJoin`

### 3.4 Dash

- `dashLength/gapLength/dashOffset`：虚线参数
- `DashSpace.ScreenPixel`：按屏幕像素计算弧长（VE/Compute/CPU 在重建时按相机烘焙，CPU 也可用屏幕投影弧长）
- `DashSpace.World`：按世界弧长计算
- SDF 后端由 CPU 按弧长切分 dash run（`LineDashSplitter`，闭合折线旋转到 dash 起点）；VE/Compute/CPU 在片元里按累计弧长取相位
- 语义：dash 基于累计弧长；闭合/非闭合折线按点序列累积

### 3.5 Depth

- `DepthMode.Overlay`：始终可见（`ZTest Always, ZWrite Off`）
- `DepthMode.DepthTest`：深度测试（`ZTest LEqual, ZWrite Off`）
- `DepthMode.XRay`：双 pass 简化实现；遮挡 pass `ZTest Greater` + `xrayOccludedColor`，可见 pass `ZTest LEqual` + `xrayVisibleColor`

### 3.6 Blend

- `PremultipliedAlpha`（默认）：`One, OneMinusSrcAlpha`
- `StraightAlpha`：`SrcAlpha, OneMinusSrcAlpha`
- `Additive`：`One, One`
- `Opaque`：`One, Zero`
- `Custom` 未实现，设置会抛 `NotSupportedException`
- 片元输出为覆盖率预乘形式（`rgb * coverage, a * coverage`），与 BlendMode 配合使用

### 3.7 Picking

- `CpuScreenPickingProvider`：屏幕空间点到线段距离拾取，返回 handle/objectId/segment/distance；近平面裁剪使用共享 `LineClipUtil.TryGetScreenSegment`
- `GpuIdPickingProvider`：渲染 ID RT + 回读，3×3 邻域候选按距离排序，按 `MaskObjectId` 依次解析；命中后由 CPU 在裁剪后的屏幕线段上精化；同步 `TryPick` 与异步 `RequestPick/TryCompletePick` 均可用
- 输入：`LinePickRequest(Camera, ScreenPoint, TolerancePixels)`；`objectId` 通过 `LinePolyline.ObjectId` 传入

## 4. 后端能力矩阵

| 能力 | VE(推荐) | CPU | SDF(2D可选) | Compute(实验) |
|---|---:|---:|---:|---:|
| Pixel Width | 支持 | 支持(相机烘焙) | 2D 支持(相机烘焙) | 支持 |
| World Width | 支持 | 支持 | 支持 | 支持 |
| Analytic AA | 支持 | 支持 | 支持(SDF) | 支持 |
| Dash | 支持 | 支持 | 支持 | 支持 |
| Join/Cap | 支持 | 支持 | 近似(Round Join；3D 实线圆盘补齐) | 支持 |
| XRay | 支持 | 支持 | 支持 | 支持 |
| Scissor | 支持 | 支持 | 支持 | 支持 |
| Picking | CPU/GPU ID | CPU/GPU ID | CPU/GPU ID | CPU/GPU ID |
| 适用 | 默认 | 回退 | 2D 质量基线 | 大规模基线 |

Backend 选择：`LineRenderSystem.PreferredStrategy`；不支持时回退。默认推荐 VE；Compute 需 Compute+Indirect 支持。

## 5. 能力边界与降级承诺

- **推荐后端**：`VertexExpansion` 为默认 canonical；Compute 为可选实验后端，仅保证不崩溃、基本可见、关键样式可用，必要时回退 VE。
- **Join/Cap**：Miter/Bevel/Butt/Square 为稳定主路径；Round 在 VE/CPU/SDF/Compute 均保留近似或解析实现。
- **像素宽度**：接受屏幕空间近似，保证视觉连续、无明显破洞。
- **Near-plane clipping**：采用 CPU 预裁剪 + shader near-clip fallback；CPU/GPU 拾取精化共用同一裁剪线段逻辑。
- **SDF**：定位为 2D 高质量路径，支持 Round Join/Cap 与 min-SDF 连接、闭合环绕与连续 dash；3D 支持世界宽度（相机朝向 ribbon），**3D + 像素宽度会自动改走 VertexExpansion**（resolver 重定向并输出 warning），因为世界空间距离场无法稳定表达屏幕空间宽度/join；3D 虚线同样由 CPU 切分，但圆头帽用平面内近似（不像实线 3D 那样补相机朝向圆盘）；Miter/Bevel 不追求精确 SDF，按 Round Join/近似降级。
- **Dash/XRay**：以 VE 语义为参考；其他后端允许视觉近似一致。XRay 保留双 pass + tint，不扩展复杂策略。
- **Picking**：CPU screen-space 为主；GPU ID 为可选加速（3×3 候选、version/camera cache、depthMode ZTest、CPU refine）；不做 region readback 版本适配/复杂节流。
- **基准/测试**：EditMode smoke + Benchmark 页生成的 `BenchmarkReport.md`（`Application.persistentDataPath`）+ 手工 Profiler/FrameTiming；不做 CI 自动 GPU/RT 门禁或穷尽像素级 parity。
- **不在范围/不做**：HDRP/Built-in 真实实现；XR/移动端动态分辨率最终实机验收；完整裁剪拓扑重建；精确 miter/bevel SDF；穷尽跨后端像素一致。

## 6. Demo

- Sample：`Samples~/LineDemo`
- 场景：`Samples~/LineDemo/Scenes/LineFeatureDemo.unity`（总控，可切后端），以及按后端锁定的 `LineFeatureDemo_VE/CPU/SDF/Compute.unity`
- UI：左侧功能导航、右侧说明/参数/统计，Unity 暗色风格 UGUI
- 参数：Width、WMode、Cap、Join、Miter、Dash、DashL、DashG、DashO、DSpace、Color、Occluder、Pick、PickTol、Scissor、Edit、Backend、Resolver、Reset（只显示当前页面真正生效的项）
- 页面：2D/3D 基础、Pixel/World 宽度、Caps、Joins、闭合折线、Local Space、Dash、Blend、Depth、XRay、Editing、Picking、Scissor、Backend Matrix、Resolver、Benchmark、RT Compat；当前后端不支持的页面自动隐藏
- 截图：`Documentation~/docs/images/`（每页一张，见 `Documentation~/docs/index.md`）

## 7. 验证

- `uloop compile`
- `uloop run-tests --filter-type assembly --filter-value MUD.Modules.Lines.Editor.Tests --test-mode EditMode`（当前 161 项：154 通过 / 7 个有意跳过）
- 手动验收：打开 `LineFeatureDemo`，检查 VE（主路径）、CPU/SDF、Compute（实验，可选）、XRay、Dash、Picking（CPU 主路径/GPU 实验）、Compat RT、Benchmark smoke 报告
- 详细逐项：见 `Packages/com.mud.modules.lines/验收清单.md`
