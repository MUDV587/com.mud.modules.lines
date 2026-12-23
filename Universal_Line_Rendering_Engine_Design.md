# Universal Line Rendering Engine

## Unity 2D/3D 可插拔线条渲染引擎：架构设计与兼容性方案

**文档状态：** 技术设计草案\
**目标：** Unity 中构建一套同时服务于 2D 绘图、3D
视口、CAD/矢量编辑和建模辅助显示的线条渲染系统。\
**核心原则：** 统一数据与 API，2D/3D
分域，渲染能力可组合，后端可替换，并为不同图形
API、渲染管线和硬件提供明确降级路径。

------------------------------------------------------------------------

# 1. 目标与非目标

## 1.1 目标

-   同一套 Line API 支持 2D、3D、Polyline、圆弧、Bezier 等绘制输入。
-   2D 与 3D 可独立启用，并独立选择渲染策略。
-   支持固定屏幕像素宽度和世界单位宽度。
-   支持抗锯齿、圆头/平头、Join、虚线、透明度、深度测试、Overlay、选中高亮。
-   支持 CPU 与 GPU 路径，能按平台能力选择实现。
-   支持运行时切换后端，不丢失上层线条数据。
-   支持 URP、HDRP、Built-in 的集成适配；具体功能由对应适配层提供。
-   对 Geometry Shader、Compute Shader、Indirect Draw、MSAA
    等能力提供显式检测和降级策略。

## 1.2 非目标（第一阶段不做）

-   不尝试完全复刻 Blender 的全部视口行为。
-   不将每条线创建为独立 GameObject 或 LineRenderer。
-   不要求所有后端都具备完全相同的性能特征。
-   不将 Geometry Shader 作为跨平台基础能力。
-   不承诺任意复杂路径在所有后端都逐像素完全一致；目标是统一语义和可控误差。

------------------------------------------------------------------------

# 2. 关键架构决策

## 2.1 不把 SDF、GEO、GPU 当成同一层级的互斥选项

这三个名称代表的维度不同：

-   **SDF**：一种距离场/覆盖率计算方式，通常属于片元阶段的形状表达与抗锯齿策略。
-   **Geometry
    Expansion**：将中心线扩展为有面积的线条几何体的方法，可以由
    CPU、Vertex Shader 或 Compute Shader 完成。
-   **GPU**：计算发生的位置或执行方式，不是单一的线条算法。CPU
    上传数据后由 Vertex Shader 扩展，同样是 GPU 渲染。

因此建议把渲染后端拆成多个可组合的决策维度：

  -----------------------------------------------------------------------
  维度                                可选实现
  ----------------------------------- -----------------------------------
  Domain                              2D / 3D

  Geometry Generation                 CPU Mesh / Vertex Shader Expansion
                                      / Compute Expansion

  Coverage & AA                       Analytic AA / SDF / MSAA 辅助 / 无
                                      AA

  Submission                          MeshRenderer / CommandBuffer Draw /
                                      Procedural / Indirect

  Visibility                          No Depth / Depth Test / Depth Fade
                                      / Overlay

  Data Processing                     CPU Culling / GPU Culling /
                                      分块裁剪
  -----------------------------------------------------------------------

用户界面仍可提供易懂的预设，例如
`2D SDF`、`2D Geometry`、`2D GPU`、`3D Geometry`、`3D GPU`；内部由配置组合成实际执行路径。

## 2.2 建议的逻辑架构

``` text
Public Line API
      |
      v
Line Commands / Persistent Line Store
      |
      v
Canonical Line Data + Style
      |
      v
Render Dispatcher
      |
      +-----------------------+
      |                       |
   2D Domain               3D Domain
      |                       |
      v                       v
Backend Resolver          Backend Resolver
      |                       |
      +-----------+-----------+
                  |
          Geometry Strategy
                  |
             AA Strategy
                  |
          Submission Strategy
                  |
          Pipeline Adapter
                  |
              GPU Draw
```

**Pipeline Adapter** 负责 URP/HDRP/Built-in
的注入时机、相机过滤、目标纹理和深度纹理访问。它不应承担线段算法本身。

------------------------------------------------------------------------

# 3. 统一数据模型

## 3.1 数据类型分层

不要让业务层直接持有 Mesh、GraphicsBuffer 或 Shader 参数。建议分为：

1.  **Input Primitive**：用户提交的语义输入，例如
    Segment、Polyline、Bezier、Circle。
2.  **Canonical
    Representation**：引擎内部统一表示，例如线段列表、路径段列表、样式引用。
3.  **Backend Data**：各后端所需的 GPU Buffer、CPU Mesh 或 SDF 参数。

建议支持以下输入类型：

-   `LineSegment`
-   `Polyline`
-   `Bezier2D` / `Bezier3D`
-   `Arc2D` / `Arc3D`
-   `Circle`
-   `Rectangle`
-   `Path`（后续扩展）

曲线可先在 CPU 侧按误差阈值细分成线段；后续再为 GPU
曲线细分增加专用后端。

## 3.2 统一线段结构

示意结构（实际 GPU 布局应使用 blittable 类型，并显式核对 C# 与 HLSL
的对齐）：

``` csharp
public struct LineSegment
{
    public Vector3 start;
    public Vector3 end;

    public uint styleIndex;
    public uint objectId;
    public uint flags;
    public uint reserved;
}
```

将颜色、宽度、Dash、Cap、Join 等放入 Style
表，避免每条线重复存储大量参数：

``` csharp
public struct LineStyle
{
    public Vector4 color;
    public float width;
    public float dashLength;
    public float gapLength;
    public float dashOffset;
    public uint widthMode;   // Pixel / World
    public uint capMode;     // Butt / Square / Round
    public uint joinMode;    // Miter / Bevel / Round
    public uint depthMode;   // Overlay / Test / XRay
}
```

注意： - C# `Color`、`bool`、枚举和 HLSL `float3`
的内存布局不能想当然。GPU 数据结构优先使用 `float4`、`uint`
等明确宽度字段。 - 使用 `Marshal.SizeOf` 或显式布局测试核对 stride。 -
颜色空间、预乘 Alpha、HDR 色值策略应在引擎级统一定义。 - 对 2D 与 3D
的坐标含义应明确：2D 可采用世界平面坐标或屏幕坐标，不能仅靠 `z = 0`
推断语义。

## 3.3 数据生命周期

建议把数据分成三类：

  类别        例子                   更新策略
  ----------- ---------------------- ---------------------------
  Static      网格边线、固定辅助线   创建/修改时上传，长期缓存
  Dynamic     拖拽预览、实时曲线     局部或每帧更新
  Transient   鼠标射线、临时 Gizmo   帧内提交，帧末回收

采用 `LineHandle`
管理对象生命周期。上层修改或删除线条时更新数据存储，不直接操作后端资源。

------------------------------------------------------------------------

# 4. Domain 设计：2D 与 3D 分离

## 4.1 2D Domain

2D 需要明确两种宽度模式：

-   **Pixel Width**：线宽以屏幕像素为单位，适合
    UI、编辑器辅助线、矢量选择轮廓。
-   **World Width**：线宽以 2D
    世界单位为单位，随相机缩放变化，适合具有真实宽度的 2D 图形。

建议后端：

  --------------------------------------------------------------------------------------
  预设              Geometry                    AA                适用
  ----------------- --------------------------- ----------------- ----------------------
  2D SDF            屏幕/局部四边形或批量图元   SDF + 导数 AA     圆头、圆角、矢量轮廓

  2D Geometry       CPU 或 Vertex Expansion     Analytic AA       普通线段、大量简单线

  2D GPU            Compute/Indirect 或 Vertex  Analytic AA / SDF 超大规模线条、GPU 剔除
                    Expansion                                     
  --------------------------------------------------------------------------------------

对于普通直线，不需要为每条线建立一个复杂 SDF 纹理。可直接在 Quad
内计算像素到线段的距离。SDF
在此处表示解析距离函数，不一定需要预生成纹理。

## 4.2 3D Domain

3D 需要区分：

-   **World Width**：线条具有世界空间真实宽度，适合管线、实体边条等。
-   **Pixel
    Width**：投影后保持固定屏幕宽度，适合建模软件的边线、顶点辅助线、选择高亮。

推荐后端：

  ---------------------------------------------------------------------------
  预设              Geometry              AA                适用
  ----------------- --------------------- ----------------- -----------------
  3D Geometry       Vertex Shader         Analytic AA       常规视口线
                    Clip-Space Expansion                    
                    或 CPU Mesh                             

  3D GPU            GPU culling +         Analytic AA，可选 超大规模线框
                    Indirect/Procedural   SDF               
                    Submission                              
  ---------------------------------------------------------------------------

3D 的关键要求： - 在线段扩展前处理 near-plane clipping。 - Pixel Width
应在投影后扩展，避免随相机距离变化。 -
深度测试应使用原始线段对应的深度，而不是错误地将扩展后的四边形当作真实几何深度。 -
对透视相机和正交相机分别验证。 -
处理相机位于线段附近、线段跨越近裁剪面、端点投影重合等退化情况。

------------------------------------------------------------------------

# 5. Geometry Generation 方案

## 5.1 CPU Mesh Expansion

CPU 将每条线段扩展成两个三角形（Quad），上传顶点与索引。

**优点** - 兼容性最好。 - 便于调试。 - 可以直接使用普通 Mesh 绘制。 -
可支持没有 Compute Shader 的平台。

**缺点** - CPU 生成顶点和索引有成本。 -
动态线条频繁变化时上传压力较大。 - 大量独立 Mesh 或 Renderer
会产生管理和提交开销。

**建议用途** - 兼容性后备路径。 - 低数量、低更新频率线条。 - 需要 CPU
侧几何访问的场景。

## 5.2 Vertex Shader Expansion（首选基础路径）

CPU 只上传每条线段的端点和属性。Draw 时由 Vertex Shader 根据顶点 ID/实例
ID 生成 Quad 的四个角。

典型思路： 1. 每条线段由 4 个逻辑顶点组成。 2. Vertex Shader
读取线段端点。 3. 将端点变换到 Clip Space。 4. 转换到
NDC/像素空间计算方向与法线。 5. 按像素宽度扩展两侧。 6. 将偏移乘以适当的
`w` 项后写回 Clip Position。

优点： - 不需要 CPU 为每条线构建完整 Mesh。 - 可使用少量 Draw Call
批量绘制。 - 是跨平台 GPU 路径的良好基础，不依赖 Geometry Shader。

注意： - `SV_VertexID`、`SV_InstanceID` 和 procedural draw 的具体支持与
Unity 版本、图形 API、Shader 编译目标有关，必须在目标平台实测。 - 不要把
`Graphics.DrawProcedural`、`CommandBuffer.DrawProcedural`、Indirect API
的可用性视为所有 Unity 版本完全一致；通过适配层封装。 -
线段端点必须在裁剪空间中正确处理，不能简单地对跨越 near plane
的两个端点直接做除以 `w`。

## 5.3 Geometry Shader Expansion（可选，不作为默认）

Geometry Shader 可接收线段 primitive 并输出 Quad。

**优点** - 逻辑直观，输入是线段，输出是扩展后的三角形。 -
某些桌面平台上开发和调试方便。

**限制** - 移动平台、部分 Metal 路径及部分图形
API/驱动环境不支持或表现不一致。 - 输出顶点数量和吞吐受硬件限制。 -
在不同平台上 Shader 编译与行为差异较大。 -
不适合作为跨平台产品的唯一实现。

**策略** - 作为可选实验后端或桌面专用后端。 - 启动时检测图形 API、Shader
支持和平台白名单。 - 不满足条件时自动回退到 Vertex Shader Expansion 或
CPU Mesh。 - 不要仅根据 `SystemInfo.graphicsDeviceType`
推断所有功能可用；还要检查 Unity 版本、Shader
编译结果和目标平台实际运行结果。

## 5.4 Compute Expansion

Compute Shader 可以完成： - 线段剔除。 - 分块分类。 - 曲线细分。 -
输出可见线段列表。 - 生成 Indirect Draw 所需参数。 -
特定实现中生成扩展顶点。

优点是适合大规模数据处理；缺点是引入额外
Buffer、同步、资源管理和平台限制。

建议只在性能分析确认 CPU
剔除或普通批量绘制成为瓶颈后启用。小规模线条不应强制经过 Compute Pass。

------------------------------------------------------------------------

# 6. Anti-Aliasing 设计与兼容性

## 6.1 Analytic AA（默认推荐）

对线段 Quad
或解析距离函数，计算片元到理想线条边界的距离，再根据像素导数估算边缘覆盖率。

常见 HLSL 形式：

``` hlsl
float aa = max(fwidth(distanceToEdge), 1e-4);
float coverage = 1.0 - smoothstep(
    halfWidth - aa,
    halfWidth + aa,
    distanceToEdge
);
```

更准确的实现应根据距离函数的符号约定、线宽定义和距离梯度调整公式。

**优点** - 不依赖 MSAA。 - 对任意非整数像素线宽有较好表现。 -
对普通线段开销较低。 - 可与 Vertex Expansion 配合。

**兼容性** - `fwidth` 属于片元导数功能，需确保 Shader target 和目标图形
API 支持。 -
导数在非一致控制流、动态分支边界处可能不稳定；尽量在可用的统一执行区域计算。 -
极细线条、极端缩放和低分辨率下需要做视觉测试。 - 若目标 Shader
路径不支持导数，使用固定 AA 宽度或 MSAA/纹理后备路径。

## 6.2 SDF / 解析距离 AA

SDF 适合表达圆头、圆角、胶囊形线段、复杂 2D
轮廓。对单条线段可直接计算点到线段的距离，无需生成 SDF 纹理。

**优点** - 圆头、圆角和边界样式容易统一。 -
可自然支持描边、内外轮廓和虚线。 - 适合 2D 矢量风格。

**成本与限制** - 每像素计算成本高于简单 Quad 边缘
AA，尤其在大量宽线、大面积覆盖时。 - 复杂 Join
或大量路径需要避免重复计算和过度绘制。 - SDF 不是自动解决 3D
深度、遮挡和透视的方案；这些仍需独立处理。

建议将 SDF 作为 AA/Shape Strategy，而不是与 GPU、Geometry
同级的唯一渲染后端。

## 6.3 MSAA

MSAA
是几何边缘采样方案，可改善多边形边界，但对透明线条、复杂片元边界和后处理链路的效果受渲染目标与管线配置影响。

**建议** - 可作为整体场景抗锯齿的补充。 -
不应要求用户为了线条系统必须开启 MSAA。 - 不把 MSAA 当作 Analytic AA
的替代品。 - 在 URP/HDRP 中确认目标 Render Texture、Camera、Render Pass
的 MSAA 设置和 resolve 行为。

## 6.4 FXAA / SMAA / TAA

这些通常是全屏或时域抗锯齿技术，不应成为线条几何的唯一 AA 方案。

-   FXAA：成本较低，但可能模糊细线。
-   SMAA：边缘质量通常更好，但依赖管线集成。
-   TAA：可改善时域稳定性，但可能出现细线闪烁、拖影或抖动。
-   建议线条自身先做 Analytic AA，再按项目需要叠加场景级 AA。

## 6.5 推荐 AA 选择表

  场景                首选                     后备
  ------------------- ------------------------ ------------------------
  2D 普通直线         Analytic AA              固定宽度 AA / MSAA
  2D 圆头与圆角       SDF/解析距离 + 导数 AA   几何圆帽 + Analytic AA
  3D 固定像素宽度线   Analytic AA              MSAA 辅助
  3D 世界宽度实体线   几何边缘 AA              MSAA
  不支持导数的目标    固定 AA 宽度或 MSAA      CPU Mesh + 平滑纹理

------------------------------------------------------------------------

# 7. Join、Cap 与 Polyline

线段逐条扩展会在连接处出现缝隙、重叠或尖刺。必须把 Polyline
作为高层输入处理，不能只将它拆成互不相关的 Segment。

## 7.1 Cap

-   Butt：端点截断在线段端点。
-   Square：沿线方向延长半个线宽。
-   Round：用半圆/胶囊距离函数或额外圆形几何实现。

## 7.2 Join

-   Miter：计算两侧边缘交点；必须设置 Miter
    Limit，避免锐角产生无限长尖刺。
-   Bevel：截去尖角，稳定且较易实现。
-   Round：使用扇形几何或解析距离函数。

建议默认 `Bevel` 或带 Miter Limit 的 `Miter`。Round Join
可作为高质量选项。

## 7.3 Polyline 策略

-   对连续路径统一计算相邻段方向。
-   对闭合路径处理首尾连接。
-   处理零长度段、重复点和极小夹角。
-   对动态编辑可只重建受影响的局部段。
-   大规模路径可按分段块上传，但 Join 边界要保留相邻段上下文。

------------------------------------------------------------------------

# 8. 3D 投影、深度与裁剪

## 8.1 固定像素宽度

建议使用 Clip Space / NDC 屏幕空间扩展。概念上：

1.  端点变换到 Clip Space。
2.  对线段进行 near-plane clipping。
3.  透视除法得到 NDC。
4.  在屏幕像素空间计算方向与法线。
5.  按像素宽度扩展。
6.  将 NDC 偏移转换回 Clip Space。

不要直接在 World Space 加一个固定宽度向量，否则线宽会随距离和视角变化。

## 8.2 Near Plane Clipping

如果端点位于相机近裁剪面后方，直接除以 `w`
会导致巨大偏移或数值异常。应在 Clip Space
对线段进行裁剪，再执行透视除法。

需要覆盖： - 两端都在近裁剪面前。 - 一端在前、一端在后。 -
两端都在后。 - 端点接近 `w = 0`。 - 线段投影长度接近零。

## 8.3 Depth Mode

建议提供三个语义模式：

  模式        行为                            用途
  ----------- ------------------------------- ------------------
  Overlay     不做深度测试                    UI、辅助标记
  DepthTest   正常深度测试                    模型边线、空间线
  XRay        可见与遮挡部分不同颜色/透明度   选择、编辑辅助

XRay 通常需要额外的遮挡判断或双 Pass，不等同于简单关闭 ZTest。

深度写入默认关闭，除非线条被定义为真实实体几何。透明线条需明确排序或采用适合的混合策略。

## 8.4 深度偏移

不要对所有线条使用固定、未经验证的 Clip Z
偏移。不同深度范围、Reverse-Z、平台和投影矩阵会影响结果。优先使用深度测试策略、深度偏移状态或独立
Overlay Pass，并在目标管线中验证。

------------------------------------------------------------------------

# 9. Backend Resolver 与能力系统

## 9.1 能力枚举

每个后端声明能力，而不是仅声明一个名称：

``` csharp
[Flags]
public enum LineCapabilities
{
    None             = 0,
    PixelWidth       = 1 << 0,
    WorldWidth       = 1 << 1,
    AnalyticAA       = 1 << 2,
    SdfShape         = 1 << 3,
    RoundCap         = 1 << 4,
    RoundJoin        = 1 << 5,
    DashedLine       = 1 << 6,
    DepthTest        = 1 << 7,
    XRay             = 1 << 8,
    ComputeCulling   = 1 << 9,
    IndirectDraw     = 1 << 10,
    BezierInput      = 1 << 11
}
```

还应区分： - `Supported`：原生支持。 - `Emulated`：通过额外 Pass 或 CPU
处理模拟。 - `Unsupported`：无法提供。 - `RequiresFeature`：需要特定图形
API、Shader Model 或管线设置。

## 9.2 运行时能力检测

建议建立统一 `LinePlatformCapabilities`，在启动时收集：

-   Unity 版本与渲染管线。
-   `SystemInfo.graphicsDeviceType`。
-   `SystemInfo.supportsComputeShaders`。
-   `SystemInfo.supportsInstancing`。
-   `SystemInfo.maxComputeBufferInputs...` 等相关限制（按 Unity 版本 API
    可用性编译）。
-   `SystemInfo.graphicsShaderLevel`。
-   `SystemInfo.supportsAsyncGPUReadback`（仅在确有需要时）。
-   实际 Shader Variant 是否成功编译。
-   Indirect 参数 Buffer 和对应 Draw API 是否可用。

**重要：** Unity 的 SystemInfo 属性并不能完整证明某个具体 Shader
Pass、Indirect Draw
变体或特定资源格式在目标设备上可用。最终应通过平台构建测试和运行时初始化结果确认。

## 9.3 后端解析规则

推荐优先级示例：

**3D Pixel Width** 1. Vertex Shader Expansion + Analytic AA + Procedural
Draw。 2. CPU Mesh Expansion + Analytic AA。 3. CPU Mesh + MSAA/固定
AA。

**2D 高质量圆头线** 1. SDF/解析距离 + Analytic AA。 2. Geometry
Cap/Join + Analytic AA。 3. CPU Tessellation + MSAA/固定 AA。

**超大规模 GPU 线** 1. Compute Culling + Indirect Draw。 2. Vertex
Expansion + 普通 Procedural Draw。 3. CPU Culling + CPU Mesh。

用户手动选择后端时，默认应明确提示不支持的能力。可配置
`Strict`（不允许降级）或 `Fallback`（允许自动降级）模式。

------------------------------------------------------------------------

# 10. 推荐接口设计

以下是结构示意，需按目标 Unity 版本和管线 API 调整：

``` csharp
public enum LineDomain
{
    TwoD,
    ThreeD
}

public enum LineBackendPreset
{
    Sdf,
    Geometry,
    Gpu
}

public interface ILineRenderBackend : IDisposable
{
    LineCapabilities Capabilities { get; }

    void Initialize(LineBackendContext context);

    void Upload(LineBatch batch);

    void Render(LineRenderContext context);
}

public interface ILineBackendFactory
{
    bool IsSupported(LinePlatformCapabilities platform);
    ILineRenderBackend Create(LineBackendContext context);
}
```

`LineBatch`
应包含数据范围、更新版本、数据类别和样式表引用。不要在每帧把所有静态线条重新上传。

## 10.1 运行时切换

切换流程：

1.  保留 Core 层的规范化线条数据。
2.  创建并初始化新 Backend。
3.  上传静态数据和当前动态数据。
4.  验证新 Backend 的资源创建与 Shader Pass。
5.  在安全帧边界切换 Dispatcher。
6.  延迟释放旧 Backend 的 GPU 资源。

如果新 Backend 初始化失败，应保留旧 Backend
继续渲染，并报告明确错误。不要先释放旧资源再尝试新后端。

------------------------------------------------------------------------

# 11. Unity 渲染管线集成

建议 Core 不直接引用 URP/HDRP 专属程序集。通过独立适配程序集隔离。

## 11.1 URP

可使用 `ScriptableRendererFeature` / `ScriptableRenderPass` 将线条 Pass
插入指定阶段。具体 API 随 URP 版本变化，应以项目安装版本的官方 API
为准。

需要配置： - 注入事件（例如不透明物体之后或后处理之前，依需求选择）。 -
是否读取相机深度。 - 是否输出到 Camera Color。 - Scene View、Game
View、Overlay Camera 的过滤规则。 - Render Texture 与 MSAA 兼容策略。

## 11.2 HDRP

使用 HDRP Custom Pass 或对应版本支持的自定义渲染扩展点。不要让 Core
直接依赖 HDRP 的 Custom Pass 类型。

需要验证： - Camera 类型与 Custom Pass 注入点。 - 深度缓冲可读性。 -
XR/多视图路径。 - 动态分辨率。 - HDR 输出和 Alpha 混合。

## 11.3 Built-in Render Pipeline

可通过 Camera CommandBuffer
或适当的绘制回调集成。需要注意相机事件顺序、深度纹理生成时机和多相机重复绘制。

## 11.4 多管线策略

``` text
LineEngine.Core
      |
      +-- LineEngine.URP
      |
      +-- LineEngine.HDRP
      |
      +-- LineEngine.BuiltIn
```

Core 只定义抽象接口和数据结构。每个管线适配器负责： - 注册/移除渲染
Pass。 - 获取相机矩阵、Viewport、目标纹理。 -
提供深度资源（如果可用）。 - 执行绘制命令。 - 管理管线相关资源生命周期。

------------------------------------------------------------------------

# 12. 性能策略

## 12.1 不要按线段数量盲目切换后端

性能取决于： - 线段数量。 - 每条线的屏幕覆盖面积。 - 线宽。 -
Overdraw。 - 动态更新比例。 - 剔除效率。 - Draw Call 数量。 -
目标分辨率与 GPU 架构。

建议提供可配置阈值，并通过 Benchmark
场景实测，不要将固定数量阈值写死为通用规则。

## 12.2 数据分层

-   Static Buffer：只在内容变化时上传。
-   Dynamic Buffer：使用环形缓冲或分段更新。
-   Transient Buffer：按帧重置。
-   Style Buffer：样式独立存储，多个线段共享 Style Index。

## 12.3 剔除

按成本递进：

1.  CPU 视锥/屏幕矩形粗裁剪。
2.  分块（Spatial Chunk）裁剪。
3.  GPU Compute Culling。
4.  对极密集数据做 LOD 或聚合显示。

2D 可使用视口矩形裁剪；3D 使用相机视锥裁剪。对 Pixel Width
线段，裁剪边界应包含线宽扩展余量。

## 12.4 Overdraw 与透明度

-   尽量使用不透明或预乘 Alpha 的明确混合约定。
-   对相同颜色/样式线条分批。
-   避免大量全屏宽 Quad。
-   对重复覆盖的网格线考虑合并或 LOD。
-   不要默认开启深度写入。
-   透明线条排序成本高时，考虑按渲染层/深度模式分批。

## 12.5 何时使用 Compute

Compute 不一定更快。只有当 GPU 剔除、细分或数据处理节省的成本超过额外
Pass、Buffer 读写和同步成本时才有收益。先实现 Vertex Expansion
基线，再用 Profiler 和 GPU 工具确定瓶颈。

------------------------------------------------------------------------

# 13. 兼容性矩阵与降级方案

下表是架构层面的建议，不是对每个 Unity
版本/设备组合的绝对保证。发布前必须按实际 Unity 版本、图形 API
和目标设备建立测试矩阵。

  -----------------------------------------------------------------------------------------------------------------------
  特性          Desktop DX11/12        Vulkan           Metal                  OpenGL ES                后备方案
  ------------- ---------------------- ---------------- ---------------------- ------------------------ -----------------
  Vertex Shader 通常可用               通常可用         通常可用               通常可用，需核对目标     CPU Mesh
  Expansion                                                                    Shader                   

  Geometry      视 API/驱动而定        支持情况需验证   不应作为通用路径       通常不作为可依赖路径     Vertex Expansion
  Shader                                                                                                

  Compute       通常可用               通常可用         通常可用，需核对设备   依设备/API，限制较多     CPU Culling
  Shader                                                                                                

  Indirect Draw 支持与 API/Unity       支持与 API/Unity 需核对具体 Draw API    需谨慎验证               Procedural/普通
                版本有关               版本有关                                                         Draw 或 CPU Mesh

  Fragment      通常可用               通常可用         通常可用               目标 Shader Level 下验证 固定 AA / MSAA
  Derivatives                                                                                           
  (`fwidth`)                                                                                            

  MSAA          支持但受目标纹理影响   同左             同左                   设备与渲染目标限制较多   Analytic AA

  Async GPU     需验证                 需验证           需验证                 不应假设可用             CPU
  Readback                                                                                              侧拾取/延迟读取
  -----------------------------------------------------------------------------------------------------------------------

### 兼容性原则

1.  **默认路径不依赖 Geometry Shader。**
2.  **默认 AA 使用 Analytic AA，MSAA 只作为补充。**
3.  **Compute 和 Indirect 属于可选增强路径。**
4.  **必须保留 CPU Mesh 后备路径。**
5.  **Shader 编译成功不等于运行时资源与绘制路径一定可用。**
6.  **在真实目标设备上测试，不只依赖 Editor。**
7.  **XR、动态分辨率、Render Texture、移动设备需要独立测试。**

------------------------------------------------------------------------

# 14. 推荐初始配置

面向通用编辑器，建议初始默认值：

  项目                默认配置
  ------------------- --------------------------------
  2D Domain           Enabled
  3D Domain           Enabled
  2D Geometry         Vertex Expansion
  2D AA               Analytic AA
  2D Round Cap/Join   解析距离或几何实现，按样式启用
  3D Geometry         Clip-Space Vertex Expansion
  3D AA               Analytic AA
  Compute             Disabled，按平台和规模启用
  Geometry Shader     Disabled，实验性选项
  Indirect Draw       支持且规模达到阈值时启用
  CPU Mesh            Compatibility Fallback
  Depth Write         Off
  Depth Mode          每个 Batch 独立设置

预设建议：

-   **Compatible**：CPU Mesh + Analytic/固定 AA。
-   **Balanced**：Vertex Expansion + Analytic AA。
-   **High Scale**：Compute Culling + Indirect + Vertex Expansion。
-   **2D Vector Quality**：SDF/解析距离 + Analytic AA。
-   **Desktop Experimental**：可选择 Geometry
    Shader，但必须保留回退路径。

------------------------------------------------------------------------

# 15. 测试与验收

## 15.1 视觉测试

-   0.5 px、1 px、1.5 px、2 px、4 px、8 px 线宽。
-   水平、垂直、45 度、极小角度线。
-   Round/Bevel/Miter Join。
-   Butt/Square/Round Cap。
-   虚线、透明度、预乘 Alpha。
-   透视与正交相机。
-   near plane 前后跨越。
-   极远距离和极近距离。
-   高 DPI、动态分辨率、不同 Render Texture 尺寸。
-   深度遮挡、Overlay、XRay。

## 15.2 性能测试

建立可重复的 Benchmark： - 1k、10k、100k、按目标设备能力增加更高规模。 -
静态线条与每帧更新线条分别测试。 - 细线与宽线分别测试。 - 低 Overdraw
与高 Overdraw 场景分别测试。 - CPU 主线程、Render Thread、GPU
时间、Buffer 上传量、Draw Call、显存分别记录。

不要只记录 FPS。需要记录 CPU/GPU frame time 和具体场景配置。

## 15.3 平台测试

至少覆盖： - Windows + DX11。 - Windows + DX12（如果项目支持）。 -
Android + Vulkan。 - Android + OpenGL ES（如果项目支持）。 - iOS +
Metal。 - macOS + Metal。 - 目标 XR 设备（如果需要）。

实际支持列表以项目 Unity 版本、Player
Settings、包版本和设备测试结果为准。

------------------------------------------------------------------------

# 16. 分阶段实施计划

## Phase 1：Core 与基础绘制

-   统一数据模型和 Line API。
-   2D/3D Domain 分离。
-   CPU Mesh 后备路径。
-   基础 Segment / Polyline。
-   固定像素宽度与世界宽度。
-   Analytic AA。

**验收：** 两个 Domain 能独立开关，基础线条视觉正确。

## Phase 2：Vertex Expansion 与样式

-   Vertex Shader Expansion。
-   Cap / Join。
-   Dash。
-   Depth Test / Overlay。
-   Static / Dynamic / Transient 数据管理。

**验收：** 不依赖 Geometry Shader 和 Compute 的主路径可用。

## Phase 3：Backend Resolver 与运行时切换

-   Capability 系统。
-   平台能力检测。
-   Strict / Fallback 模式。
-   运行时切换与资源安全释放。

**验收：** 切换失败不影响当前后端继续工作。

## Phase 4：SDF 与高质量 2D

-   解析距离函数。
-   圆头、圆角、复杂轮廓。
-   SDF/Analytic AA 组合。
-   Overdraw 优化。

**验收：** 2D 高质量模式与基础模式可切换。

## Phase 5：GPU Scale

-   GraphicsBuffer 管理。
-   Procedural Draw。
-   Compute Culling。
-   Indirect Draw。
-   分块与 LOD。

**验收：** 在目标设备上证明 GPU 路径相对基线确实有收益。

## Phase 6：管线与平台扩展

-   URP Adapter。
-   HDRP Adapter。
-   Built-in Adapter（若需要）。
-   移动端、XR、动态分辨率兼容测试。

------------------------------------------------------------------------

# 17. 最终建议

建议把产品层配置做得简单，把内部架构做得可组合。

**用户看到的选择：** - 2D：SDF / Geometry / GPU - 3D：Geometry / GPU -
Quality：Compatible / Balanced / High Quality / High Scale

**内部真正的实现：** - Domain：2D / 3D - Geometry：CPU Mesh / Vertex
Expansion / Compute Expansion / 可选 Geometry Shader - AA：Analytic /
SDF / MSAA 辅助 - Submission：Mesh / Procedural / Indirect -
Visibility：Overlay / Depth Test / XRay - Pipeline：URP / HDRP /
Built-in

最重要的工程决策是：**把 Vertex Shader Expansion 作为跨平台主路径，把
Geometry Shader 作为可选优化，把 Compute + Indirect
作为大规模场景增强，把 CPU Mesh 保留为兼容性后备。**

这样既能实现可切换后端，也不会让整个系统被某一种硬件特性绑死。
