# VividRP 文档索引 (`Documentation~`)

返回主文档：[中文 README](../README.md) | [English README](../README_EN.md)

本目录汇集了 VividRP 的核心架构设计、子系统规范、材质合约、算法验证报告以及工具使用说明。可按以下主题快速定位所需文档。

---

## 推荐阅读路径

1. **初次接触 VividRP**：先阅读 [VividRP Wizard](VividRPWizard.md) 与 [Bindless 插件设置](Bindless.md) 完成环境配置，再通过 [RenderGraph 编辑器](RenderGraphEditor.md) 了解 `.vrdg` 渲染图的搭建方式。
2. **编写自定义 RenderPass**：阅读 [RenderGraph 编辑器](RenderGraphEditor.md)、[RenderGraph 可序列化资源描述符](RenderGraphResourceDescriptors.md) 与 [RenderGraph SubSystem](RenderGraphSubSystem.md)。
3. **深入 GPU Driven 与场景管线**：依次阅读 [PrimitiveScene V1](PrimitiveSceneV1.md) → [保守实例视锥裁剪](GPUDrivenInstanceCulling.md) → [Cluster LOD 生成与选择](GPUDrivenClusterLOD.md) → [保守 Meshlet 裁剪](GPUDrivenMeshletCulling.md)。
4. **材质与着色开发**：先阅读 [Slab & Substrate 材质系统架构与设计理念](Material/SlabMaterialSystemArchitecture.md) 了解双目标 `.slab.shader` 编译器与 Substrate Closure Buffer 设计，再按需查阅 [OpenPBROpaque V1 默认材质合约](Material/OpenPBROpaqueV1.md)、[SimpleSlab V1 冻结合约](Material/SimpleSlabV1.md)、[实体光学玻璃与焦散架构](SolidOpticalGlass.md) 与 [FurSlab DCC 资产制作与 Houdini 烘焙指南](Material/FurDCCAuthoringGuide.md)。
5. **虚拟阴影图（VSM）与光照烘焙**：阅读 [VirtualShadowMap 代码布局](VirtualShadowMapCodeLayout.md)、[VSM Shader 与 Unreal 参考关系](VirtualShadowMapShaderReference.md) 与 [Meshlet APV 烘焙验证](MeshletAPVBaking.md)。

---

## 分类文档目录

### 0. Agent 工作指南与核心约束 (`Guides/`)

| 文档 | 内容概要 |
| --- | --- |
| [../AGENTS.md](../AGENTS.md) | 根目录 Agent 入口：包上下文、全局不可机械化约束、验证命令与渐进加载索引 |
| [Guides/UnitTestScopePolicy.md](Guides/UnitTestScopePolicy.md) | `Tests/Editor/` 高价值测试准入标准、禁用模式及 Unity CLI（`vivid_smoke` 等）替代方案 |
| [Guides/ShaderAuthoringRules.md](Guides/ShaderAuthoringRules.md) | `.hlsl` 规范、标准包路径、`[GenerateHLSL]`/`StructLayout` ABI 约束与 D3D11 8-UAV 例外 |
| [Guides/ReferencePortingContract.md](Guides/ReferencePortingContract.md) | UE5 / 论文参考代码移植 Ground Truth 契约（原样搬运、薄适配层、禁止静默近似、Deviation Log） |
| [Guides/PerformanceAndABProtocol.md](Guides/PerformanceAndABProtocol.md) | 性能对比与交替 A/B 实验预算（4–8 次独立进程运行）及运动视觉回归规范 |

### 1. RenderGraph 与核心框架

| 文档 | 内容概要 |
| --- | --- |
| [RenderGraphEditor.md](RenderGraphEditor.md) | 基于 Graph Toolkit 的 `.vrdg` 图资产编辑、节点类型、Pass 自持资源（`PassOwnedOverrideable`）、临时资源（`[TransientResource]`）、History 导入与运行时执行流程 |
| [RenderGraphSubSystem.md](RenderGraphSubSystem.md) | 基于 `Local Subgraph` 的 `SubSystem` 折叠机制、显式边界资源类型、导入期扁平化展开规则与校验约束 |
| [RenderGraphResourceDescriptors.md](RenderGraphResourceDescriptors.md) | `RenderGraphTextureDesc`、`RenderGraphBufferDesc`、`RenderGraphAccelerationStructureDesc` 可序列化描述符体系，以及零 GPU 开销的 `[PassBypass]` 旁路机制 |
| [AccelerationStructureSupport.md](AccelerationStructureSupport.md) | 光线追踪加速结构（RTAS）在 RenderGraph 中的声明式配置、`RTASBuildPass` 及下游 Shader 绑定示例 |
| [PerObjectBuffer.md](PerObjectBuffer.md) | 不依赖 `MaterialPropertyBlock` 的逐 Renderer SSBO 数据系统、代码布局声明、集中生成 HLSL 接口、内置颜色示例与 CPU 基准测试 |

### 2. 材质与着色合约 (`Material/`)

| 文档 | 内容概要 |
| --- | --- |
| [Material/SlabMaterialSystemArchitecture.md](Material/SlabMaterialSystemArchitecture.md) | Slab（`.slab.shader`）与 Substrate Closure Buffer 材质系统的核心动机、六大设计理念、双目标编译器与模板钩子、ABI v1 字节预算、Tier 0–3 分档与延迟/前向选型边界 |
| [Material/OpenPBROpaqueV1.md](Material/OpenPBROpaqueV1.md) | 下一代默认 PBR（`OpenPBROpaqueV1`）冻结合约：OpenPBR 1.1 原生 11 项输入、能力边界、校验规则、Prepare/Eval/Sample 语义与原生延迟光照闭环 |
| [Material/SimpleSlabV1.md](Material/SimpleSlabV1.md) | 第一代默认实时 BSDF（`SimpleSlabV1`）冻结合约：版本指纹、单层/双层 Slab 输入、Kulla-Conty 能量补偿、LUT 规范与延迟光照集成 |
| [SolidOpticalGlass.md](SolidOpticalGlass.md) | 实体光学玻璃与实时焦散架构：`TransparentBackfacePass` + `ForwardRefractionPass` + `TransmissiveCausticsPass`、双面 Snell 折射、RGB 色散、Beer–Lambert 吸收与 HG 内散射 |
| [Material/FurDCCAuthoringGuide.md](Material/FurDCCAuthoringGuide.md) | `FurSlab` DCC 毛发贴图通道契约（FlowMap / 2D Pattern / 3D Flipbook 图集）、Houdini 22 `hython` 烘焙脚本与 GPUDriven DesktopBCn SVT 绑定指南 |
| [Material/MicrocylinderCloth.md](Material/MicrocylinderCloth.md) | 8D 丝袜的纱线散射、双向切线分布、论文公式与参数假设、延迟光照和验证 |
| [Material/MaterialLookDev.md](Material/MaterialLookDev.md) | 展亭材质与灯光样例、同机位导出、曝光与白平衡、间接光和阴影分项对照 |
| [Material/ToonCharacterAssetSpec.md](Material/ToonCharacterAssetSpec.md) | Route A 卡通角色资产制作与验收规范：5 类材质拆分、面数/缩放/骨骼、UV0–UV7 与 `UV4` 保留契约、顶点色、贴图色彩空间与 `gemini.fbx` 实机诊断案例 |
| [LWGUI.md](LWGUI.md) | 内嵌 LWGUI 版本说明、相对路径图标适配，以及面向 D3D12 Shader Model 6 DXIL 的 DXC 静态性能分析后端 |
| [Hlsl2021.md](Hlsl2021.md) | UberPost 中的 HLSL 2021 语言标准试点（`#pragma hlsl_version 2021`）与独立 DXC 编译矩阵验证 |

### 3. GPU Driven、地形与场景表示

| 文档 | 内容概要 |
| --- | --- |
| [GPUDrivenClusterLOD.md](GPUDrivenClusterLOD.md) | 基于 meshoptimizer v1.1 的 Cluster LOD 构建、边界锁与属性权重、16B 共享组表、保守运行时 LOD 选择、主视图层级遍历与八面体/16-bit 顶点量化 |
| [GPUDrivenInstanceCulling.md](GPUDrivenInstanceCulling.md) | `GPUInstanceCulling.compute` 仿射包围盒（Affine Box）平面支撑测试、严格原生 FP16 算术误差界与 41,024 用例 D3D12 验证 |
| [GPUDrivenMeshletCulling.md](GPUDrivenMeshletCulling.md) | `GPUMeshletCulling.compute` 视锥支撑测试、局部空间法线锥裁剪、Reversed-Z 双阶段 HZB 遮挡剔除与 24,640 用例 D3D12 验证 |
| [PrimitiveSceneV1.md](PrimitiveSceneV1.md) | `PrimitiveScene` V1：带 `SceneToken` 的 Author Handle、稀疏/密集双表维护、每相机 Burst 粗剔除与 8 桶 `VividPrimitiveDrawSet` 生产接入 |
| [PrimitiveScenePrototype.md](PrimitiveScenePrototype.md) | `VividPrimitiveScene` V0 原型：Renderer 粒度稳定身份、逻辑句柄生命周期、DrawSection 连续区间分配与 7 张 GPU 缓冲区增量上传设计 |
| [VividTerrainBaking.md](VividTerrainBaking.md) | `VividTerrain` 转换工作流：Unity Terrain 无损复制、高度图/洞采样、8 层材质与 Control Map VT 绑定、锁边界多级 Meshlet LOD 与 LZ4 压缩存储 |
| [GPUDrivenMainTraversalAB.md](GPUDrivenMainTraversalAB.md) | 实测 A/B 报告：Sponza 移动屋顶路线下扁平遍历 vs. 两阶段层级遍历的几何等价性、时域稳定性与 GPU 计时分析 |
| [GPUDrivenGenerationQualityAB.md](GPUDrivenGenerationQualityAB.md) | 实测 A/B 报告：旧版构建器 vs. 紧凑球界 + 法线/UV 权重构建器在渲染法线、Base Color、UV RMSE 与 GPU 耗时上的对比 |

### 4. 阴影、光照与 APV

| 文档 | 内容概要 |
| --- | --- |
| [MeshletAPVBaking.md](MeshletAPVBaking.md) | 静态 MeshletRenderer 代理几何 APV 烘焙工作流、Meta-pass 投影矩阵修复与独立 URP 对照验证 |
| [SponzaNoonLook.md](SponzaNoonLook.md) | Sponza 正午基准场景构图对齐、自动曝光与 APV / 反射探针调优记录 |
| [VirtualShadowMapCodeLayout.md](VirtualShadowMapCodeLayout.md) | VSM Runtime 子系统与 `Shaders/Core` Public/Private 目录职责、独立 `VSMShadowPass`、布局重映射、当帧请求与常驻状态分离、动态缓存与工作列表补绘顺序 |
| [VirtualShadowMapShaderReference.md](VirtualShadowMapShaderReference.md) | VividRP VSM Shader 与 Unreal Engine 5.7.4 `ReferenceVSM`（37 个文件）的主链路对照、函数级映射表与差异说明 |
| [UnifiedVirtualShadowMapArchitecture.md](UnifiedVirtualShadowMapArchitecture.md) | Directional + Point + Spot 统一 VSM 架构设计：VSMHandle 分段、256B 统一投影 ABI、LightGrid 裁剪标页、透视剔除与 `(VSMId, Mip)` 视图压缩、One-Pass Projection、跨面 SMRT 与分阶段落地路线 |
| [SMRTAdaptiveRays.md](SMRTAdaptiveRays.md) | `VSMShadowResolveAdaptive` 生产自适应射线退出策略：首条射线全亮退出、双射线全暗退出、缺页投票保护与历史失效规则 |
| [SMRTReceiverPreparation.md](SMRTReceiverPreparation.md) | SMRT 接收面法线、投影参数、随机相位与起始纹素坐标在射线循环外的准备与跨层复用 |
| [SMRTCostDiagnostics.md](SMRTCostDiagnostics.md) | `smrt-cost` 诊断工具用法、32 项逐像素源码级工作量计数器、R16_SFloat 重放一致性校验与性能测量注意事项 |
| [LumenReflectionMigration.md](LumenReflectionMigration.md) | UE5 Lumen 高光反射一期移植进度（Software SDF + 原生降噪器）、材质系统重构耦合边界、Deviation Log 及后续 HWRT 演进路线图 |
| [ScreenProbeImplementationAlignment.md](ScreenProbeImplementationAlignment.md) | VividRP Screen Probe Gather GI 与 UE 5.7.4 Lumen 实现对照主文档（权威汇总） |
| [SdfEmissionSidedness.md](SdfEmissionSidedness.md) | Screen Hit / Mesh SDF / Radiosity / 远场材质单面判定规范与验证 |
| [GiEvidenceRetention.md](GiEvidenceRetention.md) | GI 长期实验证据保留、磁盘预算与归档清理规范（本目录其余 70+ 篇 `ScreenProbe*.md` / `Radiosity*.md` / `Cornell*.md` 为按需查阅的 GI 专项实验与否决候选归档记录） |

### 5. 光线追踪、路径追踪与毛发

| 文档 | 内容概要 |
| --- | --- |
| [HairPathTracing.md](HairPathTracing.md) | 基于 RTXCR Chiang 近场 BCSDF 的 `VividRP/Material/Hair` 光追管线、DOTS 12 顶点线段网格契约、`HairDotsGpuStream` 持久 GPU 更新与 DLSS-RR 运动向量引导 |
| [NVAPIShaderExecutionReordering.md](NVAPIShaderExecutionReordering.md) | 参考路径追踪中的 NVIDIA SER 硬件线程重排集成、`g_NvidiaExt` UAV 绑定与 `PluginSource~/NVAPINative~` 源码说明 |
| [RTXTextureFiltering.md](RTXTextureFiltering.md) | 参考路径追踪中的 NVIDIA RTXTF 随机纹理过滤（Linear / Cubic / Gaussian）作用范围与收敛重置规则 |

### 6. 虚拟纹理、天空、流体体积与后处理

| 文档 | 内容概要 |
| --- | --- |
| [VirtualTextureCoreArchitecture.md](VirtualTextureCoreArchitecture.md) | 虚拟纹理核心（VT Core）架构：`VirtualTextureSystem`、Producer 注册、Allocation、Page-Table Space、Stack/Layer、Physical Pool、Feedback 与每帧绑定 |
| [FFTBloom.md](FFTBloom.md) | `BloomPass` 的 `Convolution FFT` 模式：2 的幂频域构造、Wave32/Wave64 与 LDS 兼容路径、频谱核缓存与性能边界 |
| [LocalExposure.md](LocalExposure.md) | 基于双边网格（64×64 tile × 32 亮度切片）的 `LocalExposurePass` 后处理管线顺序、作用范围与 Volume 参数 |
| [SkyAtmosphereAndVolumetricFogUEArchitecture.md](SkyAtmosphereAndVolumetricFogUEArchitecture.md) | 参考 UE 5.7.4 重构 `SkyAtmosphere` / `SkyLight` / `ExponentialHeightFog` / `VolumetricFog` / `LocalFogVolume` 的权威架构、组件契约、单位适配规范与分阶段路线 |
| [FluidSmokeAndHeterogeneousVolumesUEArchitecture.md](FluidSmokeAndHeterogeneousVolumesUEArchitecture.md) | 实时交互烟雾（对标 UE `NiagaraFluids` `Grid3D_Gas`）与 UE 5.7.4 `HeterogeneousVolumes` 渲染管线的权威架构、组件与 GPU ABI 契约、Deviation 规范与分阶段路线 |
| [SkySystemRoadmap.md](SkySystemRoadmap.md) | （历史）旧版基于 HDRP 参考的天空系统路线图与阶段记录 |
| [PhysicallyBasedSkyHdrpGapInventory.md](PhysicallyBasedSkyHdrpGapInventory.md) | （历史）旧版 Physically Based Sky 相对 HDRP 17.5 的兼容层与差距清单 |

### 7. 环境配置、调试工具与升级记录

| 文档 | 内容概要 |
| --- | --- |
| [VividRPWizard.md](VividRPWizard.md) | **Window > Rendering > VividRP Wizard** 向导：Windows Standalone Direct3D 12 首选 API 与 Build Profile DXC 配置 |
| [Bindless.md](Bindless.md) | `UnityBindless.dll` 早加载机制说明（`UUM-134389`）、`BindlessNative~` 载荷与 `Setup-Bindless.ps1` 安装流程 |
| [StartupMemoryIsolation.md](StartupMemoryIsolation.md) | 启动内存隔离诊断模式（`VIVIDRP_STARTUP_SRP=minimal`）与外部目录链接安全防护 |
| [AgenticPixM3Acceptance.md](AgenticPixM3Acceptance.md) | Agentic PIX M3 端到端捕获、多队列校验、DOS 8.3 路径修复、异步 CommandBuffer 标志恢复与验收边界记录 |
| [../Editor/AgenticDebugger/README.md](../Editor/AgenticDebugger/README.md) | AgenticDebugger（Frame Debugger / [PIX](../Editor/AgenticDebugger/PIX.md) / [GC Profiler](../Editor/AgenticDebugger/GCProfiler.md)）CLI 与 C# 自动化诊断接口说明 |
| [../SourceGenerators~/README.md](../SourceGenerators~/README.md) | `VividRP.RenderPassNodeGenerator` Roslyn 增量生成器测试与构建部署说明 |
