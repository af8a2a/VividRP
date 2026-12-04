# Unit Test Scope Policy (`Tests/Editor/`)

Back to: [AGENTS.md](../../AGENTS.md) · [Documentation~ Index](../README.md)

`Tests/Editor/` is strictly reserved for high-value verification of complex systems and invariants. **Do not add low-value unit tests.** Deterministic anti-patterns are enforced by `python -B -X utf8 Tools~/Check-RepoInvariants.py --rule test-scope-policy`.

## Keep / Add in `Tests/Editor/` Only For

- Complex stateful or multi-frame temporal simulations (e.g., Virtual Texture scheduling/eviction/feedback/compression, RenderGraph DAG compilation/culling/transient/camera history, VividECS, Particle Burst simulation, PrimitiveScene).
- Culling, geometry, numerical, and physical-transport algorithm correctness (e.g., frustum/GPU culling, Meshlet clustering/simplification, clustered light bounds, radiative transport/MIS/BSDF).
- Real GPU compute/raytracing kernel validation (e.g., VSM, TSR, Lumen/SDF GI, BSDF energy conservation, AOT material pipeline).
- Compilers/IR/code generators, binary serialization codecs, and CPU/GPU or native interop struct ABI layout verification (`UnsafeUtility.SizeOf`, `Marshal.OffsetOf`, `IsLayoutSequential`, e.g., `Tests/Editor/SubSystem/GPUDriven/VividGPUDrivenBufferSetTests.cs`).
- Focused hot-path zero-allocation regression checks: warm up first, prepare inputs/delegates/assertion messages outside measurement, then measure repeated stable calls with `GC.GetAllocatedBytesForCurrentThread()`.

## Do NOT Write Unit Tests For (Use Unity CLI Instead)

- Simple component lifecycle, singleton registration/re-initialization, interface implementation (`as IFoo`), default values, clamping/getter-setter passthrough, or trivial utility wrappers.
- Per-pass `*PassNodeTests` checking generated ports or `GeneratedRenderPassNodeRegistry` (enforced by `Check-RepoInvariants.py`; covered by `SourceGenerators~/VividRP.RenderPassNodeGenerator.Tests`).
- Shader/source text-grep "contract" tests (`File.ReadAllText` + `StringAssert.Contains` / `File.Exists`; enforced by `Check-RepoInvariants.py`); use DXC compilation and real GPU or runtime checks instead.
- Custom Inspectors, `VolumeComponent` editors, `PropertyDrawer`s, `DebugManager` UI paths, or Editor tool panels.
- Thin `RenderPass` `Initialize()` / `Prepare()` wiring tests that reflect private fields or check descriptor copies without testing real rendering behavior.
- One-off historical migration/convergence checks or tests targeting archived code/shaders.

## Unity CLI Verification Replacements

When an Editor is connected via `com.unity.pipeline`:

- `unity command vivid_smoke -- --request all` (or `rendergraphs`, `editors`, `resources`, `subsystems`) — non-destructive smoke check of RenderPassNode registry coverage, `.vrdg` asset resolution, Volume/Asset custom editors, DebugUI registration, `PipelineResources` shader errors, and core component wiring.
- `unity command console get -- --since <cursor> --level error` — verify zero compile/import/runtime errors.
- `unity command script eval`, `unity command agentic_frame_debugger`, `unity command agentic_gc`, `unity command vivid_diagnostics` — live Editor/scene behavior, pass execution, and GC verification.

## Active Editor Session Constraint

Run Unity Test Framework (`-batchmode`) tests **only when Unity Editor is not running**. If an interactive Editor is open, do not use UI automation to launch tests; compile/validate offline and state in handoff which Unity tests the user should run manually.
