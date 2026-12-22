# 逐 Pass 帧捕获（Frame Capture）

Frame Capture 在 VividRP 自己的 RenderGraph 录制流程中捕获**一帧**：按执行顺序记录图中每个 Pass（含未激活 Pass）、它读写的资源，以及每个被写入的 2D 纹理在该 Pass 执行后的 PNG 快照。输出是 `vivid-frame-capture` v1 文件夹，供网页 Frame Debugger 逐 Pass 浏览。

- 不使用 Unity Frame Debugger 内部接口（见 `Editor/AgenticDebugger/README.md`：本版本检查 Raster/Native Render Pass 会崩溃）。
- 仅 Editor 可用。运行时钩子在 `#if UNITY_EDITOR` 中；未捕获时 `PassRecorder.RecordRenderGraph` 每图只读一次静态引用、每 Pass 一次空判断，无分配、反射或委托。Player 不编译钩子。

## 捕获

### 窗口

**Tools → VividRP → Frame Capture**：

| 字段 | 说明 |
| --- | --- |
| Camera | Game 相机（Main Camera 置顶）或 Scene View 相机；**Refresh** 重新枚举 |
| Output Folder | 留空为 `<项目>/FrameCaptures/<yyyyMMdd-HHmmss>`；相对路径相对项目根目录；目标已有 `capture.json` 时自动追加 `-1`、`-2` |
| Max Snapshot Size | 快照最长边上限（默认 1280），更大的纹理按最近点降采样 |
| GPU Timing Frames | 捕获帧之后用于统计逐 Pass GPU 时间的帧数（默认 16，0 关闭） |
| Title / Description | 写入 `capture.json` 的标题与说明 |

点击 **Capture** 后工具会请求目标视图（Game 视图或对应 Scene 视图）重绘，捕获该相机下一帧 VividRP 渲染；进度、快照数、警告数显示在窗口下方。目标视图需可见；Edit Mode 与 Play Mode 均可。**Cancel** 立即停止（已写出的 PNG 保留，不写 `capture.json`）。

### 脚本 API

```csharp
using VividRP.Editor.FrameCapture;

VividFrameCapture.Capture(Camera.main, new VividFrameCapture.Settings
{
    OutputDirectory = "FrameCaptures/forest-noon", // 可选
    MaxSize = 1280,
    TimingFrames = 16,
    Title = "Forest noon",
}, result => Debug.Log(result.captureJson));
```

`Capture` 立即返回；完成、失败或取消时在主线程回调。`VividFrameCapture.Status` 返回当前或本 Editor 会话最后一次的结果；`Cancel()` 取消。同一时间只允许一个捕获。

### Unity CLI

`vivid_frame_capture` 命令（位于 `VividRP.Diagnostics.Cli`，需要 `com.unity.pipeline`），`request` 为 JSON：

```json
{"action":"cameras"}
{"action":"capture","cameraId":"","outputDirectory":"FrameCaptures/test","maxSize":1280,"timingFrames":16,"title":"Test"}
{"action":"status"}
{"action":"cancel"}
```

`cameraId` 留空为主相机，`"sceneview"` 为最近激活的 Scene View，其余取自 `cameras` 返回的 `id`。`capture` 立即返回 `state: "waiting"`，之后用 `status` 轮询，直到 `complete` / `failed` / `cancelled`。

## 工作方式

1. 捕获挂到 `PassRecorder` 的 Editor 钩子（`IVividFrameCaptureRecorder`，独占）。目标相机下一次 `RecordRenderGraph` 时，每个 Pass 录制完成（或因 `IsActive()` 为 false 被跳过）后回调一次。
2. 对每个**激活且写入纹理**的 Pass，在其后追加一个 Unsafe Pass：读取该纹理句柄，用 `VividFrameCaptureCopy.compute` 最近点拷贝/降采样到 RGBA16F（8 位、packed、half 源）或 RGBA32F（深度、32 位浮点、16 位 Norm、整数源）暂存纹理，再 `RequestAsyncReadback`。读回在 GPU 时间线上该位置复制，同尺寸快照复用暂存纹理。
3. 读回完成后统计每通道 min/max，按格式选择编码并写 PNG；所有快照与计时结束后写 `capture.json`。

## 输出格式

```text
<out>/capture.json
<out>/textures/<passIndex>_<pass>__<resource>.png
```

格式契约为博客仓库 `src/lib/frame-capture/types.ts`（`format: "vivid-frame-capture"`, `version: 1`）；修改任一侧都要同步并在破坏性变更时提升 `version`。要点：

- `passes` 按图顺序，`index` 含未激活 Pass；未激活 Pass `active: false` 且无快照。`type`：`raster` / `compute` / `unsafe`，`IRenderGraphRecordingPass`（如抗锯齿）为 `graph`。`passType` 是 C# 类型名。
- `group` 取 Pass 脚本所在目录（`Runtime/RenderPass/` 之下，如 `Core/Volumetric`；其它运行时目录保留 `Runtime/` 之下路径），找不到脚本时退回命名空间。
- `resources` 为所有被读写的 Texture / Buffer / Render List / Acceleration Structure，`id` 为 `tex0`、`buf0`、`list0`、`as0` 形式。纹理尺寸、`GraphicsFormat`、维度、MSAA、mip 数优先取自 RenderGraph 实际句柄，否则取描述符；`imported` 表示外部导入资源。
- 快照编码：sRGB 格式 → `srgb8`；8 位 UNorm → `linear` 8 位（scale 1 / bias 0）；非负 HDR 颜色（float/half/R11G11B10，≥3 通道）→ `rgbe`（不保存 alpha，丢失时 Pass `notes` 会说明）；深度及其它 float / 有符号 / 整数数据 → `linear` 16 位，`scale = max − min`、`bias = min`。`min` / `max` 为快照像素实测值（NaN/Inf 不参与，数量写入 `notes`）。PNG 一律自上而下（`topDown: true`）。
- `gpuMs`：捕获帧之后的 N 帧普通帧中，用 GPU `ProfilerRecorder` 读取每个 Pass `Record` 的 `VividRP.RenderPass.Record/<index>:<name>` 标记求平均。仅接受“该帧恰好执行一次”的样本，且有效样本不少于一半时才写；否则省略。`graph` 类型 Pass 与 `frameGpuMs` 不写。
- 无法快照的写入（transient、内置/后缓冲目标、3D/Cube、MSAA、压缩格式、整数数组、纯 stencil）只保留资源元数据，原因写入 Pass `notes`。

## 限制

- 捕获帧额外插入拷贝 Pass，会打断 Native Render Pass 合并并增加 GPU 负载；该帧不用于计时。
- 快照为最近点降采样，min/max 基于快照像素而非全分辨率。纹理数组只取 slice 0；深度-模板只取深度。
- 行序依据 `SystemInfo.graphicsUVStartsAtTop` 处理（仅在自下而上的平台上翻转），PNG 一律自上而下输出。内容完全相同的 PNG 按 SHA-256 去重复用，以减小导出体积。
- 只覆盖 `PassResource` 声明的资源；Pass 在 `Prepare` 中通过 `ImportTextureForPass` / `ImportBufferForPass` 额外导入的句柄、全局纹理不在 reads/writes 中。`culled` 与 `history` 不写（VividRP Pass 均禁用剔除；History 绑定目前无法与其它导入区分）。
- 图编辑器中的 Local Subgraph / SubSystem 名称不在运行时 `RenderGraphData` 中，因此 `group` 使用脚本目录。
- GPU 计时需要 `SystemInfo.supportsGpuRecorder`；Scene View 与 Game View 同时渲染同一图时，单帧会出现两次样本而被丢弃——计时时请只保留目标视图。
- 一次捕获的读回内存约为各快照 `宽 × 高 × 8/16` 字节之和；大量 Pass 时可降低 Max Snapshot Size。

## 发布到网站

1. 捕获完成后，将输出文件夹整体复制到博客仓库：

   ```powershell
   Copy-Item -Recurse "<项目>/FrameCaptures/20261222-120000" "e:/blog/public/captures/<id>/"
   ```

   结果应为 `e:/blog/public/captures/<id>/capture.json` 与 `e:/blog/public/captures/<id>/textures/*.png`（快照路径相对 `capture.json`，不要改动目录结构）。
2. 在网页 Frame Debugger 中按 `<id>` 引用该捕获；`<id>` 建议只用小写字母、数字和 `-`。
3. 体积较大时可先降低 Max Snapshot Size 重新捕获；PNG 已无损压缩，不建议再转码（会破坏 `linear` / `rgbe` 数值）。

## 验证

- 离线检查（编码与 JSON 形状，无需 Unity）：`dotnet run --project Editor/FrameCapture/Tests~/FrameCaptureChecks`。
- 实际捕获需在 Unity Editor 中执行，并用网页查看器核对快照方向、编码与数值范围。
