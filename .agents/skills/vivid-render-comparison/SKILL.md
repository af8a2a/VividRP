---
name: vivid-render-comparison
description: 在 VividRP 中把对应的 Unity 渲染帧做成 A/B 对比视频，用于观察材质闪烁、摩尔纹、运动重影、时域收敛等单张截图无法说明的差异。优先通过常驻 CLI `agentic_render_recorder` 确定性直录单文件无损归档并自动配对编码，不落盘零散 PNG。不用于性能计时或桌面录屏。
---

# VividRP 逐帧渲染对照视频

核心流程：**预先排好确定性轨迹 → Unity 实际渲染 A/B（流式无损归档）→ 校验 manifest 一致性并配对编码对比视频**。不要用人工桌面录屏或间隔不固定的 Game View 截图充当确定性对照。已有两份录制目录或配对原帧时，直接从配对编码步骤开始，无需重新渲染。

## 1. 设计对照

- 读取 [AGENTS.md](../../../AGENTS.md)、[unity-cli skill](../unity-cli/SKILL.md) 和 [RenderRecorder.md](../../../Editor/AgenticDebugger/RenderRecorder.md)，检查实际项目路径、Editor 版本、当前场景、未保存状态和可用命令。已有 Editor 时用现有会话；不启动 Unity Test Framework，不清空控制台。记录采集前的 Console 游标。
- 先写下唯一变量。A/B 使用同一网格、位置、光照、曝光、后处理、分辨率、渲染比例、抗锯齿和相机轨迹。棚拍时，左右展品在不同位置容易受到不同强度的光；优先在同一个位置，逐批替换材质或切分支/开关。按需求固定时间、种子和历史预热策略；不要为了得到干净的视频私自关掉被测功能。
- 轨迹由帧号 `i / (N - 1)` 决定，不由墙钟决定。记录采样轨迹和输出帧率，两者不是 GPU 实际耗时。选择能覆盖现象的最短序列。
- 输出到唯一的本地目录，优先用 `Temp/AgenticDebugger/Recordings/<run>` 或项目外的临时目录；在项目内留证据时只用已确认被 Git 忽略的位置。不使用递归链接，不覆盖旧证据。

## 2. 优先路径：使用 `agentic_render_recorder` 直录与对比

VividRP 内置了常驻 CLI 命令 `agentic_render_recorder`（[RenderRecorderCommands.cs](../../../Editor/AgenticDebugger/Pipeline/RenderRecorderCommands.cs)），通过离屏 `RenderTexture` + `AsyncGPUReadback` 保序直连 `ffmpeg` 管道输出单文件无损 `lossless.mkv`（FFV1 intra-frame）与 `manifest.json`，无需写临时脚本或落盘上百张 PNG：

```powershell
$project = 'E:/VividRP_Reborn'

# 1) 预检 VividRP、AsyncGPUReadback、ffmpeg 与默认相机
unity command agentic_render_recorder --project-path $project --action preflight --format json

# 2) 录制 A（内置轨迹：static | pan | subpixel_pan | orbit）
unity command agentic_render_recorder --project-path $project --action record `
  --output Temp/AgenticDebugger/Recordings/runA `
  --trajectory subpixel_pan --subpixel_x 1.0 --depth 2.0 `
  --frames 96 --warmup 16 --fps 32 --format json

# 3) 轮询 status 直到 data.result.state == "ready"
unity command agentic_render_recorder --project-path $project --action status --session_id <SESSION_ID> --format json

# 4) 切换被测变量后，用完全相同的参数录制 B
unity command agentic_render_recorder --project-path $project --action record `
  --output Temp/AgenticDebugger/Recordings/runB `
  --trajectory subpixel_pan --subpixel_x 1.0 --depth 2.0 `
  --frames 96 --warmup 16 --fps 32 --format json

# 5) 自动校验两份 manifest（分辨率/帧数/FPS/trajectoryHash）并生成 [A | B | |A-B|*8] 对比视频
#    若只需 2 联 [A | B]，将 --diff_gain 设为 0
unity command agentic_render_recorder --project-path $project --action compare `
  --input_a Temp/AgenticDebugger/Recordings/runA `
  --input_b Temp/AgenticDebugger/Recordings/runB `
  --output Temp/AgenticDebugger/Recordings/compare_ab.mp4 `
  --diff_gain 8 --format json
```

- 录制完成后，优先检查返回结果与 `manifest.json` 中的 `temporalStats`：确认 `allFramesBlack == false`、运动轨迹下 `firstLastIdentical == false`、`framesEncoded == framesTotal`，并检查 Console 增量。
- 若需单独观看某一组，运行 `--action preview --input_a <runDir>` 按需从 `lossless.mkv` 转码 `preview.mp4`；若需对某一帧做像素级/离线 Python 统计，直接从 `lossless.mkv` 无损解码（FFV1 `bgr0` 与原始读回 RGB8 逐位一致）。
- **静态复核**仍可先用 `capture game_view` 确认初始构图与光照。

## 3. 回退路径：自定义复杂轨迹或已有 PNG 序列

仅当被测场景需要 `agentic_render_recorder` 尚未涵盖的自定义驱动（如逐帧改动态材质参数、驱动自定义动画/光源轨迹或读取中间 RenderGraph buffer）时，使用作用域受限的 Editor 诊断脚本：

- 不写入材质资产、场景或项目设置；先保存原状态，测试时临时调整相机及 fixture，`finally` 恢复相机、投影、`targetTexture`、对象启用状态和材质引用，退订回调并释放所拥有的纹理。按项目规则清理临时入口及其自动生成的 `.meta`。
- 最终色由 [FinalBlitPass](../../../Runtime/RenderPass/Core/PostProcessing/FinalBlitPass.cs) 写入 `camera.targetTexture`；每步确认指定相机实际完成渲染，并按提交帧号顺序消费异步读回。
- 对已有等长、同尺寸 PNG 序列配对编码时，使用偶数尺寸、`yuv420p`、固定 `-frames:v`（不用 `-shortest`、补帧或重采样）：

```bash
run='/absolute/path/to/capture'
a="$run/A/frame-%04d.png"
b="$run/B/frame-%04d.png"
fps=32
frames=96
ffmpeg=$(command -v ffmpeg) || ffmpeg=$(python -I -c 'import imageio_ffmpeg; print(imageio_ffmpeg.get_ffmpeg_exe())')
"$ffmpeg" -hide_banner -n \
  -framerate "$fps" -start_number 0 -i "$a" \
  -framerate "$fps" -start_number 0 -i "$b" \
  -filter_complex '[0:v][1:v]hstack=inputs=2[out]' -map '[out]' \
  -frames:v "$frames" -an -c:v libx264 -crf 14 -pix_fmt yuv420p \
  -movflags +faststart "$run/comparison.mp4"
```

- 细线有可能被 MP4 的 `yuv420p` 滤掉，有争议时看无损 `lossless.mkv` 解码帧或原始 PNG。交付有说明的 MP4、无损源路径、运行条件和局限；不要提交大体积视频或临时证据目录。

## 4. 判读运动与闪烁

- 动画不是指标。先用 `trajectory=static` 检查静止相机的噪声底，再切到 `pan` / `subpixel_pan` / `orbit` 测试运动场景。相机移动时逐帧比较屏幕固定像素会把正常的网纹位移算成闪烁；优先用网格/深度/运动矢量把同一表面点跨帧配准，避开轮廓、遮挡和几何断层，在无损原帧上报告亮度域、ROI 和指标。不要把视觉波动和 GPU 耗时混在同一次读回里，连续帧也不是独立性能样本。
- 亚像素控制：`subpixel_pan` 通过移动 `camera.transform`（`2 * depth * tan(verticalFov / 2) / height`）实现约 1 像素平移，避免 SRP 未把手工投影偏移落实到最终画面的问题；录制后仍应抽查首/尾帧确认产生预期位移。
- 例如 `StockingPressureLookDev` 的网袜：一组 96 帧固定远景横移，加一组约 1 像素相机平移。程序化菱格与 mipmap 遮罩在同一腿模位置拍摄；在无损帧上统计配准后的亮度波动，对比视频提供直观证据。该比较无法将更稳的画面只归因于 mipmap，因为程序化图案也有法线扰动，并且两组远景细纹对比度不同。
