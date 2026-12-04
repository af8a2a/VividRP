#!/usr/bin/env python3
"""Counterexample and positive verification tests for Check-RepoInvariants.py."""

from __future__ import annotations

import importlib.util
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


SCRIPT_PATH = Path(__file__).resolve().parent / "Check-RepoInvariants.py"
SPEC = importlib.util.spec_from_file_location("check_repo_invariants", SCRIPT_PATH)
assert SPEC and SPEC.loader
MOD = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = MOD
SPEC.loader.exec_module(MOD)


class RepoInvariantCounterexampleTests(unittest.TestCase):
    def setUp(self) -> None:
        self._tmp = tempfile.TemporaryDirectory(prefix="vividrp-invariants-")
        self.root = Path(self._tmp.name)
        (self.root / "package.json").write_text(
            '{"name": "com.vivid.render-pipelines"}\n',
            encoding="utf-8",
        )

    def tearDown(self) -> None:
        # Remove any directory junctions non-recursively before TemporaryDirectory cleanup.
        for current, dirs, _ in os.walk(self.root, followlinks=False):
            for d in list(dirs):
                candidate = Path(current) / d
                if MOD._is_reparse_point(candidate):
                    os.rmdir(candidate)
                    dirs.remove(d)
        self._tmp.cleanup()

    def test_hlsli_ban_catches_vivid_include_and_allows_vendor(self) -> None:
        (self.root / "Shaders/Core/Public").mkdir(parents=True)
        (self.root / "Shaders/Core/Public/Good.hlsl").write_text("// ok\n", encoding="utf-8")
        (self.root / "Shaders/ThirdParty/VendorLib").mkdir(parents=True)
        (self.root / "Shaders/ThirdParty/VendorLib/Keep.hlsli").write_text("// vendor\n", encoding="utf-8")
        self.assertEqual(MOD.check_hlsli_ban(self.root), [])

        bad = self.root / "Shaders/Core/Public/BadInclude.hlsli"
        bad.write_text("// counterexample\n", encoding="utf-8")
        findings = MOD.check_hlsli_ban(self.root)
        self.assertEqual(len(findings), 1)
        self.assertEqual(findings[0].rule, "hlsli-ban")
        self.assertEqual(findings[0].path, "Shaders/Core/Public/BadInclude.hlsli")

    def test_gpu_struct_layout_catches_missing_and_auto(self) -> None:
        (self.root / "Runtime/GPU").mkdir(parents=True)
        good_cs = self.root / "Runtime/GPU/Good.cs"
        good_cs.write_text(
            "[GenerateHLSL]\n[StructLayout(LayoutKind.Sequential)]\npublic struct OkGpu { public uint A; }\n",
            encoding="utf-8",
        )
        self.assertEqual(MOD.check_gpu_struct_layout(self.root), [])

        bad_cs = self.root / "Runtime/GPU/Bad.cs"
        bad_cs.write_text(
            "[GenerateHLSL]\npublic struct MissingLayout { public uint A; }\n\n"
            "[StructLayout(LayoutKind.Auto)]\npublic struct AutoGpu { public uint B; }\n",
            encoding="utf-8",
        )
        findings = MOD.check_gpu_struct_layout(self.root)
        self.assertEqual(len(findings), 2)
        self.assertTrue(any("MissingLayout" in f.message for f in findings))
        self.assertTrue(any("AutoGpu" in f.message for f in findings))

    def test_package_path_canonical_catches_legacy_prefix(self) -> None:
        (self.root / "Runtime/Core").mkdir(parents=True)
        (self.root / "Runtime/Core/Ok.cs").write_text(
            'const string p = "Packages/com.vivid.render-pipelines/Shaders/Foo.hlsl";\n',
            encoding="utf-8",
        )
        self.assertEqual(MOD.check_package_paths(self.root), [])

        (self.root / "Runtime/Core/Bad.cs").write_text(
            'const string p = "Packages/com.af8a2a.vividrp/Shaders/Foo.hlsl";\n',
            encoding="utf-8",
        )
        findings = MOD.check_package_paths(self.root)
        self.assertEqual(len(findings), 1)
        self.assertEqual(findings[0].rule, "package-path-canonical")
        self.assertIn("Packages/com.vivid.render-pipelines", findings[0].fix)

    def test_test_scope_policy_catches_pass_node_and_shader_grep_tests(self) -> None:
        (self.root / "Tests/Editor/Pass").mkdir(parents=True)
        (self.root / "Tests/Editor/Pass/HighValueAlgoTests.cs").write_text(
            "public class HighValueAlgoTests { }\n",
            encoding="utf-8",
        )
        self.assertEqual(MOD.check_test_scope_policy(self.root), [])

        (self.root / "Tests/Editor/Pass/MyPassNodeTests.cs").write_text(
            "public class MyPassNodeTests { }\n",
            encoding="utf-8",
        )
        (self.root / "Tests/Editor/Pass/ShaderGrepTests.cs").write_text(
            'var src = File.ReadAllText("Shaders/Foo.hlsl"); StringAssert.Contains("bar", src);\n',
            encoding="utf-8",
        )
        findings = MOD.check_test_scope_policy(self.root)
        self.assertEqual(len(findings), 2)
        self.assertTrue(any("MyPassNodeTests.cs" in f.path for f in findings))
        self.assertTrue(any("ShaderGrepTests.cs" in f.path for f in findings))

    def test_doc_links_catches_missing_and_temp_links(self) -> None:
        (self.root / "Documentation~").mkdir(parents=True)
        (self.root / "Documentation~/Good.md").write_text("# Good\n", encoding="utf-8")
        (self.root / "AGENTS.md").write_text(
            "[ok](Documentation~/Good.md)\n[missing](Documentation~/NoSuchDoc.md)\n[tmp](Temp~/run/report.md)\n",
            encoding="utf-8",
        )
        findings = MOD.check_doc_links(self.root)
        self.assertEqual(len(findings), 2)
        self.assertTrue(any("NoSuchDoc.md" in f.message for f in findings))
        self.assertTrue(any("Temp~/" in f.message for f in findings))

    def test_unity_meta_orphan_catches_dangling_meta(self) -> None:
        (self.root / "Runtime").mkdir(parents=True)
        (self.root / "Runtime/Real.cs").write_text("// ok\n", encoding="utf-8")
        (self.root / "Runtime/Real.cs.meta").write_text("fileFormatVersion: 2\n", encoding="utf-8")
        (self.root / "Runtime/EmptyFolder.meta").write_text(
            "fileFormatVersion: 2\nfolderAsset: yes\n",
            encoding="utf-8",
        )
        (self.root / "Runtime/Deleted.cs.meta").write_text("fileFormatVersion: 2\n", encoding="utf-8")
        findings = MOD.check_unity_meta_orphans(self.root)
        self.assertEqual(len(findings), 1)
        self.assertEqual(findings[0].path, "Runtime/Deleted.cs.meta")

    def test_no_reparse_points_catches_directory_junction(self) -> None:
        target = Path(tempfile.mkdtemp(prefix="vividrp-junction-target-"))
        link = self.root / "Temp~" / "bad-link"
        link.parent.mkdir(parents=True, exist_ok=True)
        try:
            if os.name == "nt":
                proc = subprocess.run(
                    ["cmd", "/c", "mklink", "/J", str(link), str(target)],
                    capture_output=True,
                    text=True,
                    check=False,
                )
                if proc.returncode != 0:
                    self.skipTest(f"mklink /J unavailable: {proc.stderr}")
            else:
                os.symlink(target, link)

            findings = MOD.check_no_reparse_points(self.root)
            self.assertEqual(len(findings), 1)
            self.assertEqual(findings[0].rule, "no-reparse-points")
            self.assertEqual(findings[0].path, "Temp~/bad-link")
        finally:
            if link.exists() or MOD._is_reparse_point(link):
                os.rmdir(link)
            target.rmdir()


if __name__ == "__main__":
    unittest.main()
