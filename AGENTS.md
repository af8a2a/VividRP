# VividRP Agent Guide

## 1. Project Context

VividRP is a Unity Scriptable Render Pipeline package. Work from this package directory; the containing Unity project supplies the Editor environment. Read `package.json` for package dependencies and the containing project's `ProjectSettings/ProjectVersion.txt` for its actual Editor version before choosing tools or APIs.

- `Runtime/`: pipeline, render graph, subsystems, and runtime resources.
- `Editor/`: graph tooling, resource synchronization, and Editor integrations.
- `Shaders/`: shader code and includes; check the matching C# bindings when changing GPU interfaces.
- `Tests/Editor/`: Unity Editor tests.
- `SourceGenerators~/`: independent Roslyn generator and .NET tests; see its `README.md` for build/deployment details.
- `Tools~/` and `Documentation~/`: consult the relevant tool or feature documentation as needed.

## 2. Execution and Decisions

Complete authorized work through implementation and appropriate verification. For routine, reversible choices, follow nearby code and proceed; state assumptions only when they affect behavior or scope. Ask a focused question when missing information materially changes correctness, compatibility, data ownership, or an irreversible action. Continue independent work while waiting.

Start with the relevant instructions, working-tree status, implementation, callers, and existing tests. Search narrowly with `rg` and expand when the evidence requires it. For substantial work, give a short plan with observable completion criteria; skip formal planning for simple edits.

Follow the user's current request and accepted decisions. Apply skills and repository guidance within that scope; do not invent additional approval gates from general advice. If an applicable instruction blocks progress, identify its source and exact constraint, explain the unresolved step, and finish unaffected work.

Use subagents only when requested or explicitly authorized by applicable instructions. When using them, assign independent, bounded tasks with clear file ownership and validation expectations; review their results before integration.

## 3. Change Boundaries

Implement the smallest complete solution consistent with the existing architecture. Preserve local style, public contracts, serialized data, and CPU/GPU layout agreement. Add abstractions, dependencies, or fallback behavior only when the task needs them.

Keep edits tied to the request. Preserve pre-existing and concurrent changes; do not reset, overwrite, or clean unrelated work. Remove only dead code introduced by your own changes. If overlapping edits prevent a reliable merge, resolve the overlap with the user rather than guessing intent.

Fix the cause supported by evidence. Inspect ownership, lifetime, invalidation, and call sites before changing resource behavior. Do not hide failures by weakening assertions, disabling checks, or catching errors without handling them.

## 4. Rendering Performance and Correctness

Stable rendering paths must allocate zero managed memory after warm-up. This includes frame preparation, subsystem updates, pass preparation/recording, scene building, culling, history, virtual-texture scheduling, and helpers called per camera or instance.

- Reuse owned scratch collections, arrays, and descriptors. Copy into existing storage without aliasing mutable shared state.
- Cache names and recurring delegates. Keep string formatting, diagnostic dumps, LINQ, boxed enumeration, and `params` arrays out of stable paths.
- Cache layouts and validation by their actual inputs; invalidate when those inputs change. Recreate GPU resources only when their effective descriptors change.
- Preserve required initialization, defensive copies, disposal, and synchronization. Allocation reduction must not break resource ownership or rendering correctness.

For hot-path changes, add or update a focused allocation regression check where feasible: warm up, prepare inputs/delegates/assertion messages outside measurement, then measure repeated stable calls with `GC.GetAllocatedBytesForCurrentThread()`. Use profiler evidence for claims about other threads or whole-frame behavior. Respect the Editor-session restrictions below and report any measurement that remains unverified.

## 5. Verification and Handoff

Choose checks that address the changed behavior. Prefer a focused compilation or regression test; add broader coverage only for affected dependencies, failures, or unresolved risks. Documentation-only changes need content and diff checks, not a Unity build. Stop repeating successful checks unless new changes justify another run.

### Unit Test Scope Policy (High-Value Tests Only)

`Tests/Editor/` is strictly reserved for high-value verification of complex systems and invariants. **Do not add low-value unit tests.**

- **Keep / Add in `Tests/Editor/` only for**:
  - Complex stateful or multi-frame temporal simulations (e.g., Virtual Texture scheduling/eviction/feedback/compression, RenderGraph DAG compilation/culling/transient/camera history, VividECS, Particle Burst simulation, PrimitiveScene).
  - Culling, geometry, numerical, and physical-transport algorithm correctness (e.g., frustum/GPU culling, Meshlet clustering/simplification, clustered light bounds, radiative transport/MIS/BSDF).
  - Real GPU compute/raytracing kernel validation (e.g., VSM, TSR, Lumen/SDF GI, BSDF energy conservation, AOT material pipeline).
  - Compilers/IR/code generators, binary serialization codecs, and CPU/GPU or native interop struct ABI layout verification (`UnsafeUtility.SizeOf`, `Marshal.OffsetOf`, `IsLayoutSequential`).
- **Do NOT write unit tests for (use Unity CLI instead)**:
  - Simple component lifecycle, singleton registration/re-initialization, interface implementation (`as IFoo`), default values, clamping/getter-setter passthrough, or trivial utility wrappers.
  - Per-pass `*PassNodeTests` checking generated ports or `GeneratedRenderPassNodeRegistry` (covered by `SourceGenerators~/VividRP.RenderPassNodeGenerator.Tests`).
  - Shader/source text-grep "contract" tests (`File.ReadAllText` + `StringAssert.Contains` / `File.Exists`); use DXC compilation and real GPU or runtime checks instead.
  - Custom Inspectors, `VolumeComponent` editors, `PropertyDrawer`s, `DebugManager` UI paths, or Editor tool panels.
  - Thin `RenderPass` `Initialize()` / `Prepare()` wiring tests that reflect private fields or check descriptor copies without testing real rendering behavior.
  - One-off historical migration/convergence checks or tests targeting archived code/shaders.
- **Unity CLI verification replacements** (preferred when an Editor is connected via `com.unity.pipeline`):
  - `unity command vivid_smoke -- --request all` (or `rendergraphs`, `editors`, `resources`, `subsystems`) — non-destructive smoke check of RenderPassNode registry coverage, `.vrdg` asset resolution, Volume/Asset custom editors, DebugUI registration, `PipelineResources` shader errors, and core component wiring.
  - `unity command console get -- --since <cursor> --level error` — verify zero compile/import/runtime errors.
  - `unity command script eval`, `unity command agentic_frame_debugger`, `unity command agentic_gc`, `unity command vivid_diagnostics` — live Editor/scene behavior, pass execution, and GC verification.

For generator changes, the standalone test command is:

```powershell
dotnet test SourceGenerators~/VividRP.RenderPassNodeGenerator.Tests/VividRP.RenderPassNodeGenerator.Tests.csproj
```

When the task requires rebuilding and deploying the generator:

```powershell
dotnet build SourceGenerators~/VividRP.RenderPassNodeGenerator/VividRP.RenderPassNodeGenerator.csproj -c Release -t:DeployToUnity
```

These .NET tests are separate from Unity Test Framework tests. For other changes, use the applicable checks in Important Notes. Verify available tools, references, shader entry points, and defines before invoking them; do not invent a package-wide build command or treat an isolated compilation as proof of runtime rendering correctness.

Before handoff, inspect the final diff for scope, accidental generated changes, and whitespace errors. Distinguish checks that passed, checks that failed, and checks not run. If verification is blocked, give the specific reason and the smallest remaining manual check.

Respond in the user's language with concise progress updates and a final explanation of the result, relevant file links, validation, and material limitations. Preserve the original objective when the user adds a correction or asks a status question. Do not claim completion or performance improvements without supporting evidence.


## 6. Performance and A/B Experiment Budget
- Compare the same workload and settings; record cache/warmup conditions and the measured scope. Report pass timings as pass timings, not end-to-end speedups. Keep generated captures and images out of source control unless intentionally included as evidence.
- One run is one independent process launch measured after warmup. Frames within a run are not independent samples.
- Default protocol: interleaved A-B-A-B (4 runs). Stop and report when every B is on the same side of every A and the A/B gap exceeds the within-variant spread.
- Extend to at most 8 interleaved runs only when the first 4 are mixed, the gap is comparable to the spread, or a run is clearly disturbed (e.g. shader compile, thermal or background spike; name the cause). Do not extend once the result is already clear.
- If 8 runs are still inconclusive, stop and report "no measurable difference" with the observed numbers. Do not rerun to seek a clearer result. Exceeding 8 runs, or adding scenes/resolutions/settings beyond those the change affects, requires the user's approval with a stated reason.
- Iterate on candidates with a single quick A/B or diagnostic. Run the full A-B-A-B protocol and the correctness check only for the final candidate, not for every intermediate attempt.
- Functional changes follow the same principle: run the focused tests and one runtime check that cover the changed behavior; do not repeat a passing check for reassurance.
- For motion-dependent visual regressions (shimmer, moiré, ghosting, or convergence), follow the [VividRP frame-by-frame comparison skill](.agents/skills/vivid-render-comparison/SKILL.md): render paired lossless frames at identical poses and show a synchronized side-by-side video. Measure from the original frames, not the encoded video; keep this capture separate from performance timing.


## 7. Reference Code Porting Rules (Ground Truth Contract)

When porting, migrating, or adapting code from a mature reference implementation (e.g., Unreal Engine 5, official TechSamples, papers' reference code):

1. **Verbatim-First Mandate (原样搬运优先)**
  - Treat the reference implementation as the **numerical and algorithmic Ground Truth**.
  - **DO NOT** rewrite, simplify, "clean up", or "modernize" core algorithms, math expressions, magic numbers, bit-hacks, or branching logic from scratch.
  - Preserve exact mathematical ordering (e.g., multiply-add order, clamping bounds, epsilon values) to guarantee bit-level or visual parity.

2. **Thin Adapter Layer Only (仅编写胶水适配层)**
  - Restrict modifications strictly to **API/type translation and resource binding** (e.g., mapping `FVector` -> `float3`, `Texture2D` sampling macros, buffer layouts, or engine-specific headers).
  - Keep the reference function structure, variable naming, and control flow intact whenever possible so line-by-line diffing against the source remains trivial.

3. **Zero Silent Approximations (禁止静默近似)**
  - Never replace a complex reference step with a "simpler equivalent" or heuristic approximation without explicit user approval.
  - If a hardware feature, intrinsic, or API is missing in the target environment, **STOP and report the gap** instead of silently inventing a fallback.

4. **Mandatory Deviation Log (变更审计)**
  - Before finishing a port, list every non-syntactic deviation from the reference (e.g., coordinate system handedness, Y-flip, reversed-Z, precision downgrade `fp32` -> `fp16`). If there are no algorithmic deviations, explicitly state: `Deviation: None (verbatim logic port)`.

### Anti-Patterns (Strictly Forbidden)
- ❌ Re-deriving math formulas from memory instead of copying the provided reference code.
- ❌ Dropping "seemingly redundant" guards, bias terms, or performance optimizations (e.g., loop unrolling, wave intrinsics, precomputed LUTs).
- ❌ Refactoring a reference file into new abstractions/classes before parity is verified.

## 8. Important Notes
- Ignore shader compilation errors caused specifically by the D3D11 limit of 8 UAVs, including SPD and other shaders that exceed this limit. Treat these diagnostics as non-blocking during validation; do not change shaders or add D3D11 compatibility workarounds solely to eliminate them. This exception does not apply to other shader errors or errors on other graphics backends.
- C# structs uploaded directly to GPU buffers must use `[StructLayout(LayoutKind.Sequential)]` or an explicitly defined layout matching HLSL; never use `LayoutKind.Auto`. Runtime upgrades can reorder fields without changing the total struct size. In Unity 7000.0.0a7, this broke `VividGPUCullingContext` and `VividGPULODSelectionContext`, producing zero visible Meshlets while RTAS still worked.
- When changing GPU-shared structs or upgrading Unity, verify both buffer stride and individual field offsets against HLSL, including fixed arrays and padding. Extend the layout checks in `Tests/Editor/SubSystem/GPUDriven/VividGPUDrivenBufferSetTests.cs` as needed. Compilation and size-only checks do not prove layout compatibility; for missing geometry, inspect culling counters and indirect draw arguments separately from RTAS validation.
- Validate C# and shader changes with focused, non-Unity-test checks whenever possible. Use C# Roslyn or .NET assembly compilation for C# code, MCP-based Unity console inspection, DXC shader compilation, or equivalent targeted checks to confirm the result of a code change.
- Run Unity Test Framework unit tests only when Unity Editor is not running. If an open Unity Editor prevents `-batchmode` tests from running, treat that as an active interactive user session: do not use computer-use, UI automation, or similar means to start Unity tests proactively; instead, state in the final task handoff that the user should run the relevant Unity tests manually.
- Unity `.meta` files are auto-generated; do not manually create or edit them
- Always use `.hlsl` (never `.hlsli`) for VividRP shader include files; Unity assigns `DefaultImporter` to `.hlsli` instead of `ShaderIncludeImporter`, which prevents dependency tracking and leaves stale in-memory include caches in `UnityShaderCompiler` until Editor restart. Keep third-party vendor `.hlsli` files untouched unless intentionally migrating a vendor subtree.
- Do not hand-edit generated or synchronized artifacts such as `Editor/SourceGenerators/VividRP.RenderPassNodeGenerator.dll` or `Runtime/Resources/PipelineResources.asset`; rebuild the former from `SourceGenerators~/VividRP.RenderPassNodeGenerator` and update the latter through its sync pipeline
- Unity `.meta` files, generated assets, and package-relative paths must stay in sync when moving or renaming files
- The repository currently uses both `Packages/com.af8a2a.vividrp/...` and `Packages/VividRP/...` path constants; do not “fix” only one side during refactors — audit all package-relative paths together
- Package path changes require an audit of `Editor/PipelineResource/PipelineResourceUpdater.cs` and all package-relative constants found by the package path search below
- Keep temporary shader/compiler include aliases outside the containing Unity project and its package trees, preferably in a unique OS temporary directory. Never create a junction or directory symlink inside these trees that points back to the project, a package root, an ancestor, or another tree that can lead back to it. Verify the resolved temporary location before creating aliases.
- `Temp~`, other `~` directories, hidden directories, and `.gitignore` do not guarantee exclusion from Unity Search or filesystem-based recursive scanners. In Unity 7000.0.0a16, old include junctions under `Temp~` pointing back to VividRP caused `AssetIndexer.GetDependencies()` to traverse a cycle, accumulating directory handles and tens of GiB of memory. See [Startup memory isolation](Documentation~/StartupMemoryIsolation.md).
- Track every temporary link created by a tool and remove owned links in `finally`, including failure paths. Before removal, verify the absolute link path, reparse-point type, and expected target; remove only the link non-recursively and preserve its target. Do not recursively delete or traverse a link target, or remove pre-existing links whose ownership is unknown.
- After tools create directory aliases, audit for leftover links before starting Unity and before handoff, including after interrupted runs. Audit reparse points without following them; recursive directory checks must skip junctions/symlinks or detect cycles by resolved directory identity.
- When investigating startup memory or handle growth, run diagnostic Editor processes under an external watchdog. Set private-memory and handle-count limits from a measured normal startup; a fixed 4 GiB threshold alone is not a leak diagnosis for this project. Immediately terminate the diagnostic Editor and its workers on abnormal growth or a limit breach; do not wait for stack collection or a memory dump before stopping the process.
- Codex Only:When computer use is required, delegate the UI interaction phase to a sub-agent using `gpt-6.1-terra`. The main agent is responsible for providing the necessary context, coordinating the work, integrating the results, and performing final verification.
- Quick searches:
  - Pass/resource search: `rg "IRenderPass|RenderGraphResource|PipelineResource|ResourcePath" Runtime Editor Tests`
  - Editor/codegen search: `rg "GeneratedRenderPassNodeRegistry|RenderPassNodeSourceGenerator|GetRegisteredPassType" Editor Runtime Tests SourceGenerators~`
  - Package path audit: `rg "Packages/VividRP|Packages/com.af8a2a.vividrp|com.af8a2a.vividrp" Runtime Editor Tests package.json`


