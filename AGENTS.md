# VividRP Agent Guide

## 1. Project Context

VividRP is a Unity Scriptable Render Pipeline package (`Packages/com.vivid.render-pipelines`; see `package.json` for dependencies and the containing Unity project's `ProjectSettings/ProjectVersion.txt` for the active Editor version). Embedded `Packages/CoreRP` is a separate repository synced alongside Unity upgrades.

- `Runtime/`: pipeline, render graph, subsystems, and runtime resources.
- `Editor/`: graph tooling, resource synchronization (`PipelineResourceUpdater.cs`), `AgenticDebugger/`, and `Tools/Diagnostics/`.
- `Shaders/`: shader code and includes (keep C# bindings and GPU struct ABI aligned).
- `Tests/Editor/`: high-value Unity Editor tests only.
- `SourceGenerators~/`: independent Roslyn generator/validator (`VividRP.RenderPassNodeGenerator`) and `.NET` tests.
- `Tools~/` & `Documentation~/`: validators, diagnostic CLIs, architecture specs, and scoped agent guides.

## 2. Global Constraints

- **Scope & safety**: Implement the smallest complete change consistent with local architecture. Preserve pre-existing/concurrent edits; never hide failures by weakening assertions or swallowing errors. Ask focused questions only when missing information materially changes correctness, compatibility, ownership, or irreversible actions. Use subagents only when requested or authorized by instructions.
- **Zero-alloc stable render paths**: Frame preparation, subsystem updates, pass prepare/record, scene building, culling, history, VT scheduling, and per-camera/instance helpers must allocate **0 B** managed memory after warmup. Reuse scratch buffers/collections, cache names/delegates, avoid LINQ/boxing/string-formatting/`params`, and recreate GPU resources only when effective descriptors change.
- **CPU/GPU ABI & shaders**: GPU-shared / `[GenerateHLSL]` structs must declare `[StructLayout(LayoutKind.Sequential)]` or `[StructLayout(LayoutKind.Explicit)]` (never `LayoutKind.Auto`; enforced by Roslyn `VRPG007`) and verify field offsets against HLSL. Always use `.hlsl` (never `.hlsli`) for VividRP includes and canonical `Packages/com.vivid.render-pipelines/...` paths (enforced by `Tools~/Check-RepoInvariants.py`). Ignore **only** D3D11 8-UAV shader compile limit errors; never add D3D11 workarounds solely to silence them.
- **Unity assets & generated artifacts**: Never manually create or edit `.meta` files. Never hand-edit `Editor/SourceGenerators/VividRP.RenderPassNodeGenerator.dll` (rebuild via `DeployToUnity`) or `Runtime/Resources/PipelineResources.asset` (update via `PipelineResourceUpdater`).
- **Active Editor session**: Run Unity Test Framework (`-batchmode`) tests **only when Unity Editor is not running**. If an interactive Editor is open, do not UI-automate test runs; verify via Unity CLI / offline checks and list manual Unity tests in handoff.
- **No workspace junctions/symlinks**: Keep temporary shader/compiler include aliases outside the Unity project and package trees (e.g., OS temp dir), remove owned links non-recursively in `finally`, and audit with `Check-RepoInvariants.py` (enforced by `no-reparse-points`).
- **Codex Only**: When computer use is required, delegate the UI interaction phase to a sub-agent using `gpt-6.1-terra`; the main agent coordinates context, integration, and final verification.

## 3. Verification & Handoff Entrypoints

Choose focused checks matching the change; stop repeating passing checks unless new edits warrant re-running.

```powershell
# Fast offline repo invariant checks (.hlsli, junctions, GPU StructLayout, canonical paths, test scope, doc links, .meta)
python -B -X utf8 Tools~/Check-RepoInvariants.py

# Roslyn generator/validator tests & Unity DLL deploy (when touching SourceGenerators~/)
dotnet test SourceGenerators~/VividRP.RenderPassNodeGenerator.Tests/VividRP.RenderPassNodeGenerator.Tests.csproj
dotnet build SourceGenerators~/VividRP.RenderPassNodeGenerator/VividRP.RenderPassNodeGenerator.csproj -c Release -t:DeployToUnity

# Live Editor verification (when connected via com.unity.pipeline)
unity command vivid_smoke -- --request all --format json
unity command console get -- --since <cursor> --level error --format json
```

Before handoff: inspect `git diff --check` and scope, respond in the user's language, link changed files, and explicitly separate **passed**, **failed**, and **not run / unverified** checks (never claim unverified passes or performance gains).

## 4. Progressive Knowledge Index (Load On Demand)

| Task / Scope | Authoritative Reference |
| --- | --- |
| Adding or editing `Tests/Editor/` | [Unit Test Scope Policy](Documentation~/Guides/UnitTestScopePolicy.md) |
| Editing `Shaders/` or GPU-shared structs | [Shader & GPU ABI Rules](Documentation~/Guides/ShaderAuthoringRules.md) |
| **Porting UE5 / paper / reference code** | **MUST read** [Reference Code Porting Contract](Documentation~/Guides/ReferencePortingContract.md) |
| Performance benchmarks or A/B experiments | [Performance & A/B Protocol](Documentation~/Guides/PerformanceAndABProtocol.md) |
| Startup memory / directory-link diagnostics | [Startup Memory Isolation](Documentation~/StartupMemoryIsolation.md) |
| Motion/shimmer A/B comparison video | [vivid-render-comparison skill](.agents/skills/vivid-render-comparison/SKILL.md) · [RenderRecorder](Editor/AgenticDebugger/RenderRecorder.md) |
| Stylized toon character craft & audit | [vivid-toon-character-craft skill](.agents/skills/vivid-toon-character-craft/SKILL.md) · [Validate-ToonCharacter.py](Tools~/ToonCharacter/Validate-ToonCharacter.py) · [Validator Docs](Tools~/ToonCharacter/README.md) |
| PIX GPU capture & analysis | [vivid-pix-workflow skill](.agents/skills/vivid-pix-workflow/SKILL.md) · [PIX spec](Editor/AgenticDebugger/PIX.md) |
| Frame Debugger, GC Profiler & Diagnostics | [AgenticDebugger](Editor/AgenticDebugger/README.md) · [GCProfiler](Editor/AgenticDebugger/GCProfiler.md) · [Diagnostics CLI](Tools~/Diagnostics/README.md) |
| Unity Editor CLI commands | [unity-cli skill](.agents/skills/unity-cli/SKILL.md) |
| Subsystem architecture, specs & GI archive | [Documentation~ Index](Documentation~/README.md) · [SourceGenerators~](SourceGenerators~/README.md) |
