# AgenticDebugger — Render Recorder

确定性逐帧 VividRP 相机序列录制器，面向时域渲染调试（材质闪烁、摩尔纹、重影、TAA/TSR/GI 收敛对比）。
通过 `Camera.Render()` 写入离屏 `RenderTexture` 并经 `AsyncGPUReadback` 按提交帧序流式写入 `ffmpeg` `stdin`，输出**单文件无损归档 (`lossless.mkv`，FFV1 intra-frame)**，不落盘零散 PNG；支持按需转码观看用 `preview.mp4` 及 A/B 自动配对对比（`[A | B]` 或 `[A | B | |A-B|×gain]`）。

核心逻辑位于 `Editor/AgenticDebugger/RenderRecorderSession.cs`（零 Unity 依赖，支持独立 .NET 离线测试）与 `RenderRecorderBridge.cs`；CLI 适配位于 `Editor/AgenticDebugger/Pipeline/RenderRecorderCommands.cs`。空闲时零订阅、零每帧分配。

## 调用

```powershell
$project = 'E:/VividRP_Reborn'

# 1) 环境预检（确认 VividRP、AsyncGPUReadback、ffmpeg 与默认相机/分辨率）
unity command agentic_render_recorder --project-path $project --action preflight --format json

# 2) 录制 Baseline A（非阻塞启动；默认输出 lossless.mkv + manifest.json，不落盘 PNG）
unity command agentic_render_recorder --project-path $project --action record `
  --output Temp/AgenticDebugger/Recordings/runA `
  --trajectory subpixel_pan --subpixel_x 1.0 --depth 2.0 `
  --frames 96 --warmup 16 --fps 32 --format json

# 3) 轮询进度，等待 data.result.state == "ready"
unity command agentic_render_recorder --project-path $project --action status --session_id <SESSION_ID> --format json

# 4) 修改材质/Shader/渲染参数后，使用相同轨迹参数录制 B
unity command agentic_render_recorder --project-path $project --action record `
  --output Temp/AgenticDebugger/Recordings/runB `
  --trajectory subpixel_pan --subpixel_x 1.0 --depth 2.0 `
  --frames 96 --warmup 16 --fps 32 --format json

# 5) 一键校验 manifest 一致性并生成 [A | B | |A-B|*8] 对比视频（diff_gain=0 仅输出 [A | B]）
unity command agentic_render_recorder --project-path $project --action compare `
  --input_a Temp/AgenticDebugger/Recordings/runA `
  --input_b Temp/AgenticDebugger/Recordings/runB `
  --output Temp/AgenticDebugger/Recordings/compare_ab.mp4 `
  --diff_gain 8 --format json

# 可选：对单次录制的 lossless.mkv 按需生成观看用 preview.mp4
unity command agentic_render_recorder --project-path $project --action preview `
  --input_a Temp/AgenticDebugger/Recordings/runA --format json

# 如需中止进行中的录制
unity command agentic_render_recorder --project-path $project --action cancel --session_id <SESSION_ID> --format json
```

Editor C#（主线程）调用同一入口：

```csharp
var result = VividRP.AgenticDebugger.RenderRecorderBridge.Execute(action: "preflight");
```

## 内置确定性轨迹

轨迹由帧号 `t = i / (frames - 1)` 决定，直接驱动 `camera.transform`（不篡改手工投影矩阵）。所有预热帧均固定在 `frame 0` 姿态渲染；`reset_history=true` 时仅在首帧预热（或无预热时的第 0 帧）调用 `VividAdditionalCameraData.ResetPostProcessingHistory()`。

- `static`：静止机位（用于测量时域噪声底）。
- `pan`：沿初始相机局部坐标轴平移（`pan_x` 右、`pan_y` 上、`pan_z` 前，单位米）。
- `subpixel_pan`：按 `2 * depth * tan(verticalFov / 2) / height` 自动换算 1 像素世界位移，沿相机平面平移（`subpixel_x`、`subpixel_y`、`depth`）。
- `orbit`：绕初始前向 `orbit_distance` 处的锚点绕世界 Y 轴旋转 `orbit_degrees` 度。

## 产物与校验

每次 `record` 在输出目录写入：
- `lossless.mkv`：FFV1 level 3、关键帧间隔 `1`、`bgr0` 像素格式（不透明无损 RGB8，避免 `FinalBlitPass` 的 `A=0` 导致透明），支持任意帧随机提取。
- `manifest.json`：记录分辨率、帧数、FPS、相机姿态、轨迹参数、`trajectoryHash`、图形 API 与 `temporalStats`（亮度统计、帧间亮度变化、首/中/尾未压缩原帧 SHA-256、`firstLastIdentical`、`allFramesBlack`）。
- `preview.mp4`（仅当 `generate_preview=true` 或后续执行 `preview` action 时生成）：`libx264 -crf 14 -pix_fmt yuv420p +faststart`。

## 边界与安全约束

- `ffmpeg` 自动发现顺序：`--ffmpeg_path` → 环境变量 `VIVID_FFMPEG` → `PATH` → `python -I` 下的 `imageio_ffmpeg`。
- 通过 `VividCaptureHooks` 独占相机边界，逐帧确认目标相机实际完成 `VividCaptureOutcome.Submitted`；与 `agentic_pix`、`agentic_frame_debugger` 互斥。
- 租约超时（默认 120s，范围 1..600s）、程序集重载、Play Mode 切换、Editor 退出或 `cancel` 均自动等待在途读回、中止 `ffmpeg`、释放临时 `RenderTexture` 并恢复相机位姿与 `targetTexture`。
- 禁止覆盖已有产物目录或目标 `.mp4`，遇到已有文件返回 `path_exists`。
- 禁止将 `record` 或 `compare` 过程计入性能基线。

## 离线验证

```powershell
dotnet run --project Editor/AgenticDebugger/Tests~/RenderRecorderChecks
```

在独立 .NET 10 进程中验证轨迹数学、`trajectoryHash` 敏感性、乱序读回重排、时域统计、状态机生命周期/背压/超时/取消/失败清理；当本机可用 `ffmpeg` 时，同时执行真实管道写入 `lossless.mkv` 的逐像素无损往返校验、按需 `preview.mp4` 生成以及 2 联/3 联 `compare` 集成检查。
