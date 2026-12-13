# VividRP 卡通角色资产制作与验收规范（Route A）

返回：[Documentation~ 索引](../README.md) · [AGENTS.md](../../AGENTS.md)

本规范定义面向 VividRP **Route A（专用前向角色子图 + 共享 PreDepth / Stencil / MotionVectors）** 的二次元/卡通角色资产制作契约，涵盖 DCC 拆分、网格预算、骨骼与比例、UV 通道、顶点色、贴图与导入参数、Unity 侧烘焙与自动化校验工具，并附带真实二创模型（`gemini.fbx`）的实机诊断对照案例。

---

## 1. 五类功能材质拆分契约（强制）

VividRP Route A 通过 `LightMode` 与 Stencil 掩码协同驱动 **高精度刘海投影**、**刘海眼睛透视**、**Face SDF**、**天使环高光** 与 **平滑描边**。单网格、单材质合并模型无法激活专属通道，角色**必须**按以下 5 类功能区拆分为独立 Submesh 或独立 SkinnedMeshRenderer：

| 功能区 | 指定 Shader | 关键 Pass 与 Stencil 合约 | 推荐命名规范 | 依赖的专属特性 |
| --- | --- | --- | --- | --- |
| **1. 刘海（Bangs）** | `VividRP/Material/Toon/ToonBang` | 写入 `VividToonBangDepth`；前向 Pass 写 `Stencil Ref 192 (Bit 6+7)` | `SM_Char_Hair_Bang` / `M_Char_Bang` | 高精度屏幕空间刘海投影源、刘海眼睛透视窗口、Kajiya-Kay 天使环 |
| **2. 普通头发（General Hair）** | `VividRP/Material/Toon/ToonHair` | 不写 `BangDepth`；前向 Pass 写 `Stencil Ref 128 (Bit 7)` | `SM_Char_Hair_Back` / `M_Char_Hair` | 与刘海视觉完全一致的天使环，但不触发误透视或误投影 |
| **3. 眼睛（Eyes）** | `VividRP/Material/Toon/ToonEye`（3 种 Part 预设） | **Iris / BrowLash** 参与 `VividToonEyeOverlay`（`ZTest Greater` + `Stencil Equal 64` + 深度窗验证）；**Sclera** 仅接收刘海投影 | `SM_Char_Eye_Iris` / `Sclera` / `BrowLash` | 凹面视差、逆向焦散月牙、双动态高光点、**零前景穿帮的刘海眼睛透视** |
| **4. 皮肤（Skin）** | `VividRP/Material/Toon/ToonSkin`（`Face` / `Body`） | `Face` 模式采样 `FaceSDF` + `ToonBangDepth`；`Body` 模式走标准身体 Ramp + 暖色 SSS 边缘带 | `SM_Char_Face` / `SM_Char_Body` | 头部空间 Face SDF（零鼻梁/球体阴影噪点）、高精度刘海阴影、腮红/唇部高光 |
| **5. 普通材质（Clothes / Props）** | `VividRP/Material/Toon/ToonLit`（`Cloth` / `Metal` / `Silk` / `Stocking`） | 标准 `VividToonForward` + `VividToonOutline` + `VividGBuffer`（UNLIT Stub） | `SM_Char_Cloth_*` / `Metal_*` / `Stocking` | 4 套材质预设（布料 / 金属 MatCap / 丝绸 / 透肉丝袜）、ILM 贴图驱动 |
| **6. 绒毛 / 毛尾 / 兽耳（Fur，可选）** | `VividRP/Material/Toon/ToonFur` + `VividFurShellRenderer` | 零 GC GPU 实例化多层壳（`VividPreDepth` + 稀疏 VSM `ShadowCaster` + `VividGBuffer` Stub + 同步 WPO `MotionVectors` + `[earlydepthstencil]` `VividToonForward`） | `SM_Char_Tail` / `SM_Char_Ear_*` / `M_Char_Fur_*` | Hybrid Slab Raymarch 抗微距分层、360° 无缝圆柱双频毛簇、色偏体积根部 AO、逆光绒边光晕、裸肤零壳裁切 |

> **关键几何间隙要求（刘海眼睛透视防穿帮）**：
> - `ToonEyeOverlayPass` 除校验 `Stencil Bit 6 == 64` 外，还使用 `VividToonRenderingVolume.eyeOverlayMaxDepthGapMeters`（默认 **`0.20 m`**）过滤前排其他角色刘海误透视。
> - 角色模型中，**刘海最前表面到眼球/眉毛平面的法向间距应保持在 `0.02 m ~ 0.12 m`**，且切勿穿模；眉毛、上睫毛建议略浮于眼白前方 `0.002 m ~ 0.006 m`。

---

## 2. 比例、坐标系与骨骼绑定规范

| 规范项 | 强制标准 | 常见坑与说明 |
| --- | --- | --- |
| **世界单位** | **1 Unity 单位 = 1 米**；常规二次元角色身高 **`1.50 m ~ 1.75 m`**（Q 版 `0.9 ~ 1.2 m`） | 脚底贴合 `Y = 0` 原点 |
| **Transform 缩放归零** | FBX 导出前在 DCC 中 Apply Scale，确保导入后 **`localScale = (1, 1, 1)`**、`lossyScale ≈ 1` | **严禁残留 Blender 默认 `FileScale = 0.01` + `localScale = (100, 100, 100)`**（虽然 `ToonSmoothNormalBaker` 已兼容 bounds 归一化烘焙，但异常 `100×` 缩放会导致物理、布料解算、LOD 距离与部分局部坐标脚本失真） |
| **角色朝向** | 角色默认面朝 **`+Z`**（Unity 标准正向），或明确在 `VividToonCharacterController` 中配置 `m_HeadLocalForward / Right / Up` | 与 `FaceSDF` 水平左右翻转直接相关；朝向配反会导致 Face SDF 全脸反亮或全暗 |
| **骨骼与蒙皮** | 使用 `SkinnedMeshRenderer`（Humanoid / Generic），必须存在稳定的 **`Head` 骨骼** 并绑定至 `VividToonCharacterController.m_HeadBone` | `VividToonCharacterController` 每帧零 GC 上传 `HeadForward/Right/Up` 到 `VividPerObjectBuffer` |
| **BlendShape 法线** | 若面部包含表情 BlendShape，`ModelImporter.importBlendShapeNormals` 设为 `Import`（或 `Calculate`），且 `Read/Write` 在烘焙 UV7 前开启 | 避免表情变形后描边法线错位 |

---

## 3. 拓扑结构与面数预算

| 角色等级 | 推荐三角面预算 | 硬性实时上限 | 校验等级（`ToonCharacterAssetValidator`） |
| --- | --- | --- | --- |
| 主角 / 展示近景 Hero | **40,000 ~ 80,000 tris** | 100,000 tris | `> 100,000` 报 `WARNING` |
| 常规 NPC / 战斗同屏角色 | **15,000 ~ 35,000 tris** | 50,000 tris | — |
| 实时硬性红线（禁止直接入库） | — | **300,000 tris** | `> 300,000` 报 `ERROR` |

**拓扑与 AI 雕刻/手办模型注意事项**：
- **禁止直接将 AI 生成/ZBrush 百万面白模（如 100 万~200 万面、`xatlas` 碎块 UV）投入实时管线**：高密度微三角会造成 PreDepth/Outline 光栅化严重退化（大量 2×2 Quad Helper Lane 浪费）并破坏发丝各向异性高光。
- **面部法线修型（可选推荐）**：面部网格在 DCC 中可使用球面/代理体平滑法线迁移（Normal Transfer），即使关闭 Face SDF 也能消除鼻翼/颧骨畸形阴影。
- **单面/双面策略**：衣服下摆、飘带、发片内侧优先做薄双层实体或显式关闭背面剔除（`_Cull = Off`），但刘海主体建议保留厚度或单面外向法线以保证 `ToonBangDepthPass` 深度稳定。

---

## 4. UV 通道分配契约（`UV0` ~ `UV7`）

| UV 通道 | 用途 | 约束与要求 |
| --- | --- | --- |
| **`UV0` (`TEXCOORD0`)** | 主贴图 UV（BaseMap / Mask / ILM / Normal） | **头发（`ToonBang` / `ToonHair`）必须按发根→发梢拉直排布**（`V = 1` 发根，`V = 0` 发梢；若横排需打开 `_HairStrandAxis`），严禁使用 `xatlas` 碎片 UV，否则 Kajiya-Kay 天使环会碎裂成噪点；**虹膜（`ToonEye` Iris）**以 `(0.5, 0.5)` 为瞳孔中心圆整展开 |
| **`UV1` (`TEXCOORD1`)** | 面部 SDF 正投影 UV 或 360° 无缝圆柱毛发 UV | `ToonSkin` 勾选 `_FaceSDFUseUV1` 时采样对称面部 UV1；`ToonFur` 勾选 `_FurUseUV1` 时采样由 `ToonFurMeshBaker` 生成的 360° 无缝展开圆柱 UV1 |
| **`UV2` (`TEXCOORD2`)** | 毛发梳理流向（`ToonFur` 可选） / 预留 | `ToonFur` 勾选 `_UseUv2CombFlow` 时读取对象空间根→尖切线梳理矢量（`Vector3`），由 `ToonFurMeshBaker` 自动烘焙 |
| `UV3` | 预留（细节贴图 / Lightmap） | 角色可留空 |
| **`UV4` (`TEXCOORD4`)** | **VividRP 蒙皮运动向量硬性保留通道** | **严禁在 `SkinnedMeshRenderer` 网格上写入任何自定义数据到 `UV4`**！VividRP `MotionVectorPass` 与 `ToonOutlinePass` 使用 `TEXCOORD4` 传递 `previousPositionOS` |
| `UV5` / `UV6` | 预留 | — |
| **`UV7` (`TEXCOORD7`)** | **切线空间平滑描边法线（`smoothNormalTS`）** | 由 Unity 内置工具 `ToonSmoothNormalBaker` 自动烘焙生成（菜单 `VividRP/Toon/Smooth Normal Baker` 或右键 Mesh 资产），保证硬边与 UV 接缝处描边零开裂、且支持蒙皮骨骼随动变形 |

---

## 5. 顶点色通道契约（`COLOR`）

所有使用描边或皮肤/头发着色的角色网格推荐写入顶点色（未写入时 DX12 硬件默认回退为 `(1, 1, 1, 1)`，但会丢失微区控制能力）：

| 通道 | 物理/视觉含义 | 推荐赋值参考 |
| --- | --- | --- |
| **`R`** | **描边宽度乘数**（`0.0 ~ 1.0`） | 嘴唇/鼻翼/内眼角/极细饰品 = `0.0 ~ 0.15`；发梢尖端 = `0.15 ~ 0.30`（防黑疙瘩）；脸部外轮廓 = `0.55 ~ 0.75`；躯干/四肢/裙摆 = `0.85 ~ 1.0` |
| **`G`** | **描边视图深度后推乘数**（`_OutlineZOffset` 权重） | 面部五官、口腔、细密褶皱与发丝交叠区 = `0.75 ~ 1.0`（防止反面描边自相交遮挡五官）；外轮廓躯干 = `0.2 ~ 0.5` |
| **`B`** | **固有环境光遮蔽（Intrinsic AO / 阴影偏移）** | `1.0` = 无额外压暗；腋下/发根/裙底深折 = `0.2 ~ 0.6`（在着色器中以 `(color.b - 1.0) * 0.25` 柔和拉向暗面） |
| **`A`** | **发梢染色 / 软过渡权重** | `ToonBang` / `ToonHair`：发根 `0.0` → 发梢 `1.0`（驱动 `_HairTipTintColor` 发梢透肤/渐变染色）；其他部位默认 `1.0` |

---

## 6. 贴图通道打包与 Unity 导入设置契约

| 贴图槽位 | 适用材质 | 色彩空间 | 压缩 / 滤波 / Wrap 规范 | 通道定义 |
| --- | --- | --- | --- | --- |
| **`_BaseMap`** | 全部 5 类 | **sRGB** | BC7 / ASTC，MipMap 开 | RGB 固有色（去光影中性亮度，避免把深黑阴影直接画死在 BaseMap）；A 透明裁切（`_AlphaClip`） |
| **`_RMOMap`** | 全部 5 类（与 VividRP `StandardLit` 统一） | **Linear（`sRGB = Off`）** | BC7 / Linear，MipMap 开 | **`R` = Perceptual Roughness（线性粗糙度 `[0..1]`）**；**`G` = Metallic（金属度 `[0..1]`）**；**`B` = Baked AO（固有环境遮蔽 `[0..1]`）**；**`A` = 预留通道（V1 保持 `1.0` / `255`，预留供后续材质扩展）**。拖入后 `ToonShaderGUI` 自动启用 `_RMOMAP` 关键字，并支持 `Roughness / Metallic / AO` 区间 Remap |
| **`_FaceSDFMap`** | `ToonSkin (Face)` | **Linear（`sRGB = Off`）** | **RGBA8 UNorm（Uncompressed）**，MipMap 关，**`Clamp`** | 少女前线2兼容四通道布局：**`R`** = 面部阴影 SDF（`0` 暗面 → `1` 亮面，绘制单侧受光并由着色器自动镜像）；**`G`** = 鼻梁/鼻尖与下唇**左侧**方向高光 SDF（左缘 `1` → 右缘 `0`，区域外 `0`）；**`B`** = 鼻梁/鼻尖与下唇**右侧**方向高光 SDF（右缘 `1` → 左缘 `0`，区域外 `0`）；**`A`** = 面部阴影有效遮罩（`1` 启用 FaceSDF 阴影，`0` 豁免；旧版 RGB 图自动回退为 `1`）。搭配 `ToonSkin` 的 `_UseFaceNoseLine` 解析鼻尖微影线时，着色器零额外采样复用 `G/B` 在受光高光对侧同步生成柔和鼻侧三角影 |
| **`_SkinMaskMap`** | `ToonSkin` | **Linear（`sRGB = Off`）** | BC7 / Linear，Clamp | `R` = 腮红遮罩；`G` = 唇部/锁骨高光；`B` = 固有 AO；`A` = Rim Light 遮罩 |
| **`_HairMaskMap`** | `ToonBang` / `ToonHair` | **Linear（`sRGB = Off`）** | BC7 / Linear，Repeat(U)/Clamp(V) | `R` = 天使环丝状偏移噪声（0.5 居中）；`G` = 发根 AO；`B` = 天使环纵向衰减带；`A` = 发梢渐变遮罩 |
| **`_LightMap`** | `ToonLit`（可选 ILM 兼容模式，勾选 `_USE_ILM_MAP`） | **Linear（`sRGB = Off`）** | BC7 / Linear | `R` = 高光强度 / 金属遮罩；`G` = 固有阴影 AO（0.5 中性）；`B` = 高光锐度；`A` = Ramp 行号 ID。若同时挂载 `_RMOMap`，由 `_RMOMap` 主导 Roughness/Metallic/AO 细节 |
| **`_RampAtlas`** | `ToonSkin` / `ToonHair` / `ToonBang` / `ToonLit` | **sRGB** | **Uncompressed**，**MipMap 关**，**`Clamp`** | `256 × 16`（或 `× 32`）多行色阶图集；按 `_RampRowIndex` 选择行（例：`0.125` 皮肤、`0.375` 头发、`0.625` 布料、`0.875` 金属） |
| **`_BumpMap`** | 除 Face 外按需使用 | **NormalMap 类型** | `TextureImporterType.NormalMap` | 卡通风格建议保持低强度（`_BumpScale = 0.1 ~ 0.35`）；**面部皮肤禁用高频法线贴图** |
| **`_MatCapMap`** | `ToonLit (Metal)` / `ToonEye` | **sRGB** | BC7，`Clamp` | 球形环境映射图（金属高反差地平线 + 高光点） |

---

## 7. Unity 导入与自动化校验工作流

1. **导入 FBX**：确认 `ModelImporter` 勾选 `Read/Write = Enabled`、`Normals = Import`、`Tangents = Calculate Mikktspace`。
2. **修正贴图导入器**：所有法线图设为 `NormalMap`，所有数据图（`FaceSDF / SkinMask / HairMask / ILM / Metallic / Roughness`）关闭 `sRGB`。
3. **烘焙 UV7 平滑法线**：运行 `VividRP/Toon/Smooth Normal Baker`（或调用 `ToonSmoothNormalBaker.BakeToUv7`），工具自动在归一化包围盒空间内焊点并按面积/夹角加权写入 `UV7`，同时校验 **`UV4` 未被篡改**。
4. **烘焙四通道 Face SDF 与鼻尖微影对齐**：打开菜单 **`VividRP/Toon/Face SDF Baker`**（对应代码 [ToonFaceSdfBaker.cs](../../Editor/Tools/Toon/ToonFaceSdfBaker.cs) / [ToonFaceSdfBakerWindow.cs](../../Editor/Tools/Toon/ToonFaceSdfBakerWindow.cs)），拖入任意角色 Face 网格（自动识别 `UV1/UV0`、3D 鼻尖峰与 Albedo 唇线），实时预览 `-65° ~ +65°` 鼻尖/下唇动态高光与鼻尖小竖影联动效果，并一键导出 Linear `RGBA8 UNorm`（`R/G/B/A`）PNG 贴图与推荐 `_NoseLineCenterUV` / `_FaceSDFFlipX` 材质参数。
5. **烘焙兽耳 / 毛尾 Shell Fur 网格（可选）**：打开菜单 **`VividRP/Toon/Fur Shell Mesh Baker`**（对应代码 [ToonFurMeshBaker.cs](../../Editor/Tools/Toon/ToonFurMeshBaker.cs) / [ToonFurMeshBakerWindow.cs](../../Editor/Tools/Toon/ToonFurMeshBakerWindow.cs)），按 `TailSpine` / `EarPinna` / `PlushTuft` 预设自动执行测地脊柱拟合、360° 无缝圆柱 `UV1`、`UV2` 梳理流向、`COLOR.RG` 毛长/裸肤遮罩与 `UV7` 平滑法线烘焙，并可一键挂载 `VividFurShellRenderer` 与同步推荐 `_StrandTiling`。
6. **挂载角色控制器**：在角色根节点添加 `VividToonCharacterController`，绑定 `m_HeadBone` 与头部三轴朝向，确保运行时零 GC 推送 `VividPerObjectBuffer`。
7. **一键验收体检**：选中角色 Prefab 或场景根节点，执行菜单 **`VividRP/Toon/Audit Selected Character Asset`**（对应代码 [ToonCharacterAssetValidator.cs](../../Editor/Tools/Toon/ToonCharacterAssetValidator.cs)），要求 `0 ERROR` 方可合入正式资产库。

---

## 8. 真实资产诊断对照案例：`gemini.fbx`

在真实二创模型 `gemini.fbx`（约 166 MB，AI 雕刻/手办级网格）接入 `Assets/lookdev/GeminiToon/GeminiToonLookDev.unity` 并实机渲染验证时，`ToonCharacterAssetValidator` 产出了如下逐项体检结果与工程处理结论：

| 规范维度 | `gemini.fbx` 实测现状 | 校验结果 | 实机影响与 DCC 整改建议 |
| --- | --- | --- | --- |
| **面数预算** | `1,295,701` 顶点 / `1,982,474` 三角面（3 个连通块，主体占 97.9%） | **ERROR** | 超出实时上限 6.6×；需在 Blender/ZBrush 中重拓扑至 `50k~75k` 三角面并烘焙低模法线 |
| **五类材质拆分** | `SubMeshes = 1`、单材质 `Material`（全角色焊接成一整块流形） | **ERROR** | 无法独立启用 `ToonBang` / `ToonEye` / `ToonSkin` / `ToonHair`；导致面部只能用低 `_EnvShadowWeight` 弱化阴影，无法获得 Face SDF、高精度刘海投影与刘海眼睛透视。需在 DCC 按 5 类材质拆分子网格 |
| **骨骼与控制器** | `bones = 0`（静态 `MeshRenderer`），原始无 `VividToonCharacterController` | **ERROR / WARN** | 接入时通过 `VirtualHeadAnchor` + `VividToonCharacterController` 补齐了控制器（消除 Error），但仍需绑定人形骨骼（含 `Head` 骨）以支持动画与蒙皮 MotionVectors |
| **导出缩放** | `FileScale = 0.01`，`localScale = (100, 100, 100)`，网格局部高度仅 `0.01155` | **WARN** | 暴露并推动修复了 `ToonSmoothNormalBaker` 的绝对焊点阈值缺陷（现已升级为包围盒归一化焊点，`1.30M` 顶点烘焙耗时 `661 ms`，精准焊出 `990,664` 位置）；DCC 侧仍应在导出前 Apply Scale |
| **UV 布局与 UV7** | 仅 `UV0`（`xatlas` 高密度碎块 UV，接缝重复顶点占比 `23.5%`），原始无 `UV7` | **WARN → PASS** | 碎片 UV 无法形成头发连续天使环；Unity 侧执行 `ToonSmoothNormalBaker` 后已补齐 `100%` 有效 `UV7` |
| **顶点色** | `VertexColors = none`（DX12 默认回退白色） | **WARN** | 实机通过调高 `_OutlineZOffset = 1.8` + `_OutlineColorBlend = 0.48` 缓解了五官/荷叶边描边噪点；正式资产需绘制 `COLOR.RGBA` 精细控宽 |
| **贴图色彩空间** | 内嵌 4 张 `2048×2048` 贴图提取后 `normal/metallic/roughness` 均为 `sRGB=True` | **ERROR → PASS** | Unity 侧修正 `normal` 为 `NormalMap`、`metallic/roughness` 为 `Linear` 后通过；同时调低 `_BumpScale = 0.14` 消除 AI 雕刻高频凹凸高光噪点 |
