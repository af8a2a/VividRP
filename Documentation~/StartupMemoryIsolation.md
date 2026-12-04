# Startup memory isolation and directory-link safeguards

Back to: [AGENTS.md](../AGENTS.md) · [Documentation~ Index](README.md)

## Minimal SRP startup diagnostic

For an Editor-only minimal SRP diagnostic, set `VIVIDRP_STARTUP_SRP=minimal`
in the environment of the **new Editor process**. Clear it for normal rendering.
No pipeline asset or project setting is changed.

```powershell
$env:VIVIDRP_STARTUP_SRP = 'minimal'
# Launch the Editor using an external memory/handle watchdog.
# Restore this shell's previous environment value afterwards.
```

The pipeline keeps its declared `VividRenderPipeline` type, creates one reusable
command buffer, clears camera targets and submits. It skips global-settings
setup, RenderGraph, runtime subsystem initialization and normal subsystem
teardown. Player builds do not contain this diagnostic branch. Native plugin
preloading, Editor initialization callbacks, scene components and Unity's asset
indexer remain active, so a stable minimal run alone does not identify a plugin.

### External watchdog discipline

- Run diagnostic Editor processes under an external watchdog when investigating startup memory or handle growth.
- Set private-memory and handle-count limits from a measured normal startup; a fixed 4 GiB threshold alone is not a leak diagnosis for this project (startup caches and graphics initialization can legitimately exceed 4 GiB — distinguish a plateau from continuing growth).
- Immediately terminate the diagnostic Editor and its workers on abnormal growth or a limit breach; do not wait for stack collection or a memory dump before stopping the process.

## Directory-link safeguards (Recursive package aliases — 2026-11-06)

The observed runaway directory handles were traced to
`UnityEditor.Search.AssetIndexer.GetDependencies()` calling a recursive
`System.IO.Enumeration.FileSystemEnumerator`. Two old shader-capture include
trees under `Temp~/reference-pt-20261009/includes/Packages` and
`Temp~/openpbr-deferred-20261012/includes/Packages` contained junctions pointing
back to VividRP. Traversing either alias re-entered `Temp~` and repeated the tree.
The four temporary VividRP/CoreRP aliases were removed non-recursively; their
target directories and files were retained.

`Temp~`, other `~` directories, hidden directories, and `.gitignore` do **not**
guarantee exclusion from Unity Search or filesystem-based recursive scanners.

### Mandatory rules for temporary include aliases

1. Keep temporary shader/compiler include aliases **outside** the containing Unity project and its package trees (preferably in a unique OS temporary directory). Verify the resolved location before creating aliases; never create a junction or directory symlink inside these trees pointing back to the project, a package root, an ancestor, or any tree leading back to it.
2. Track every temporary link created by a tool and remove owned links in `finally`, including failure paths. Before removal, verify the absolute link path, reparse-point type, and expected target; remove only the link non-recursively and preserve its target. Never recursively delete or traverse a link target, or remove pre-existing links of unknown ownership.
3. Audit for leftover links before starting Unity and before handoff (including after interrupted runs) without following reparse points:

```powershell
python -B -X utf8 Tools~/Check-RepoInvariants.py --rule no-reparse-points
```
