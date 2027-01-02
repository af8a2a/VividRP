# Material LookDev · 同一组材质的光照对照

在 Unity 菜单选择 **VividRP → LookDev → Open Material LookDev**，打开[展亭场景](../../Samples/MaterialLookDev/MaterialLookDev.unity)并选中根节点。使用 16:9 Game 视图观察。场景可以在编辑模式切灯、换镜头和导出，不需要修改项目默认 Volume。

## 展示与校准

整机、细节和漫游机位展示庭院听音室。[陈设模型](../../Samples/MaterialLookDev/Models/Atelier.fbx)包含收音机的滚花、铭牌和调频字盘，以及桌布、木作、陶器、纸灯和庭院植物。室外树冠直接参与投影。室内用暖主灯和较冷的轮廓光分离机身，用壁面洗光连接挂画、木格栅与吊灯。

`Materials` 自动换上四枚样块，`Calibration` 显示色卡与参考球并收起遮挡它们的花器。两种机位都关闭景深。勾选 `Show References` 可在其他机位同时展示两套参照物。展示机位可以用 `Focus On Receiver` 开关景深，漫游接近工作台时景深逐渐变浅。

## 建议展示顺序

1. 在 `Receiver` 机位依次展示白天、阴天和室内。先让观众看完整收音机，再切到 `Materials`，比较相同曲面上的材质差异。
2. 切到 `Detail` 看刻度、按键和旋钮的接触处。切到 `Calibration` 查看 24 色卡、18% 灰球和镜面球。三者分别帮助观察色偏、漫反射明暗和光源方向。
3. 使用 `Threshold` 和 `Walkthrough`。编辑模式拖动 `Travel`，或在 Play 模式点击 **Replay from terrace**。相机从露台进入展亭，位置、目标和视场角平滑插值，默认时长 8 秒。该镜头内维持同一套混合照明。
4. 用 **Export four lighting presets (1920 × 1080)** 导出当前机位的四张 PNG。每组先重置后处理历史，渲染至少 160 帧，启用 TAA 时对齐完整采样周期并保存最后一帧。每次新建带时间戳的目录，结束后恢复原灯光和渲染目标。漫游机位导出的是当前进度对应的静帧。

## 灯光和颜色

| 灯组 | 主光设置 | EV100 | 白平衡温度偏移 |
| --- | --- | ---: | ---: |
| Daylight | 34,000 lx，4630 K 的日光和窗边补光 | 12.85 | −10 |
| Overcast | 天空光、6900 K 柔光和面光源，无直射日光 | 9.32 | +24 |
| Interior | 3350 K 暖主灯投影，6200 K 轮廓灯和辅助照明补光 | 6.22 | −19 |
| Threshold | 6,250 lx 庭院日光与 3200 K 暖主灯 | 7.65 | −2 |

- **展示材质外观**时使用默认 `Per Environment`，按灯组匹配手动曝光和白平衡。所有机位共用灯组参数。偏移是 VividRP 的白平衡调节量，单位与灯具色温不同。
- **只比较光源**时使用 `Locked`，指定统一 EV100，取消 `Balance Per Environment`，锁定 Temperature、Tint、Compensation 和 Tone Mapping。四种照明跨度超过六档，固定曝光时暗部和高光可能超出 SDR 可显示范围。
- **比较测光响应**时选择 `Histogram`。自动曝光随构图改变，做材质或渲染分项对照时请用手动曝光。
- 本场景按 Linear 项目、ACEScg 调色、ACES 色调映射和 sRGB PNG 设计。根节点的临时 Volume 关闭局部曝光和 Bloom，曝光补偿默认归零。可在同一灯光下切换 ACES 与 Khronos PBR。色卡用于相对比较，未做显示器标定或色差认证。

## 材质与光照分项

[收音机及样块模型](../../Samples/MaterialLookDev/Models/Receiver.fbx)中的四枚样块使用同一网格。机壳和浇筑混凝土、金属饰边和拉丝铜、旋钮和朱红塑料、面板和胡桃木分别共享材质引用。切灯逻辑只改变照明、相机和本场景的 Volume 参数。

Base 纹理按 sRGB 导入，Normal 使用法线贴图类型，RMO 作为线性数据读取，RGB 依次为粗糙度、金属度、遮蔽。Hairline 表现金属拉丝与局部失光，Satin 在调谐旋钮外缘表现摩擦抛光和细划痕。旋钮正面单独展开 UV，样块避开环形磨痕。Cloth 和 Glaze 分别用于织物和陶釉。灰球、镜面球、色卡和部分环境贴图复用包内 SceneTemplates 资源。修改共享材质前先复制，避免影响原场景模板。

### 桌面近景

- 在 `Interior / Detail` 看旋钮和按键的投影。场景 Volume 启用虚拟阴影贴图的 SMRT 软阴影与屏幕空间降噪。室内和门廊的主灯半径为 0.37 m，轮廓灯半径为 0.39 m。关闭 `Soft Shadows` 可在保留投影的情况下比较半影宽度。
- 在 `Receiver` 看钢笔与桌布正面。桌布从水平面经半径 18 mm 的圆弧连续垂落，包边和条纹共用同一张网格。底座倒角接住侧光，机脚落在底座上表面。
- 在 `08   Listening room / Ceramics` 下转动杯碟或把钢笔一端架在碟沿上。切到 `Materials` 后可单独旋转、倾斜、叠放 `02   Finish studies` 下的样块。物体与桌面、物体之间都能产生遮蔽，无需登记底面轮廓或更新贴图。
- 右侧包边位于世界 X 约 0.66 m。将杯碟从布面移到木台，可观察接触阴影在两种材质和凸起包边之间的变化。木台面、平坦布面和底座的世界 Y 分别为 0.8425、0.845、0.867 m。遮蔽读取实际间距，摆放时仍需让模型相接，系统不会自动吸附或解决穿插。

### 对比三种接触遮蔽

根节点默认启用 `Indirect Diffuse`、`Near Occlusion` 和 `Geometry Contacts`。最后一项切换几何查询和屏幕空间近场遮蔽，直接投影仍由 VSM 处理。Flax、Counter 和 Deck 使用普通 Standard Lit 材质，RMO 保留表面自身的微观细节。

保持前两项开启，锁定机位、曝光和灯组，再按下表切换。每次切换后等待历史收敛。

| 模式 | Geometry Contacts | Screen Space Contact Radius |
| --- | --- | --- |
| 原版 Short Range AO | 关 | 0 |
| 增强 Short Range AO | 关 | 0.115 m（本场景预设） |
| 几何参考 | 开 | 硬件查询生效时忽略此值 |

增强版在[半分辨率搜索](../../Shaders/Core/Private/GlobalIllumination/SdfShortRangeAO.compute)中将世界半径投影到屏幕，搜索尺度上限为画面高度的 9.5%。每个 16×16 线程组分成八个 8×4 区块，连续 32 个线程索引对应同一区块。这样相邻区块在同一个线程组内读取附近的深度，便于复用缓存。每个线程沿一条固定轴线在近、中、远三档各查两次深度，将深度换算为相对接收面切平面的高度。区块内的 32 条轴线覆盖半圈，方向不随蓝噪声相位轮换。

探针覆盖的世界距离随深度、投影和分辨率变化。分类时根据这段距离调整判定遮挡的最小高度，减少远处轻微起伏触发整块搜索的情况。近、中、远三档的高度上限分别为 0.22、3.6、10 mm，另受接触半径约束。视线与接收面接近平行，或单个像素在该深度覆盖的宽度小于 0.36 mm 时，沿用原有灵敏度。像素宽度从 0.36 mm 增至 0.54 mm 时平滑过渡，保护钢笔搭在碟沿等近景细节。该调整只影响分类，实际地平线搜索仍使用原半径和 0.18 mm 共面衰减。

区块内未探测到遮挡时，直接使用接收面法线和完全可见的结果。仅中远处有遮挡时，保留四个切片、八个方向上的中远两档，共 16 次地平线查询。近处有遮挡或明显的透视深度突变时，保留全部 24 次查询。斜裁剪等使逆投影齐次 W 随屏幕位置变化的投影直接用完整搜索。分类是近似判断，细小凸起、掠射角和薄轮廓仍可能漏判。评估开销时还要计入每线程的六次分类读取和区块归并。

接收面深度和两张 GBuffer 贴图可以并行读取。分类器先发出六个探针的深度查询，再计算切平面和高度阈值。线程组在读取深度前初始化共享掩码，并检查波内线程布局。支持 `UNITY_DEVICE_SUPPORTS_WAVE_32` 时，每个区块的首线程记录所在波是否恰好包含该区块的全部 32 个线程。初始化同步后，所有线程检查同一组八个标记。只有八个区块都完整时，才直接用 `WaveActiveBitOr` 归并各自的遮挡标记，计算完深度后无需再次等待其他区块。

当任一区块跨波或无法使用波内操作时，整组均走共享掩码路径。每个区块独占两位，先移位再归并，最后统一同步。边界补齐线程也参与投票。一次线程组同步只能协调该组内的执行。分析长尾还需分别核对 GPU 上下文切换、队列提交间隔和独立派发的计时。

地平线搜索将读取和使用深度分开。每个切片先发出中、远两档正反方向的四次深度查询，接着计算切片法线投影、开角和切线地平线，再使用返回的深度重建样本。近档查询仍由区块标记控制，外缘仅在可能改变地平线时读取。样本按原索引保存，按近、中、远顺序积分，采样位置、阈值和时域权重不变。只有接触内核使用 16×16 线程组，[派发端](../../Runtime/RenderPass/Core/GlobalIllumination/LumenIndirectDiffusePass.cs)在初始化时缓存该内核覆盖的屏幕像素数。

重建样本时，每次搜索先检查逆投影矩阵的 `m01`、`m10`、`m21` 和 `m31`。仅当四项均为零时，前两列的每一行最多需要一次乘法，可与深度读取并行计算。保留第三列的深度项和最后一列的平移项，避免改变临界处的遮挡判断。其他矩阵沿用完整矩阵乘法。检查指令调度时，同时记录 Long Scoreboard 的 PC 采样占比、平均等待 warp 数、活跃 warp 数和独立派发耗时。PC 占比会随其他等待和在途任务数量变化，无法直接换算成可节省的毫秒数。

只有某个样本能抬高地平线、距离权重非零且高度进入衰减区间，才读取该方向的外缘深度。同一方向的样本共用这次查询，最坏情况下每个有效点仍需八次外缘查询。搜索沿用受限的角度和径向随机偏移，降低相机转动时细轮廓引起的跳变。

若外缘已回到接收面附近，则按遮挡点距离接收平面的高度逐渐减弱贡献，缓解悬空杯把下方过黑的问题。外缘在画外或缺少深度时保留原遮挡贡献。这是依赖可见深度的近似，无法判断被遮住的真实厚度。屏幕空间与几何查询即使设为同一半径，实际覆盖也可能不同。

在碟沿上架起钢笔，转动相机，观察笔环正下方和旁边的釉面。再看杯脚、笔尾与上下样块的接缝，确认接触范围和渐变。可用 Lumen 的 `Short Range AO` 调试视图检查可见度，黑色表示遮蔽较强。GPU 标记 `Lumen Short Range AO` 覆盖本场景的独立搜索。[时域重建](../../Shaders/Core/Private/GlobalIllumination/SdfScreenProbeGatherTemporal.compute)沿用深度、法线引导的 3×3 邻域和历史约束，与 GI 共用 `Lumen Screen Probe Temporal Denoise`，不能把该标记的全部时间计入 AO。

在其他场景中，[Lumen Indirect Diffuse](../../Runtime/RenderPass/Core/GlobalIllumination/LumenIndirectDiffuse.cs) 的 `Geometry Contact AO` 默认关闭，`Screen Space Contact Radius` 默认为 0。两项使用半分辨率的屏幕探针弯曲法线合成路径，需要 Bent Normal AO 和像素时域重建。几何查询还需要硬件内联光追。几何查询未启用或不可用时，由屏幕空间半径选择原版或增强版。

[几何查询](../../Shaders/Core/Private/GlobalIllumination/SdfGeometryContactAO.compute)在每个半分辨率采样点向法线半球发送 8 条短射线，按最近三角形的命中距离衰减，再复用深度、法线引导的重建与时域历史。听音室的查询半径为 11.5 cm。[遮挡场景](../../Runtime/RenderPass/Core/GlobalIllumination/SdfContactScene.cs)优先使用已构建的场景加速结构。当前渲染图没有活动的 RTAS 构建节点，因此会按需收集相机层内启用投影及光追的不透明 Unity 渲染器。仅有屏幕外遮挡物也能产生遮蔽。透明、裁剪材质和只存在于 GPU 自定义绘制中的网格不在本场景的验证范围内。

| 控制项 | 推荐机位 | 如何解读 |
| --- | --- | --- |
| Shadows | Daylight / Receiver | 同时切换定向光和局部光的虚拟阴影，观察树叶、杯子和笔在桌上的投影。 |
| Soft Shadows | Interior / Detail | 对照旋钮边缘、下方按键和面板上的投影。靠近接触面处更清晰，离开表面后变软。 |
| Indirect Diffuse | Overcast / Receiver | 关闭 Lumen 后回退到天空光，同时影响专用反射。两图差异包含这两条路径的变化。 |
| Near Occlusion | Interior / Materials | 同时控制屏幕探针近场遮蔽和弯曲法线 AO，观察底缘接触处。 |
| Screen Space Contact Radius | Overcast / Receiver | 关闭 Geometry Contacts，在 0 和 0.115 m 之间切换，看杯脚和钢笔下的暗部宽度。 |
| Geometry Contacts | Overcast / Materials | 叠放两枚样块，观察上层样块对下层弧面的遮蔽。抬高上层后，遮蔽随间距减弱。 |
| Reflections | Interior / Materials | 切换专用 Lumen 反射，保留天空镜面光。 |
| Tone Mapping | Interior / Receiver | 固定灯光、白平衡和曝光，比较塑料饱和度、铜面高光与深色网罩。 |

## 工程依赖

- 需要 VividRP、GPU Driven、Realtime GI 和包含对应 GI、VSM、后处理节点的渲染图。检查器显示当前管线的调色与 GI 模式，不会改写管线资产。
- 展亭的部分静态结构使用 MeshletRenderer、Mesh SDF 和 [Surface Cache](../../Samples/MaterialLookDev/Lighting/Pavilion.asset)。改动静态结构时同步更新相关数据。收音机和样块使用常规 MeshRenderer，屏幕外反射及间接光受场景表示和可见性限制。
- [场景控制器](../../Samples/MaterialLookDev/Scripts/MaterialLookDev.cs)拥有根节点 Volume 的临时配置。请在控制器上调节参数。切换大幅度不同的照明后，等待间接光与时域历史稳定再比较。
