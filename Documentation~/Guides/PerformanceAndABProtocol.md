# Performance and A/B Experiment Protocol

Back to: [AGENTS.md](../../AGENTS.md) · [Documentation~ Index](../README.md)

Apply this protocol to GPU/CPU performance comparisons, A/B experiments, and motion-dependent visual regression checks.

## Measurement Discipline

- Compare the same workload and settings; record cache/warmup conditions and the measured scope.
- Report pass timings as pass timings, not end-to-end speedups.
- Keep generated captures and images out of source control unless intentionally included as evidence.
- **One run = one independent process launch measured after warmup.** Frames within a single run are not independent samples.

## Interleaved A/B Budget

- **Default protocol**: interleaved `A-B-A-B` (4 runs). Stop and report when every B is on the same side of every A and the A/B gap exceeds the within-variant spread.
- **Extension (max 8 runs)**: extend only when the first 4 runs are mixed, the gap is comparable to the spread, or a run is clearly disturbed (e.g., shader compile, thermal or background spike — name the cause). Do not extend once the result is already clear.
- **Inconclusive stop**: if 8 runs are still inconclusive, stop and report "no measurable difference" with the observed numbers. Do not rerun to seek a clearer result.
- Exceeding 8 runs, or adding scenes/resolutions/settings beyond those the change affects, requires user approval with a stated reason.

## Iteration vs. Final Verification

- Iterate on candidates with a single quick A/B or diagnostic (`Tools~/Diagnostics/vivid_diagnostics.py`).
- Run the full `A-B-A-B` protocol and correctness checks only for the final candidate, not every intermediate attempt.
- Functional changes follow the same budget principle: run focused tests and one runtime check covering the changed behavior; do not repeat passing checks for reassurance.

## Motion-Dependent Visual Regressions

- For shimmer, moiré, ghosting, or temporal convergence, follow [vivid-render-comparison](../../.agents/skills/vivid-render-comparison/SKILL.md): render paired lossless frames at identical poses and produce a synchronized side-by-side video.
- Measure metrics from the lossless original frames (`lossless.mkv`), not the encoded MP4; keep visual captures separate from performance timing.
