---
name: vivid-pix-workflow
description: 在 VividRP 中执行 agentic PIX 工作流：检查 D3D12/PIX 注入、捕获指定相机与 pass、调用外部 vivid-pix-analyzer，并根据结构化证据诊断 GPU 事件、资源绑定、时序与计数器。用于 PIX 空 capture 排查、VividRP 捕获到分析的端到端验证，以及已有 .wpix 的定向分析；不用于通用 Unity 编辑或 Nsight 工作流。
---

# VividRP PIX Workflow

复用仓库维护的脚本与契约，交付可追溯的诊断与原始证据。不要复制捕获实现，也不要沿用历史验收中的路径、PID、pass 序号或事件编号。

- CLI 契约与默认/上限边界（分页、超时、重试）：见 [Tools~/PIX/README.md](../../../Tools~/PIX/README.md) 或 `--help`
- M0/M1/M2 协议、队列边界与字段覆盖：见 [Editor/AgenticDebugger/PIX.md](../../../Editor/AgenticDebugger/PIX.md)
- 原生工具构建与部署：见 [PluginSource~/PixCaptureNative~/README.md](../../../PluginSource~/PixCaptureNative~/README.md)

## 1. 定位与预检

1. 从 package 根目录（本文件 `../../..`）执行命令。读取 `package.json` 及宿主项目的 `ProjectSettings/ProjectVersion.txt`，确认 `$project`、`$pix`（以及仅在启动时需要的 `$editor`），验证 Python 3.10+、Unity CLI 与 `Tools~/PIX/bin/vivid-pix-analyzer.exe`。操控场景时使用 `unity-cli` skill，不手改序列化资产。
2. 先对当前会话执行预检：

```powershell
unity command agentic_gpu_debugger --project-path $project --backend pix --action preflight --format json
```

检查 D3D12、VividRP、native 可用性、已注入 PIX 路径、会话占用、active graph、相机与精确 pass markers。选定正常渲染的 `$camera` 与预期含非零 draw/dispatch 的**精确 `$marker`**；歧义或缺失必须解决，不得自动换 pass 凑过。

## 2. 按状态选择入口

| 当前状态 | 决策与行动 |
| --- | --- |
| Editor 已正确注入且工具匹配 | 直接复用会话，运行第 3 节 `diagnose`。 |
| 原生工具缺失或需更新 | 按 [原生构建指南](../../../PluginSource~/PixCaptureNative~/README.md) 构建部署；已加载且变更的 DLL 须正常关闭 Editor 后替换。 |
| 项目尚未打开 | 用下方 `launch` 通过官方 `pixtool launch` 早注入（输出目录须尚不存在）。 |
| Editor 已打开但注入缺失/版本不匹配 | 晚加载 DLL 无法修复已有 D3D12 device。明确告知需正常关闭后重启；未经授权不得强杀或自动重启。 |
| 已有目标 `.wpix`，仅需继续分析 | 按 [PIX.md](../../../Editor/AgenticDebugger/PIX.md) 直接调用外部分析器（`diagnose` 会生成新 capture）。 |

仅项目已关闭时使用的启动命令：

```powershell
$launchOutput = Join-Path (Get-Location) ('Temp~/PIX-runs/launch-' + [guid]::NewGuid().ToString('N'))
python -X utf8 ./Tools~/PIX/vivid_pix_agent.py launch --project $project --pix $pix --editor $editor --output $launchOutput
```

遇被活跃进程独占持有的 `UnityLockfile` 不得强杀或强制删锁绕过；若 Editor 已正常退出（OS 独占句柄检测未锁定且目标项目无活跃 `Unity.exe` 进程），Windows 上偶发残留的 0 字节陈旧 `UnityLockfile` 由 `vivid_pix_agent.py launch` 自动核验清理并继续启动，不阻塞流程。启动超时先查保留的 PID、日志和进程状态，不重复拉起 Editor。

## 3. 捕获与定向分析

先明确问题再按需加可选 replay 参数；基础命令已包含捕获、内容验证、事件、pipeline 与静态资源绑定：

```powershell
$diagnoseOutput = Join-Path (Get-Location) ('Temp~/PIX-runs/diagnose-' + [guid]::NewGuid().ToString('N'))
python -X utf8 ./Tools~/PIX/vivid_pix_agent.py diagnose --project $project --pix $pix --output $diagnoseOutput --camera $camera --marker $marker --question '<明确问题>'
```

按需追加：
- `--timing`：所选事件 replay 时序（不能代表整帧耗时或瓶颈）。
- `--accessed`：实际访问资源（静态绑定不能替代）。
- `--counter 'Exact Name'`：最多 4 个精确计数器名（`--question` 不会自动选指标）。
- `--occupancy`：仅在需要时请求，接受 SDK 明确返回不可用。

默认选取精确 marker 下首个 `gpuWork=true` 的非零事件（不代表最慢事件）。`queueId` + `eventIndex` 仅在同一份 capture 内有效；对已有 capture 追加查询时保留原始路径、session、expected pass、boundary mode 与 SHA-256，使用新 request ID 和输出文件并分页限流。

## 4. 证据门槛与失败处理

- **Hard gate**：必须到达经过内容验证的 `ready`（目标 pass 有真实 GPU 工作，session 边界成对有序，`boundaryMode=all` 要求 4 个逻辑 queue scope 通过）。文件存在/大小、HRESULT 或 fence 完成均不构成成功证据。
- **Console 游标**：新增渲染错误、游标重置或证据丢失不得视为干净验收。
- **Schema & 限制**：校验 analyzer schema 3、SHA-256 与退出码一致；读取 `diagnosis.json`（schema 1）中的 `limitations`、截断标志与可选查询状态，不能只看 `success=true`。
- **失败不掩盖**：仅 capture 阶段瞬态 `editor_busy` 允许脚本内有限重试；preflight 失败、缺 pass、空捕获、渲染错误与超时均保留证据并诊断。失败/取消仅释放本次持有的 session；每次使用新输出目录。

## 5. 解读与交付

优先读 `diagnosis.json` 及链接的有界 JSON，不把 `.wpix` 二进制送入上下文。

- `queueType`：0=graphics、1=compute、2=copy；graph 的 `asyncCompute` 选项不证明实际在 compute queue 执行。
- 区分静态绑定与实际访问资源；保留 64 位字符串精度与单位；未解码 counter 只报 raw/format，不得把 unavailable/null 写成 0。
- 历史限制（如 occupancy `E_NOTIMPL`、counter format 7、Unity DXBC shader hash 缺失）及 [M3 实机验收记录](../../../Documentation~/AgenticPixM3Acceptance.md) 仅作参考，以当前 SDK 实际返回为准。
- 修改工作流脚本后运行 `python -X utf8 ./Tools~/PIX/test_workflow.py`；Editor 运行中不得启动 Unity Test Framework。交付时链接证据并区分通过、失败、未验证项及清理状态。
