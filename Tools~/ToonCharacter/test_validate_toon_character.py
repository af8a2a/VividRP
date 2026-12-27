#!/usr/bin/env python3
"""Positive and counterexample unit tests for Validate-ToonCharacter.py."""

from __future__ import annotations

import importlib.util
import json
from pathlib import Path
import struct
import sys
import tempfile
import unittest

import numpy as np

try:
    from PIL import Image
except ImportError:
    Image = None  # type: ignore[assignment]


SCRIPT_PATH = Path(__file__).resolve().parent / "Validate-ToonCharacter.py"
SPEC = importlib.util.spec_from_file_location("validate_toon_character", SCRIPT_PATH)
assert SPEC and SPEC.loader
MOD = importlib.util.module_from_spec(SPEC)
sys.modules[SPEC.name] = MOD
SPEC.loader.exec_module(MOD)


def _pad4(b: bytes) -> bytes:
    rem = len(b) % 4
    return b if rem == 0 else b + b"\x00" * (4 - rem)


def _make_grid_mesh(
    nx: int,
    ny: int,
    x_range: tuple[float, float],
    y_range: tuple[float, float],
    z_val: float,
    z_bump: float = 0.0,
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Create a clean manifold quad-grid mesh facing +Z with outward normals and clean [0,1] UV."""
    xs = np.linspace(x_range[0], x_range[1], nx, dtype=np.float32)
    ys = np.linspace(y_range[0], y_range[1], ny, dtype=np.float32)
    gx, gy = np.meshgrid(xs, ys)
    cx = 0.5 * (x_range[0] + x_range[1])
    cy = 0.5 * (y_range[0] + y_range[1])
    rx = max((x_range[1] - x_range[0]) * 0.5, 1e-4)
    ry = max((y_range[1] - y_range[0]) * 0.5, 1e-4)
    gz = z_val + z_bump * np.exp(-(((gx - cx) / rx) ** 2 + ((gy - cy) / ry) ** 2))
    pos = np.stack([gx.ravel(), gy.ravel(), gz.ravel()], axis=1).astype(np.float32)
    u = np.linspace(0.05, 0.95, nx, dtype=np.float32)
    v = np.linspace(0.05, 0.95, ny, dtype=np.float32)
    gu, gv = np.meshgrid(u, v)
    uv = np.stack([gu.ravel(), gv.ravel()], axis=1).astype(np.float32)
    tris: list[tuple[int, int, int]] = []
    for j in range(ny - 1):
        for i in range(nx - 1):
            v00 = j * nx + i
            v10 = v00 + 1
            v01 = v00 + nx
            v11 = v01 + 1
            tris.append((v00, v10, v11))
            tris.append((v00, v11, v01))
    tri_arr = np.array(tris, dtype=np.uint32)
    nor = np.tile(np.array([[0.0, 0.0, 1.0]], dtype=np.float32), (len(pos), 1))
    return pos, nor, uv, tri_arr


def _write_glb(path: Path, parts_spec: list[dict]) -> None:
    """Build a minimal valid glTF 2.0 binary (.glb) from raw numpy attribute dicts."""
    bin_buf = bytearray()
    buffer_views: list[dict] = []
    accessors: list[dict] = []
    meshes: list[dict] = []
    nodes: list[dict] = []
    materials: list[dict] = []

    def add_accessor(arr: np.ndarray, comp_type: int, acc_type: str, normalized: bool = False) -> int:
        raw = np.ascontiguousarray(arr).tobytes()
        while len(bin_buf) % 4 != 0:
            bin_buf.append(0)
        off = len(bin_buf)
        bin_buf.extend(raw)
        bv_idx = len(buffer_views)
        buffer_views.append({"buffer": 0, "byteOffset": off, "byteLength": len(raw)})
        acc = {
            "bufferView": bv_idx,
            "componentType": comp_type,
            "count": int(arr.shape[0]),
            "type": acc_type,
        }
        if normalized:
            acc["normalized"] = True
        if acc_type == "VEC3" and arr.dtype == np.float32 and len(arr) > 0:
            acc["min"] = [float(x) for x in arr.min(axis=0)]
            acc["max"] = [float(x) for x in arr.max(axis=0)]
        idx = len(accessors)
        accessors.append(acc)
        return idx

    for spec in parts_spec:
        mat_idx = len(materials)
        materials.append(
            {
                "name": spec.get("material", spec["name"]),
                "doubleSided": bool(spec.get("doubleSided", False)),
                "alphaMode": spec.get("alphaMode", "OPAQUE"),
            }
        )
        attrs: dict[str, int] = {}
        attrs["POSITION"] = add_accessor(spec["pos"].astype(np.float32), 5126, "VEC3")
        if spec.get("nor") is not None:
            attrs["NORMAL"] = add_accessor(spec["nor"].astype(np.float32), 5126, "VEC3")
        if spec.get("uv0") is not None:
            attrs["TEXCOORD_0"] = add_accessor(spec["uv0"].astype(np.float32), 5126, "VEC2")
        if spec.get("uv1") is not None:
            attrs["TEXCOORD_1"] = add_accessor(spec["uv1"].astype(np.float32), 5126, "VEC2")
        if spec.get("uv4") is not None:
            attrs["TEXCOORD_4"] = add_accessor(spec["uv4"].astype(np.float32), 5126, "VEC2")
        if spec.get("uv7") is not None:
            attrs["TEXCOORD_7"] = add_accessor(spec["uv7"].astype(np.float32), 5126, "VEC3")
        if spec.get("col") is not None:
            attrs["COLOR_0"] = add_accessor(spec["col"].astype(np.float32), 5126, "VEC4")
        if spec.get("weights") is not None and spec.get("joints") is not None:
            attrs["WEIGHTS_0"] = add_accessor(spec["weights"].astype(np.float32), 5126, "VEC4")
            attrs["JOINTS_0"] = add_accessor(spec["joints"].astype(np.uint16), 5123, "VEC4")
        if spec.get("weights1") is not None and spec.get("joints1") is not None:
            attrs["WEIGHTS_1"] = add_accessor(spec["weights1"].astype(np.float32), 5126, "VEC4")
            attrs["JOINTS_1"] = add_accessor(spec["joints1"].astype(np.uint16), 5123, "VEC4")

        idx_acc = add_accessor(spec["tris"].astype(np.uint32).reshape(-1), 5125, "SCALAR")
        m_idx = len(meshes)
        meshes.append({"name": spec["name"], "primitives": [{"attributes": attrs, "indices": idx_acc, "material": mat_idx}]})
        nd: dict = {"name": spec["name"], "mesh": m_idx}
        if "scale" in spec:
            nd["scale"] = list(spec["scale"])
        nodes.append(nd)

    gltf = {
        "asset": {"version": "2.0"},
        "scene": 0,
        "scenes": [{"nodes": list(range(len(nodes)))}],
        "nodes": nodes,
        "meshes": meshes,
        "materials": materials,
        "accessors": accessors,
        "bufferViews": buffer_views,
        "buffers": [{"byteLength": len(bin_buf)}],
    }
    json_bytes = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    while len(json_bytes) % 4 != 0:
        json_bytes += b" "
    bin_padded = _pad4(bytes(bin_buf))
    total_len = 12 + 8 + len(json_bytes) + 8 + len(bin_padded)
    header = struct.pack("<3I", 0x46546C67, 2, total_len)
    c0 = struct.pack("<2I", len(json_bytes), 0x4E4F534A) + json_bytes
    c1 = struct.pack("<2I", len(bin_padded), 0x004E4942) + bin_padded
    path.write_bytes(header + c0 + c1)


class ValidateToonCharacterTests(unittest.TestCase):
    def setUp(self) -> None:
        self._tmp = tempfile.TemporaryDirectory(prefix="vivid-toon-val-test-")
        self.root = Path(self._tmp.name)

    def tearDown(self) -> None:
        self._tmp.cleanup()

    def _build_compliant_glb(self, out_path: Path) -> None:
        parts: list[dict] = []

        def make_part(name: str, mat: str, nx: int, ny: int, xr, yr, z: float, double_sided: bool = False, uv1=False, vary_r=False, z_bump=0.0):
            pos, nor, uv0, tris = _make_grid_mesh(nx, ny, xr, yr, z, z_bump=z_bump)
            uv7 = np.tile(np.array([[0.0, 0.0, 1.0]], dtype=np.float32), (len(pos), 1))
            col = np.ones((len(pos), 4), dtype=np.float32)
            if vary_r:
                col[:, 0] = np.linspace(0.0, 1.0, len(pos), dtype=np.float32)
            elif any(k in name.lower() for k in ("eye", "lash", "brow")):
                col[:, 0] = 0.0
            weights = np.zeros((len(pos), 4), dtype=np.float32)
            weights[:, 0] = 1.0
            joints = np.zeros((len(pos), 4), dtype=np.uint16)
            return {
                "name": name,
                "material": mat,
                "pos": pos,
                "nor": nor,
                "uv0": uv0,
                "uv1": uv0.copy() if uv1 else None,
                "uv7": uv7,
                "col": col,
                "weights": weights,
                "joints": joints,
                "tris": tris,
                "doubleSided": double_sided,
            }

        # Total ~32k tris, height 0.0m .. 1.62m, 5+ Route A roles + 3-layer eyes + valid bang gap (40mm)
        parts.append(make_part("Char_Face", "M_Face", 32, 32, (-0.075, 0.075), (1.40, 1.55), 0.05, uv1=True, vary_r=True, z_bump=0.02))
        parts.append(make_part("Char_EyeWhite", "M_EyeWhite", 8, 6, (-0.045, 0.045), (1.45, 1.48), 0.048))
        parts.append(make_part("Char_Eyes", "M_Eyes", 8, 6, (-0.045, 0.045), (1.45, 1.48), 0.049))
        parts.append(make_part("Char_Lashes", "M_Lashes", 10, 6, (-0.048, 0.048), (1.47, 1.49), 0.054))
        parts.append(make_part("Char_HairBangs", "M_HairBangs", 30, 30, (-0.08, 0.08), (1.44, 1.59), 0.095, uv1=True, vary_r=True))
        parts.append(make_part("Char_HairBack", "M_HairBack", 48, 48, (-0.18, 0.18), (0.95, 1.62), -0.06, double_sided=True, uv1=True, vary_r=True))
        parts.append(make_part("Char_BodySkin", "M_BodySkin", 50, 50, (-0.25, 0.25), (0.65, 1.40), 0.00))
        parts.append(make_part("Char_Cloth_Top", "M_Cloth_Top", 65, 65, (-0.26, 0.26), (0.80, 1.38), 0.02))
        parts.append(make_part("Char_Cloth_Skirt", "M_Cloth_Skirt", 65, 65, (-0.28, 0.28), (0.50, 0.85), 0.03, double_sided=True))
        parts.append(make_part("Char_Cloth_Boots", "M_Cloth_Boots", 55, 55, (-0.15, 0.15), (0.00, 0.65), 0.01))
        _write_glb(out_path, parts)

    def test_compliant_gf2_hero_glb_passes_cleanly(self) -> None:
        glb = self.root / "hero_ok.glb"
        self._build_compliant_glb(glb)
        asset = MOD.load_glb_or_gltf(glb)
        rep = MOD.validate_character(asset, profile="gf2-hero")
        self.assertEqual(rep["status"], "PASS", msg=MOD.format_human_report(rep))
        self.assertEqual(rep["summary"]["errors"], 0)
        self.assertEqual(rep["summary"]["warnings"], 0)
        self.assertEqual(rep["score"], 100)

    def test_bad_ai_blob_glb_triggers_hard_boundaries(self) -> None:
        # Simulates an unpartitioned Blender-0.01/100x scaled blob with UV4 conflict, >4 bone weights,
        # unnormalized weights, non-unit UV7, inverted normals, flat COLOR.r, and degenerate faces
        pos, nor, uv0, tris = _make_grid_mesh(12, 12, (-0.002, 0.002), (0.0, 0.001), 0.0)
        nor = -nor  # inverted normals
        # Inject 20% degenerate triangles
        tris[:30, 1] = tris[:30, 0]
        uv7 = np.zeros_like(pos)  # broken zero-length UV7
        col = np.ones((len(pos), 4), dtype=np.float32)  # flat COLOR
        w0 = np.full((len(pos), 4), 0.3, dtype=np.float32)  # sum = 1.2 + 0.3 = 1.5 (>4 influences!)
        w1 = np.zeros((len(pos), 4), dtype=np.float32)
        w1[:, 0] = 0.3
        j0 = np.tile(np.array([[0, 1, 2, 3]], dtype=np.uint16), (len(pos), 1))
        j1 = np.tile(np.array([[4, 0, 0, 0]], dtype=np.uint16), (len(pos), 1))

        glb = self.root / "bad_blob.glb"
        _write_glb(
            glb,
            [
                {
                    "name": "Cloth_Blob",
                    "material": "Default",
                    "pos": pos,
                    "nor": nor,
                    "uv0": None,  # missing UV0
                    "uv4": uv0,  # illegal UV4 on skinned mesh
                    "uv7": uv7,
                    "col": col,
                    "weights": w0,
                    "joints": j0,
                    "weights1": w1,
                    "joints1": j1,
                    "tris": tris,
                    "scale": [100.0, 100.0, 100.0],
                }
            ],
        )
        asset = MOD.load_glb_or_gltf(glb)
        rep = MOD.validate_character(asset, profile="gf2-hero")
        rules = {(f["rule"], f["severity"]) for f in rep["findings"]}
        self.assertEqual(rep["status"], "FAIL")
        self.assertIn(("scale-meters-height", "error"), rules)
        self.assertIn(("transform-scale-clean", "error"), rules)
        self.assertIn(("mesh-integrity", "error"), rules)
        self.assertIn(("role-partitioning", "error"), rules)
        self.assertIn(("uv0-quality-and-xatlas", "error"), rules)
        self.assertIn(("uv4-motion-vector-reserved", "error"), rules)
        self.assertIn(("uv7-smooth-normals", "error"), rules)
        self.assertIn(("skinning-max4-weights", "error"), rules)
        self.assertIn(("normal-regime-by-role", "warning"), rules)

    def test_part_profile_allows_single_weapon_glb(self) -> None:
        pos, nor, uv0, tris = _make_grid_mesh(16, 10, (-0.5, 0.5), (-0.05, 0.1), 0.0)
        uv7 = np.tile(np.array([[0.0, 0.0, 1.0]], dtype=np.float32), (len(pos), 1))
        col = np.ones((len(pos), 4), dtype=np.float32)
        glb = self.root / "weapon.glb"
        _write_glb(
            glb,
            [
                {
                    "name": "Weapon_Kar98k",
                    "material": "M_Weapon",
                    "pos": pos,
                    "nor": nor,
                    "uv0": uv0,
                    "uv7": uv7,
                    "col": col,
                    "tris": tris,
                }
            ],
        )
        asset = MOD.load_glb_or_gltf(glb)
        rep = MOD.validate_character(asset, profile="part")
        self.assertEqual(rep["status"], "PASS", msg=MOD.format_human_report(rep))
        self.assertEqual(rep["summary"]["errors"], 0)

    def test_obj_loader_and_face_uv_rules(self) -> None:
        obj = self.root / "mini.obj"
        obj.write_text(
            "o SingleBlob\n"
            "v 0 0 0\nv 0.05 0 0\nv 0 0.05 0\n"
            "f 1 2 3\n",
            encoding="utf-8",
        )
        asset = MOD.load_obj(obj)
        rep = MOD.validate_character(asset, profile="gf2-hero")
        rules = {f["rule"] for f in rep["findings"]}
        self.assertEqual(rep["status"], "FAIL")
        self.assertIn("scale-meters-height", rules)
        self.assertIn("role-partitioning", rules)
        self.assertIn("uv0-quality-and-xatlas", rules)

    @unittest.skipIf(Image is None, "Pillow required for texture pixel sanity tests")
    def test_offline_unity_folder_texture_importer_and_pixel_rules(self) -> None:
        char_dir = self.root / "TestChar"
        (char_dir / "Textures").mkdir(parents=True)
        (char_dir / "Materials").mkdir(parents=True)

        def write_tex_and_meta(fname: str, guid: str, arr_u8: np.ndarray, srgb: int, tex_type: int, wrap: int, mip: int, comp: int):
            p = char_dir / "Textures" / fname
            Image.fromarray(arr_u8).save(p)
            meta = (
                f"fileFormatVersion: 2\nguid: {guid}\nTextureImporter:\n"
                f"  mipmaps:\n    enableMipMap: {mip}\n    sRGBTexture: {srgb}\n"
                f"  textureSettings:\n    wrapU: {wrap}\n"
                f"  textureType: {tex_type}\n"
                f"  platformSettings:\n  - buildTarget: DefaultTexturePlatform\n    textureCompression: {comp}\n"
            )
            (char_dir / "Textures" / (fname + ".meta")).write_text(meta, encoding="utf-8")

        # 1. Dark baked skin Albedo (triggers albedo-delighting-check)
        dark_skin = np.full((512, 512, 4), [20, 15, 15, 255], dtype=np.uint8)
        write_tex_and_meta("T_Body_Albedo.png", "aaaa1111aaaa1111aaaa1111aaaa1111", dark_skin, srgb=1, tex_type=0, wrap=0, mip=1, comp=1)
        # 2. Body RMO mistakenly sRGB=1 AND high metallic in G channel!
        bad_rmo = np.full((512, 512, 4), [128, 220, 255, 255], dtype=np.uint8)
        bad_rmo[0, 0, 0] = 50  # non-constant so std check doesn't hide metallic check
        write_tex_and_meta("T_Body_RMO.png", "bbbb2222bbbb2222bbbb2222bbbb2222", bad_rmo, srgb=1, tex_type=0, wrap=0, mip=1, comp=1)
        # 3. Normal map mistakenly imported as Default (textureType=0)
        nrm = np.full((512, 512, 4), [128, 128, 255, 255], dtype=np.uint8)
        write_tex_and_meta("T_Body_Normal.png", "cccc3333cccc3333cccc3333cccc3333", nrm, srgb=0, tex_type=0, wrap=0, mip=1, comp=1)
        # 4. PNG RampAtlas with sRGB=1, Clamp, NoMip, Uncompressed -> MUST NOT error!
        ramp = np.full((16, 256, 4), [200, 180, 190, 255], dtype=np.uint8)
        write_tex_and_meta("T_RampAtlas.png", "dddd4444dddd4444dddd4444dddd4444", ramp, srgb=1, tex_type=0, wrap=1, mip=0, comp=0)

        (char_dir / "Materials" / "M_Body.mat").write_text(
            "Material:\n  m_ValidKeywords:\n  - _TOONSKINMODE_BODY\n  m_SavedProperties:\n    m_TexEnvs:\n"
            "    - _BaseMap:\n        m_Texture: {fileID: 2800000, guid: aaaa1111aaaa1111aaaa1111aaaa1111, type: 3}\n"
            "    - _RMOMap:\n        m_Texture: {fileID: 2800000, guid: bbbb2222bbbb2222bbbb2222bbbb2222, type: 3}\n"
            "    - _BumpMap:\n        m_Texture: {fileID: 2800000, guid: cccc3333cccc3333cccc3333cccc3333, type: 3}\n"
            "    - _RampAtlas:\n        m_Texture: {fileID: 2800000, guid: dddd4444dddd4444dddd4444dddd4444, type: 3}\n",
            encoding="utf-8",
        )

        asset = MOD.load_directory(char_dir)
        rep = MOD.validate_character(asset, profile="gf2-hero")
        rules = {(f["rule"], f["target"], f["severity"]) for f in rep["findings"]}
        self.assertIn(("texture-colorspace-and-importer", "T_Body_RMO", "error"), rules)
        self.assertIn(("texture-colorspace-and-importer", "T_Body_Normal", "error"), rules)
        self.assertIn(("albedo-delighting-check", "T_Body_Albedo", "warning"), rules)
        self.assertIn(("rmo-channel-sanity", "T_Body_RMO", "warning"), rules)
        # PNG RampAtlas must NOT produce a colorspace error
        self.assertFalse(any(f["target"] == "T_RampAtlas" and f["severity"] == "error" for f in rep["findings"]))


if __name__ == "__main__":
    unittest.main()
