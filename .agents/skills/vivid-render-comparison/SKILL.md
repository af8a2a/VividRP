---
name: vivid-render-comparison
description: 在 VividRP 中把对应的 Unity 渲染帧做成 A/B 对比视频，用于观察材质闪烁、摩尔纹、运动重影、时域收敛等单张截图无法说明的差异。固定场景与逐帧机位，保存无损原帧，验证实际渲染后再拼接编码。不用于性能计时或桌面录屏。
---

# VividRP 逐帧渲染对照视频

核心流程：**预先排好帧 → Unity 实际渲染 A/B → 按帧号一一配对 → 并排编码**。不要用人工录屏或间隔不固定的 Game View 截图充当确定性对照。已有配对原帧时，从编码步骤开始，无需打开 Unity。

## 1. 设计对照

- 读取 [AGENTS.md](../../../AGENTS.md) 和 [unity-cli skill](../unity-cli/SKILL.md)，检查实际项目路径、Editor 版本、当前场景、未保存状态和可用命令。已有 Editor 时用现有会话；不启动 Unity Test Framework，不清空控制台。记录采集前的 Console 游标。
- 先写下唯一变量。A/B 使用同一网格、位置、光照、曝光、后处理、分辨率、渲染比例、抗锯齿和相机轨迹。棚拍时，左右展品在不同位置容易受到不同强度的光；优先在同一个位置，逐批替换材质。按需求固定时间、种子和历史的预热策略；不要为了得到干净的视频私自关掉被测功能。
- 轨迹由帧号决定，不由墙钟决定。例：用 `i / (N - 1)` 插值相机位置与朝向，在指定机位逐帧渲染。记录采样轨迹和输出帧率，两者不是 GPU 实际耗时。模板帧数不是要求，选择能覆盖现象的最短序列。
- 输出到唯一的本地目录，优先用项目外的临时目录；在项目内留证据时用已确认被 Git 忽略的位置，例如包内 `Logs/`。忽略目录仍可能被 Unity 索引；不用递归链接，不覆盖旧证据。证据目录记录场景、材质、帧数、机位/运动方向、渲染设置、预热帧数、裁切和编码参数。

## 2. 让 Unity 逐帧渲染

- **静态复核**可先用发现的 `capture game_view` 命令从实际 Game View 导出 PNG 并检查画面。它适合证明场景/机位正确；重复运行命令不能保证连续帧或同一采样时刻。
- **确定性序列**优先复用仓库的 Editor 诊断入口；需要新入口时，用作用域受限的 Editor 诊断或项目支持的脚本入口。不要写入材质资产、场景或项目设置；先保存原状态，测试时临时调相机及 fixture，`finally` 恢复相机、投影和 `targetTexture`、对象启用状态和材质引用，退订回调并释放所拥有的纹理。按项目规则清理临时入口及其自动生成的 `.meta`。若权限不允许，报告缺口，不绕过。
- 在 VividRP，已验证的一种做法是给目标相机接一个固定尺寸的 `RenderTexture`，在 Editor 诊断里按帧序号设置机位、`Camera.Render()`、`ReadPixels` 成无损 PNG。只计**指定相机**的 `RenderPipelineManager.endCameraRendering`，每步确认实际完成一次渲染，并检查目标有正确画面。最终色由 [FinalBlitPass](../../../Runtime/RenderPass/Core/PostProcessing/FinalBlitPass.cs) 写入 `camera.targetTexture`；不支持主动渲染的路径应使用实际 Game View 的选定相机渲染回调，不能将清屏或上一帧当结果。
- 每一组从相同姿态和历史策略开始。只有需要复位时调用 `ResetPostProcessingHistory()`；预热后再按连续编号采集，如 `A/frame-0000.png`、`B/frame-0000.png`。使用相同裁切矩形，不做尺寸调整、亮度增强或时间插帧。若用 GPU 异步读回，文件名应绑定**提交时**的帧号，并等待读回全部完成再消费；不能取回调到达顺序当帧序。
- 检查 A/B 帧号区间一致、无缺帧或读回失败、尺寸一致。抽查开始、中间、结束帧，并用可预期的运动验证不是冻结或空画面。`Time.frameCount` 在 Edit Mode 可能不增长，用自己的 capture index。采集后检查 Console 增量和恢复状态，不靠文件存在证明成功。

## 3. 配对与编码

输入已经检查为两个等长、同尺寸的 PNG 序列（从 0 开始，以下为 96 帧示例；替换实际路径、编号格式、帧数和播放帧率）。原帧用于分析；MP4 只用于观看。任选已安装的 `ffmpeg`，不必为本流程安装或升级工具；下例可用现有的 `imageio-ffmpeg` 找到本机编码器。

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

- `hstack` 左 A、右 B。使用偶数尺寸（`yuv420p`），并避免用 `-shortest`、补帧或重采样掩盖输入缺帧。编码后重新解码，核实帧数和播放顺序，预览首/中/尾画面。标签可用 Pillow 或已有组件加在画面外；局部近邻放大、慢放或重播须标明，对两组一视同仁。细线有可能被 MP4 滤掉，有争议时看 PNG。
- 交付有说明的 MP4、少量关键帧或原帧路径、运行条件和局限。不要提交大体积 PNG、视频或本机证据路径，除非有意保留且经过确认。

## 4. 判读运动与闪烁

- 动画不是指标。检查静止相机的连续原帧当作噪声底；再移动相机测试。相机移动时逐帧比较屏幕固定像素，会把正常的网纹位移算成闪烁。优先用网格/深度/运动矢量把同一表面点跨帧配准，避开轮廓、遮挡和几何断层；使用一致的去趋势或高通窗口，报告亮度域、ROI 和指标。不要把视觉波动和 GPU 耗时混在同一次读回里，连续帧也不是独立性能样本。
- 可加亚像素控制：固定朝向，仅在相机平面上平移相当于约一像素的距离，按实际深度重投影配准。水平及垂直平移量可用 `2 * depth * tan(verticalFov / 2) / height` 换算；先检查首尾是否确实产生预期位移。曾遇到 SRP 没有把手工投影偏移落实到最终画面，不能只凭改了矩阵就算成功。
- 例如 `StockingPressureLookDev` 的网袜：一组 96 个固定远景横移机位，加一组约 1 像素的相机平移。程序化菱格与 mipmap 遮罩在同一腿模位置拍摄；PNG 上统计配准后的亮度波动，视频只提供直观证据。该比较无法将更稳的画面只归因于 mipmap，因为程序化图案也有法线扰动，并且两组远景细纹对比度不同。
