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
| `UV5` (`TEXCOORD5`) | 可选表面笔画，四分量浮点 | `ToonLit`、`ToonBang`、`ToonHair` 开启 Surface Ink 后使用。详见下方烘焙流程 |
| `UV6` (`TEXCOORD6`) | 可选发束曲线，三分量浮点 | `ToonBang`、`ToonHair` 的 Curved Strips 需要与 UV5 配套烘焙。关闭时保留原有数据 |
| **`UV7` (`TEXCOORD7`)** | **切线空间平滑描边法线（`smoothNormalTS`）** | 由 Unity 内置工具 `ToonSmoothNormalBaker` 自动烘焙生成（菜单 `VividRP/Toon/Smooth Normal Baker` 或右键 Mesh 资产），保证硬边与 UV 接缝处描边零开裂、且支持蒙皮骨骼随动变形 |

---

### 4.1 表面笔画

适合跟随表面移动的发束分线、衣领缝线。原有倒壳外扩可以独立保留。只在需要内线的材质上打开 **Surface Ink (UV5) → Enable Surface Ink**，对应本地关键字 `_TOON_SURFACE_INK`。复制材质后也可以调用 `ToonMaterialUtility.SetupToonMaterial` 同步关键字。生成 Player 时要包含实际开启该变体的材质。

1. 在 Assets 下用 **Create → VividRP → Toon → Surface Ink Baker** 建立配方，引用可读且 UV5 空闲的原网格。
2. 每笔填一个导入后顶点索引 `seedVertex`，选取按三角形索引连通的整片。沿 U 或 V 填至少两个有序 UV0 控制点，选定轴必须严格递增或递减。方向决定起收笔。配方使用原始 UV0，材质贴图的平铺和偏移不会移动内线。
3. `width` 是该笔线宽倍率，`flow` 控制墨量。在配方组件的上下文菜单执行 **Bake New UV5 Mesh and Ink Profile**。将生成的网格副本和 Profile 分别赋给渲染器与材质。每次烘焙都会生成新资产，修改后记得切换引用。保留原始网格、骨权重、表情和 UV4、UV7。
4. 用 `_InkWidth` 指定参考屏高下的整笔宽度，用 `_InkTaperStart`、`_InkTaperEnd` 调节起收笔的长度比例。`_InkColor.a` 控制整笔透明度。Profile 是带 mip 的 256 × 1 线性钳制纹理，R 为笔压，G 为墨量，B 为干笔遮罩，白色代表保留。用 `_InkDryness` 控制 B 的影响。未指定 Profile 时使用白色。

| UV5 分量 | 含义 |
| --- | --- |
| x | 按 UV0 折线弧长归一化的笔画坐标。笔端外继续外推到 0 以下或 1 以上 |
| y | 横向有符号坐标，中心为 0。先求屏幕导数再估算像素覆盖 |
| z | 线宽倍率。未标记岛整片为 0 |
| w | 墨量倍率，范围 0 至 1 |

同一连通片只能用此工具烘一笔。工具不合并重合顶点。重叠 UV、分叉或多笔穿过同一三角形时，应先在 DCC 划独立线带，或直接输出上述通道。稀疏网格上的折线会受原三角形限制。优化、重新导入或换 LOD 后检查顶点索引、UV5 精度及有效笔画区域。开启后材质审计会检查通道维度。

表面笔画在 Toon Forward 内以线性颜色合入，之后仍走角色染色、受击、预曝光和雾。线宽跟随全局与角色倍率、参考分辨率及材质距离曲线。笔画复用原来的表面深度和速度，无需额外的模板位或全屏 Pass。

**近景笔画稳定性**。在 ToonBang 或 ToonHair 的 Surface Ink 中调 **Close-up Pan Stability** (`_InkMotionStability`，默认 0)。启用投影抖动时，前向 Pass 用两帧无抖动相机矩阵和对应的物体变换计算同一表面点的屏幕位移。相机与角色同步平移时，两者的位移相互抵消。动态发束需要打开 SkinnedMeshRenderer 的 **Skinned Motion Vectors** 并为 Unity 保留 UV4。没有上一帧蒙皮流时，只能跟踪物体变换和相机运动。

只沿笔画法向补偿时间累积造成的滞后。笔压、干笔和收笔仍按原弧长取样。相对静止时没有前移，快速摆动时前移平滑归零，覆盖滤波继续生效。前移量按输出与渲染分辨率的实际比例过渡。NativeAA 的前移截止速度为每帧 1/3 个渲染像素，TSR Balanced 约为 0.20 个。Balanced 近景中，动态发束的三角滤波半径在相对静止时为 0.84 个渲染像素，随慢移收至 0.75 个。发束继续加速时，半径逐渐回到 0.84 个，在每帧 0.20 个渲染像素处完成过渡，抑制快速扫过像素时的闪烁。

相机与发束缓慢相对平移时，Balanced 近景对实线使用 0.75 个渲染像素的三角滤波半径。沿笔画方向将纹理采样范围最多放大至 2 倍，保持笔刷的三线性过滤、弧长与收笔位置。稳定性开满时，每帧相对位移从 0.002 增至 0.006 个渲染像素的过程中逐步启用微移调整，前移量最多减少 37.5%。速度达到每帧 0.03 个渲染像素时恢复原有前移量。三角滤波半径与笔刷采样范围在每帧 0.03 至 0.045 个渲染像素之间平滑恢复原有响应。

有上一帧蒙皮数据时，按当前投影将顶点形变量换算为渲染像素。为容忍数值误差，局部形变达到每帧 0.000125 个渲染像素时，该顶点完全恢复原有的摆动响应。

TSR 放大时，近景发丝按笔刷的干笔系数 `lerp(1, 笔刷蓝通道, _InkDryness)` 处理断墨。系数从 0.4 降到 0.2 的区间内，滤波半径逐渐向 1.35 个渲染像素过渡，墨量乘数随之提高。Balanced 稳定性开满时最多增加 35%。采样后的零墨量保持透明，系数大于等于 0.4 的笔画保持原有墨量。

在 Balanced 近景且稳定性开满时，发束摆动沿用原有的补墨权重。缓慢平移会扩大纹理采样范围，带入两侧墨色，因此随微移权重将补墨上限从 35% 平滑降至 31%。其他放大倍率和稳定性设置下，补墨量还会随三角滤波的混合权重变化。刚体和蒙皮发束共用补墨规则。笔刷纹理、弧长和设定线宽不变。NativeAA、衣领笔画和 GPU 轮廓不使用这项调整。

参数归零、关闭投影抖动或使用 Force No Motion 时保留原始方盒覆盖率。稳定性与下方的正面下颌减重均按视场角归一化距离计算，从描边 Volume 的近距阈值开始减弱，在 1.5 倍近距处关闭。

**低权重发丝**。上面的半径和前移量适用于常规笔画。用 `_InkVertexWidth` 在白色与顶点 R 之间插值得到有效宽度权重。权重从 0.56 降至 0.44 时，逐渐改用细发响应。Balanced 近景且稳定性开满时，细发在实线与断墨段共用 0.98 个渲染像素的滤波半径，保留原前移量的 80%。这可以减少发梢反向和跨过断墨段时的线宽跳动。边缘覆盖率最多补偿 0.0475。按上一步的干笔系数，0.30 以下再乘 1.23，0.95 以上乘 0.98，中间平滑过渡。原本完全透明的断墨保持透明。无需重画笔刷或指定左右方向。

**远景减重**。材质的 **Distance Falloff** (`_InkDistanceFalloff`) 单独控制附加笔画。0 沿用原有线宽。以描边 Volume 的近距阈值为起点，用相同的视场角归一化距离计算超出比例 `e = max(距离 / 近距 - 1, 0)`。附加线宽倍率为 `1 / (1 + falloff × e² / (e + 0.15))`。近距保持笔压，拉远后逐渐减细。线宽小于一像素时由覆盖率控制明暗，不套用外扩的最小光栅宽度。优先调发丝，再调衣领与下颌。

**平滑发束**。在配方开启 **Fit Curves**，选择物体空间拟合平面的法线。正面朝 Z 的发片可用默认值。**Smoothing Radius** 是相对于首尾投影弦长的局部拟合半径，**Tip Inset** 是在发片可用长度内提前收笔的比例。生成网格后，在对应的头发材质开启 **Curved Strips (UV6)**。关闭时请换回原 UV5 网格。已有 UV6 的网格、出入同一片多次的笔画、沿弦方向折返的中心线都需要先整理或拆片。拟合只改变发片上的笔画，不改变网格轮廓或顶点位置。

烘焙在静止姿势求笔画与三角形边的交点，局部二次拟合得到 `v = f(u)`。UV5.y 存 `v - f(u)`，UV6.xyz 存 `(u, f'(u), u × f'(u))`。插值后给 UV5.y 加 `0.5 × (UV6.z - UV6.x × UV6.y)`，再求导和覆盖率。UV5.x 在截短的笔端局部调整，使起收笔落在发片以内，尽量保留笔身飞白的位置。不要将这套 UV 压成低精度再检查细线。

Toon Forward 和 GBuffer 使用 `ZTest Equal`。预深度、GBuffer、运动矢量和 Forward 须保持一致的顶点变换与编译选项。D3D12 下这几条路径都使用 DXC。验收时同时检查 Player 的正面和斜视镜头，深度不一致时可能只有转动后才出现三角形黑斑。

### 4.2 Kuro 对照场景和局部下颌实验

若宿主包含 `Assets/lookdev/KuroLookDev/KuroLookDev.unity`，单独打开该场景并保存原有编辑，再从 **VividRP → Toon → Build Kuro Ink Comparison** 建立独立目录。生成器绑定这版静态网格的拓扑。三个副本使用同一个特写机位，保留原场景抗锯齿设置。

- `A_Hull` 保留原材质和网格。
- `B_SurfaceInk` 打开刘海与衣领笔画。配方保存在同目录，便于修改和重新烘焙。
- `C_GPUJaw` 在 B 基础上叠加 `Kuro_Jaw_GPU`。切换对象可查看下颌差异。原外扩提供底线。

单独打开已保存的 `C_GPUJaw`，执行 **VividRP → Toon → Build Kuro Ink Refinement**。在新目录下生成 `Kuro_Refined` 场景、刘海配方和曲线网格以及三份材质。对照时沿用 C 的相机和原有底线。刘海、衣领、下颌的 Distance Falloff 分别为 0.8、0.58、0.64。刘海的拟合半径为 0.07，收笔内缩 0.025。新场景仍引用原对照目录里的 Profile、衣领网格与下颌条带，请一起保留。

单独打开已保存的 `Kuro_Refined`，执行 **VividRP → Toon → Build Kuro Ink Balance**。新目录下的 `Kuro_Balanced` 仅替换刘海、GPU 下颌两份材质，继续引用上一版的曲线网格、笔刷和衣领。刘海的 Close-up Pan Stability 取 1，下颌的 Front Close-up Opacity Reduction 取 0.18。两项归零可对照 `Kuro_Refined` 的材质响应。

在 `Kuro_Jaw_GPU` 的探针上调 **Stability**。0 按原投影弧长取笔压。优化场景用 0.95，按固定射线编号稳定笔压位置，对相邻投影交点做五点对称平滑并固定首尾。局部采样间隔和镜头投影共同约束位移，1440 高画幅上限为半个像素，其他分辨率等比例缩放。保留所选边的深度，不跨帧混合，也不需要为每个相机分配历史缓存。

下颌材质的 **Outward Fraction** 为 0 时，笔带以轮廓为中心。接近切线的脸面会遮挡内半边，换边时露出的宽度也会改变。优化场景取 1，把可见笔幅放到轮廓外侧，并将峰值宽度从 3.1 调到 2.3。偏移量跟随实际笔压，收尖时回到轮廓线上。保留原深度偏移和深度测试，前景物体仍能挡住笔画。

**Front Close-up Opacity Reduction** (`_InkFrontRelief`，默认 0) 控制近景正面的下颌减重。`Kuro_Balanced` 取 0.18，最多降低 18% 的不透明度。逐点比较观察方向与 Kuro 面部局部 +Z 轴，常规过渡在夹角小于约 8° 时充分生效，超过约 14° 时不再减重。

正面特写时，GPU 笔带与脸部外扩重叠，换边会改变露出的宽度。启用投影抖动和超分辨率时，放缓正面减重随视角的变化。完整的减重过渡从约 16.3° 开始，转到约 8.1°时完全生效。当材质参数达到 0.18 且输出高度至少为渲染高度的 5/3 时，可以达到最大权重。权重在约 15° 至 24° 之间淡出，也会随视场角归一化距离从 Volume 近距的 0.35 倍到 0.65 倍淡出。

按同一权重混入半径为 0.75 个渲染像素的三角滤波。从约 11.5° 转向正面时，这项覆盖率调整逐渐减弱。小于约 8.1° 时恢复原有方盒覆盖。覆盖中心最多向内收 0.04 个渲染像素，在收尖处或外移比例为零时不偏移。边缘覆盖率最多补偿 0.02625。GPU 选边、笔压坐标、笔带几何与深度测试不变。使用 NativeAA、关闭投影抖动或将减重参数设为零时，仍用方盒覆盖和原有减重曲线。

**顶点色下颌**。当特写调整随距离淡出，正面近景中减细的笔带会逐渐启用另一项补偿，减少脸部外扩在不同 TSR 相位遮住的墨量差异。有效宽度权重从 1 降至 0.85 时逐渐生效。Balanced 下，外移比例为 1、减重参数达到 0.18 且补偿完全生效时，使用同一半径 0.75 的三角滤波，覆盖中心最多向外移 0.25 个渲染像素，收尖处随笔压回到原轮廓。为抵消露出的墨量，覆盖宽度乘 0.97，不透明度乘 0.95，取消额外的边缘覆盖率补偿。选边、深度和笔带几何保持不变。距离从 Volume 近距到其 1.5 倍时平滑退出。全白、未启用顶点色控宽或外移比例为零时沿用原有响应。

想单看 GPU 笔带时，在 C 场景中给 `Kuro_Face` 指定一份独立的材质副本，关闭该副本的 `VividToonOutline` Pass，再切换 `Kuro_Jaw_GPU`。此操作也会关掉脸部其他位置的外扩，只比较下颌区域。不要修改原角色的共享材质。

下颌实验只针对 Kuro 的刚性头部和正面左右约 30°。离线只在此资产配对同位置接缝，保留两个相反方向的半边。每相机一次计算派发根据邻面朝向选边，以 128 条射线取外缘，累加投影弧长。现有 Toon Outline 列表绘制一条带，做深度测试，不写深度、模板或独立速度。超出候选容量或有射线无交点时整条附加笔带回退到外扩。多层轮廓、蒙皮与表情变形、任意侧脸及通用轮廓时序跟踪不在该样例覆盖范围。

### 4.3 在 Rendering Debugger 对照描边

打开 **Window → Analysis → Rendering Debugger → Rendering → VividRP Debug → Debug View**。将 **Category** 设为 **Toon Outlines**，保留 **Channel → RGB**、**Display Mode → Fullscreen** 和 100% 不透明度。在 **Outline View** 选择观察方式。

| 模式 | 画面与用途 |
| --- | --- |
| Compare (TSR Final) | 直接比较两张完整的 TSR 成片。拖动 **Hull / Ink Split (%)**，左侧为外扩，右侧为外扩加表面笔画和 GPU 轮廓。0% 全手绘，100% 全外扩，端点隐藏分界线。 |
| Compare (Wipe) | 默认白底同帧划分。左侧为原有法线外扩，右侧为完整手绘描边。拖动 **Hull / Ink Split (%)** 逐根检查刘海，0% 全手绘，100% 全外扩。 |
| Side by Side | 左右各放一张等比例缩小的完整画面，便于核对造型和左右主笔。 |
| Baseline (Hull) | 仅显示当前网格的外扩底线，保留顶点红通道、材质宽度与距离衰减。 |
| Hand Drawn (All) | 在底线上合成表面笔画和 GPU 轮廓，白底显示全部线条。 |
| Added Ink Only | 显示完整覆盖率减去外扩覆盖率的正差。白色表示没有新增覆盖，重合的实线不会重复计入。 |
| Stroke Sources | 深灰为外扩，蓝色为刘海、衣领等表面笔画，朱红为 GPU 轮廓。 |
| Added Ink on Scene | 在原成片上用青色标出表面笔画，橙色标出 GPU 轮廓，外扩底线保留原色。 |

**Compare (TSR Final)** 适用于开启 TSR 的单目 SDR 相机。在播放模式或 Player 中，对直接输出到主屏幕的游戏相机，可用鼠标左键拖动青色分界线。在场景视图、离屏渲染或需要精确定位时使用面板的百分比。它为外扩额外渲染一次完整场景，保留同一帧的姿态、相机、抖动相位及后处理，各自维护时域历史。分界线仅参与最终合成，移动它不会重置历史。进入后先让新建的外扩历史积累几帧。若任一路未执行 TSR 或尺寸、相位不一致，原样显示主相机画面。此模式始终全屏原色显示，保留其他视图的通道、透明度和布局设置。比较结束后退出以释放额外的渲染目标和 TSR 历史。

其他模式下，切换 **Channel** 可在黑底单独观察覆盖率。Red 对应外扩底线，Green 对应表面笔画，Blue 对应 GPU 轮廓，Alpha 对应三者合成。切回 RGB 恢复白底比较。**Display Mode → Slider (Split Compare)** 的分界线比较成片与调试画面，独立于外扩与手绘之间的分界线。也可用 **Overlay (PiP)** 或降低 **Opacity** 对照原画。将 **Category** 或 **Outline View** 切回 **None** 退出。

调试需要启用图中的 `ToonOutlinePass` 和 Volume 的描边开关。除成片比较外，在游戏相机或场景视图中，调试时额外分配一张渲染分辨率的 RGBA8 纹理，用两组 Renderer List 在当前深度上重绘覆盖率。两边共享姿态、遮挡和采样相位。白底图使用时域重建前的单帧覆盖率，抵消投影抖动的偏移后增强显示对比度，便于辨认淡笔。外扩基线和手绘视图都反映材质的近景细线设置。检查 TSR 后的闪烁、墨色或光照请选择 **Compare (TSR Final)**。

基线始终沿用当前资产。若已修改 `COLOR.r`，基线也会带上新的宽度分布。需要核对改色前的原始模型时请用 `A_Hull`。在该场景中新增覆盖应全白，`B_SurfaceInk` 应可见蓝色笔画，`C_GPUJaw` 才增加朱红下颌线。调试视图不会替资产生成笔画，也不会改写材质或网格。

## 5. 顶点色通道契约（`COLOR`）

所有使用描边或皮肤/头发着色的角色网格推荐写入顶点色（未写入时 DX12 硬件默认回退为 `(1, 1, 1, 1)`，但会丢失微区控制能力）：

| 通道 | 物理/视觉含义 | 推荐赋值参考 |
| --- | --- | --- |
| **`R`** | **描边宽度乘数**（`0.0 ~ 1.0`） | 嘴唇/鼻翼/内眼角/极细饰品 = `0.0 ~ 0.15`；发梢尖端 = `0.15 ~ 0.30`（防黑疙瘩）；脸部外轮廓 = `0.55 ~ 0.75`；躯干/四肢/裙摆 = `0.85 ~ 1.0` |
| **`G`** | **描边视图深度后推乘数**（`_OutlineZOffset` 权重） | 面部五官、口腔、细密褶皱与发丝交叠区 = `0.75 ~ 1.0`（防止反面描边自相交遮挡五官）；外轮廓躯干 = `0.2 ~ 0.5` |
| **`B`** | **固有环境光遮蔽（Intrinsic AO / 阴影偏移）** | `1.0` = 无额外压暗；腋下/发根/裙底深折 = `0.2 ~ 0.6`（在着色器中以 `(color.b - 1.0) * 0.25` 柔和拉向暗面） |
| **`A`** | **发梢染色 / 软过渡权重** | `ToonBang` / `ToonHair`：发根 `0.0` → 发梢 `1.0`（驱动 `_HairTipTintColor` 发梢透肤/渐变染色）；其他部位默认 `1.0` |

### 5.1 在模型上标记描边宽度

用材质 **Outline Width at Vertex R = 1** 设定参考线宽，用网格的 **COLOR.r** 分配轻重。例如线宽设为 2 px，R 为 1、0.5、0 的区域分别按 2、1、0 px 外扩，然后再应用角色全局倍率、屏高和距离衰减。希望一侧加粗时，先提高材质线宽上限，再收细另一侧。主导方向指模型上哪一侧的线更重，随模型移动和转身。外扩方向仍由 UV7 平滑法线决定。

近景侧发或衣肩出现断线时，在 ToonBang、ToonHair 或 ToonLit 材质的 **Inverted Hull Outline → Thin Line Raster Width (px)**（`_OutlineThinLineWidth`）调节外扩的采样宽度。默认 1.08，范围 0 到 1.5，单位是 TSR 重建前的渲染像素。设为 0 可对照旧效果。检查时固定相机，在 **Hand Drawn (All)** 看断点，再用 **Compare (TSR Final)** 观察移动时的墨色。

细线会适当加宽外扩几何，并按原线宽降低不透明度，保留顶点色的轻重。宽于设定值的线条保持原宽，接近零的笔尖限制扩张幅度，R 为 0 仍不绘制。保护强度随视场角归一化距离平滑减弱，从 1.5 倍近距到 2.25 倍近距逐渐退出。它只调整外扩底线，保留面部皮肤、表面笔画的断墨及 GPU 轮廓设置。

如果静止时细线连续，跟拍时却明暗跳动，请检查 `ToonOutlinePass` 的 **MotionVectors (R, A1)** 输入。它应复用同一相机的 `MotionVectorPass.m_MotionVectorTexture`，让外扩像素把自己的运动写入第二个颜色附件。光照子图可使用已有的 **MotionVectors (R)** 输入。保持光照前的运动矢量读取连线不变。未连接时仍可单目标绘制，但 TSR 可能沿背景运动重投影细线。蒙皮网格需启用 **Skinned Motion Vectors** 并保留 `TEXCOORD4`。

`ToonSkin` 的 **Face** 模式保留描边下方已有的运动矢量，避免下颌矢量线和外扩线交接时切换运动来源。**Body**、**Stocking**、头发和服装仍写入外扩轮廓自身的运动。该选择只作用于第二个颜色附件，不改变顶点色线宽、笔锋或距离衰减。

**TSR Balanced** 会利用上述运动矢量稳定近景细发。启用细线保护的 `ToonHair` 和 `ToonBang` 会标记屏幕上正在移动的细线。标记跟随线宽和覆盖率，反转顶点色权重后同样生效。亚像素摆动时降低单帧采样的影响。快速步行时，在轮廓和邻近表面的速度接近、历史仍有效的区域内，优先采用轮廓速度并限制历史权重。遮挡、明显色差和相机切换仍会触发历史拒绝。

此路径在描边绘制时增加一张渲染分辨率的临时 R8 附件，并将 TSR 的临时细几何覆盖纹理从 R8 扩为 RG8。无需额外绘制或持久历史。未连接运动矢量、设备不支持三个颜色附件或所需格式时，仍沿用原来的路径。**Compare (TSR Final)** 左侧的外扩参考相机也保留原来的重建方式。检查动态效果时看右侧成片，白底线稿只反映重建前的覆盖率。

1. 在 Project 选一个可读 Mesh，或在场景中选带 MeshRenderer 或 SkinnedMeshRenderer 的对象。打开 **Tools → VividRP → Toon Outline Width (Vertex R)**。支持 float4、RGBA32 和无顶点色的网格。缺色时从白色开始。不要对 ToonFur 使用，毛发长度占用 R。
2. **Heavy side** 是网格局部空间方向，例如 (1, −1, 0) 偏向 +X 和 −Y。**Reverse Direction** 对调轻重。沿此方向投影所有静止姿态顶点，**Transition / Span** 是居中渐变区占投影跨度的比例。两侧用 Opposite 和 Heavy Side 指定权重，以平滑曲线连接。垂直于平面网格且投影无跨度时用中点值。
3. 默认 **Multiply Source R** 将权重乘原始 R 后限制在 0～1，保留已有的发梢渐细和零宽区域。关闭后直接写入权重。只想手绘时，选 **Copy & Paint Without Gradient**。保存到新 .asset，场景模式会替换当前实例的网格引用，可撤销。重新应用渐变会从原始网格开始，覆盖副本上的局部手绘。
4. 场景模式中点 **Paint in Scene View**，设置目标 R、强度和世界空间半径，左键拖动。青色表示细，橙色表示粗。画笔以命中的三角形为起点，在半径内沿相连顶点扩散，同位置接缝相通。小笔刷内没有顶点时要放大半径。笔画按次保存到副本，可撤销。结束时点 **Finish Editing Copy** 并保存场景。原网格、GBA、UV、骨权重和表情数据保持不变。

ToonLit、ToonBang、ToonHair 的 **Surface Ink → Vertex R Width Influence**（`_InkVertexWidth`）默认为 0。设为 1 时，UV5 笔画宽度额外乘以插值后的 R。中间值按 `lerp(1, R, influence)` 混合。它只调线宽，起收笔、笔压曲线、干笔遮罩和墨量仍分别由配方与材质控制。重新烘焙 UV5 时，请从已有宽度标记的网格生成，或在最终 UV5 网格上绘制。

### 5.2 Kuro 左右主笔对照

单独打开已保存的 `Kuro_Balanced.unity`，执行 **VividRP → Toon → Build Kuro Vertex Width**。在新目录中切换 `Kuro_Left`、`Kuro_Right`，两者共用材质、机位和笔刷，只反转刘海、服装和面部的 R 渐变。Kuro 正面视角中，网格 +X 对应画面左侧。

GPU 下颌示例离线保存脸部每条候选边两端的 `R − 1`，旧数据为 0，等价于白色。命中后按透视校正的边内参数插值，由下颌材质的 **Face Vertex R Width Influence** 控制强度。编辑 `Kuro_Face` 后，在子对象 `Kuro_Jaw_GPU` 的 ToonJawContourProbe 组件菜单执行 **Refresh Kuro Face Widths**，再保存场景。仅适用于前述刚性 Kuro 面部拓扑。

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
