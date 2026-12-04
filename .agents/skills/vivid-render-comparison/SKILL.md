---
name: vivid-render-comparison
description: 在 VividRP 中把对应的 Unity 渲染帧做成 A/B 对比视频，用于观察材质闪烁、摩尔纹、运动重影、时域收敛等单张截图无法说明的差异。优先通过常驻 CLI `agentic_render_recorder` 确定性直录单文件无损归档并自动配对编码，不落盘零散 PNG。不用于性能计时或桌面录屏。
---

# VividRP 逐帧渲染对照视频

核心流程：**确定性轨迹 → Unity 流式无损直录 A/B（`lossless.mkv` + `manifest.json`）→ 校验 manifest 一致性并配对编码对比视频**。禁止用人工桌面录屏或非固定间隔截图充当确定性对照；已有配对录制目录时直接进入 `compare`。

完整 CLI 参数、内置轨迹数学（`static` / `pan` / `subpixel_pan` / `orbit`）、产物格式与安全边界见 SSOT：[RenderRecorder.md](../../../Editor/AgenticDebugger/RenderRecorder.md)。

## 1. 对照设计原则

- 确认项目路径、Editor 版本、当前场景、未保存状态与 Console 游标；复用已有 Editor 会话，不启动 Unity Test Framework，不清空控制台。
- **单一变量**：A/B 严格保持同一网格、机位、光照、曝光、后处理、分辨率、渲染比例、抗锯齿与轨迹。棚拍时优先在同一位置切换材质/开关，避免左右摆位引入光照差异；按需固定时间、种子和历史预热，不私自关闭被测功能。
- **帧号驱动**：轨迹由 `i / (N - 1)` 决定而非墙钟；选择覆盖现象的最短序列。
- **输出位置**：使用唯一目录（优先 `Temp/AgenticDebugger/Recordings/<run>` 或项目外临时目录），禁止覆盖旧证据、使用目录链接或提交大体积视频。

## 2. 标准入口：`agentic_render_recorder`

```powershell
# 1) 预检 VividRP / AsyncGPUReadback / ffmpeg / 默认相机（$project 取宿主 Unity 项目路径）
unity command agentic_render_recorder --project-path $project --action preflight --format json

# 2) 录制 A，再轮询 status 至 data.result.state == "ready"
unity command agentic_render_recorder --project-path $project --action record `
  --output Temp/AgenticDebugger/Recordings/runA `
  --trajectory subpixel_pan --subpixel_x 1.0 --depth 2.0 `
  --frames 96 --warmup 16 --fps 32 --format json
unity command agentic_render_recorder --project-path $project --action status --session_id <SESSION_ID> --format json

# 3) 切换唯一变量后以相同参数录制 runB，再校验 manifest 并生成 [A | B | |A-B|*8]（diff_gain=0 为 2 联）
unity command agentic_render_recorder --project-path $project --action compare `
  --input_a Temp/AgenticDebugger/Recordings/runA `
  --input_b Temp/AgenticDebugger/Recordings/runB `
  --output Temp/AgenticDebugger/Recordings/compare_ab.mp4 --diff_gain 8 --format json
```

- 每次录制后必须校验 `manifest.json` 的 `temporalStats`：`allFramesBlack == false`、运动轨迹下 `firstLastIdentical == false`、`framesEncoded == framesTotal`，并检查 Console 增量。
- 静态构图初查可用 `capture game_view`；单组回看用 `--action preview`；像素级定量统计直接无损解码 `lossless.mkv`（FFV1 `bgr0` 与读回 RGB8 逐位一致）。

## 3. 回退路径（仅当内置轨迹无法覆盖时）

仅当需要逐帧改动态材质参数、驱动自定义动画/光源或读回中间 RenderGraph buffer 时，才编写临时 Editor 诊断脚本：

- 不修改材质/场景/项目设置；`finally` 恢复相机、投影、`targetTexture`、对象启用状态与材质引用，退订回调、释放纹理并清理临时脚本及其自动生成的 `.meta`。
- 最终色由 [FinalBlitPass](../../../Runtime/RenderPass/Core/PostProcessing/FinalBlitPass.cs) 写入 `camera.targetTexture`；按提交帧序消费异步读回。
- 已有等长同尺寸 PNG 序列配对时，使用 `ffmpeg` 偶数尺寸、`libx264 -crf 14 -pix_fmt yuv420p +faststart`、固定 `-frames:v`（不用 `-shortest`、补帧或重采样）。细线可能被 `yuv420p` 柔化，有争议时以 `lossless.mkv` 解码帧或原始 PNG 为准。

## 4. 判读运动与闪烁

- **动画不是指标**：先用 `trajectory=static` 测静止噪声底，再测 `pan` / `subpixel_pan` / `orbit`。
- 相机移动时直接对固定屏幕像素做帧差会把正常位移误判为闪烁；应按网格/深度/运动矢量配准同一表面点，避开轮廓与遮挡断层，在无损原帧上报告亮度域、ROI 和指标，并避免把多重变量变化（如法线扰动 + 远景对比度差异）单一归因。
- 视觉录制与 GPU 性能计时必须分离；连续帧不是独立性能样本。
- `subpixel_pan` 移动 `camera.transform`（`2 * depth * tan(verticalFov / 2) / height`）以规避手工投影偏移未落实到最终画面的风险，录制后仍需抽查首/尾帧确认位移符合预期。
