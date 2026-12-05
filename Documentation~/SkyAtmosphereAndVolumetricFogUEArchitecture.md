# SkyAtmosphere、SkyLight、ExponentialHeightFog、VolumetricFog 与 LocalFogVolume（UE 5.7.4 重构架构与参考契约）

返回索引：[Documentation~ 索引](README.md) · 相关契约：[Reference Code Porting Contract](Guides/ReferencePortingContract.md) · [Shader & GPU ABI Rules](Guides/ShaderAuthoringRules.md) · 历史参考：[Sky System Roadmap](SkySystemRoadmap.md) | [Physically Based Sky HDRP 差距清单](PhysicallyBasedSkyHdrpGapInventory.md)

审计与定稿日期：2026-12-05。本文为 VividRP 放弃 HDRP 不完全移植、按 **Unreal Engine 5.7.4** 完整重构天空大气、环境天光、高度雾、体积雾与局部雾系统的权威架构规范与移植基线（Phase 0 交付物）。

---

## 1. 核心架构决议（ADR）

1. **破坏性重构 + 极薄 `[Obsolete]` 数据壳迁移**
   - 新渲染链路 **100% 脱离旧 HDRP Volume 与旧 `VividLocalVolumetricFog` 管线**，不保留双源驱动或静默 fallback。
   - 迁移期仅保留旧组件（`SkySettingsVolume`、`PhysicallyBasedSkyVolume`、`HDRISkyVolume`、`VividVolumetricFogVolume`、`VividLocalVolumetricFog`）的序列化字段作为 `[Obsolete]` 壳，配套一次性 Editor 迁移工具将旧数值换算写入新场景组件，场景迁移完成后彻底清理旧代码。
2. **场景组件化替代 Volume Stack（正交 4 组件模型）**
   - 废除 `SkySettingsVolume` + 特定天空 Volume 的双重配置模式，采用与 UE 5.7.4 同构的场景组件（支持挂在独立 GameObject 或合并挂在同一 Environment Rig 上）：
     - `VividSkyAtmosphere`（对应 `USkyAtmosphereComponent`）：物理大气、空中透视与太阳透射联动；自带 `Transform` 语义控制行星中心/海平面。
     - `VividSkyLight`（对应 `USkyLightComponent`）：统一环境光 IBL/SH 源（`CapturedScene` 实时捕获天空大气 vs `SpecifiedCubemap` 直接指定 HDRI），天然实现视觉天空与环境光照分离；纯 HDRI 场景仅需挂此一个组件即可同时承担背景与 IBL。
     - `VividExponentialHeightFog`（对应 `UExponentialHeightFogComponent`）：双层解析高度雾 + 全局体积雾统一配置；`transform.position.y` 直接作为主雾层基准高度。
     - `VividLocalFogVolume`（对应 `ULocalFogVolumeComponent`）：UE5 解析椭球局部雾体，近景自动体素化进 VolumetricFog、远景在 HeightFog 中解析积分。
3. **严格遵循 [ReferencePortingContract.md](Guides/ReferencePortingContract.md)**
   - 核心物理积分、LUT 参数化、体积雾重投影与能量守恒切片积分均以本机 UE 5.7.4 源码为数值与算法 Ground Truth 原样移植；仅在薄适配层集中处理坐标系（Y-up vs Z-up）、长度单位（m vs cm）、Reversed-Z 与引擎资源绑定，并强制维护 Deviation Log。

---

## 2. UE 5.7.4 参考基线清单

本机参考引擎版本：`E:/UnrealEngine/Engine/Build/Build.version` → **`5.7.4`**（`Changelist=0`、`CompatibleChangelist=47537391`、`BranchName=UE5`）。

| 分组 | UE 5.7.4 相对路径（`E:/UnrealEngine/Engine/`） | 行数 | SHA256 前 16 位 | VividRP 对应目标 |
| --- | --- | ---: | --- | --- |
| 公共介质与相位 | `Shaders/Private/ParticipatingMediaCommon.ush` | 405 | `8603DF1130D6B54D` | `Shaders/Core/Public/Environment/VividParticipatingMediaCommon.hlsl` |
| 大气公共数学 | `Shaders/Private/SkyAtmosphereCommon.ush` | 352 | `D22C761FB57E8000` | `Shaders/Core/Public/Environment/VividSkyAtmosphereCommon.hlsl` |
| 大气 LUT 与合成 | `Shaders/Private/SkyAtmosphere.usf` | 1929 | `18CF356B47349BF6` | `Shaders/Core/Private/SkyAtmosphere/SkyAtmosphereLUTs.compute` + `SkyAtmosphereComposite.shader` |
| 大气 C++ 调度 | `Source/Runtime/Renderer/Private/SkyAtmosphereRendering.cpp` | 2313 | `D85ACFBA97421CED` | `Runtime/SubSystem/Environment/VividSkyAtmosphereSystem.cs` + `Runtime/RenderPass/Core/Environment/SkyAtmosphereLutPass.cs` / `SkyAtmosphereCompositePass.cs` |
| 大气 Setup 数学 | `Source/Runtime/Engine/Public/Rendering/SkyAtmosphereCommonData.cpp` | 330 | — | `Runtime/SubSystem/Environment/VividSkyAtmosphereSetup.cs` |
| 高度雾公共函数 | `Shaders/Private/HeightFogCommon.ush` | 538 | `14276FD42AA779D7` | `Shaders/Core/Public/Environment/VividHeightFogCommon.hlsl` |
| 高度雾全屏合成 | `Shaders/Private/HeightFogPixelShader.usf` | 138 | `38F171EC115FB564` | `Shaders/Core/Private/Fog/HeightFogComposite.shader` |
| 高度雾顶点 | `Shaders/Private/HeightFogVertexShader.usf` | 25 | `CC5034D9FA91C963` | 合并至 `HeightFogComposite.shader` |
| 高度雾 C++ 调度 | `Source/Runtime/Renderer/Private/FogRendering.cpp` | 675 | `7C286782348DFE73` | `Runtime/RenderPass/Core/Environment/HeightFogCompositePass.cs` |
| 体积雾核心管线 | `Shaders/Private/VolumetricFog.usf` | 1137 | `23D2A03A73F199D5` | `Shaders/Core/Private/Fog/VolumetricFog.compute` |
| 体积雾体素化参考 | `Shaders/Private/VolumetricFogVoxelization.usf` | 345 | `0A904F059ACC623A` | Phase 3+ 可选材质体素化扩展参考 |
| 体积雾 C++ 调度 | `Source/Runtime/Renderer/Private/VolumetricFog.cpp` | 1998 | `22A3F289FFFDF083` | `Runtime/RenderPass/Core/Environment/VolumetricFogPass.cs` |
| 局部雾公共数学 | `Shaders/Private/LocalFogVolumes/LocalFogVolumeCommon.ush` | 434 | `7C85D0A10977EB42` | `Shaders/Core/Public/Environment/VividLocalFogVolumeCommon.hlsl` |
| 局部雾 Tile 剔除 | `Shaders/Private/LocalFogVolumes/LocalFogVolumeTiledCulling.usf` | 157 | `205D47DB79893005` | `Shaders/Core/Private/Fog/LocalFogVolumeCull.compute` |
| 局部雾独立 Splat | `Shaders/Private/LocalFogVolumes/LocalFogVolumeSplat.usf` | 154 | `46F4CA2296012762` | 合并进 `HeightFogComposite.shader`（与 UE `RenderDuringHeightFogPass` 同构） |
| 局部雾 C++ 调度 | `Source/Runtime/Renderer/Private/LocalFogVolumeRendering.cpp` | 1130 | `2C4C009C83C98841` | `Runtime/SubSystem/Environment/VividFogSystem.cs` + `Runtime/RenderPass/Core/Environment/LocalFogVolumeCullPass.cs` |

---

## 3. 场景组件与注册表设计（Phase 0 已落地契约）

所有 4 个新组件均位于 `Runtime/SubSystem/Environment/`，带有 `[ExecuteAlways]` 与 `[DisallowMultipleComponent]`，在 `OnEnable`/`OnDisable` 自动注册到零分配静态注册表 `VividEnvironmentSceneRegistry`。

### 3.1 多场景、Prefab Stage 与优先级隔离规则

- `VividEnvironmentSceneRegistry` 按组件类型维护紧凑列表，每帧解析不产生任何托管堆分配（0 B GC）。
- 解析主实例（`ResolveSkyAtmosphere` / `ResolveSkyLight` / `ResolveExponentialHeightFog`）顺序：
  1. 若 `camera != null` 且 `camera.scene.IsValid()`，**优先仅匹配 `component.gameObject.scene == camera.scene`**（彻底防止打开 Prefab Stage 时串入主场景天空或雾）。
  2. 常规 SceneView / GameView 下若相机未绑定特定 scene（或 `camera.scene` 属于主世界），回退匹配所有已加载活动场景中的启用组件。
  3. 同一过滤范围内存在多个组件时，按 `priority` 降序取最高优先级；同优先级按 `GetEntityId()` 确定性决胜（避免帧间抖动），Inspector 提示多实例冲突警告。
- `CollectLocalFogVolumes(Camera, List<VividLocalFogVolume>)` 复用调用方预分配列表，执行场景过滤 + 有效密度过滤 + 排序键准备（0 B 分配）。

### 3.2 四大组件核心字段与 UE 5.7.4 默认值映射

#### A. `VividSkyAtmosphere`（对应 `USkyAtmosphereComponent`）

- 物理距离单位保持 **km**，散射/吸收系数单位保持 **`1/km`**（与 UE 完全一致，无需二次心算）：
  - `transformMode`：`PlanetTopAtAbsoluteWorldOrigin`（默认） / `PlanetTopAtComponentTransform` / `PlanetCenterAtComponentTransform`
  - `bottomRadiusKm = 6360.0f`、`atmosphereHeightKm = 60.0f`、`groundAlbedo = (0.4, 0.4, 0.4)`（对应 UE `FColor(170,170,170)` 线性值）
  - Rayleigh：`rayleighScatteringScale = 0.033100f`、`rayleighScattering = (0.175287, 0.409607, 1.0)`、`rayleighExponentialDistributionKm = 8.0f`
  - Mie：`mieScatteringScale = 0.003996f`、`mieScattering = white`、`mieAbsorptionScale = 0.000444f`、`mieAbsorption = white`、`mieAnisotropy = 0.8f`、`mieExponentialDistributionKm = 1.2f`
  - Ozone（Tent）：`otherAbsorptionScale = 0.001881f`、`otherAbsorption = (0.345561, 1.0, 0.045189)`、`tipAltitudeKm = 25.0f`、`tipValue = 1.0f`、`widthKm = 15.0f`
  - Art Direction：`multiScatteringFactor = 1.0f`、`skyLuminanceFactor = white`、`skyAndAerialPerspectiveLuminanceFactor = white`、`aerialPerspectiveViewDistanceScale = 1.0f`、`heightFogContribution = 1.0f`、`transmittanceMinLightElevationAngle = -90.0f`、`aerialPerspectiveStartDepthKm = 0.1f`、`traceSampleCountScale = 1.0f`
  - Sun Disk & Light Coupling：`renderSunDisk = true`、`sunDiskAngularDiameterScale = 1.0f`、`applyTransmittanceToDirectionalLight = true`
- 配套值类型 `VividAtmosphereSetup` 完整复刻 `FAtmosphereSetup`：
  - `TentToCoefficients`、`UpdateTransform`（Unity Y-up：`PlanetCenterKm = (0, -BottomRadiusKm, 0)`）、`ComputeAtmosphereVersionHash`（驱动 `TransmittanceLUT` / `MultiScatteredLuminanceLUT` 缓存）、`GetTransmittanceAtGroundLevel`（15 步光学厚度积分）、`ComputeViewData`（构建 `SkyViewLutReferential` 并将地表下相机安全吸附到 `+5m`）。

#### B. `VividSkyLight`（对应 `USkyLightComponent`）

- 统一管理场景环境光（GPU-only Diffuse SH + Specular GGX Prefilter Cubemap）以及 HDRI 背景：
  - `sourceType`：`CapturedScene`（默认，实时捕获 `VividSkyAtmosphere` 等场景天空） / `SpecifiedCubemap`（指定 HDRI Cubemap）
  - `cubemap`、`sourceCubemapAngleDeg`（绕 Y 轴旋转）、`renderCubemapAsSkyBackground`（纯 HDRI 模式一键渲染背景，无需额外 SkySettings）
  - `intensity = 1.0f`、`lightColor = white`、`volumetricScatteringIntensity = 1.0f`
  - `realTimeCapture = true`、`cubemapResolution = 128`（幂次）、`specularQuality`
  - `lowerHemisphereIsSolidColor = true`、`lowerHemisphereColor = black`
  - **严格约束**：`CapturedScene` 捕获天空 Cubemap 时强制 `SOURCE_DISK_ENABLED = 0`，彻底杜绝太阳在方向光与天空 IBL 中的双计入。

#### C. `VividExponentialHeightFog`（对应 `UExponentialHeightFogComponent`）

- 保留 UE5 艺术家熟悉的数值量级，同时所有世界距离字段直接使用 **Unity 米（m）**：
  - 主雾层：`fogDensity = 0.02f`、`fogHeightFalloff = 0.2f`（基准高度直接取 `transform.position.y`）
  - 次雾层（`VividExponentialHeightFogLayer`）：`fogDensity = 0.0f`、`fogHeightFalloff = 0.2f`、`fogHeightOffsetMeters = 0.0f`
  - 着色与大气联动：`fogInscatteringLuminance = black`、`skyAtmosphereAmbientContributionColorScale = white`、`matchVolumetricFog = true`（对应 UE `PROJECT_EXPFOG_MATCHES_VFOG`）
  - 可选 Cubemap 雾色与方向光散射：`inscatteringColorCubemap`、`inscatteringColorCubemapAngleDeg`、`inscatteringTextureTint`、`fullyDirectionalInscatteringColorDistanceMeters = 1000.0f`、`nonDirectionalInscatteringColorDistanceMeters = 10.0f`、`directionalInscatteringExponent = 4.0f`、`directionalInscatteringStartDistanceMeters = 100.0f`、`directionalInscatteringLuminance = black`
  - 距离与不透明度：`fogMaxOpacity = 1.0f`、`startDistanceMeters = 0.0f`、`endDistanceMeters = 0.0f`、`fogCutoffDistanceMeters = 0.0f`
  - 体积雾：`enableVolumetricFog = true`、`volumetricFogScatteringDistribution = 0.2f`、`volumetricFogAlbedo = white`、`volumetricFogEmissive = black`、`volumetricFogExtinctionScale = 1.0f`、`volumetricFogViewDistanceMeters = 60.0f`（对应 UE `6000 cm`）、`volumetricFogStartDistanceMeters = 0.0f`、`volumetricFogNearFadeInDistanceMeters = 0.0f`、`volumetricFogStaticLightingScatteringIntensity = 1.0f`、`overrideLightColorsWithFogInscatteringColors = false`
  - 质量与时域参数：`gridPixelSize = 16`、`gridSizeZ = 64`、`depthDistributionScale = 32.0f`、`temporalReprojection = true`、`historyWeight = 0.9f`、`upsampleJitterMultiplier = 0.5f`、`useGlobalSdfSkyOcclusion = true`
- **精确 cm → m 单位换算证明**（见 `SceneCore.cpp:403-406`）：
  - UE5 中 `Density_cm = FogDensity / 1000.0f`，沿光线长度 `L_cm = 100 * L_m` 积分得到光学厚度 `(FogDensity / 1000.0f) * (100 * L_m) = (FogDensity * 0.1f) * L_m`。
  - UE5 中 `HeightFalloff_cm = FogHeightFalloff / 1000.0f`，高度差 `ΔZ_cm = 100 * ΔY_m`，指数项 `HeightFalloff_cm * ΔZ_cm = (FogHeightFalloff * 0.1f) * ΔY_m`。
  - 因此 VividRP 在米制着色器中只需令 `DensityPerMeter = fogDensity * 0.1f`、`HeightFalloffPerMeter = fogHeightFalloff * 0.1f`，即可与 UE5 编辑器参数取得 **100% 数值等价**！

#### D. `VividLocalFogVolume`（对应 `ULocalFogVolumeComponent`）

- 单位球基半径：`BaseVolumeRadiusMeters = 5.0f`（对应 UE `GetBaseVolumeSize() = 500.0f cm`），实际球半径由 `BaseVolumeRadiusMeters * max(lossyScale)` 决定（支持非均匀缩放形成椭球）。
- 核心字段与 UE 5.7.4 一一对应：`radialFogExtinction = 1.0f`、`heightFogExtinction = 1.0f`、`heightFogFalloff = 1000.0f`（安全钳制 `max(x, 1.0f) * 0.01f`）、`heightFogOffset = 0.0f`、`fogPhaseG = 0.2f`、`fogAlbedo = white`、`fogEmissive = black`、`fogSortPriority = 0`。
- 配套 `[StructLayout(LayoutKind.Sequential)]` GPU 结构 `VividLocalFogVolumeGpuInstance`（48 字节 = 3×`uint4`，严格复刻 `FLocalFogVolumeGPUInstanceData` 的 `Data0/Data1/Data2` 压缩编码）。

---

## 4. 坐标、单位与引擎边界 Deviation 规范

后续 Phase 1–3 所有移植代码必须在 PR/文档中维护 Deviation Log，以下引擎固有差异统一收口在薄适配层：

| 维度 | UE 5.7.4 原生 | VividRP 适配层约定 |
| --- | --- | --- |
| 坐标手性与天顶轴 | 左手 Z-up | 左手 Y-up：`TransmittanceLUT` / `MultiScatteringLUT` / `DistantSkyLightLUT` 保留本地 Z-up 计算（逐行原样）；`SkyViewLutReferential` 自动将世界行星法线（`+Y`）映射到本地 `+Z`；`HeightFog` / `VolumetricFog` / `LocalFogVolume` 高度轴由 `.z` 适配为 `.y`。 |
| 世界长度单位 | cm（`CM_TO_SKY_UNIT = 1e-5`） | m（`M_TO_SKY_UNIT = 1e-3`、`SKY_UNIT_TO_M = 1000.0`）；`HeightFog` 密度/衰减系数乘 `0.1` 转为 `1/m`；`LocalFogVolume` 移除 `CENTIMETER_TO_METER` 冗余缩放。 |
| 深度缓冲与 NDC Y | Reversed-Z（Far=0, Near=1），D3D12 UV 左上 | 同为 Reversed-Z，通过薄包装 `VividConvertFromDeviceZ` / `VividConvertToDeviceZ` 映射 `_ZBufferParams` 与 `UNITY_RAW_FAR_CLIP_VALUE`；统一校验 NDC Y 翻转。 |
| 曝光 | `View.PreExposure` / `View.OneOverPreExposure` | 对接 `AutoExposure.hlsl` 的 `VividGetPreExposure()`，在 VolumetricFog 历史状态中由 GPU 侧比值补偿上一帧曝光变化。 |
| 体积雾深度分布参数 | `NearOffset = 0.095 * 100` cm（`RenderUtils.h:694`） | 米制下 `NearOffset = 0.095 m`，并保持 `screenUV = (gridCoord.xy + cellOffset.xy) * GridPixelSize * _VolFogViewportSize.zw` 与 `SVPos * _VolFogScreenToVolumeUV` 在非整除分辨率下像素对齐。 |
| GPU 结构体 ABI | UE `SHADER_PARAMETER_STRUCT` | C# 侧所有 ConstantBuffer / StructuredBuffer 结构体强制 `[StructLayout(LayoutKind.Sequential)]`（满足 Roslyn `VRPG007` 与 `Check-RepoInvariants.py`）：`VividSkyAtmosphereCB = 576 B`、`VividFogCB = 784 B`、`VividLocalFogVolumeGpuInstance = 48 B`。 |
| RenderGraph RasterPass 常量绑定 | UE `SetShaderParameters` | Unity RenderGraph `RasterCommandBuffer` 禁止 `ConstantBuffer.PushGlobal`，在 `SkyAtmosphereCompositePass` 与 `HeightFogCompositePass` / `AtmosphericScatteringPass` 统一使用 `ConstantBuffer.Push(cmd, cb, material, shaderId)`；非 RasterPass 全局绑定由 `VividFogSystem.BindGlobalsForTranslucent` 在 Compute/RenderGraph 入口发布。 |

---

## 5. RenderGraph Pass 拓扑与子系统集成

```mermaid
flowchart LR
    PreDepth["PreDepth / HZB / VSM / GlobalSDF / LightGrid"] --> AtmosLUT["1. SkyAtmosphereLutPass<br/>(T/MS缓存 + DistantSkyLight + SkyView + AP3D)"]
    PreDepth --> LFVCull["2. LocalFogVolumeCullingPass<br/>(128x128 Tile + HZB)"]
    AtmosLUT --> SkyCapture["SkyLight 实时 IBL/SH 卷积<br/>(无日盘)"]
    LFVCull --> VolFog["3. VolumetricFogPass<br/>(MaterialSetup + ShadowedLocal + LightScattering + FinalIntegration)"]
    SkyCapture --> VolFog
    SkyCapture --> DefLight["DeferredLightingPass"]
    DefLight --> SkyComp["4. SkyAtmosphereCompositePass<br/>(FastSky + FastAP, Blend One SrcAlpha)"]
    SkyComp --> FogComp["5. HeightFogCompositePass<br/>(HeightFog + LFV远景 + VolFog, Blend One SrcAlpha)"]
    VolFog --> FogComp
    LFVCull --> FogComp
    FogComp --> Trans["Transparent / Forward / Glass / Fabric<br/>(VividEnvironmentFogSampling.hlsl 统一采样)"]
```

---

## 6. 旧系统外部引用与严格切流状态（Phase 4 已完成）

| 外部文件 | 原始依赖 | 最终状态（Phase 4） |
| --- | --- | --- |
| `Runtime/RenderPipeline/Sky/SkyManager.cs` | 注册 `PhysicallyBasedSkyRenderer` 并回退旧 `SkySettingsVolume` | **已严格切流**：移除旧 `PhysicallyBasedSkyRenderer` 与 Volume 天空回退，仅消费 `VividSkyAtmosphere` / `VividSkyLight`。 |
| `Runtime/RenderPass/Core/Volumetric/VolumetricDensityPass.cs` / `VolumetricLightingPass.cs` / `VolumetricMaxZPass.cs` | 执行旧 HDRP 体积雾 Compute | **已退役旧执行**：保留 RenderGraph Pass 类与端口以兼容既有 `.vrdg` 资产，但不再调度任何旧 HDRP 体积雾 Pass；`VolumetricDensityPass` 仅作为旧 `.vrdg` 兼容挂点调度 UE5 `LocalFogVolumeCull` + `VolumetricFog`（缺省图由 `SkyInjectionPass` 兜底调度）。 |
| `Runtime/RenderPass/Core/Sky/AtmosphericScatteringPass.cs` | 执行旧 `OpaqueAtmosphericScattering` Volume 合成 | **已严格切流**：存在有效 UE5 `VividFogFrameData` 时执行 UE5 HeightFog/LFV/VolumetricFog 合成，否则执行纯 `BlitTexture` 透传。 |
| `Runtime/RenderGraph/FrameContext/ShaderVariablesGlobal.cs` | 调 `SkyPlanet.Resolve(volume, ...)` | **已切换**：`ResolvePlanetData` 仅读取 `VividSkyAtmosphere`（缺省时返回标准地球参数）。 |
| `Runtime/RenderPass/Core/GlobalIllumination/LumenIndirectDiffusePass.cs` | 查 `SkySettingsVolume.GetIncludeSunInBaking` | **已移除旧查询**：由 `VividSkyLight` 捕获链路强制剔除日盘。 |
| `Runtime/ComponentData/VividTimeOfDayController.cs` | 写入 `PhysicallyBasedSkyVolume` | **已切换**：优先驱动场景中 `VividSkyAtmosphere`。 |
| `Runtime/RenderPass/Core/GlobalIllumination/ReferencedPathtracing/ReferencedPathTracing*.cs` | 读取 `PhysicallyBasedSkyVolume` / `VividVolumetricFogVolume` | **已对接**：`ReferencedPathTracingEnvironmentState` 与 `ReferencedPathTracingGlobalFogState` 优先消费 UE5 `VividSkyAtmosphere` / `VividExponentialHeightFog`。 |
| 旧 Volume 组件与 Inspector（5 个） | 处于主创建菜单并参与运行时渲染 | **已弃用降级**：菜单移至 `VividRP/Deprecated (Legacy HDRP)/...`，Inspector 展示醒目弃用横幅与一键迁移按钮；保留序列化壳确保 `VividEnvironmentMigrationUtility` 可无损迁移旧场景。 |

---

## 7. 分阶段交付与验收状态

- **Phase 0（场景组件与契约基线）**：
  - [x] UE 5.7.4 参考基线审计与架构定稿文档（本文）。
  - [x] 4 个场景组件（`VividSkyAtmosphere`、`VividSkyLight`、`VividExponentialHeightFog`、`VividLocalFogVolume`）、`VividAtmosphereSetup`、`VividEnvironmentSceneRegistry` 及 Editor 创建菜单落地。
- **Phase 1（SkyAtmosphere + SkyLight）**：
  - [x] 移植 UE5 5 张 LUT（Transmittance 256×64、MultiScat 32×32、DistantSkyLight 1×1 LDS、SkyView 192×104、CameraAerialPerspectiveVolume 32×32×16）、`SkyAtmosphereLutPass`、`SkyAtmosphereCompositePass`、太阳透射联动与 `VividSkyLight` 无日盘实时 IBL 卷积。
  - [x] GPU 回读验收通过（`CBStride=576 B`、`DistantSkyLightLUT`、`TransZenith`/`TransLowSun` 与 64×64 7-mip Cubemap 数值正确）。
- **Phase 2（ExponentialHeightFog + VolumetricFog + LocalFogVolume）**：
  - [x] 移植 UE5 双层高度雾、3 阶段 VolumetricFog（`MaterialSetupCS` / `LightScatteringCS` 含 VSM 阴影与 GlobalSDF 45° 天空遮蔽 / `FinalIntegrationCS`）与 `LocalFogVolume`（128×128 Tile + HZB 剔除 + 近景体素化 + 远景解析积分）。
  - [x] GPU 回读验收通过（`FogCBStride=784 B`、`LfvInstStride=48 B`、`d0=0.1950 m` / `d64=60.0000 m`、2 帧历史重投影与 CenterTile LFV 剔除数值正确）。
- **Phase 3（半透明统一 + PathTracing / TOD + Editor 工具与迁移）**：
  - [x] 公共采样头文件 `Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl` 与全局绑定接入 `UnlitPass.hlsl`（半透明）、`SheerFabric.shader`、`Glass.shader`。
  - [x] `ReferencedPathTracingEnvironmentState` / `ReferencedPathTracingGlobalFogState`、`VividTimeOfDayController` 对接 UE5 组件。
  - [x] 4 个自定义 Inspector（含多实例冲突警告与 `VividLocalFogVolume` 球体半径 Gizmo）、一键 Undo 安全迁移工具 `VividEnvironmentMigrationUtility`（`Tools/VividRP/Environment/Migrate Legacy Sky & Fog to UE5 Components`）及 5 个旧组件弃用菜单与横幅。
- **Phase 4（严格切流、E2E 与 0B GC 验收闭环）**：
  - [x] 运行时严格切流至 UE5 4 组件，退役旧 HDRP Volume 运行时回退与旧体积雾 Compute 调度，并补齐 `RenderPassGpuProfiler` 分桶统计与 `SkyInjectionPass` 兜底调度。
  - [x] Unity Editor 端到端渲染验证通过（640×360 全屏非零、0 NaN、0 Inf、0 控制台新异常）、稳态 **0 B/frame** GC 分配实测通过、一键迁移工具 + Undo 回滚验证通过。
  - [ ] 交互式美术向视觉验收（`vivid-render-comparison` A/B 视频、`vivid-pix-workflow` 实景 GPU 耗时抓取及 `-batchmode` Unity Test Framework 全量回归，待关闭交互式 Editor 后按需执行）。
