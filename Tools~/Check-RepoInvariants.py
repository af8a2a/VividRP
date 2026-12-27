#!/usr/bin/env python3
"""Mechanized repository invariant checker for VividRP.

Enforces deterministic rules that were previously prose-only in AGENTS.md:
  - hlsli-ban: VividRP shader includes must use .hlsl (never .hlsli) outside vendor subtrees.
  - no-reparse-points: No directory junctions or symlinks inside the package tree.
  - gpu-struct-layout: [GenerateHLSL] structs must declare Sequential/Explicit StructLayout; no LayoutKind.Auto.
  - package-path-canonical: Use package.json canonical root (Packages/com.vivid.render-pipelines) outside explicit fallback lists.
  - test-scope-policy: Ban *PassNodeTests.cs and shader source text-grep tests in Tests/Editor/.
  - doc-links: Local markdown links in agent/index docs must resolve and must not target Temp~/.
  - unity-meta-orphan: Every tracked .meta file must have a matching asset or directory.
  - no-asset-vt-streams: Ban new .vividvt.stream binaries inside Packages/ (and optionally Assets/ via --check-project-assets).
  - no-legacy-svt-path-hardcoding: Ban hardcoded legacy SVT/Bin folder paths and StreamedVirtualTextureBinaryFolderName regressions.
"""

from __future__ import annotations

import argparse
from dataclasses import asdict, dataclass
import json
import os
from pathlib import Path
import re
import stat
import subprocess
import sys
from typing import Iterable


WIN_FILE_ATTRIBUTE_REPARSE_POINT = 0x0400

VENDOR_HLSLI_PREFIXES = (
    "Shaders/ThirdParty/",
    "Shaders/Material/Hair/Vendor/",
    "Shaders/Core/Private/NRD/REBLUR/Private/",
)

LEGACY_HLSLI_ALLOWLIST = frozenset({
    "Shaders/Core/Private/NRD/REBLUR/VividReblurSignalEncoding.hlsli",
})

LEGACY_PACKAGE_PREFIXES = (
    "Packages/com.af8a2a.vividrp",
    "Packages/VividRP",
    "Packages/Custom_URP",
)

PACKAGE_FALLBACK_REGISTRY_ALLOWLIST = frozenset({
    "Editor/VividPackagePathUtility.cs",
    "Runtime/RenderPipeline/VividRenderPipeline.cs",
    "Editor/GPUDriven/Material/VividSlabShaderImporter.cs",
    "Tests/Editor/SubSystem/GPUDriven/MaterialProgramCatalogAssetTests.cs",
    "Tests/Editor/SubSystem/GPUDriven/SimpleSlabEnergyTests.cs",
})

LEGACY_PACKAGE_PATH_BASELINE = frozenset({
    "Runtime/SubSystem/GPUDriven/Bindless/NativeBindlessTextureDescriptorAllocator.cs",
    "Tests/Editor/RenderPass/Shadows/VirtualShadowMapAreaLightTests.cs",
    "Tests/Editor/RenderPass/Shadows/VirtualShadowMapLocalShadowPhase3Tests.cs",
    "Tests/Editor/RenderPass/Shadows/VirtualShadowMapScaleAndDebugPhase4Tests.cs",
    "Tests/Editor/RenderPass/Shadows/VirtualShadowMapUnityMeshRendererPhase2Tests.cs",
    "Tests/Editor/RenderPass/Shadows/VirtualShadowMapUnityMeshRendererPhase3Tests.cs",
})

COMPILER_TEST_ALLOWLIST = frozenset({
    "Tests/Editor/SubSystem/GPUDriven/MaterialCoverageHlslBackendTests.cs",
    "Tests/Editor/SubSystem/GPUDriven/MaterialGraphEditorTests.cs",
    "Tests/Editor/SubSystem/GPUDriven/MaterialProgramCatalogAssetTests.cs",
    "Tests/Editor/SubSystem/GPUDriven/MaterialSurfaceHlslBackendTests.cs",
    "Tests/Editor/SubSystem/GPUDriven/VividSlabShaderImporterTests.cs",
})

LEGACY_VT_STREAM_BASELINE = frozenset({
    "Samples/SurfaceCacheCornellBox/GPUDrivenGenerated/SVT/Bin/Layered Panel_79db4ea6c8f298443b256785b78709ac_0000000000200B20_GPUDriven_Surface.vividvt.stream",
})

LEGACY_SVT_PATH_TEST_ALLOWLIST = frozenset({
    "Tests/Editor/SubSystem/VirtualTexture/VividVirtualTextureAssetBuilderTests.cs",
})

BANNED_LEGACY_SVT_PATH_TOKENS = (
    "SVT/Bin",
    "SVT\\\\Bin",
    "StreamedVirtualTextureBinaryFolderName",
)

AGENT_DOC_GLOBS = (
    "AGENTS.md",
    "Tests/Editor/AGENTS.md",
    "Shaders/AGENTS.md",
    ".agents/skills/vivid-pix-workflow/SKILL.md",
    ".agents/skills/vivid-render-comparison/SKILL.md",
    ".agents/skills/vivid-toon-character-craft/SKILL.md",
    ".agents/skills/vivid-toon-character-craft/references/*.md",
    "Documentation~/README.md",
    "Documentation~/StartupMemoryIsolation.md",
    "Documentation~/Guides/*.md",
    "Editor/AgenticDebugger/*.md",
    "Tools~/PIX/README.md",
    "Tools~/Diagnostics/README.md",
    "Tools~/ToonCharacter/README.md",
    "SourceGenerators~/README.md",
)

STRUCT_DECL_RE = re.compile(
    r"(?ms)((?:\[[^\]]+\]\s*)*)(?:public|internal|private|protected)?\s*"
    r"(?:readonly\s+)?(?:unsafe\s+)?(?:partial\s+)?struct\s+(\w+)"
)
MD_LINK_RE = re.compile(r"!?\[[^\]]*\]\(([^)]+)\)")


@dataclass(frozen=True)
class Finding:
    rule: str
    severity: str
    path: str
    line: int
    message: str
    fix: str


def _rel_posix(path: Path, root: Path) -> str:
    return path.relative_to(root).as_posix()


def _is_reparse_point(path: Path) -> bool:
    try:
        st = os.lstat(path)
    except OSError:
        return False
    if stat.S_ISLNK(st.st_mode):
        return True
    attrs = getattr(st, "st_file_attributes", 0)
    return bool(attrs & WIN_FILE_ATTRIBUTE_REPARSE_POINT)


def _walk_no_follow(root: Path, skip_dirs: frozenset[str]) -> Iterable[tuple[Path, list[str], list[str]]]:
    stack = [root]
    while stack:
        current = stack.pop()
        dirs: list[str] = []
        files: list[str] = []
        try:
            with os.scandir(current) as it:
                for entry in it:
                    is_sym = entry.is_symlink()
                    if is_sym:
                        dirs.append(entry.name)
                        continue
                    is_dir = entry.is_dir(follow_symlinks=False)
                    if is_dir:
                        if entry.name in skip_dirs:
                            continue
                        entry_path = Path(entry.path)
                        dirs.append(entry.name)
                        if not _is_reparse_point(entry_path):
                            stack.append(entry_path)
                    else:
                        files.append(entry.name)
        except OSError:
            continue
        yield current, dirs, files


def check_no_reparse_points(root: Path) -> list[Finding]:
    findings: list[Finding] = []
    skip = frozenset({".git"})
    for current, dirs, _ in _walk_no_follow(root, skip):
        for name in dirs:
            candidate = current / name
            if _is_reparse_point(candidate):
                findings.append(
                    Finding(
                        rule="no-reparse-points",
                        severity="error",
                        path=_rel_posix(candidate, root),
                        line=1,
                        message="Directory junction or symlink found inside package tree.",
                        fix=(
                            "Remove the link non-recursively (preserving its target) and keep temporary "
                            "shader/compiler include aliases in an OS temp directory outside the Unity project "
                            "(see Documentation~/StartupMemoryIsolation.md)."
                        ),
                    )
                )
    return findings


def check_hlsli_ban(root: Path, strict_baseline: bool = False) -> list[Finding]:
    findings: list[Finding] = []
    shaders_root = root / "Shaders"
    if not shaders_root.is_dir():
        return findings
    for current, _, files in _walk_no_follow(shaders_root, frozenset({".git"})):
        for fn in files:
            if not fn.lower().endswith(".hlsli"):
                continue
            rel = _rel_posix(current / fn, root)
            if any(rel.startswith(prefix) for prefix in VENDOR_HLSLI_PREFIXES):
                continue
            if not strict_baseline and rel in LEGACY_HLSLI_ALLOWLIST:
                continue
            findings.append(
                Finding(
                    rule="hlsli-ban",
                    severity="error",
                    path=rel,
                    line=1,
                    message="VividRP shader include uses .hlsli instead of .hlsl.",
                    fix=(
                        "Rename to .hlsl (and update #include sites) so Unity assigns ShaderIncludeImporter "
                        "instead of DefaultImporter."
                    ),
                )
            )
    return findings


def check_gpu_struct_layout(root: Path) -> list[Finding]:
    findings: list[Finding] = []
    for sub in ("Runtime", "Editor"):
        sub_root = root / sub
        if not sub_root.is_dir():
            continue
        for current, _, files in _walk_no_follow(sub_root, frozenset({"bin", "obj", "Tests~"})):
            for fn in files:
                if not fn.endswith(".cs"):
                    continue
                fp = current / fn
                text = fp.read_text(encoding="utf-8-sig", errors="replace")
                if "struct " not in text:
                    continue
                for m in STRUCT_DECL_RE.finditer(text):
                    attrs, name = m.group(1), m.group(2)
                    line = text.count("\n", 0, m.start(2)) + 1
                    has_auto = "LayoutKind.Auto" in attrs
                    has_safe = "LayoutKind.Sequential" in attrs or "LayoutKind.Explicit" in attrs
                    has_hlsl = "GenerateHLSL" in attrs
                    if has_auto:
                        findings.append(
                            Finding(
                                rule="gpu-struct-layout",
                                severity="error",
                                path=_rel_posix(fp, root),
                                line=line,
                                message=f"Struct '{name}' explicitly uses LayoutKind.Auto.",
                                fix="Replace with [StructLayout(LayoutKind.Sequential)] or [StructLayout(LayoutKind.Explicit)] (VRPG007).",
                            )
                        )
                    elif has_hlsl and not has_safe:
                        findings.append(
                            Finding(
                                rule="gpu-struct-layout",
                                severity="error",
                                path=_rel_posix(fp, root),
                                line=line,
                                message=f"[GenerateHLSL] struct '{name}' lacks explicit Sequential/Explicit StructLayout.",
                                fix="Add [StructLayout(LayoutKind.Sequential)] (or Explicit) and verify field offsets against HLSL (VRPG007).",
                            )
                        )
    return findings


def _read_canonical_package_root(root: Path) -> str:
    pkg_json = root / "package.json"
    if pkg_json.is_file():
        data = json.loads(pkg_json.read_text(encoding="utf-8-sig"))
        name = data.get("name")
        if isinstance(name, str) and name.strip():
            return f"Packages/{name.strip()}"
    return "Packages/com.vivid.render-pipelines"


def check_package_paths(root: Path, strict_baseline: bool = False) -> list[Finding]:
    findings: list[Finding] = []
    canonical = _read_canonical_package_root(root)
    exts = {".cs", ".hlsl", ".shader", ".compute", ".raytrace", ".template"}
    for sub in ("Runtime", "Editor", "Shaders", "Tests"):
        sub_root = root / sub
        if not sub_root.is_dir():
            continue
        for current, _, files in _walk_no_follow(sub_root, frozenset({"bin", "obj", "ThirdParty", "Vendor"})):
            for fn in files:
                if Path(fn).suffix.lower() not in exts:
                    continue
                fp = current / fn
                rel = _rel_posix(fp, root)
                if rel in PACKAGE_FALLBACK_REGISTRY_ALLOWLIST:
                    continue
                if not strict_baseline and rel in LEGACY_PACKAGE_PATH_BASELINE:
                    continue
                text = fp.read_text(encoding="utf-8-sig", errors="replace")
                for line_no, line_text in enumerate(text.splitlines(), 1):
                    for legacy in LEGACY_PACKAGE_PREFIXES:
                        if legacy in line_text:
                            findings.append(
                                Finding(
                                    rule="package-path-canonical",
                                    severity="error",
                                    path=rel,
                                    line=line_no,
                                    message=f"Legacy package path prefix '{legacy}' used instead of '{canonical}'.",
                                    fix=f"Use '{canonical}/...' (or route through VividPackagePathUtility for Editor fallback resolution).",
                                )
                            )
    return findings


def check_test_scope_policy(root: Path) -> list[Finding]:
    findings: list[Finding] = []
    tests_root = root / "Tests" / "Editor"
    if not tests_root.is_dir():
        return findings
    for current, _, files in _walk_no_follow(tests_root, frozenset({"bin", "obj"})):
        for fn in files:
            if not fn.endswith(".cs"):
                continue
            fp = current / fn
            rel = _rel_posix(fp, root)
            if fn.endswith("PassNodeTests.cs"):
                findings.append(
                    Finding(
                        rule="test-scope-policy",
                        severity="error",
                        path=rel,
                        line=1,
                        message="Per-pass *PassNodeTests.cs violates Unit Test Scope Policy.",
                        fix=(
                            "Remove per-pass PassNode boilerplate tests; generator contracts belong in "
                            "SourceGenerators~/VividRP.RenderPassNodeGenerator.Tests and runtime wiring is verified by vivid_smoke."
                        ),
                    )
                )
            if rel in COMPILER_TEST_ALLOWLIST:
                continue
            text = fp.read_text(encoding="utf-8-sig", errors="replace")
            has_read_text = "File.ReadAllText(" in text
            has_shader_path = bool(re.search(r'Shaders[\\/]|(?:\.hlsl|\.shader|\.compute|\.raytrace)"', text))
            has_text_assert = "StringAssert.Contains(" in text or "Does.Contain(" in text
            if has_read_text and has_shader_path and has_text_assert:
                line = 1
                for idx, ln in enumerate(text.splitlines(), 1):
                    if "File.ReadAllText(" in ln:
                        line = idx
                        break
                findings.append(
                    Finding(
                        rule="test-scope-policy",
                        severity="error",
                        path=rel,
                        line=line,
                        message="Shader/source text-grep contract test violates Unit Test Scope Policy.",
                        fix="Replace File.ReadAllText + substring grep with DXC compilation or real GPU/runtime verification (see Tests/Editor/AGENTS.md).",
                    )
                )
    return findings


def _strip_fenced_code(text: str) -> list[tuple[int, str]]:
    in_fence = False
    out: list[tuple[int, str]] = []
    for idx, line in enumerate(text.splitlines(), 1):
        stripped = line.lstrip()
        if stripped.startswith("```"):
            in_fence = not in_fence
            continue
        if not in_fence:
            out.append((idx, line))
    return out


def check_doc_links(root: Path) -> list[Finding]:
    findings: list[Finding] = []
    seen_files: set[Path] = set()
    for pattern in AGENT_DOC_GLOBS:
        for match in sorted(root.glob(pattern)):
            if match.is_file():
                seen_files.add(match)
    for doc_path in sorted(seen_files):
        rel_doc = _rel_posix(doc_path, root)
        text = doc_path.read_text(encoding="utf-8-sig", errors="replace")
        for line_no, line_text in _strip_fenced_code(text):
            for m in MD_LINK_RE.finditer(line_text):
                raw_target = m.group(1).strip().split()[0]
                if raw_target.startswith(("http://", "https://", "mailto:", "#", "file://")):
                    continue
                target_no_anchor = raw_target.split("#", 1)[0]
                if not target_no_anchor:
                    continue
                resolved = (doc_path.parent / target_no_anchor).resolve()
                try:
                    rel_target = resolved.relative_to(root.resolve()).as_posix()
                except ValueError:
                    rel_target = str(resolved)
                if "Temp~/" in target_no_anchor or rel_target.startswith("Temp~/"):
                    findings.append(
                        Finding(
                            rule="doc-links",
                            severity="error",
                            path=rel_doc,
                            line=line_no,
                            message=f"Link '{raw_target}' points into gitignored Temp~/.",
                            fix="Replace with a tracked doc link or plain inline code reference if describing untracked scratch artifacts.",
                        )
                    )
                elif not resolved.exists():
                    findings.append(
                        Finding(
                            rule="doc-links",
                            severity="error",
                            path=rel_doc,
                            line=line_no,
                            message=f"Broken local markdown link '{raw_target}'.",
                            fix="Fix the target path or remove the stale reference.",
                        )
                    )
    return findings


def check_unity_meta_orphans(root: Path) -> list[Finding]:
    findings: list[Finding] = []
    git_dir = root / ".git"
    meta_paths: list[Path] = []
    if git_dir.exists():
        proc = subprocess.run(
            ["git", "ls-files", "*.meta"],
            cwd=root,
            capture_output=True,
            text=True,
            check=False,
        )
        if proc.returncode == 0:
            for line in proc.stdout.splitlines():
                line = line.strip()
                if line:
                    meta_paths.append(root / line)
    else:
        for current, _, files in _walk_no_follow(root, frozenset({".git", "Temp~"})):
            for fn in files:
                if fn.endswith(".meta"):
                    meta_paths.append(current / fn)

    ignored_paths: set[str] = set()
    if git_dir.exists() and meta_paths:
        missing_assets = [
            _rel_posix(Path(str(mp)[: -len(".meta")]), root)
            for mp in meta_paths
            if mp.exists() and not Path(str(mp)[: -len(".meta")]).exists()
        ]
        if missing_assets:
            ign_proc = subprocess.run(
                ["git", "check-ignore", "--stdin"],
                cwd=root,
                input="\n".join(missing_assets) + "\n",
                capture_output=True,
                text=True,
                check=False,
            )
            if ign_proc.returncode in (0, 1):
                for line in ign_proc.stdout.splitlines():
                    if line.strip():
                        ignored_paths.add(line.strip().replace("\\", "/"))

    for meta_path in meta_paths:
        if not meta_path.exists():
            continue
        asset_path = Path(str(meta_path)[: -len(".meta")])
        if asset_path.exists():
            continue
        rel_asset = _rel_posix(asset_path, root)
        if rel_asset in ignored_paths:
            continue
        try:
            meta_head = meta_path.read_text(encoding="utf-8-sig", errors="replace")[:512]
        except OSError:
            meta_head = ""
        # Git does not track empty directories; a tracked folderAsset .meta is expected in fresh worktrees.
        if "folderAsset: yes" in meta_head:
            continue
        findings.append(
            Finding(
                rule="unity-meta-orphan",
                severity="error",
                path=_rel_posix(meta_path, root),
                line=1,
                message=f"Orphaned Unity .meta file without matching asset '{asset_path.name}'.",
                fix="Delete the orphaned .meta file or restore its paired asset; never manually fabricate .meta files.",
            )
        )
    return findings


def check_no_asset_vt_streams(
    root: Path,
    strict_baseline: bool = False,
    check_project_assets: bool = False,
) -> list[Finding]:
    findings: list[Finding] = []
    skip = frozenset({".git", "Temp~", "Library", "obj", "bin"})
    for current, _, files in _walk_no_follow(root, skip):
        for fn in files:
            if not fn.lower().endswith(".vividvt.stream"):
                continue
            rel = _rel_posix(current / fn, root)
            if not strict_baseline and rel in LEGACY_VT_STREAM_BASELINE:
                continue
            findings.append(
                Finding(
                    rule="no-asset-vt-streams",
                    severity="error",
                    path=rel,
                    line=1,
                    message="Generated .vividvt.stream binary must not live inside Packages/.",
                    fix="Reimport the owning .vividvt so its stream is stored in Library/VividRP/VTCache/ DDC and delete this binary.",
                )
            )

    if check_project_assets:
        project_root = root.parent.parent
        assets_dir = project_root / "Assets"
        if assets_dir.is_dir():
            for current, _, files in _walk_no_follow(assets_dir, skip):
                for fn in files:
                    if not fn.lower().endswith(".vividvt.stream"):
                        continue
                    rel = _rel_posix(current / fn, project_root)
                    findings.append(
                        Finding(
                            rule="no-asset-vt-streams",
                            severity="error",
                            path=rel,
                            line=1,
                            message="Generated .vividvt.stream binary must not live inside Assets/.",
                            fix="Run 'VividRP/GPUDriven/Audit & Clean Orphan Generated Assets' or reimport the owning .vividvt into Library/ DDC.",
                        )
                    )
    return findings


def check_no_legacy_svt_path_hardcoding(root: Path, strict_baseline: bool = False) -> list[Finding]:
    findings: list[Finding] = []
    for sub in ("Runtime", "Editor", "Tests"):
        sub_root = root / sub
        if not sub_root.is_dir():
            continue
        for current, _, files in _walk_no_follow(sub_root, frozenset({"bin", "obj"})):
            for fn in files:
                if not fn.endswith(".cs"):
                    continue
                fp = current / fn
                rel = _rel_posix(fp, root)
                if not strict_baseline and rel in LEGACY_SVT_PATH_TEST_ALLOWLIST:
                    continue
                text = fp.read_text(encoding="utf-8-sig", errors="replace")
                for line_no, line_text in enumerate(text.splitlines(), 1):
                    for token in BANNED_LEGACY_SVT_PATH_TOKENS:
                        if token in line_text:
                            findings.append(
                                Finding(
                                    rule="no-legacy-svt-path-hardcoding",
                                    severity="error",
                                    path=rel,
                                    line=line_no,
                                    message=f"Legacy SVT binary folder reference '{token}' is banned.",
                                    fix="Store VT stream payloads in Library/VividRP/VTCache/ via VividVirtualTextureDdcCache instead of hardcoding SVT/Bin paths.",
                                )
                            )
    return findings


ALL_RULES = {
    "no-reparse-points": lambda root, strict, check_assets: check_no_reparse_points(root),
    "hlsli-ban": lambda root, strict, check_assets: check_hlsli_ban(root, strict_baseline=strict),
    "gpu-struct-layout": lambda root, strict, check_assets: check_gpu_struct_layout(root),
    "package-path-canonical": lambda root, strict, check_assets: check_package_paths(root, strict_baseline=strict),
    "test-scope-policy": lambda root, strict, check_assets: check_test_scope_policy(root),
    "doc-links": lambda root, strict, check_assets: check_doc_links(root),
    "unity-meta-orphan": lambda root, strict, check_assets: check_unity_meta_orphans(root),
    "no-asset-vt-streams": lambda root, strict, check_assets: check_no_asset_vt_streams(
        root,
        strict_baseline=strict,
        check_project_assets=check_assets,
    ),
    "no-legacy-svt-path-hardcoding": lambda root, strict, check_assets: check_no_legacy_svt_path_hardcoding(
        root,
        strict_baseline=strict,
    ),
}


def run_checks(
    root: Path,
    rules: Iterable[str] | None = None,
    strict_baseline: bool = False,
    check_project_assets: bool = False,
) -> dict:
    selected = list(rules) if rules else list(ALL_RULES.keys())
    findings: list[Finding] = []
    for name in selected:
        findings.extend(ALL_RULES[name](root, strict_baseline, check_project_assets))
    return {
        "ok": len(findings) == 0,
        "root": str(root),
        "checkedRules": selected,
        "findingCount": len(findings),
        "findings": [asdict(f) for f in findings],
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--root",
        type=Path,
        default=Path(__file__).resolve().parent.parent,
        help="VividRP package root directory (defaults to parent of Tools~).",
    )
    parser.add_argument(
        "--rule",
        action="append",
        choices=sorted(ALL_RULES.keys()),
        help="Run only specified rule(s). May be passed multiple times.",
    )
    parser.add_argument(
        "--strict-baseline",
        action="store_true",
        help="Also report documented pre-existing legacy baseline items.",
    )
    parser.add_argument(
        "--check-project-assets",
        action="store_true",
        help="Also scan the containing Unity project's Assets/ folder for forbidden .vividvt.stream binaries.",
    )
    parser.add_argument(
        "--json",
        action="store_true",
        help="Emit machine-readable JSON report.",
    )
    args = parser.parse_args(argv)
    report = run_checks(
        args.root.resolve(),
        rules=args.rule,
        strict_baseline=args.strict_baseline,
        check_project_assets=args.check_project_assets,
    )
    if args.json:
        print(json.dumps(report, indent=2, ensure_ascii=False))
    else:
        if report["ok"]:
            print(f"[OK] All {len(report['checkedRules'])} VividRP repo invariant checks passed.")
        else:
            print(f"[FAIL] {report['findingCount']} invariant violation(s) found:")
            for item in report["findings"]:
                print(f"  - [{item['rule']}] {item['path']}:{item['line']} — {item['message']}")
                print(f"      Fix: {item['fix']}")
    return 0 if report["ok"] else 1


if __name__ == "__main__":
    sys.exit(main())
