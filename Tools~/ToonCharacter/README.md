# VividRP / GF2 Toon Character Asset Validator

`Validate-ToonCharacter.py` 是面向 VividRP Route A 与《少女前线2：追放》（GF2）品质基准的**离线 + 联机角色资产硬规则检查器**。它以确定性数值门槛锁死可机检的制作边界，并输出结构化 JSON（含 `rule`、`metric`、`threshold` 与可执行 `fix` 指令），供 AI 建模/精修 Agent 与美术管线形成自动化闭环。

配套制作工艺与不可脚本化审美/迭代指南见 Skill：[vivid-toon-character-craft](../../.agents/skills/vivid-toon-character-craft/SKILL.md) · VividRP Route A 资产规范见 [ToonCharacterAssetSpec.md](../../Documentation~/Material/ToonCharacterAssetSpec.md)。

## 1. 快速用法

```powershell
# 1) 检查 DCC / AI 导出的 .glb / .gltf / .obj
python -X utf8 Tools~/ToonCharacter/Validate-ToonCharacter.py path/to/character.glb --profile gf2-hero

# 2) 检查单个模块化 AI 部件（头发 / 服装 / 武器，跳过全身比例与五类角色强制要求）
python -X utf8 Tools~/ToonCharacter/Validate-ToonCharacter.py path/to/weapon.glb --profile part

# 3) 离线检查 Unity 角色目录（.mat YAML + .meta 导入器 + 贴图像素去光影/RMO 校验）
python -X utf8 Tools~/ToonCharacter/Validate-ToonCharacter.py E:\VividRP_Reborn\Assets\lookdev\LisbethLookDev

# 4) 联机深度检查 Unity Prefab 或场景对象（需 Editor 运行且连接 unity-cli）
python -X utf8 Tools~/ToonCharacter/Validate-ToonCharacter.py `
  --unity-project E:\VividRP_Reborn `
  --prefab Assets/lookdev/LisbethLookDev/Lisbeth_GFL2_LookDev.prefab `
  --profile gf2-hero --json --report Temp~/toon_audit.json

# 5) 严格门禁模式（任意 Warning 也返回退出码 1）
python -X utf8 Tools~/ToonCharacter/Validate-ToonCharacter.py path/to/character.glb --fail-on-warn
```

退出码：`0` = PASS / WARN（0 ERROR）；`1` = FAIL（存在 ERROR，或 `--fail-on-warn` 下存在 WARNING）；`2` = 参数或输入读取失败。

## 2. Profile 阈值档位

| Profile | 适用场景 | 推荐活跃面数 | 硬性上限 | 强制 5 类拆分 | 眼部多层 & 刘海间隙 |
| --- | --- | --- | --- | --- | --- |
| `gf2-hero`（默认） | GF2 级展示主角 / LookDev Hero | `25,000 ~ 120,000` | `300,000` | 是 | 是 |
| `vivid-standard` | 通用 VividRP Route A 角色 | `10,000 ~ 100,000` | `300,000` | 是 | 否 |
| `part` | 单个模块化部件（发/衣/靴/武器） | `1 ~ 45,000` | `150,000` | 否 | 否 |

## 3. 确定性规则清单

| 规则 ID | 默认级别 | 检查边界（脚本强约束） |
| --- | --- | --- |
| `scale-meters-height` | Error / Warn | 米制身高 `[1.35m, 1.90m]`（`<0.2m` 或 `>10m` 判 Error）、脚底贴地 `|minY| <= 0.15m` |
| `transform-scale-clean` | Error / Warn | 节点/渲染器 `lossyScale` 接近 `(1,1,1)`，拦截 Blender `0.01`/`100×` 缩放残留 |
| `symmetry-centering` | Warn | 静止姿态水平中心 `|centerX| <= 0.12m` |
| `triangle-budget` | Error / Warn | 实时硬上限 `300k`（Error）与各 Profile 推荐区间 |
| `mesh-integrity` | Error / Warn | 零 NaN/Inf 顶点属性、退化零面积面（`>2%` Warn / `>10%` Error）、非流形边比例（`>3%` Warn） |
| `density-allocation` | Warn | 面部中位边长 `<= 8.5mm`、禁止布料密度倒挂面部、拦截 `>15%` 亚 `0.5mm` 微三角（AI 雕塑通病） |
| `role-partitioning` | Error / Warn | 禁止单块未拆分网格（Error）；要求 Route A 5 类功能区（`Bang`/`Hair`/`Eye`/`Face`/`Cloth`） |
| `eye-layer-stack` | Warn | 眼部多层拆分（`Sclera`/`Iris`/`Lash_Brow` + 可选叠层）及刘海至眼球前向间隙 `15mm ~ 140mm`（匹配 `ToonEyeOverlayPass` 200mm 上限） |
| `cull-alpha-isolation` | Warn | 封闭皮肤网格禁用 `Cull=Off`；拦截整套高面数服装混在一个 `Cull=Off` 材质内 |
| `uv0-quality-and-xatlas` | Error / Warn | 强制有效 `UV0`；拦截面部/头发 `xatlas` 碎块高缝合率 UV |
| `uv1-special-channels` | Error / Warn | 面部 `UV1` 正交 `[0,1]` 范围（Unity `_FaceSDFUseUV1` 开启缺 `UV1` 判 Error）；头发 `UV1` 提示 |
| `uv4-motion-vector-reserved` | Error | 蒙皮网格严禁写入 `UV4`（`TEXCOORD4` 为 VividRP 蒙皮运动向量保留通道） |
| `uv7-smooth-normals` | Error / Warn | `UV7` 切线空间平滑描边法线完备性与单位长度校验（Unity 开启描边缺 `UV7` 判 Error） |
| `normal-regime-by-role` | Warn | `Body`/`Cloth`/`Weapon` 保持 PBR 写实法线（反面率 `<= 5%`）；VividRP 双面 `ToonHair` 防 `faceSign` 翻转冲突 |
| `vertex-color-outline-width` | Warn | `Face`/`Hair` 的 `COLOR.r` 禁止全白无梯度；眼/眉/睫毛/指甲开启描边时不得非零外扩 |
| `vertex-color-vivid-channels` | Warn | 面部 `COLOR.g` Z 推回有效性、非毛发网格 `COLOR.b` AO 均值防压死 |
| `skinning-max4-weights` | Error / Warn | 蒙皮单顶点最多 4 骨且权重归一化；Unity 模式强检 `VividToonCharacterController` + 有效 `m_HeadBone` |
| `unity-shader-route-a` | Error / Warn | Route A 专用 Shader 分配、`Face` 缺失 `_FaceSDFMap`、`SurfaceInk` 缺 4 分量 `UV5` / `CurvedStrips` 缺 `UV6` |
| `texture-resolution-tier` | Error / Warn | 2 的幂尺寸、硬上限 `<= 4096`（Hero 推荐 `<= 2048`）、`Face`/`Body` 主色不低于 `512` |
| `texture-colorspace-and-importer` | Error / Warn | Linear 数据图（`RMO`/`FaceSDF`/`SkinMask`/`HairMask`/`ILM`/`.exr` Ramp）禁止 `sRGB=True`；法线图必须 `NormalMap`；SDF/Ramp 须 `Clamp + NoMip + Uncompressed` |
| `albedo-delighting-check` | Warn | 皮肤/面部 Albedo 像素亮度分布检查，拦截 AI 烤死黑影纹理 |
| `rmo-channel-sanity` | Warn | 拦截纯色占位 RMO/ORM 贴图，以及误把金属度画到皮肤通道（自动区分 Unity RMO.G 与 glTF ORM.B） |

## 4. 自测

```powershell
python -B -X utf8 -m unittest Tools~/ToonCharacter/test_validate_toon_character.py -v
```
