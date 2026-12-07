# 实时交互烟雾与 Heterogeneous Volumes（UE 5.7.4 架构与参考契约）

返回索引：[Documentation~ 索引](README.md) · 相关契约：[Reference Code Porting Contract](Guides/ReferencePortingContract.md) · [Shader & GPU ABI Rules](Guides/ShaderAuthoringRules.md) · 联动架构：[SkyAtmosphere 与 VolumetricFog（UE 5.7.4）](SkyAtmosphereAndVolumetricFogUEArchitecture.md)

审计与定稿日期：2026-12-06。本文为 VividRP 引入实时交互流体烟雾（`VividFluidSmoke`）与基于 **Unreal Engine 5.7.4** 的 `HeterogeneousVolumes` 体积渲染管线的权威架构规范与移植基线（Phase 0 交付物）。

---

## 1. 核心架构决议（ADR）

1. **首期聚焦实时交互烟雾，世界风场延期并预留单一替换钩子**
   - 首期优先打通 **实时交互 3D 烟雾模拟 + 静态/动态障碍物交互 + 高质量体积光照与自阴影渲染** 闭环（如烟雾弹、火把烟羽、角色穿过烟雾产生卷吸涡流）。
   - 独立的世界级风场系统（`VividWindSystem`）延期实施；求解器内通过单一 HLSL 入口 `VividSampleSmokeAmbientWindWS()` 采样常量环境风与低频微扰，未来接入全局风场 Clipmap 时仅替换该函数体，模拟核心零重构。
2. **渲染侧严格对齐 UE 5.7.4 `HeterogeneousVolumes`，模拟侧对标 UE `NiagaraFluids` `Grid3D_Gas`**
   - 审计本机 UE 5.7.4 源码可知：`HeterogeneousVolumes` 提供完整的纯 HLSL + C++ 源码，遵循 [ReferencePortingContract.md](Guides/ReferencePortingContract.md) 做 Ground-Truth 移植；而 `NiagaraFluids` 的 `Grid3D_Gas` 求解阶段以 Niagara `.uasset` 节点图封装（`Shaders/NiagaraFluids.ush` 仅含 61 行 Raymarch 宏），因此模拟侧按 UE `Grid3D_Gas` 的完整 Simulation Stage 拓扑与物理语义以纯 HLSL Compute 实现。
   - **不引入外部 Native 流体 SDK 运行时**（避免与 Unity D3D12 RenderGraph 产生 Barrier 与资源生命周期冲突）；运行时 100% 为零分配 C# + Compute Shader。
3. **世界步进与相机渲染解耦（彻底杜绝多相机重复推进）**
   - Editor 下 GameView、SceneView 与探针可能在同一帧触发多次渲染。`FluidSmokeSimPass` 按 `Time.frameCount` 门控与固定时间步累加器执行，**每世界帧最多步进一次**；`HeterogeneousVolumePass` 保持 Per-Camera 执行。
4. **速度/压力与密度/温度分离分辨率（吸收 NVIDIA Flow 关键优化）**
   - 允许 `Velocity / Pressure / SolidSdfVel` 以密度网格的 `1/2` 分辨率求解（默认开启，可切换 `1:1` 全分辨率），将压力泊松求解开销降低约 8 倍，同时保持密度场与边缘的视觉锐度。
5. **面向未来稀疏体积（SVT / NanoVDB / Flow 稀疏块）的采样接口抽象**
   - `HeterogeneousVolume` 渲染器保留 UE 的 `FVolumeSampleContext` 与 `SampleExtinction / SampleAlbedo / SampleEmission` 接口边界；一期直采实时流体 `DensityTemp` 3D 纹理，后续接入离线 VDB/SVT Brick Pool 或 Flow 稀疏块时无需重写光照缓存与合成管线。

---

## 2. UE 5.7.4 参考基线清单

本机参考引擎版本：`E:/UnrealEngine/Engine/Build/Build.version` → **`5.7.4`**。

| 分组 | UE 5.7.4 相对路径（`E:/UnrealEngine/Engine/`） | 行数 | SHA256 前 16 位 | VividRP 对应目标 |
| --- | --- | ---: | --- | --- |
| HV 公共调度头 | `Source/Runtime/Renderer/Private/HeterogeneousVolumes/HeterogeneousVolumes.h` | 1051 | `9589F3573B34F0A4` | `Runtime/SubSystem/FluidSmoke/VividFluidSmokeShaderParams.cs` |
| HV 主管线与 CVar | `Source/Runtime/Renderer/Private/HeterogeneousVolumes/HeterogeneousVolumes.cpp` | 1731 | `D4152561D4A058C1` | `Runtime/SubSystem/FluidSmoke/VividFluidSmokeSystem.cs` |
| HV LiveShading C++ 调度 | `Source/Runtime/Renderer/Private/HeterogeneousVolumes/HeterogeneousVolumesLiveShadingPipeline.cpp` | 3599 | `B81C3FAF4A28ADA2` | `Runtime/RenderPass/Core/Volumetric/HeterogeneousVolumePass.cs` |
| HV LiveShading 核心 CS | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesLiveShadingPipeline.usf` | 912 | `9A71A5EB2B77B28D` | `Shaders/Core/Private/FluidSmoke/HeterogeneousVolumeLiveShading.compute` |
| HV 步进与光照工具 | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesRayMarchingUtils.ush` | 693 | `9288C51DB9697947` | `Shaders/Core/Public/FluidSmoke/VividHeterogeneousVolumeRayMarch.hlsl` |
| HV 步进类型定义 | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesRayMarchingTypes.ush` | 190 | `DE5CAECB74522BF6` | 合并至 `VividHeterogeneousVolumeRayMarch.hlsl` |
| HV 盒求交与速度工具 | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesTracingUtils.ush` | 42 | `60C73D64425091B7` | 合并至 `VividHeterogeneousVolumeRayMarch.hlsl` |
| HV 材质采样包装 | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesLiveShadingUtils.ush` | 74 | `61367397B625AD9B` | 合并至 `HeterogeneousVolumeLiveShading.compute` |
| HV 光源初始化 | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesLightingUtils.ush` | 14 | `C92560D8AC5587E3` | 适配 VividRP 光源统一结构 |
| HV 透射率缓存采样 | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesTransmittanceVolumeUtils.ush` | 33 | `A7FE86F82401A6E3` | 合并至 `VividHeterogeneousVolumeRayMarch.hlsl` |
| HV Beer Shadow Map | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesBeerShadowMapUtils.ush` | 107 | `D22D7300485497CE` | Phase 3 半透明穿插遮挡（`VividBeerShadowMap.hlsl`） |
| HV 上采样/滤波/合成 | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesComposite.usf` | 228 | `B4B31951CBF2813D` | `Shaders/Core/Private/FluidSmoke/HeterogeneousVolumeComposite.compute` |
| HV 体积环境光遮蔽 | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesAmbientOcclusionPipeline.usf` | 413 | `683AB4F9D416AF1D` | Phase 3 可选 3D 体积 AO |
| HV AVSM 工具与采样 | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesAdaptiveVolumetricShadowMap*.ush` | 1579 | `F8076DEC` / `133F3DDF` / `A35983B2` | Phase 3 可选多体积重叠与阴影投影 |
| HV 随机过滤 | `Shaders/Private/HeterogeneousVolumes/HeterogeneousVolumesStochasticFiltering.ush` | 71 | `ED4674B2754E6881` | 离线/路径追踪可选扩展 |
| Niagara 流体 Raymarch 宏 | `Plugins/FX/NiagaraFluids/Shaders/NiagaraFluids.ush` | 61 | `C2511B7CB0AEE97C` | 模拟侧参考；求解阶段对标 `Grid3D_Gas_*` 模块拓扑 |

---

## 3. 场景组件与零分配注册表（Phase 0 已落地契约）

所有组件位于 `Runtime/SubSystem/FluidSmoke/`，带 `[ExecuteAlways]`，在 `OnEnable`/`OnDisable` 自动注册至零分配静态注册表 `VividFluidSmokeSceneRegistry`（沿用 `VividEnvironmentSceneRegistry` 的场景与 Prefab Stage 隔离规则、`EntityId` 确定性排序及 `SubsystemRegistration` 域重载清理）。

### 3.1 三大场景组件

1. **`VividFluidSmokeVolume`**（对应 UE `Grid3D_Gas_Smoke` + `HeterogeneousVolumeComponent`）
   - **模拟域与网格**：`boundsSize`（米，默认 `6×6×6 m`）、`gridResolution`（默认 `64×64×64`，安全钳制 `16–192`）、`velocityResolutionScale`（`Full = 1` / `Half = 2`，默认 `Half`）、`openBoundaries`（6 面开放/封闭位掩码，默认底面 `-Y` 封闭、其余 5 面开放）。
   - **流体求解参数**：`simulateInEditMode`、`fixedDeltaTime`（`1/60 s`）、`maxSubsteps`（`2`）、`advectionMethod`（`SemiLagrangian` / `MacCormack`）、`buoyancy`、`ambientTemperature`、`densityDissipation`、`temperatureDissipation`、`velocityDissipation`、`vorticityStrength`、`pressureIterations`、`enableGlobalSdfCollision`、`globalSdfSurfaceBiasMeters`。
   - **预留环境风钩子**：`ambientWindVelocity`（m/s）、`windTurbulenceAmplitude`、`windTurbulenceFrequency`。
   - **UE 5.7.4 HV 着色与质量**：`smokeAlbedo`、`extinctionScale`（`1/m`）、`scatteringPhaseG`（默认 `0.0` 对齐 UE 各向同性 LightingCache）、`emissionColor`、`emissionTemperatureThreshold`、`emissionTemperatureScale`、`indirectInscatteringFactor`、`lightingCacheResolution`（默认 `32×32×32`）、`stepFactor`、`shadowStepFactor`、`maxStepCount`、`maxTraceDistanceMeters`（`300 m`）、`maxShadowTraceDistanceMeters`（`300 m`）、`downsampleFactor`（`Full`/`Half`）、`upsampleMode`、`filterMode`、`jitter`、`useExistenceMask`、`injectIntoVolumetricFog`、`sortPriority`。
2. **`VividFluidSmokeEmitter`**（对应 UE `Grid3D_Gas_SphereSource` / `ImplicitSource`）
   - 支持 `Sphere` / `Box` / `Capsule` 形状、`densityRate`、`temperature`、`initialVelocity`、`velocityInheritance`、`noiseAmplitude`、`noiseFrequency`、`softness` 与可选 `targetVolume`（空表示作用于同场景内所有重叠体积）。
   - 内置按仿真步号 `simTick` 去重的世界速度追踪，确保多相机渲染不会篡改上一帧位置。
3. **`VividFluidSmokeCollider`**（对应 UE `Grid3D_ActorMotionForce` + 隐式边界）
   - 支持 `Sphere` / `Box` / `Capsule` 形状、`isSolid`（阻挡流体并施加速度边界 vs 仅施加尾流扰动力）、`velocityScale`、`paddingMeters` 与可选 `targetVolume`。
   - 与 `GlobalSDF` 静态场景碰撞叠加：静止墙壁/地面由 `VividGlobalSdfClipmap` 自动提供，动态角色/移动物件由 `VividFluidSmokeCollider` 提供精确速度尾流。

---

## 4. CPU / GPU ABI 冻结合约（Phase 0）

所有 GPU 共享结构体强制声明 `[StructLayout(LayoutKind.Sequential)]`（满足 Roslyn `VRPG007` 与 `Check-RepoInvariants.py`），并与 `Shaders/Core/Public/FluidSmoke/VividFluidSmokeTypes.hlsl` 保持逐字节对齐：

| C# 结构体（`VividFluidSmokeShaderParams.cs`） | HLSL 镜像（`VividFluidSmokeTypes.hlsl`） | 字节跨度 | 说明 |
| --- | --- | ---: | --- |
| `VividFluidSmokeEmitterGpuData` | `VividFluidSmokeEmitterData` | **96 B** (6×`float4`) | 体积局部空间中心、朝向轴、半尺寸/半径、密度率/温度/噪声、局部速度与形状掩码 |
| `VividFluidSmokeColliderGpuData` | `VividFluidSmokeColliderData` | **96 B** (6×`float4`) | 体积局部空间中心、朝向轴、半尺寸/半径、局部尾流速度、固体/扰动标志 |
| `VividFluidSmokeSimCB` | `CBUFFER_START(VividFluidSmokeSimCB)` | **256 B** (12×`float4` + 1×`float4x4`) | 密度与速度网格分辨率、局部盒尺寸、步长/浮力/消散/涡量/边界掩码、环境风钩子、GlobalSDF 偏置与 LocalToWorld |
| `VividHeterogeneousVolumeCB` | `CBUFFER_START(VividHeterogeneousVolumeCB)` | **384 B** (16×`float4` + 2×`float4x4`) | `LocalToWorld` / `WorldToLocal`、`LocalBoundsOrigin/Extent`、分辨率、Step/ShadowStep/MaxTrace/Downsample、材质 Albedo/Extinction/Emission、光照与滤波参数 |

---

## 5. 坐标、单位与引擎边界 Deviation 规范

后续 Phase 1–3 所有移植与实现代码必须严格遵守以下薄适配层约定并在交付时审计 Deviation Log：

| 维度 | UE 5.7.4 原生 | VividRP 适配层约定 |
| --- | --- | --- |
| 坐标手性与浮力轴 | 左手 Z-up，浮力沿 `+Z` | 左手 Y-up，浮力沿 `+Y`；`LocalBounds` 与 `GlobalSDF` 采样全部使用 Unity Y-up 世界/局部坐标。 |
| 世界长度单位 | cm（`MaxTraceDistance = 30000`） | m（`MaxTraceDistance = 300.0`，`MaxShadowTraceDistance = 300.0`）；`Extinction` 单位为 `1/m`，确保 `Extinction * StepSize` 无量纲光学厚度等价。 |
| 深度缓冲与 Reversed-Z | Reversed-Z（Far=0, Near=1） | 同为 Reversed-Z，通过 `VividConvertFromDeviceZ` / `VividConvertToDeviceZ` 映射 `_ZBufferParams`；NDC Y 与 `ScreenUV` 按 Unity D3D12 统一校验。 |
| 曝光 | `View.PreExposure` / `View.OneOverPreExposure` | 对接 `AutoExposure.hlsl` 的 `VividGetPreExposure()`，在 `LightingCache` 写入与 `SingleScattering` 输出两端成对缩放。 |
| 场景硬表面阴影 | `SampleVirtualShadowMapTranslatedWorld` + CSM | 直接复用 `VirtualShadowMapWorldSampleBinding`（与 `VolumetricFogPass` 同源）。 |
| 间接光照 | `GetTranslucencyGIVolumeLighting`（Lumen 2-Band SH） | Phase 2 先接入 `VividSkyLight` 实时 SH；后续可扩展对接 APV / Lumen。 |
| 雾效融合 | `CalculateHeightFog` + `CombineVolumetricFog`（`LINEAR_APPROX`） | 复用 `VividEnvironmentFogSampling.hlsl`，两端点线性近似采样高度雾与体积雾。 |
| 体积材质求值 | `CalcPixelMaterialInputs` | Phase 2 通过统一 `FVolumeSampleContext` 直接采样流体 `DensityTemp` 3D 纹理；未来接入 SVT / 自定义体积材质时仅替换采样宏。 |

---

## 6. RenderGraph Pass 拓扑规划

```mermaid
flowchart LR
    PreDepth["PreDepth / HZB"] --> GlobalSDF["GlobalSdfClipmapPass"]
    GlobalSDF --> FluidSim["1. FluidSmokeSimPass<br/>(每世界帧最多步进 1 次)"]
    FluidSim --> VSM["VSMShadowPass / SkyAtmosphere / SkyLight"]
    VSM --> VolFog["VolumetricFogPass<br/>(可选 Tier1 低频体素化注入)"]
    VolFog --> DefLight["DeferredLightingPass"]
    DefLight --> EnvComp["SkyAtmosphereComposite → HeightFogComposite"]
    EnvComp --> HV["2. HeterogeneousVolumePass<br/>(ExistenceMask → LightingCache → SingleScattering → Upsample/Filter → Composite)"]
    FluidSim --> HV
    VSM --> HV
    VolFog --> HV
    HV --> Trans["Transparent / Particles / Glass<br/>(Phase 3 可选 BSM/AVSM 深度穿插遮挡)"]
```

---

## 7. 分阶段交付与验收路线

- **Phase 0（架构契约、场景组件与 GPU ABI 基线）**：
  - [x] UE 5.7.4 参考源码基线审计（含精确行数与 SHA256）与本架构规范定稿。
  - [x] 落地 `VividFluidSmokeVolume`、`VividFluidSmokeEmitter`、`VividFluidSmokeCollider`、`VividFluidSmokeSceneRegistry`（0 B GC）与 Editor 创建菜单。
  - [x] 落地 C# GPU ABI（`VividFluidSmokeShaderParams.cs`）与 HLSL 镜像头（`VividFluidSmokeTypes.hlsl`）。
- **Phase 1（实时 3D 烟雾求解器 `FluidSmokeSimPass`）**：
  - [x] 实现 `FluidSmokeSim.compute`（GlobalSDF + 动态 Collider 边界速度、Emitter 注入、浮力、环境风钩子、Semi-Lagrangian/MacCormack 平流、涡量约束、速度/压力半分辨率各向异性 Jacobi 压力投影及 2D 调试切片输出）。
  - [x] 实现 `VividFluidSmokeResources`、`VividFluidSmokeSystem` 生命周期管理（接入 `VividRenderPipeline.Dispose`）、多相机防重复步进与 `FluidSmokeSimPass`。
  - [x] GPU 实测回读验收通过（60 步热浮力羽流上升至 `y=32..40` 速度 `3.20 m/s`、闭底 `-Y` 边界 `0.00`、固体 Collider 内部 `SolidMask=1.00 / Density=0.0000`、移动尾流横向速度非零、0 NaN/Inf、稳态 30× 调度 **0 B** GC）。
- **Phase 2（UE 5.7.4 `HeterogeneousVolumes` 核心渲染管线 `HeterogeneousVolumePass`）**：
  - [x] 对齐移植 `ExistenceMask`、`RenderLightingCacheWithLiveShadingCS`（方向光/局部光 + Vivid VSM + 自阴影透射 + SkyLight SH）、`RenderSingleScatteringWithLiveShadingCS`（BlueNoise 抖动 + Reversed-Z 深度截断 + `FOG_INSCATTERING_MODE_LINEAR_APPROX` 融合）与 `HeterogeneousVolumeComposite.compute` / `.shader`（Upsample / Bilateral / Gaussian 3×3 & 5×5 / UAV 与硬件 `Blend One SrcAlpha` 双路合成）。
  - [x] Live Editor D3D12 端到端渲染与回读验收通过（`320×180` 半分辨率 + 双线性上采样 + 双边滤波：`NaNInf=0`、`TopHits=2163 vs BotHits=141` 验证 D3D12 RT Y 朝向正确、向光右半 `0.362` vs 背光自阴影左半 `0.208`、UAV/Raster 合成最大偏差 `0.0015`、近墙 Reversed-Z 遮挡 `0.00021`、稳态 30× 渲染 **0 B** GC）。
- **Phase 3（风场、交互增强与管线融合）**：
  - [x] 实现全局与局部共享风场系统 `VividWindSystem`（`VividGlobalWind` + `VividLocalWindZone` + 零分配 `VividWindSceneRegistry` + 相机中心 2 级 3D Clipmap 与 `GlobalSDF` 绕流 + 统一 `VividWindSampling.hlsl`），并接入 `SkyInjectionPass`、`WindFieldSimPass`、`FluidSmokeSim` 与 `VividGpuParticleManager`。
  - [x] 搭建实时交互烟雾 + 风场 LookDev 示例场景（`Samples/FluidSmokeLookDev/FluidSmokeLookDev.unity`）。
  - [x] 按 UE 5.7.4 `HeterogeneousVolumesBeerShadowMapUtils.ush` 与 `INTERPOLANT_TYPE_EXPONENTIAL_FIT` 落地相机空间 `BeerShadowMap`（`VividBeerShadowMap.hlsl`、4-tap 双线性透射率滤波），接入粒子（`ParticleUnlit`/`ParticleLit`/`ParticleTrailUnlit`）、透明 `Unlit`、`SheerFabric` 与 `Glass` 实现深度穿插遮挡。
  - [x] 接入可选 `VolumetricFogPass` 低频烟雾体素化注入（`MaterialSetupCS` 支持最多 4 个开启 `injectIntoVolumetricFog` 的烟雾体积写入 `VBufferA/B`，并在 `SkyInjectionPass` 中将风场与烟雾模拟前置至 `VolumetricFog` 之前）。
  - [x] 补齐自定义 Inspector 与 SceneView 交互手柄（`VividFluidSmokeEditors.cs`、`VividWindEditors.cs`）。
- **Phase 4（离线 Sparse Volume Texture / OpenVDB 流式加载与渲染）**：
  - [x] 严格按 UE 5.7.4 `SparseVolumeTextureCommon.ush`（`16³` 活跃 Brick + 1 体素邻域边界 = `18³` Padded Brick + `R32_UInt` PageTable）落地 `VividSparseVolumeSampling.hlsl` 与 `SparseVolumeUpload.compute`（`6×6×6` 满载线程组直接散射至固定显存 `RWTexture3D<float2>` 物理 Brick 池）。
  - [x] 落地随机访问分帧 Deflate 压缩 `.vividsvt` 容器、`VividSparseVolumeAsset`、`VividSparseVolumeComponent`、零分配 `VividSparseVolumeSceneRegistry` 与带 LRU 淘汰和后台异步预取的 `VividSparseVolumeStreamingManager`（支持 `PageTableA/B` 子帧时间插值）。
  - [x] 通过 `FVolumeSampleContext`（`VividHVSampleMediumDensityTemperature`）将 SVT 与实时 `VividFluidSmokeVolume` 无缝统一至同一 `VividHeterogeneousVolumeRenderer`（共用前向排序、`ExistenceMask`、`LightingCache`、`SingleScattering`、`BeerShadowMap` 与合成）。
  - [x] 补齐纯 C# OpenVDB `.vdb` 序列读取器（`VividOpenVdbReader.cs`）、SVT 烘焙器（支持 OpenVDB / Live `VividFluidSmokeVolume` / Procedural Demo）与自定义时间轴 Inspector（`VividSparseVolumeEditor.cs`）。
  - [x] 升级 `.vividsvt` 至 v3 按 Mip 粗到细（Coarsest → Finest）独立切片容器（向后兼容 v1/v2），补齐 2×2×2 体积守恒盒滤波 3D Mip 金字塔烘焙（最多 6 级 Mip）、按相机需求单次顺序读取 `Mip Coarsest..TargetMip` 的部分驻留流式管理（首帧 `allowSyncLoad=true` 同步保底防空帧 + 已驻留帧拉近默认 `allowSyncUpgrade=false` 后台异步增量升级消主线程 I/O 卡顿、拉远滞回与显存受压优先细级 Mip 回收、安全钳位至 `ResidentMinMipLevel`）、UE 5.7.4 软件三线性 Mip 混合与 `HeterogeneousVolumes::CalcLOD` 屏幕投影自动 LOD / `2^LOD` 步长缩放。
