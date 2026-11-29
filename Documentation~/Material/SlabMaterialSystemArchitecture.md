# VividRP Slab & Substrate 材质系统设计理念、动机与架构规范

返回索引：[Documentation~ 索引](../README.md) · 相关文档：[SimpleSlab V1 合约](SimpleSlabV1.md) · [OpenPBROpaque V1 合约](OpenPBROpaqueV1.md) · [实体光学玻璃架构](../SolidOpticalGlass.md) · [FurSlab DCC 指南](FurDCCAuthoringGuide.md)

本文档系统阐述 VividRP 当前 **Slab（`.slab.shader`）与 Substrate Closure Buffer 材质架构**的设计动机、核心理念、端到端编译与运行时管线、ABI 字节预算规范，以及延迟 Substrate 与前向光学材质的职责边界。

---

## 1. 设计动机：为什么要构建 Slab & Substrate 体系？

在向现代 GPU Driven + 物理多材质管线演进的过程中，传统 Unity SRP 延迟材质架构暴露出五个结构性矛盾：

1. **固定 GBuffer 与高阶物理材质表达力的矛盾**
   传统延迟渲染依赖固定数量的 MRT 通道。一旦需要支持双法线清漆（ClearCoat Dual Normal）、各向异性切线（Anisotropy）、织物绒毛（Fuzz/Sheen）、逐像素可调 Mean Free Path 的 Burley 次表面散射（Inline MFP SSS）、Marschner/Medulla 动物短毛以及角膜/虹膜双法线眼球，要么被迫放弃物理精度，要么不断膨胀全屏 Fat GBuffer，让场景中占比 80% 以上的普通不透明像素承担无谓的显存带宽。
2. **Raster 管线与 GPU Driven（Visibility Buffer）的双源维护分裂**
   在 Visibility Buffer 架构下，若要求材质开发者分别维护光栅 `.shader` 与 GPU Driven Compute Resolve 逻辑，两套路径极易出现参数、法线解码、SVT 采样或 WPO 偏移的语义漂移；而如果将所有材质塞进单个巨型 Compute Uber-Shader 的 `switch(materialId)` 分支中，则会导致严重的 VGPR 膨胀、Occupancy 下滑以及全量重编译灾难。
3. **多 Pass 样板代码的维护成本与回归风险**
   现代管线中一个生产级不透明材质需要协同支持 `VividPreDepth`、`ShadowCaster`（含 VSM 保守包围盒标记）、`VividGBuffer`、`VividGBufferGPUDrivenDecal`、`MotionVectors`、`Meta`（APV 烘焙）、`IndirectDXR` / `ReferencedPathtracingDXR` / `RaytracingGBufferDXR`、`VividVisibilityRaster` 与 `VividVisibilityShadowCaster` 等 7–10 个 Pass。手写复制这些 Pass 极易遗漏运动向量、VSM 阴影或 Surface Cache 契约。
4. **纯连线图（MaterialGraph-only）与专业 Shader 开发的工程鸿沟**
   对于 Hybrid Shell 视线空间光线步进、双程 Beer–Lambert 丹尼尔丝袜、角膜 Snell 折射视差等算法型材质，纯节点图表达冗长且难以精确控制寄存器与抗锯齿导数；反之，若引入非标准 DSL 或裸宏占位符，又会破坏 Rider / Visual Studio / VS Code 的 ShaderLab 与 HLSL 静态分析、语法高亮与跳转体验。
5. **延迟着色与前向半透明的边界需要显式治理**
   并非所有“看起来半透明”的材质都适合同一种渲染路径：紧贴皮肤的薄丝袜与悬空飘逸的多层欧根纱、实体折射玻璃在深度排序、次表面扩散与背景折射上有本质差异。缺乏清晰边界会导致要么牺牲画面正确性，要么造成过度工程化。

---

## 2. 六大核心设计理念

### 2.1 单一源码、双目标 AOT 编译（Single Source → Dual-Target）

VividRP 引入复合扩展名 `.slab.shader` 与专用 `ScriptedImporter`（`VividSlabShaderImporter` + `VividSlabShaderAssembler`）。一份 `.slab.shader` 源码在导入期自动产出三个受管资产，实现 **Raster 与 GPU Driven 100% 同源着色**：

| 导入产物 | 资产角色 | 核心职责 |
| --- | --- | --- |
| `Shader`（`MainAsset`） | 光栅多 Pass 着色器 | 展开 `@vivid-base` 模板中的全部 Raster / Shadow / Motion / Meta / DXR / Programmable VisibilityRaster Pass |
| `ComputeShader`（`GPUDrivenResolveCompute`） | **零 `switch` 独立 Resolve 着色器** | 仅包含当前材质自身的反射参数读取、SVT/Bindless 纹理采样与 Surface 评估，由 GPU Driven 按活跃材质 Bin 位图按需 Dispatch，杜绝巨型 Uber-Shader 的 VGPR 污染与空桶开销 |
| `VividSlabProgramDescriptor`（`SlabProgramDescriptor`） | 运行时元数据与布局契约 | 记录反射生成的参数步长（`ParameterStrideInWords`）、纹理槽位（`ResourceSlots`）、预估 Substrate 字节预算、WPO 包围球膨胀属性与壳层数量（`ShellLayerCount` / `ShadowShellLayerCount`） |

### 2.2 模板继承与四个正交扩展钩子

材质作者不再重复编写管线级 Pass 骨架，只需通过 `// @vivid-base "..."` 继承标准模板：

- **`StandardLit.slab.template`**（10 Pass）：面向默认通用材质，完整覆写 PreDepth、ShadowCaster、GBuffer、GPUDrivenDecal、Meta（APV）、MotionVectors、3 个 DXR Pass 与 VisibilityRaster。
- **`SubstrateOpaque.slab.template`**（7 Pass）：面向高阶 Substrate 与程序化几何材质（如 `SkinSlab`、`FabricSlab`、`StockingSlab`、`FurSlab`、`ClearCoatDualNormal`），完整支持 PreDepth、ShadowCaster、GBuffer、GPUDrivenDecal、MotionVectors、VisibilityRaster 与 `VividVisibilityShadowCaster`。

在此基础上，作者只需按需填充 **4 个正交钩子**，编译器会自动将其同步注入所有受影响的 Raster、Shadow、MotionVector 与 GPU Driven Compute 路径：

- `@vivid-vertex-begin/end`：顶点偏移（WPO）与壳层挤出，自动同步至深度、阴影、运动向量与 GPU Driven 包围球膨胀（`@vivid-wpo-padding`）。
- `@vivid-coverage-begin/end`：AlphaTest、视差裁剪与 Hybrid Shell 层内光线步进；未定义时模板保留硬件 `[earlydepthstencil]`，定义自定义 Coverage 时自动切换安全深度测试策略。
- `@vivid-surface-begin/end`：产出标准 `VividOpenPBRV2Inputs`、`VividSlabMultiClosureOutput` 或专用 Closure（如 Hair）。
- `@vivid-instancing-begin/end`：声明逐实例数据（如 `VividFurShellRenderer` 壳层参数）。

### 2.3 IDE-Valid ShaderLab 语法契约（Zero Broken Tooling）

早期的文本替换模板容易在裸文件状态下触发 IDE 报错。当前 `.slab.shader` 全面采用 **IDE-valid ShaderLab 语法**：

- 所有编译器扩展指令均以标准单行注释形式存在（`// @vivid-base`、`// @vivid-graph-properties`、`// @vivid-use-base-subshader`、`// @vivid-cbuffer-begin/end` 等）。
- 源码本身具备合法的 `Shader "..." { Properties { ... } SubShader { // @vivid-use-base-subshader HLSLINCLUDE ... ENDHLSL } }` 结构，并在 `HLSLINCLUDE` 顶部引入 [VividSlabIdeContract.hlsl](../../Shaders/Core/Public/VividSlabIdeContract.hlsl)。
- 当 IDE 直接打开 `.slab.shader` 时，因未定义目标编译宏，`VividSlabIdeContract.hlsl` 自动提供完整的类型定义与 `VIVID_SLAB_PARAM` / `VIVID_SLAB_SAMPLE_TEX2D` 宏展开，恢复 Rider / Visual Studio / VS Code 的语法检查、自动补全与符号跳转；而在 Unity 导入汇编期，`VividSlabShaderAssembler` 将整个占位 `SubShader` 替换为目标模板与各后端专属反射访问器。

### 2.4 双层存储解耦：Surface Summary + 按特性付费的 Substrate Closure Buffer

VividRP 没有强迫所有下游渲染 Pass 去解析复杂的可变长 Closure 数据，而是采用**职责分离的双层 GBuffer 存储架构**：

1. **轻量级 TopLayer Surface Summary（MRT RT0–RT4）**（见 [SurfaceSummaryGBuffer.hlsl](../../Shaders/Core/Public/SurfaceSummaryGBuffer.hlsl)）
   - `RT0 (R8G8B8A8_UNORM sRGB)`：近似 Diffuse Albedo + 8-bit `DeferredExportHeader`（含 Decal / SSR 标志）。
   - `RT1 (A2B10G10R10_UNORM)`：八面体法线 + 感知粗糙度 + 2-bit ABI Tag。
   - `RT2 (R8G8B8A8_UNORM)`：Sqrt 编码 Specular F0 + AO。
   - `RT3 (B10G11R11_UFLOAT)`：Emissive。
   - `RT4`：Diffuse Irradiance / 辅助缓冲。
   - **设计价值**：Lumen Diffuse GI（Screen Probe Gather）、Lumen Specular Reflections、SSR、XeGTAO/CACAO 与 DBuffer Decal 只需消费这份稳定的摘要契约，完全与具体 Closure 拓扑解耦。
2. **权威物理载荷：Substrate Closure Buffer（`RWTexture2DArray<uint>`, `R32_UInt`）**（见 [VividSubstrateBuffer.hlsl](../../Shaders/Core/Public/VividSubstrateBuffer.hlsl) 与 [VividSubstrateContract.cs](../../Runtime/SubSystem/GPUDriven/Material/VividSubstrateContract.cs)）
   - 每像素按需分配 `uint`（4 B）Slice，默认帧预算为 **16 Slices = `64 B/px`**（最高支持 **24 Slices = `96 B/px`**）。
   - **Pay-for-What-You-Use**：普通 OpenPBR 不透明像素仅写 `6 Slices = 24 B/px`；Coat / Fuzz / Anisotropy / Subsurface 仅在对应特性权重非零时按规范顺序追加扩展 Slice，空闲 Slice 不产生额外读写开销。
   - **单一光照真理源**：`DeferredLightingPass` 直接读取 Closure Buffer 进行权威物理着色，彻底避免从压缩摘要反推物理参数的精度损失。

### 2.5 Wave 级 Tile 分类与物理分档（Tier 0–3）

为了避免复杂材质（如 Multi-Closure、Hair、Eye）拖累简单不透明像素的着色寄存器压力，`DeferredLightingPass` 在光照前通过 8×8 Tile 的 `WaveActiveBitOr`（[TileClassification.hlsl](../../Shaders/Core/Public/TileClassification.hlsl)）对屏幕进行分档，仅对命中的 Tile 发起对应的 Indirect Dispatch（[VividDeferredLighting.hlsl](../../Shaders/Core/Public/VividDeferredLighting.hlsl)）：

| 分档 | 覆盖材质类型 | 目的与收益 |
| --- | --- | --- |
| **Tier 0** | 仅 `FastSlab` | 最小 VGPR 占用，保底高吞吐 |
| **Tier 1** | `FastSlab` + `SingleSimple` OpenPBR（`24 B/px`） | 覆盖绝大多数标准 PBR 表面，不加载任何 Coat/Fuzz/Aniso/SSS 分支 |
| **Tier 2** | Tier 1 + `SingleComplex`（Coat / Fuzz / Aniso / Inline SSS）+ `DualSlab` | 服务皮肤、丝绸、丝袜、双法线清漆碳纤维等复杂单层材质 |
| **Tier 3** | 全能力 Catch-All（Multi-Closure 2–4 层、`Hair` 6-Slice、`Eye` 9-Slice、Error 诊断） | 隔离最重分支，确保复杂生物组织与混合图层仅在局部 Tile 付出成本 |

### 2.6 OpenPBR 1.1 物理基准 + 显式延迟/前向分界

- **物理基准统一**：`StandardLitSlab` 将 OpenPBR 1.1 作为管线默认着色基准，保留 O(1) 方向反照率 LUT 与能量守恒约束；旧版 `StandardLit` / `StandardLayeredLit` / `SimpleLit` / `SimpleForward` / `VirtualTextureDemo` 已归档至 `Shaders/Material/Archived/`（保留 `.meta` GUID 保证旧工程不丢失引用），并提供一键无损迁移 UI。
- **延迟 Substrate vs. 前向折射的清晰分界**：
  - **延迟 Substrate 优先**：凡能以“单表面或解析双层（如贴身丝袜 over 皮肤）”表达的材质，优先进入 Substrate 延迟管线，直接获得完整的 Clustered Lights、VSM、Lumen GI/Reflections、屏幕空间 Burley SSS 与零深度排序伪影。
  - **前向光学管线专精**：凡涉及真实实体折射/色散/焦散（`OpticalGlass`）或脱离底层几何、需要透视背景并保留前后双层折痕的独立薄纱（`SheerFabric`），明确归属前向折射管线，通过 `ForwardRefractionPass` 的**逐物体背面优先双 Pass（`VividRefractionBack` → `VividRefraction`）** + `_OpaqueColorPyramid` 解决自遮挡与透射散射问题。

---

## 3. 端到端系统架构

```mermaid
flowchart TD
    subgraph Authoring["1. 材质作者层（Single Source）"]
        SlabSrc[".slab.shader（IDE-Valid ShaderLab）\n@vivid-base / @vivid-cbuffer / @vivid-textures\n@vivid-vertex / @vivid-coverage / @vivid-surface"]
        Template[".slab.template\nStandardLit (10 Pass) / SubstrateOpaque (7 Pass)"]
        Graph[".vmatg（可选 MaterialGraph 混合编排）"]
        IdeHdr["VividSlabIdeContract.hlsl\n（IDE 静态检查与补全）"]
    end

    subgraph Compile["2. 导入期双目标编译器（VividSlabShaderImporter）"]
        Assembler["VividSlabShaderAssembler\n指令解析 · 参数/纹理反射 · 字节预算推导"]
        RasterOut["MainAsset: 多 Pass Raster Shader"]
        ComputeOut["SubAsset: 零 switch GPUDriven Resolve ComputeShader"]
        DescOut["SubAsset: VividSlabProgramDescriptor"]
    end

    subgraph RuntimeGeo["3. 几何与表面评估（Raster / GPUDriven 同源）"]
        RasterPath["Raster GBufferPass\nMRT RT0-4 + Closure UAV (u5 / u8)"]
        VisPath["GPUDriven VisibilityBufferPass\nActive Material Bin 位图 → 独立 Compute Resolve"]
    end

    subgraph Storage["4. 双层延迟存储契约"]
        Summary["TopLayer Surface Summary\nRT0–RT4（Lumen GI / SSR / AO / Decal 通用输入）"]
        ClosureBuf["Substrate Closure Buffer\nRWTexture2DArray<uint> (64 B/px 默认, 上限 96 B/px)"]
    end

    subgraph Shading["5. 分档延迟光照与前向光学合成"]
        TileCls["8×8 Wave Tile Classification\nTier 0 / Tier 1 / Tier 2 / Tier 3"]
        Deferred["DeferredLightingPass\nOpenPBR V2 / Multi-Closure / Hair / Eye + Burley SSS"]
        Forward["Forward Optical & Sheer Path\nTransparentBackface → ForwardRefraction (Back→Front)\nOpaqueColorPyramid · TransmissiveCaustics"]
    end

    SlabSrc --> Assembler
    Template --> Assembler
    Graph -.可选.-> Assembler
    IdeHdr -.仅 IDE 解析.-> SlabSrc

    Assembler --> RasterOut
    Assembler --> ComputeOut
    Assembler --> DescOut

    RasterOut --> RasterPath
    ComputeOut --> VisPath
    DescOut --> VisPath

    RasterPath --> Summary
    RasterPath --> ClosureBuf
    VisPath --> Summary
    VisPath --> ClosureBuf

    Summary --> TileCls
    ClosureBuf --> TileCls
    TileCls --> Deferred
    Summary --> Forward
    Deferred --> Forward
```

---

## 4. Substrate Closure Buffer ABI v1 与字节预算

权威定义同步维护于 [VividSubstrateBuffer.hlsl](../../Shaders/Core/Public/VividSubstrateBuffer.hlsl) 与 [VividSubstrateContract.cs](../../Runtime/SubSystem/GPUDriven/Material/VividSubstrateContract.cs)（`VIVID_SUBSTRATE_ABI_VERSION = 1`）。

### 4.1 Slice 0 Pixel Header（32-bit 布局）

| 位域 | 位宽 | 字段 | 语义 |
| --- | ---: | --- | --- |
| `[3:0]` | 4 | `mode` | `0=Empty`、`1=SingleSimple`、`2=SingleComplex`、`3=MultiClosure`、`4=Hair`、`5=Eye`、`15=Error` |
| `[6:4]` | 3 | `closureCount` | Closure 数量（`0..4`） |
| `[10:7]` | 4 | `topologyOp` | `0=None`、`1=HorizontalMix`、`2=VerticalLayer`、`3=GeneralTree` |
| `[18:11]` | 8 | `featureMask` | `OpenPBROpaque` / `Coat` / `Fuzz` / `Anisotropy` / `Subsurface` / `Transmission` / `MultiClosure` / `DualNormal` |
| `[24:19]` | 6 | `payloadUintCount` | Header 之后的实际载荷 `uint` 数 |
| `[27:25]` | 3 | `flags` | `ReceiveDecals` / `HasEmission` / `ThinWalled` |
| `[31:28]` | 4 | `abiVersion` | 固定 `1` |

### 4.2 载荷 Slice 组成与内置材质实际预算

单 Closure 扩展按固定规范位序紧致追加：**`Coat`（2 或 3 uint）→ `Fuzz`（2 uint）→ `Anisotropy`（2 uint）→ `Subsurface`（2 uint，log2 MFP `[0.1 mm, 50 mm]`）**。即使单 Closure 全部扩展同时开启，总计也仅为 `1 + 5 + 3 + 2 + 2 + 2 = 15 Slices = 60 B/px ≤ 64 B/px` 默认预算。

| 材质 / Closure 模式 | Pixel Mode | Slice 构成（每 Slice = 4 B） | 总预算 | 目标光照分档 |
| --- | --- | --- | ---: | --- |
| `StandardLitSlab`（基础不透明） | `SingleSimple` | 1 Header + 5 Core | **24 B/px** (6 Slices) | Tier 1 |
| `FurSlab`（Marschner + Medulla） | `Hair` | 1 Header + 5 Hair Core | **24 B/px** (6 Slices) | Tier 3 |
| `SubstrateEye`（原生眼球） | `Eye` | 1 Header + 6 Eye Core + 2 Inline SSS | **36 B/px** (9 Slices) | Tier 3 |
| `ClearCoatDualNormal`（双法线碳纤维） | `SingleComplex` | 1 Header + 5 Core + 3 CoatDualNormal + 2 Aniso | **44 B/px** (11 Slices) | Tier 2 |
| `FabricSlab`（Silk / Shot Silk） | `SingleComplex` | 1 Header + 5 Core + 2 Fuzz + 2 Aniso | **40 B/px** (10 Slices) | Tier 2 |
| `SkinSlab`（Burley SSS 皮肤） | `SingleComplex` | 1 Header + 5 Core + 2 Coat + 2 Fuzz + 2 SSS | **48 B/px** (12 Slices) | Tier 2 |
| `StockingSlab`（延迟丝袜 + 皮肤 SSS） | `SingleComplex` | 1 Header + 5 Core + 2 Fuzz + 2 Aniso + 2 SSS | **48 B/px** (12 Slices) | Tier 2 |
| `MultiClosure`（2–4 层混合/垂直层叠） | `MultiClosure` | 1 Header + (1–3 Operator Words) + 2–4 Closures | **≤ 64 / 96 B/px** | Tier 3 |

> [!NOTE]
> **D3D12 UAV 槽位约定**：在光栅 `GBufferPass` 中，MRT `SV_Target0..4` 占用槽位 `0..4`，Closure Buffer 默认绑定至 `u5`（`RasterClosureBufferUavSlot = 5`）；当同 Pass 与 Virtual Texture Feedback UAV（`u5..u7`）共存时，自动切换至 `u8`（`RasterClosureBufferVtCoexistUavSlot = 8`）。GPU Driven Compute Resolve 在单次 Dispatch 中统一写入 RT0–RT4 与 Closure Buffer UAV，无 MRT/UAV 冲突。

---

## 5. `.slab.shader` 指令集与最小编写范式

### 5.1 常用编译器指令与双目标访问宏

| 指令 / 宏 | 作用域 | 说明 |
| --- | --- | --- |
| `// @vivid-base "<templatePath>"` | 文件顶部 | 指定继承的 `.slab.template`（`StandardLit` 或 `SubstrateOpaque`） |
| `// @vivid-graph "<vmatgPath>"` | 文件顶部（可选） | 关联 MaterialGraph，将其属性与评估函数与手写钩子组合 |
| `// @vivid-graph-properties` | `Properties` 块内 | 展开关联 `.vmatg` 的图属性 |
| `// @vivid-use-base-subshader` | `SubShader` 块首 | 标记 IDE 占位 `SubShader`：导入期整块替换为模板 `SubShader` |
| `// @vivid-cbuffer-begin/end` | `HLSLINCLUDE` 内 | 声明材质标量/向量参数，自动反射进 `CBUFFER_START(UnityPerMaterial)` 与 GPU Driven 参数缓冲 |
| `// @vivid-textures-begin/end` | `HLSLINCLUDE` 内 | 声明 `TEXTURE2D` / `SAMPLER`，自动反射进 Raster 绑定与 GPU Driven Resource/SVT 槽位 |
| `// @vivid-instancing-begin/end` | `HLSLINCLUDE` 内 | 声明逐实例常量（如壳层高度、实例级覆盖参数） |
| `// @vivid-vertex-begin/end` | `HLSLINCLUDE` 内 | 自定义 `VividSlabEvaluateVertex(inout VividSlabVertexContext ctx)` WPO 钩子 |
| `// @vivid-coverage-begin/end` | `HLSLINCLUDE` 内 | 自定义 `VividSlabEvaluateCoverage(VividSlabEvalContext ctx)` AlphaTest / Raymarch 钩子 |
| `// @vivid-surface-begin/end` | `HLSLINCLUDE` 内 | 自定义 `VividSlabEvaluateSurface(VividSlabEvalContext ctx, out VividOpenPBRV2Inputs o, out float ao)` |
| `// @vivid-wpo-padding <val\|props>` | 文件顶部（可选） | 声明 GPU Driven 保守包围球膨胀半径（静态常量或材质属性名） |
| `// @vivid-shell-layers N` / `// @vivid-shadow-shell-layers M` | 文件顶部（可选） | 声明 GPU Driven 动态壳层放大倍数与阴影稀疏壳层数 |
| `VIVID_SLAB_PARAM(ctx, _Prop)` | 钩子内 | 双目标参数读取：Raster 展开为 `_Prop`，GPU Driven 展开为 `parameterAddress` 偏移读取 |
| `VIVID_SLAB_SAMPLE_TEX2D(ctx, _Tex, uv)` / `_GRAD` | 钩子内 | 双目标纹理采样：Raster 走标准 `SAMPLE_TEXTURE2D`，GPU Driven 走 Bindless / SVT 梯度采样 |

### 5.2 最小 IDE-Valid `.slab.shader` 示例

```hlsl
// @vivid-base "Packages/com.vivid.render-pipelines/Shaders/Material/Templates/SubstrateOpaque.slab.template"

Shader "VividRP/Material/Example/CustomAnisoSlab"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.8, 0.8, 0.8, 1)
        _Roughness ("Roughness", Range(0, 1)) = 0.25
        _Anisotropy ("Anisotropy", Range(0, 1)) = 0.65
        _BaseMap ("Base Map", 2D) = "white" {}
    }

    SubShader
    {
        // @vivid-use-base-subshader
        HLSLINCLUDE
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSlabIdeContract.hlsl"

        // @vivid-cbuffer-begin
        float4 _BaseColor;
        float _Roughness;
        float _Anisotropy;
        // @vivid-cbuffer-end

        // @vivid-textures-begin
        TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);
        // @vivid-textures-end

        // @vivid-surface-begin
        void VividSlabEvaluateSurface(VividSlabEvalContext ctx, out VividOpenPBRV2Inputs o, out float ao)
        {
            o = VividCreateDefaultOpenPBRV2Inputs();
            float4 albedo = VIVID_SLAB_SAMPLE_TEX2D(ctx, _BaseMap, ctx.uv0) * VIVID_SLAB_PARAM(ctx, _BaseColor);
            o.core.baseColor = albedo.rgb;
            o.core.specularRoughness = VIVID_SLAB_PARAM(ctx, _Roughness);
            o.core.normalWS = ctx.geometryNormalWS;
            o.specularAnisotropy = VIVID_SLAB_PARAM(ctx, _Anisotropy);
            o.tangentWS = ctx.geometryTangentWS.xyz;
            o.tangentHandedness = ctx.geometryTangentWS.w;
            ao = 1.0f;
        }
        // @vivid-surface-end
        ENDHLSL
    }
}
```

---

## 6. 演进脉络与材质选型指南

### 6.1 架构演进脉络

1. **Legacy 阶段**（已归档至 `Shaders/Material/Archived/`）：固定 GBuffer 的 `StandardLit` / `StandardLayeredLit` / `SimpleLit` / `SimpleForward`。
2. **契约冻结阶段**：先以 [SimpleSlabV1](SimpleSlabV1.md) 确立能量守恒 LUT 与双层摘要验证，再以 [OpenPBROpaqueV1](OpenPBROpaqueV1.md) 冻结 OpenPBR 1.1 原生输入与 Vendor BSDF 语义。
3. **Substrate & `.slab.shader` 统一阶段**：建立 `VividSubstrateBuffer` ABI v1（Tier 0–3）与双目标 `.slab.shader` 编译器，使 `StandardLitSlab` 成为管线默认材质，并升级 IDE-valid 语法。
4. **专项物理材质矩阵阶段**：围绕同一套 Substrate 基础设施扩展出皮肤（`SkinSlab`）、原生眼球（`SubstrateEye`）、Hybrid Shell 短毛（`FurSlab`）、真丝/闪光丝（`FabricSlab`）、延迟贴身丝袜（`StockingSlab`），并以前向双 Pass 折射管线补齐实体玻璃（`OpticalGlass`）与独立薄纱（`SheerFabric`）。

### 6.2 何时选择哪种材质路径？

| 需求场景 | 推荐着色器 / 路径 | 原因 |
| --- | --- | --- |
| 通用金属 / 塑料 / 建筑 / 道具 | `VividRP/Material/StandardLitSlab`（`.slab.shader`） | 管线默认、最低字节预算（`24 B/px`）、完整支持 GPU Driven / Surface Cache / DXR / APV |
| 人体皮肤 / 蜡质 / 玉石等次表面散射 | `VividRP/Material/Skin/SkinSlab`（`.slab.shader`） | 2-uint 内联 MFP Burley SSS（`48 B/px`），无需全屏 SSS Profile ID 表限制 |
| 高精度角色眼球 | `VividRP/Material/Eye/SubstrateEye`（9-Slice Native Eye） | 专用 `36 B/px` Closure 原生打包角膜/虹膜双法线、解析焦散与巩膜 SSS |
| 真丝 / 缎面 / 双色闪光丝 / 棉毛织物 | `VividRP/Material/FabricSlab`（`.slab.shader`） | 各向异性 GGX + 着色介电高光 + Disney LTC Fuzz，走延迟单层高性价比路径 |
| 紧贴皮肤的半透明丝袜 / 蕾丝袜 | `VividRP/Material/Fabric/StockingSlab`（`.slab.shader`） | 单网格延迟解析双程 Beer–Lambert 透肤 + 底层皮肤 Burley SSS，无透明排序问题 |
| 动物短毛 / 绒毛 / 地毯 | `VividRP/Material/FurSlab`（Hybrid Shells + 6-Slice Hair） | 4–8 壳层光线步进保留 Early-Z，Marschner/Medulla 24 B/px 优于通用 Tier 2 |
| 实体折射玻璃 / 宝石 / 液体与焦散 | `VividRP/Material/Glass/OpticalGlass`（Forward Refraction） | 需要双面 Snell 折射、TIR、RGB 色散与实时焦散（见 [SolidOpticalGlass.md](../SolidOpticalGlass.md)） |
| 独立悬空飘逸的欧根纱 / 雪纺 / 婚纱头纱 | `VividRP/Material/Fabric/SheerFabric`（Forward Two-Pass） | 需要透视任意背景物体、前后两层自身折痕叠加（`VividRefractionBack` → `VividRefraction`）与背光透射 |
