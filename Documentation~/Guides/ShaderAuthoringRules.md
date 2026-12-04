# Shader & CPU/GPU ABI Authoring Rules

Back to: [AGENTS.md](../../AGENTS.md) · [Documentation~ Index](../README.md)

## File Extensions & Package Paths

- **Always use `.hlsl` (never `.hlsli`)** for VividRP shader include files. Unity assigns `DefaultImporter` to `.hlsli` instead of `ShaderIncludeImporter`, breaking dependency tracking and leaving stale `UnityShaderCompiler` include caches until Editor restart. Keep third-party vendor `.hlsli` files untouched unless migrating a vendor subtree. *(Enforced by `Tools~/Check-RepoInvariants.py --rule hlsli-ban`.)*
- **Use canonical `Packages/com.vivid.render-pipelines/...`** (matching `package.json` `name`) in new shader `#include` directives and C# asset paths. Multi-root Editor fallback lookup belongs solely in `Editor/VividPackagePathUtility.cs` and explicit fallback registries. *(Enforced by `Tools~/Check-RepoInvariants.py --rule package-path-canonical`.)*

## CPU/GPU Struct ABI Safety

- Every C# struct uploaded to GPU buffers or marked `[GenerateHLSL]` **must** declare `[StructLayout(LayoutKind.Sequential)]` or `[StructLayout(LayoutKind.Explicit)]` — **never `LayoutKind.Auto`**. CoreCLR/Unity upgrades can reorder fields without changing total struct size (as happened in Unity 7000.0.0a7 on `VividGPUCullingContext` / `VividGPULODSelectionContext`). *(Enforced at compile time by Roslyn `VRPG007` and offline by `Tools~/Check-RepoInvariants.py --rule gpu-struct-layout`.)*
- When changing GPU-shared structs or upgrading Unity, verify **both total stride and individual field offsets** against HLSL (including fixed arrays and padding). Extend `Tests/Editor/SubSystem/GPUDriven/VividGPUDrivenBufferSetTests.cs` as needed; compilation and size-only checks do not prove layout compatibility. For missing geometry, inspect culling counters and indirect draw arguments separately from RTAS validation.

## Compiler Diagnostics & Standalone DXC

- **D3D11 8-UAV limit exception**: Ignore shader compilation errors caused specifically by the D3D11 limit of 8 UAVs (e.g., SPD, `OccluderDepthPyramid`, `HZBGenerate`, `ColorPyramid`). Do not alter shaders or add D3D11 compatibility workarounds solely to silence them. This exception does **not** apply to other shader errors or other graphics backends.
- **Standalone DXC / include scratch trees**: Keep temporary shader include aliases in a unique OS temp directory **outside** the containing Unity project and package trees (copy files or remove owned links in `finally`; see [StartupMemoryIsolation.md](../StartupMemoryIsolation.md)).
- **HLSL 2021**: See [Hlsl2021.md](../Hlsl2021.md) and `Tools~/Validate-Hlsl2021.py` before opting additional shaders into `#pragma hlsl_version 2021`.
