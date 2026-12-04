# Reference Code Porting Contract (Ground Truth)

Back to: [AGENTS.md](../../AGENTS.md) · [Documentation~ Index](../README.md)

Apply these rules whenever porting, migrating, or adapting code from a mature reference implementation (e.g., Unreal Engine 5, official TechSamples, or paper reference code).

## 1. Verbatim-First Mandate (原样搬运优先)

- Treat the reference implementation as the **numerical and algorithmic Ground Truth**.
- **DO NOT** rewrite, simplify, "clean up", or "modernize" core algorithms, math expressions, magic numbers, bit-hacks, or branching logic from scratch.
- Preserve exact mathematical ordering (e.g., multiply-add order, clamping bounds, epsilon values) to guarantee bit-level or visual parity.

## 2. Thin Adapter Layer Only (仅编写胶水适配层)

- Restrict modifications strictly to **API/type translation and resource binding** (e.g., mapping `FVector` -> `float3`, `Texture2D` sampling macros, buffer layouts, or engine-specific headers).
- Keep the reference function structure, variable naming, and control flow intact whenever possible so line-by-line diffing against the source remains trivial.

## 3. Zero Silent Approximations (禁止静默近似)

- Never replace a complex reference step with a "simpler equivalent" or heuristic approximation without explicit user approval.
- If a hardware feature, intrinsic, or API is missing in the target environment, **STOP and report the gap** instead of silently inventing a fallback.

## 4. Mandatory Deviation Log (变更审计)

- Before finishing a port, list every non-syntactic deviation from the reference (e.g., coordinate system handedness, Y-flip, reversed-Z, precision downgrade `fp32` -> `fp16`).
- If there are no algorithmic deviations, explicitly state: `Deviation: None (verbatim logic port)`.

## Strictly Forbidden Anti-Patterns

- Re-deriving math formulas from memory instead of copying the provided reference code.
- Dropping "seemingly redundant" guards, bias terms, or performance optimizations (e.g., loop unrolling, wave intrinsics, precomputed LUTs).
- Refactoring a reference file into new abstractions/classes before parity is verified.
