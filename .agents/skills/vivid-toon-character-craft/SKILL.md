---
name: vivid-toon-character-craft
description: 在 VividRP 中按《少女前线2：追放》（GF2）次世代风格化 PBR+Toon 品质标准制作、拆分、精修与验收二次元角色及武器模型。优先执行确定性规则脚本 `Tools~/ToonCharacter/Validate-ToonCharacter.py` 强约束物理尺度、面数预算、五类材质拆分、UV0/UV1/UV4/UV7、法线、顶点色、蒙皮与贴图导入边界；再用本 Skill 的工艺规则指导脚本无法判定的造型比例、母体复用与分件策略、微几何取舍、去光影材质分层及多视角闭环迭代。用于 AI 3D 角色生成后精修、外部角色/MMD 资产接入 VividRP Route A 与迭代验收；不用于通用场景道具、Shader 开发或 PIX 性能分析。
---

# VividRP / GF2 风格化角色制作与验收工作流

核心原则：**凡是能用确定性规则量化的边界，一律由脚本拦截（`0 ERROR` 为硬门禁）；本 Skill 只承载脚本无法判定的造型、工艺取舍与闭环迭代决策。**

- 规则检查器 CLI 契约、22 条规则阈值与 JSON Schema 见 SSOT：[Tools~/ToonCharacter/README.md](../../../Tools~/ToonCharacter/README.md)
- VividRP Route A 渲染契约（Stencil、刘海投影、眼睛透视、Surface Ink、烘焙工具）见：[ToonCharacterAssetSpec.md](../../../Documentation~/Material/ToonCharacterAssetSpec.md)
- 实测 GF2 量化参考、Blender/AI 分件工艺细节与 5 视角视觉评审量表见：[modeling-and-iteration-guide.md](./references/modeling-and-iteration-guide.md)

---

## 1. 硬门禁优先：脚本检查命令

每次模型导出、精修或接入 Unity 后，**必须先跑检查脚本**；存在任何 `ERROR` 时**禁止**直接调材质/灯光“凑画面”，必须先按 `findings[].fix` 回 DCC 或导入器修完再重跑。

```powershell
# A. 检查 DCC / AI 导出的整人 .glb / .gltf / .obj（或模块化目录）
python -X utf8 ./Tools~/ToonCharacter/Validate-ToonCharacter.py <path_to_asset> --profile gf2-hero --json

# B. 检查单个正在迭代的 AI 部件（头发 / 上衣 / 靴子 / 武器）
python -X utf8 ./Tools~/ToonCharacter/Validate-ToonCharacter.py <path_to_part.glb> --profile part

# C. 离线检查 Unity 角色目录（.mat + .meta + 贴图像素去光影/RMO 校验）
python -X utf8 ./Tools~/ToonCharacter/Validate-ToonCharacter.py <unity_char_dir> --profile gf2-hero

# D. 联机深度检查 Unity Prefab / 场景角色（需运行中的 Unity Editor + unity-cli）
python -X utf8 ./Tools~/ToonCharacter/Validate-ToonCharacter.py `
  --unity-project $project --prefab Assets/lookdev/<Char>/<Char>.prefab --profile gf2-hero
```

- 目标资产达到最终合入标准前，使用 `--fail-on-warn` 复核每一条 `WARNING`，确认均为有意识的艺术/LookDev 例外（如静态 LookDev 无蒙皮）而非制作疏漏。

---

## 2. 脚本无法约束的 5 条核心制作工艺（提示词强规范）

### 2.1 禁止“整人一坨生成”：坚持「标准化母体 + 分件组装」
- **头部与素体复用标准化母体**：优先基于已验证的 A-Pose 素体、人形骨架与头部五官母体（含 5 层眼睛、标准 `UV1` 与 `Face SDF` 基线），通过 BlendShape / 晶格形变与妆容贴图迭代角色特征，不要让端到端 AI 从零生成带眼眶和嘴腔的脸部拓扑。
- **外装与道具独立分件生成再归位**：将角色拆为 `HairBangs`、`HairBack`、`Top`、`OuterSkirt`/`InnerSkirt`、`Sleeve`、`Boots`、`Cape`、`Weapon` 分别生成高模参考，再在 DCC 中对齐素体坐标系、重拓扑并按真实材质大类拆分（同一张贴图上的「白色绸缎 / 哑光布料 / 高光皮革 / 漆皮高跟 / 金属扣」必须拆成独立 SubMesh 或对象，严禁混进同一个 `Cull=Off` 材质）。

### 2.2 实体微几何 vs 贴图表达的工艺裁决
不要把细节全推给法线贴图，也不要全局乱细分：
- **必须做真 3D 实体（`3~4mm` 边长精度）**：纽扣、皮带扣/靴扣、螺旋编绳、胸口多面宝石、衣领与裙摆折边厚度、独立鞋跟、立体卷翘睫毛与独立眉毛。优先由程序化脚本从参数化微件库沿服装边缘曲线排布，而不是让 AI 硬雕。
- **使用低面插片 / 高频平铺条带**：毛领/毛尾采用放射状错层低面毛片（约 `15~25` 面/片）+ 顶点色根部 AO；蕾丝与花边采用极简窄条带 + 高频重复 `UV0`（配合 `512²` 独立无缝贴图），不挤占主服装 `2048²` 图集。
- **交给 PBR Normal + RMO 表达**：织物细纹、皮革颗粒、车缝线压痕、金属拉丝。

### 2.3 按部位差异化的法线与顶点色“美术意图”
脚本只验证数值范围与非平坦性，**具体落笔位置必须服从以下艺术语义**：
- **法线策略**：`Body` / `Cloth` / `Weapon` 严守写实几何法线，让 PBR 褶皱与皮革高光忠实受光；仅 `Face` 做局部平滑法线修型并配套四通道 `Face SDF`（含鼻梁绿/蓝方向高光与下唇高光）。**在 VividRP 中，双面 `ToonHair` 着色器会执行 `normalWS * faceSign`，严禁将大面积内翻的球面法线直接覆盖到双面头发 `NORMAL`**——头发光照法线保持与面朝向一致，平滑描边方向一律写入 `UV7`。
- **发片造型**：头发必须做成有截面厚度的条带发束（每束约 `60~120` 面），拒绝实心头盔块；`UV0` 或专用 `UV1` 沿发根→发梢拉直对齐以保证 Kajiya-Kay 天使环连续不断裂。
- **逐顶点描边线宽（`COLOR.r`）**：
  - **脸部**：鼻翼、嘴唇边缘、内眼角、下眼睑收细至 `0.0`，颧骨与下颌外轮廓平滑过渡至 `0.55~1.0`；
  - **头发**：发梢尖端与发根收细至 `0.0~0.25`（防黑疙瘩），中段外剪影保持 `0.6~1.0`；
  - **布料**：内褶与密集小扣件 `0.1~0.5`，外轮廓 `0.8~1.0`；
  - **眼白/虹膜/睫毛/眉毛/指甲**：保持 `0.0` 或关闭 `VividToonOutline`。

### 2.4 去光影（De-lighting）与语义分区材质
- **纯净 Albedo**：主色图只表达中性漫反射固有色，严禁保留 AI 生成自带的定向阴影黑斑、环境高光或死黑褶皱；所有压暗迁移至 `RMO.B (AO)`、实时光照、GTAO 与 `ShadowTint` / `Ramp`。
- **先语义分割，再生成 PBR 通道**：先按材质语义区分「丝绸/绸缎、哑光织物、高光皮革、漆皮、拉丝金属、裸肤、透肉丝袜」，分别设定 `RMO`（`R=Roughness, G=Metallic, B=AO`）合理物理区间，再按大类配独立 `Cull` 与材质预设（如 `ToonLit` 的 `Cloth / Silk / Metal / Stocking`）。

### 2.5 视觉与数据双闭环迭代流程
每轮迭代严格按以下顺序收敛，单轮只改被定位的部件或通道：
1. **阶段 1（DCC / 部件级）**：每个新生成或修改的部件先跑 `--profile part` 清零结构错误（缩放、退化面、UV0、法线、面数）。
2. **阶段 2（装配级）**：整人合模后跑 `--profile gf2-hero`，确认 `0 ERROR`、5 类角色与眼部 5 层（含 `15~120mm` 刘海-眼球间隙）就绪，烘焙 `UV7` 平滑法线与 `Face SDF`（或导入官方 SDF）。
3. **阶段 3（Unity LookDev 实机级）**：导入 Unity 后先跑 `--unity-project ... --prefab ...` 验明贴图导入器（Linear/NormalMap/Clamp/Uncompressed）与 `VividToonCharacterController` 无误，再按 [modeling-and-iteration-guide.md](./references/modeling-and-iteration-guide.md) 固定 5 机位拍图检查（正面全身 / 背面 / 3/4 侧光脸部特写 / 逆光轮廓与毛领 / 描边 Debug），按视觉缺陷清单定向回修，不靠极端光照参数掩盖资产问题。

---

## 3. 安全与交付约束

- 操控 Unity Editor 场景、烘焙或截屏时遵循 `unity-cli` 规范：始终传 `--project-path`，先记录 Console 游标，不清空控制台，结束后检查新增 Error。
- 严禁手改或伪造 `.meta` 文件；贴图导入器配置一律通过 Unity `TextureImporter` 生效。
- 每次迭代交付时必须同时报告：**规则脚本结果（status / score / 0 ERROR 确认）**、**修改的部件/贴图列表**，以及 **5 视角视觉检查中已验证项与遗留项**。
