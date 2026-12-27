#!/usr/bin/env python3
"""Deterministic GF2-grade & VividRP Route A Stylized Character Asset Validator.

Enforces hard, machine-checkable modeling, topology, UV, normal, vertex-color,
skinning, material, and texture boundaries across DCC exports and Unity LookDev
assets so AI 3D pipelines and Technical Artists can iterate inside a closed loop.

Supported inputs:
  1. glTF 2.0 / GLB file (.glb, .gltf) — full geometry, transforms, UVs, colors,
     skinning, materials, and embedded/external textures (zero third-party mesh deps).
  2. Wavefront OBJ file (.obj + optional .mtl) — geometry, partitioning, UV0, normals.
  3. Directory of modular parts (.glb/.obj) and/or Unity character assets
     (Materials/*.mat + Textures/*.png|exr + *.meta offline audit).
  4. Live Unity Editor Prefab or Scene GameObject (--unity-project + --prefab / --scene-object)
     via `unity command script eval` read-only dump for full mesh + material + texture
     + VividToonCharacterController verification.

Exit codes:
  0 — PASS or WARN only (0 errors)
  1 — FAIL (>= 1 error, or >= 1 warning when --fail-on-warn is set)
  2 — Invalid arguments / unreadable input
"""

from __future__ import annotations

import argparse
from collections import Counter
from dataclasses import asdict, dataclass, field
import io
import json
import math
import os
from pathlib import Path
import re
import struct
import subprocess
import sys
import tempfile
from typing import Any, Iterable

import numpy as np

try:
    from PIL import Image
except ImportError:
    Image = None  # type: ignore[assignment]


SCHEMA_VERSION = 1

# ---------------------------------------------------------------------------
# Data Model (Unified Intermediate Representation)
# ---------------------------------------------------------------------------


@dataclass
class PartMesh:
    name: str
    role: str
    active: bool = True
    positions: np.ndarray = field(default_factory=lambda: np.zeros((0, 3), dtype=np.float32))
    normals: np.ndarray | None = None
    tangents: np.ndarray | None = None
    uv0: np.ndarray | None = None
    uv1: np.ndarray | None = None
    has_uv4: bool = False
    uv5_dim: int = 0
    uv6_dim: int = 0
    uv7: np.ndarray | None = None
    colors: np.ndarray | None = None  # float32 (N, 4) in [0..1]
    colors_packed_gf2_outline: bool = False  # True if GLB packs GF2 smooth normal in COLOR.rgb & width in COLOR.a
    indices: np.ndarray = field(default_factory=lambda: np.zeros((0, 3), dtype=np.int32))
    lossy_scale: tuple[float, float, float] = (1.0, 1.0, 1.0)
    is_skinned: bool = False
    bone_weights: np.ndarray | None = None
    bone_indices: np.ndarray | None = None
    material_name: str = ""
    shader_name: str = ""
    cull_mode: str = "unknown"  # "back" | "front" | "off" | "unknown"
    alpha_mode: str = "unknown"  # "opaque" | "mask" | "blend" | "unknown"
    outline_enabled: bool | None = None
    outline_width: float | None = None
    surface_ink_enabled: bool = False
    curve_fit_enabled: bool = False
    face_sdf_assigned: bool = False
    face_sdf_use_uv1: bool = False
    readable: bool = True


@dataclass
class TextureInfo:
    name: str
    path: str
    slot: str  # base | normal | rmo | face_sdf | face_sdf_omni | skin_mask | hair_mask | lightmap | ramp | matcap | other
    material_role: str = "unknown"
    width: int = 0
    height: int = 0
    channels: int = 0
    srgb: bool | None = None
    importer_type: str | None = None  # "Default" | "NormalMap" | ...
    wrap_mode: str | None = None  # "Repeat" | "Clamp" | ...
    mipmap_enabled: bool | None = None
    compression: str | None = None  # "Uncompressed" | "Compressed" | ...
    sample_rgba: np.ndarray | None = None  # downsampled float32 [0..1] (H, W, 4)


@dataclass
class MaterialRecord:
    name: str
    path: str
    shader_name: str
    role: str
    cull_mode: str = "unknown"
    alpha_mode: str = "unknown"
    outline_enabled: bool | None = None
    outline_width: float | None = None
    surface_ink_enabled: bool = False
    curve_fit_enabled: bool = False
    face_sdf_assigned: bool = False
    face_sdf_use_uv1: bool = False
    textures: dict[str, str] = field(default_factory=dict)  # prop -> asset/file ref


@dataclass
class CharacterAsset:
    name: str
    source_kind: str  # "glb" | "obj" | "directory" | "unity_live" | "unity_offline"
    source_path: str
    parts: list[PartMesh] = field(default_factory=list)
    materials: list[MaterialRecord] = field(default_factory=list)
    textures: list[TextureInfo] = field(default_factory=list)
    has_controller: bool | None = None
    has_valid_head_bone: bool | None = None
    head_local_forward: tuple[float, float, float] | None = None


@dataclass(frozen=True)
class Finding:
    rule: str
    severity: str  # "error" | "warning" | "info"
    target: str
    metric: str
    threshold: str
    message: str
    fix: str


# ---------------------------------------------------------------------------
# Role Classification (Unity Shader Authoritative -> Naming Fallback)
# ---------------------------------------------------------------------------


def classify_role(part_name: str, material_name: str = "", shader_name: str = "", skin_mode: str = "") -> str:
    sh = (shader_name or "").lower()
    if "toonbang" in sh:
        return "bang"
    if "toonhair" in sh:
        return "hair"
    if "toonfur" in sh:
        return "fur"
    if "tooneye" in sh:
        comb = f"{part_name} {material_name}".lower()
        if any(k in comb for k in ("sclera", "eyewhite", "eye_white", "white")):
            return "eye_sclera"
        if any(k in comb for k in ("lash", "brow")):
            return "lash_brow"
        if any(k in comb for k in ("plus", "shadow", "blend", "highlight")):
            return "eye_overlay"
        return "eye_iris"
    if "toonskin" in sh:
        comb = f"{part_name} {material_name}".lower()
        if any(k in comb for k in ("nail", "fingernail", "toenail")):
            return "nails"
        if any(k in comb for k in ("mouth", "tongue", "teeth", "tooth")):
            return "mouth"
        if skin_mode in ("body", "stocking"):
            return "body"
        if any(k in comb for k in ("body", "torso", "leg", "arm", "hand", "stocking")):
            return "body"
        return "face"

    text = f"{part_name} {material_name}".lower()
    # Order matters: check specific sub-roles before general words
    if any(k in text for k in ("weapon", "rifle", "gun", "sword", "kar98", "cw_", "_wl_")):
        return "weapon"
    if any(k in text for k in ("emotion", "blush_card", "sweat_fx")):
        return "emotion"
    if any(k in text for k in ("eyelash", "lashes", "lash", "eyebrow", "brows", "brow")):
        return "lash_brow"
    if any(k in text for k in ("eyewhite", "eye_white", "sclera")):
        return "eye_sclera"
    if any(k in text for k in ("eyesplus", "eye_plus", "eyeshadow", "eye_shadow", "eyeblend", "eye_blend", "eyehighlight")):
        return "eye_overlay"
    if re.search(r"(^|[_\-\s])(eyes?|iris|pupil)($|[_\-\s\d])", text):
        return "eye_iris"
    if any(k in text for k in ("mouth", "tongue", "teeth", "tooth")):
        return "mouth"
    if any(k in text for k in ("bang", "fringe", "front_hair", "fronthair", "hair_front")):
        return "bang"
    if any(k in text for k in ("hair", "ponytail", "twintail", "ahoge")):
        return "hair"
    if any(k in text for k in ("nail", "fingernail", "toenail")):
        return "nails"
    if any(k in text for k in ("fur", "fluff", "plush", "tail_fur")):
        return "fur"
    if any(k in text for k in ("face", "head_skin")) and "cloth" not in text:
        return "face"
    if any(k in text for k in ("body", "skin")) and "cloth" not in text:
        return "body"
    if "toonlit" in sh or any(
        k in text
        for k in (
            "cloth",
            "skirt",
            "sleeve",
            "boot",
            "shoe",
            "heel",
            "cape",
            "cloak",
            "coat",
            "jacket",
            "shirt",
            "top",
            "dress",
            "hat",
            "cap",
            "sock",
            "stocking",
            "lace",
            "belt",
            "pantie",
            "underwear",
            "glove",
            "gem",
            "jewel",
            "buckle",
            "button",
            "cord",
            "ribbon",
            "bow",
            "emblem",
            "deco",
            "acc",
            "armor",
            "metal",
            "leather",
            "satin",
            "silk",
        )
    ):
        return "cloth"
    return "unknown"


def is_solid_single_sided_hint(part_name: str, material_name: str, role: str) -> bool:
    if role in ("face", "body", "nails"):
        return True
    text = f"{part_name} {material_name}".lower()
    if any(k in text for k in ("boot", "heel", "shoe", "solid", "button", "buckle", "leather", "gem", "topcloth")):
        return True
    return False


def is_thin_double_sided_hint(part_name: str, material_name: str, role: str) -> bool:
    text = f"{part_name} {material_name}".lower()
    if role in ("fur",):
        return True
    return any(
        k in text
        for k in (
            "innerskirt",
            "outerskirt",
            "inner_skirt",
            "outer_skirt",
            "capeinner",
            "cape_inner",
            "innerc",
            "lace",
            "sheer",
            "ribbon",
            "frill",
            "wing",
            "feather",
        )
    )


def classify_texture_slot(name: str, prop: str = "") -> str:
    p = (prop or "").lower()
    if p == "_facesdfomnimap":
        return "face_sdf_omni"
    if p == "_facesdfmap":
        return "face_sdf"
    if p == "_rmomap":
        return "rmo"
    if p == "_skinmaskmap":
        return "skin_mask"
    if p == "_hairmaskmap":
        return "hair_mask"
    if p in ("_lightmap", "_ilmmap"):
        return "lightmap"
    if p == "_rampatlas":
        return "ramp"
    if p == "_bumpmap":
        return "normal"
    if p in ("_matcapmap", "_hairmatcapmap", "_bodysheermatcapmap"):
        return "matcap"
    if p in ("_basemap", "_maintex"):
        return "base"

    n = name.lower()
    if "facesdfomni" in n or "sdf_omni" in n:
        return "face_sdf_omni"
    if "facesdf" in n or "face_sdf" in n or n.endswith("face_b"):
        return "face_sdf"
    if "ramp" in n:
        return "ramp"
    if "skinmask" in n or "skin_mask" in n:
        return "skin_mask"
    if "hairmask" in n or "hair_mask" in n:
        return "hair_mask"
    if "matcap" in n or "diamondblend" in n or "zuanshi" in n:
        return "matcap"
    if re.search(r"(_rmo|_orm|_mra|_mask)($|[_\.])", n) or n.endswith("rmo"):
        return "rmo"
    if re.search(r"(_normal|_nrm|_n|_n_gl|_bump)($|[_\.])", n) or "normal" in n:
        return "normal"
    if re.search(r"(_ilm|_lightmap)($|[_\.])", n):
        return "lightmap"
    if re.search(r"(_albedo|_base|_basecolor|_diffuse|_d|_da|_col)($|[_\.])", n):
        return "base"
    return "other"


# ---------------------------------------------------------------------------
# Image Helpers
# ---------------------------------------------------------------------------


def inspect_image_bytes(data: bytes, tex: TextureInfo) -> None:
    if Image is None:
        # Fallback PNG header dimension parser
        if len(data) >= 24 and data[:8] == b"\x89PNG\r\n\x1a\n":
            tex.width, tex.height = struct.unpack(">II", data[16:24])
            tex.channels = 4
        return
    try:
        with Image.open(io.BytesIO(data)) as im:
            tex.width, tex.height = im.size
            tex.channels = len(im.getbands())
            rgba = im.convert("RGBA")
            if max(tex.width, tex.height) > 256:
                scale = 256.0 / max(tex.width, tex.height)
                nw = max(1, int(round(tex.width * scale)))
                nh = max(1, int(round(tex.height * scale)))
                rgba = rgba.resize((nw, nh), Image.Resampling.BILINEAR)
            tex.sample_rgba = np.asarray(rgba, dtype=np.float32) / 255.0
    except Exception:
        pass


def inspect_image_file(path: Path, tex: TextureInfo) -> None:
    if not path.is_file():
        return
    ext = path.suffix.lower()
    if ext == ".exr":
        # Minimal EXR dataWindow parser (for HDR RampMaps without OpenEXR dependency)
        try:
            raw = path.read_bytes()
            if raw[:4] == b"\x76\x2f\x31\x01":
                idx = raw.find(b"dataWindow\x00box2i\x00")
                if idx != -1:
                    off = idx + len(b"dataWindow\x00box2i\x00") + 4
                    x0, y0, x1, y1 = struct.unpack_from("<4i", raw, off)
                    tex.width = x1 - x0 + 1
                    tex.height = y1 - y0 + 1
                    tex.channels = 4
        except Exception:
            pass
        return
    try:
        inspect_image_bytes(path.read_bytes(), tex)
    except Exception:
        pass


# ---------------------------------------------------------------------------
# Loader 1: Pure Python + NumPy glTF 2.0 / GLB Parser
# ---------------------------------------------------------------------------

GLTF_COMP_DTYPE = {
    5120: np.int8,
    5121: np.uint8,
    5122: np.int16,
    5123: np.uint16,
    5125: np.uint32,
    5126: np.float32,
}
GLTF_TYPE_COUNT = {
    "SCALAR": 1,
    "VEC2": 2,
    "VEC3": 3,
    "VEC4": 4,
    "MAT2": 4,
    "MAT3": 9,
    "MAT4": 16,
}


def _gltf_node_local_matrix(node: dict[str, Any]) -> np.ndarray:
    if "matrix" in node:
        return np.array(node["matrix"], dtype=np.float64).reshape(4, 4).T
    t = np.array(node.get("translation", [0.0, 0.0, 0.0]), dtype=np.float64)
    q = np.array(node.get("rotation", [0.0, 0.0, 0.0, 1.0]), dtype=np.float64)  # xyzw
    s = np.array(node.get("scale", [1.0, 1.0, 1.0]), dtype=np.float64)
    x, y, z, w = q
    rot = np.array(
        [
            [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w), 0.0],
            [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w), 0.0],
            [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y), 0.0],
            [0.0, 0.0, 0.0, 1.0],
        ],
        dtype=np.float64,
    )
    mat = rot @ np.diag([s[0], s[1], s[2], 1.0])
    mat[:3, 3] = t
    return mat


def _read_gltf_accessor(gltf: dict[str, Any], buffers: list[bytes], acc_idx: int) -> np.ndarray:
    acc = gltf["accessors"][acc_idx]
    count = int(acc["count"])
    comp_type = int(acc["componentType"])
    dtype = np.dtype(GLTF_COMP_DTYPE[comp_type]).newbyteorder("<")
    ncomp = GLTF_TYPE_COUNT[acc["type"]]
    normalized = bool(acc.get("normalized", False))

    if "bufferView" not in acc:
        arr = np.zeros((count, ncomp), dtype=np.float32 if normalized else dtype)
    else:
        bv = gltf["bufferViews"][acc["bufferView"]]
        buf = buffers[bv["buffer"]]
        base_off = int(bv.get("byteOffset", 0)) + int(acc.get("byteOffset", 0))
        elem_size = dtype.itemsize * ncomp
        stride = int(bv.get("byteStride", 0))
        if stride == 0 or stride == elem_size:
            arr = np.frombuffer(buf, dtype=dtype, count=count * ncomp, offset=base_off).reshape(count, ncomp).copy()
        else:
            out = np.empty((count, ncomp), dtype=dtype)
            for c in range(ncomp):
                col = np.ndarray(
                    shape=(count,),
                    dtype=dtype,
                    buffer=buf,
                    offset=base_off + c * dtype.itemsize,
                    strides=(stride,),
                )
                out[:, c] = col
            arr = out

    if normalized:
        arr = arr.astype(np.float32)
        if comp_type == 5121:
            arr /= 255.0
        elif comp_type == 5123:
            arr /= 65535.0
        elif comp_type == 5120:
            arr = np.maximum(arr / 127.0, -1.0)
        elif comp_type == 5122:
            arr = np.maximum(arr / 32767.0, -1.0)
    return arr if ncomp > 1 else arr.reshape(-1)


def load_glb_or_gltf(path: Path) -> CharacterAsset:
    raw = path.read_bytes()
    buffers: list[bytes] = []
    if path.suffix.lower() == ".glb":
        if len(raw) < 20 or raw[:4] != b"glTF":
            raise ValueError(f"Invalid GLB header: {path}")
        _, version, _ = struct.unpack_from("<3I", raw, 0)
        if version != 2:
            raise ValueError(f"Unsupported glTF version {version}: {path}")
        off = 12
        gltf: dict[str, Any] | None = None
        bin_chunk = b""
        while off + 8 <= len(raw):
            clen, ctype = struct.unpack_from("<2I", raw, off)
            off += 8
            payload = raw[off : off + clen]
            off += clen
            if ctype == 0x4E4F534A:  # JSON
                gltf = json.loads(payload.decode("utf-8"))
            elif ctype == 0x004E4942:  # BIN
                bin_chunk = payload
        if gltf is None:
            raise ValueError(f"Missing JSON chunk in GLB: {path}")
        buffers.append(bin_chunk)
        for bdef in gltf.get("buffers", [])[1:]:
            uri = bdef.get("uri", "")
            if uri and not uri.startswith("data:"):
                buffers.append((path.parent / uri).read_bytes())
    else:
        gltf = json.loads(raw.decode("utf-8"))
        for bdef in gltf.get("buffers", []):
            uri = bdef.get("uri", "")
            if uri.startswith("data:"):
                import base64

                buffers.append(base64.b64decode(uri.split(",", 1)[1]))
            else:
                buffers.append((path.parent / uri).read_bytes())

    asset = CharacterAsset(name=path.stem, source_kind="glb", source_path=str(path))
    nodes = gltf.get("nodes", [])
    meshes = gltf.get("meshes", [])
    mats = gltf.get("materials", [])
    textures = gltf.get("textures", [])
    images = gltf.get("images", [])
    buffer_views = gltf.get("bufferViews", [])

    # Compute world matrices for all nodes via scene hierarchy
    world_mats: dict[int, np.ndarray] = {}
    children_set: set[int] = set()
    for nd in nodes:
        for ch in nd.get("children", []):
            children_set.add(int(ch))

    def visit(nidx: int, parent_m: np.ndarray) -> None:
        local_m = _gltf_node_local_matrix(nodes[nidx])
        wm = parent_m @ local_m
        world_mats[nidx] = wm
        for ch in nodes[nidx].get("children", []):
            visit(int(ch), wm)

    roots = [i for i in range(len(nodes)) if i not in children_set]
    ident = np.eye(4, dtype=np.float64)
    for ridx in roots:
        visit(ridx, ident)

    # Map mesh index -> node world matrices (or identity if unreferenced)
    mesh_instances: list[tuple[int, str, np.ndarray]] = []
    for nidx, nd in enumerate(nodes):
        if "mesh" in nd:
            mesh_instances.append((int(nd["mesh"]), nd.get("name", ""), world_mats.get(nidx, ident)))
    if not mesh_instances:
        for midx, mdef in enumerate(meshes):
            mesh_instances.append((midx, mdef.get("name", f"mesh_{midx}"), ident))

    # Track image role/slot usage from materials
    image_usage: dict[int, tuple[str, str]] = {}  # img_idx -> (slot, role)

    for mat_idx, mdef in enumerate(mats):
        mname = mdef.get("name", f"mat_{mat_idx}")
        role = classify_role("", mname)
        cull = "off" if mdef.get("doubleSided", False) else "back"
        amode = mdef.get("alphaMode", "OPAQUE").lower()
        asset.materials.append(
            MaterialRecord(name=mname, path=str(path), shader_name="gltf_pbr", role=role, cull_mode=cull, alpha_mode=amode)
        )
        pbr = mdef.get("pbrMetallicRoughness", {})
        for key, slot in (
            ("baseColorTexture", "base"),
            ("metallicRoughnessTexture", "gltf_orm"),
        ):
            tref = pbr.get(key)
            if tref is not None and "index" in tref:
                tdef = textures[int(tref["index"])]
                if "source" in tdef:
                    image_usage.setdefault(int(tdef["source"]), (slot, role))
        for key, slot in (("normalTexture", "normal"), ("occlusionTexture", "gltf_orm")):
            tref = mdef.get(key)
            if tref is not None and "index" in tref:
                tdef = textures[int(tref["index"])]
                if "source" in tdef:
                    image_usage.setdefault(int(tdef["source"]), (slot, role))

    # Decode embedded/external images
    for img_idx, idef in enumerate(images):
        iname = idef.get("name", f"image_{img_idx}")
        slot, mrole = image_usage.get(img_idx, (classify_texture_slot(iname), "unknown"))
        if slot == "other":
            slot = classify_texture_slot(iname)
        tinfo = TextureInfo(name=iname, path=str(path), slot=slot, material_role=mrole)
        if "bufferView" in idef:
            bv = buffer_views[int(idef["bufferView"])]
            buf = buffers[int(bv["buffer"])]
            off = int(bv.get("byteOffset", 0))
            length = int(bv["byteLength"])
            inspect_image_bytes(buf[off : off + length], tinfo)
        elif "uri" in idef:
            uri = idef["uri"]
            if uri.startswith("data:"):
                import base64

                inspect_image_bytes(base64.b64decode(uri.split(",", 1)[1]), tinfo)
            else:
                inspect_image_file(path.parent / uri, tinfo)
        asset.textures.append(tinfo)

    # Extract every primitive as a PartMesh
    for midx, node_name, wm in mesh_instances:
        mdef = meshes[midx]
        mname = mdef.get("name") or node_name or f"mesh_{midx}"
        sx = float(np.linalg.norm(wm[:3, 0]))
        sy = float(np.linalg.norm(wm[:3, 1]))
        sz = float(np.linalg.norm(wm[:3, 2]))
        rot_scale = wm[:3, :3]
        try:
            norm_mat = np.linalg.inv(rot_scale).T
        except np.linalg.LinAlgError:
            norm_mat = rot_scale

        prims = mdef.get("primitives", [])
        for pidx, prim in enumerate(prims):
            if int(prim.get("mode", 4)) != 4:  # TRIANGLES only
                continue
            attrs = prim.get("attributes", {})
            if "POSITION" not in attrs:
                continue

            pos_local = _read_gltf_accessor(gltf, buffers, int(attrs["POSITION"])).astype(np.float32)
            nv = len(pos_local)
            if "indices" in prim:
                idx_raw = _read_gltf_accessor(gltf, buffers, int(prim["indices"])).astype(np.int32).reshape(-1)
            else:
                idx_raw = np.arange(nv, dtype=np.int32)
            nt = len(idx_raw) // 3
            if nt == 0:
                continue
            tris = idx_raw[: nt * 3].reshape(-1, 3)

            # Compact primitive to vertices referenced by its triangles so shared-VB submeshes measure cleanly
            uniq_v, inv = np.unique(tris.reshape(-1), return_inverse=True)
            tris_comp = inv.reshape(-1, 3).astype(np.int32)
            pos_w = (pos_local[uniq_v].astype(np.float64) @ rot_scale.T + wm[:3, 3]).astype(np.float32)

            nor_w = None
            if "NORMAL" in attrs:
                n_raw = _read_gltf_accessor(gltf, buffers, int(attrs["NORMAL"])).astype(np.float32)[uniq_v]
                n_tr = n_raw.astype(np.float64) @ norm_mat.T
                nl = np.linalg.norm(n_tr, axis=1, keepdims=True)
                nor_w = (n_tr / np.maximum(nl, 1e-8)).astype(np.float32)

            tan_arr = None
            if "TANGENT" in attrs:
                tan_arr = _read_gltf_accessor(gltf, buffers, int(attrs["TANGENT"])).astype(np.float32)[uniq_v]

            uv0 = _read_gltf_accessor(gltf, buffers, int(attrs["TEXCOORD_0"])).astype(np.float32)[uniq_v, :2] if "TEXCOORD_0" in attrs else None
            uv1 = _read_gltf_accessor(gltf, buffers, int(attrs["TEXCOORD_1"])).astype(np.float32)[uniq_v, :2] if "TEXCOORD_1" in attrs else None
            has_uv4 = "TEXCOORD_4" in attrs
            uv5_dim = GLTF_TYPE_COUNT[gltf["accessors"][int(attrs["TEXCOORD_5"])]["type"]] if "TEXCOORD_5" in attrs else 0
            uv6_dim = GLTF_TYPE_COUNT[gltf["accessors"][int(attrs["TEXCOORD_6"])]["type"]] if "TEXCOORD_6" in attrs else 0
            uv7 = None
            if "TEXCOORD_7" in attrs:
                u7_raw = _read_gltf_accessor(gltf, buffers, int(attrs["TEXCOORD_7"])).astype(np.float32)[uniq_v]
                if u7_raw.ndim == 2 and u7_raw.shape[1] >= 3:
                    uv7 = u7_raw[:, :3]

            colors = None
            if "COLOR_0" in attrs:
                c_raw = _read_gltf_accessor(gltf, buffers, int(attrs["COLOR_0"])).astype(np.float32)[uniq_v]
                if c_raw.ndim == 2 and c_raw.shape[1] == 3:
                    colors = np.hstack([c_raw, np.ones((len(c_raw), 1), dtype=np.float32)])
                elif c_raw.ndim == 2 and c_raw.shape[1] >= 4:
                    colors = c_raw[:, :4]

            bw = None
            bi = None
            is_skinned = "WEIGHTS_0" in attrs and "JOINTS_0" in attrs
            if is_skinned:
                bw = _read_gltf_accessor(gltf, buffers, int(attrs["WEIGHTS_0"])).astype(np.float32)[uniq_v]
                bi = _read_gltf_accessor(gltf, buffers, int(attrs["JOINTS_0"])).astype(np.int32)[uniq_v]
                if "WEIGHTS_1" in attrs:
                    bw1 = _read_gltf_accessor(gltf, buffers, int(attrs["WEIGHTS_1"])).astype(np.float32)[uniq_v]
                    bw = np.hstack([bw, bw1])
                if "JOINTS_1" in attrs:
                    bi1 = _read_gltf_accessor(gltf, buffers, int(attrs["JOINTS_1"])).astype(np.int32)[uniq_v]
                    bi = np.hstack([bi, bi1])

            mat_name = ""
            cull = "unknown"
            amode = "unknown"
            if "material" in prim and 0 <= int(prim["material"]) < len(mats):
                mobj = mats[int(prim["material"])]
                mat_name = mobj.get("name", f"mat_{prim['material']}")
                cull = "off" if mobj.get("doubleSided", False) else "back"
                amode = mobj.get("alphaMode", "OPAQUE").lower()

            pname = mname if len(prims) == 1 else f"{mname}::{mat_name or f'prim{pidx}'}"
            role = classify_role(pname, mat_name)
            # If mesh name implies cloth/face/hair while material has generic name, re-check
            if role == "unknown":
                role = classify_role(mname, mat_name)

            asset.parts.append(
                PartMesh(
                    name=pname,
                    role=role,
                    active=(role != "emotion"),
                    positions=pos_w,
                    normals=nor_w,
                    tangents=tan_arr,
                    uv0=uv0,
                    uv1=uv1,
                    has_uv4=has_uv4,
                    uv5_dim=uv5_dim,
                    uv6_dim=uv6_dim,
                    uv7=uv7,
                    colors=colors,
                    indices=tris_comp,
                    lossy_scale=(sx, sy, sz),
                    is_skinned=is_skinned,
                    bone_weights=bw,
                    bone_indices=bi,
                    material_name=mat_name,
                    shader_name="gltf_pbr",
                    cull_mode=cull,
                    alpha_mode=amode,
                )
            )
    return asset


# ---------------------------------------------------------------------------
# Loader 2: Wavefront OBJ Parser
# ---------------------------------------------------------------------------


def load_obj(path: Path) -> CharacterAsset:
    asset = CharacterAsset(name=path.stem, source_kind="obj", source_path=str(path))
    vs: list[tuple[float, float, float]] = []
    vts: list[tuple[float, float]] = []
    vns: list[tuple[float, float, float]] = []

    groups: dict[tuple[str, str], list[tuple[int, int, int, int, int, int, int, int, int]]] = {}
    cur_obj = path.stem
    cur_mtl = "default"
    mtl_files: list[Path] = []

    with path.open("r", encoding="utf-8", errors="replace") as f:
        for line in f:
            if not line or line[0] == "#":
                continue
            parts = line.split()
            if not parts:
                continue
            tag = parts[0]
            if tag == "v" and len(parts) >= 4:
                vs.append((float(parts[1]), float(parts[2]), float(parts[3])))
            elif tag == "vt" and len(parts) >= 3:
                vts.append((float(parts[1]), float(parts[2])))
            elif tag == "vn" and len(parts) >= 4:
                vns.append((float(parts[1]), float(parts[2]), float(parts[3])))
            elif tag in ("o", "g") and len(parts) >= 2:
                cur_obj = parts[1]
            elif tag == "usemtl" and len(parts) >= 2:
                cur_mtl = parts[1]
            elif tag == "mtllib" and len(parts) >= 2:
                mtl_files.append(path.parent / " ".join(parts[1:]))
            elif tag == "f" and len(parts) >= 4:
                corners: list[tuple[int, int, int]] = []
                for tok in parts[1:]:
                    segs = tok.split("/")
                    vi = int(segs[0])
                    vi = vi - 1 if vi > 0 else len(vs) + vi
                    ti = int(segs[1]) if len(segs) > 1 and segs[1] else 0
                    ti = ti - 1 if ti > 0 else (len(vts) + ti if ti < 0 else -1)
                    ni = int(segs[2]) if len(segs) > 2 and segs[2] else 0
                    ni = ni - 1 if ni > 0 else (len(vns) + ni if ni < 0 else -1)
                    corners.append((vi, ti, ni))
                key = (cur_obj, cur_mtl)
                bucket = groups.setdefault(key, [])
                for k in range(1, len(corners) - 1):
                    c0, c1, c2 = corners[0], corners[k], corners[k + 1]
                    bucket.append((c0[0], c0[1], c0[2], c1[0], c1[1], c1[2], c2[0], c2[1], c2[2]))

    vs_arr = np.array(vs, dtype=np.float32) if vs else np.zeros((0, 3), dtype=np.float32)
    vts_arr = np.array(vts, dtype=np.float32) if vts else None
    vns_arr = np.array(vns, dtype=np.float32) if vns else None

    for (oname, mname), tri_tuples in groups.items():
        if not tri_tuples:
            continue
        vmap: dict[tuple[int, int, int], int] = {}
        pos_l: list[tuple[float, float, float]] = []
        uv_l: list[tuple[float, float]] = []
        nor_l: list[tuple[float, float, float]] = []
        tris_l: list[tuple[int, int, int]] = []
        has_uv = vts_arr is not None
        has_nor = vns_arr is not None
        for t in tri_tuples:
            idx3 = []
            for k in range(3):
                vi, ti, ni = t[k * 3], t[k * 3 + 1], t[k * 3 + 2]
                if ti < 0:
                    has_uv = False
                if ni < 0:
                    has_nor = False
                vk = (vi, ti, ni)
                idx = vmap.get(vk)
                if idx is None:
                    idx = len(pos_l)
                    vmap[vk] = idx
                    pos_l.append(tuple(vs_arr[vi]))
                    if vts_arr is not None and ti >= 0:
                        uv_l.append(tuple(vts_arr[ti]))
                    else:
                        uv_l.append((0.0, 0.0))
                    if vns_arr is not None and ni >= 0:
                        nor_l.append(tuple(vns_arr[ni]))
                    else:
                        nor_l.append((0.0, 1.0, 0.0))
                idx3.append(idx)
            tris_l.append((idx3[0], idx3[1], idx3[2]))

        pname = f"{oname}::{mname}" if mname != "default" else oname
        role = classify_role(oname, mname)
        asset.parts.append(
            PartMesh(
                name=pname,
                role=role,
                active=(role != "emotion"),
                positions=np.array(pos_l, dtype=np.float32),
                normals=np.array(nor_l, dtype=np.float32) if has_nor else None,
                uv0=np.array(uv_l, dtype=np.float32) if has_uv else None,
                indices=np.array(tris_l, dtype=np.int32),
                material_name=mname,
                shader_name="obj_mtl",
            )
        )

    # Parse referenced .mtl textures if available
    seen_tex: set[Path] = set()
    for mtl_p in mtl_files:
        if not mtl_p.is_file():
            continue
        cur_m = ""
        for line in mtl_p.read_text(encoding="utf-8", errors="replace").splitlines():
            toks = line.strip().split()
            if not toks:
                continue
            if toks[0] == "newmtl" and len(toks) >= 2:
                cur_m = toks[1]
            elif toks[0].lower().startswith("map_") and len(toks) >= 2:
                tf = (mtl_p.parent / toks[-1]).resolve()
                if tf.is_file() and tf not in seen_tex:
                    seen_tex.add(tf)
                    slot = classify_texture_slot(tf.stem)
                    tinfo = TextureInfo(name=tf.stem, path=str(tf), slot=slot, material_role=classify_role("", cur_m))
                    inspect_image_file(tf, tinfo)
                    asset.textures.append(tinfo)

    return asset


# ---------------------------------------------------------------------------
# Loader 3: Offline Unity Asset Directory & Modular Part Directory
# ---------------------------------------------------------------------------


def _parse_unity_meta_texture(meta_path: Path) -> dict[str, Any]:
    out: dict[str, Any] = {}
    if not meta_path.is_file():
        return out
    text = meta_path.read_text(encoding="utf-8-sig", errors="replace")
    m = re.search(r"^\s*guid:\s*([0-9a-fA-F]+)", text, re.M)
    if m:
        out["guid"] = m.group(1)
    m = re.search(r"^\s*sRGBTexture:\s*(\d+)", text, re.M)
    if m:
        out["srgb"] = m.group(1) == "1"
    m = re.search(r"^\s*enableMipMap:\s*(\d+)", text, re.M)
    if m:
        out["mipmap"] = m.group(1) == "1"
    m = re.search(r"^\s*textureType:\s*(\d+)", text, re.M)
    if m:
        out["importer_type"] = "NormalMap" if m.group(1) == "1" else "Default"
    m = re.search(r"^\s*wrapU:\s*(\d+)", text, re.M)
    if m:
        out["wrap_mode"] = "Clamp" if m.group(1) == "1" else "Repeat"
    m = re.search(r"buildTarget:\s*DefaultTexturePlatform[\s\S]*?textureCompression:\s*(\d+)", text)
    if m:
        out["compression"] = "Uncompressed" if m.group(1) == "0" else "Compressed"
    return out


def _parse_unity_material_yaml(mat_path: Path, shader_guid_map: dict[str, str], tex_guid_map: dict[str, Path]) -> MaterialRecord:
    text = mat_path.read_text(encoding="utf-8-sig", errors="replace")
    m_sh = re.search(r"m_Shader:\s*\{[^}]*guid:\s*([0-9a-fA-F]+)", text)
    sh_guid = m_sh.group(1) if m_sh else ""
    sh_name = shader_guid_map.get(sh_guid, sh_guid or "unknown")

    skin_mode = ""
    if "_TOONSKINMODE_BODY" in text:
        skin_mode = "body"
    elif "_TOONSKINMODE_STOCKING" in text:
        skin_mode = "stocking"
    elif "_TOONSKINMODE_FACE" in text:
        skin_mode = "face"

    role = classify_role(mat_path.stem, mat_path.stem, sh_name, skin_mode=skin_mode)

    def get_float(prop: str) -> float | None:
        mm = re.search(rf"^\s*-\s*{re.escape(prop)}:\s*([-+0-9.eE]+)", text, re.M)
        return float(mm.group(1)) if mm else None

    cull_f = get_float("_Cull")
    cull = {0.0: "off", 1.0: "front", 2.0: "back"}.get(cull_f, "unknown") if cull_f is not None else "unknown"
    alpha_clip = (get_float("_AlphaClip") or 0.0) > 0.5 or "_ALPHATEST_ON" in text
    render_type_m = re.search(r"RenderType:\s*(\w+)", text)
    rt = render_type_m.group(1) if render_type_m else ""
    if rt == "Transparent":
        amode = "blend"
    elif alpha_clip or rt == "TransparentCutout":
        amode = "mask"
    else:
        amode = "opaque"

    disabled_outline = bool(re.search(r"disabledShaderPasses:[\s\S]*?-\s*VividToonOutline\b", text))
    ow = get_float("_OutlineWidth")
    outline_enabled = (not disabled_outline) and (ow is None or ow > 1e-4)
    surface_ink = (get_float("_SurfaceInk") or 0.0) > 0.5 or "_TOON_SURFACE_INK" in text
    curve_fit = (get_float("_InkCurveFit") or 0.0) > 0.5
    face_sdf_uv1 = (get_float("_FaceSDFUseUV1") or 0.0) > 0.5

    tex_props: dict[str, str] = {}
    for tm in re.finditer(r"-\s*(_\w+):\s*\n\s*m_Texture:\s*\{fileID:\s*(\d+)(?:,\s*guid:\s*([0-9a-fA-F]+))?", text):
        prop, fid, tguid = tm.group(1), tm.group(2), tm.group(3)
        if fid != "0" and tguid:
            tpath = tex_guid_map.get(tguid)
            tex_props[prop] = str(tpath) if tpath else tguid

    return MaterialRecord(
        name=mat_path.stem,
        path=str(mat_path),
        shader_name=sh_name,
        role=role,
        cull_mode=cull,
        alpha_mode=amode,
        outline_enabled=outline_enabled,
        outline_width=ow,
        surface_ink_enabled=surface_ink,
        curve_fit_enabled=curve_fit,
        face_sdf_assigned="_FaceSDFMap" in tex_props,
        face_sdf_use_uv1=face_sdf_uv1,
        textures=tex_props,
    )


def _discover_vivid_shader_guids(start_dir: Path) -> dict[str, str]:
    guid_map: dict[str, str] = {}
    # Walk up to find Packages/VividRP/Shaders
    candidates = [
        Path(__file__).resolve().parent.parent.parent / "Shaders" / "Material" / "Toon",
    ]
    for anc in [start_dir, *start_dir.parents]:
        p = anc / "Packages" / "VividRP" / "Shaders" / "Material" / "Toon"
        if p.is_dir():
            candidates.append(p)
            break
    for sh_dir in candidates:
        if not sh_dir.is_dir():
            continue
        for sh_file in sh_dir.glob("*.shader"):
            meta_file = Path(str(sh_file) + ".meta")
            if not meta_file.is_file():
                continue
            gm = re.search(r"^\s*guid:\s*([0-9a-fA-F]+)", meta_file.read_text(encoding="utf-8-sig", errors="replace"), re.M)
            sm = re.search(r'Shader\s+"([^"]+)"', sh_file.read_text(encoding="utf-8-sig", errors="replace"))
            if gm and sm:
                guid_map[gm.group(1)] = sm.group(1)
    return guid_map


def load_directory(dir_path: Path) -> CharacterAsset:
    glbs = sorted(dir_path.glob("*.glb")) + sorted(dir_path.glob("*.gltf"))
    objs = sorted(dir_path.glob("*.obj"))
    mats = sorted(dir_path.rglob("*.mat"))

    if glbs and not mats:
        asset = CharacterAsset(name=dir_path.name, source_kind="directory", source_path=str(dir_path))
        for g in glbs:
            sub = load_glb_or_gltf(g)
            asset.parts.extend(sub.parts)
            asset.materials.extend(sub.materials)
            asset.textures.extend(sub.textures)
        return asset

    if objs and not mats:
        asset = CharacterAsset(name=dir_path.name, source_kind="directory", source_path=str(dir_path))
        for o in objs:
            sub = load_obj(o)
            asset.parts.extend(sub.parts)
            asset.materials.extend(sub.materials)
            asset.textures.extend(sub.textures)
        return asset

    # Offline Unity character folder (Materials/*.mat + Textures/* + *.meta + optional *.glb)
    asset = CharacterAsset(name=dir_path.name, source_kind="unity_offline", source_path=str(dir_path))
    shader_guids = _discover_vivid_shader_guids(dir_path)
    tex_guid_map: dict[str, Path] = {}
    tex_meta_map: dict[Path, dict[str, Any]] = {}
    tex_exts = {".png", ".jpg", ".jpeg", ".tga", ".exr", ".psd"}

    for fp in sorted(dir_path.rglob("*")):
        if fp.is_file() and fp.suffix.lower() in tex_exts:
            meta_info = _parse_unity_meta_texture(Path(str(fp) + ".meta"))
            tex_meta_map[fp] = meta_info
            if "guid" in meta_info:
                tex_guid_map[meta_info["guid"]] = fp

    tex_usage: dict[Path, tuple[str, str]] = {}
    for mp in mats:
        mrec = _parse_unity_material_yaml(mp, shader_guids, tex_guid_map)
        asset.materials.append(mrec)
        for prop, tref in mrec.textures.items():
            tp = Path(tref)
            if tp.is_file():
                tex_usage[tp] = (classify_texture_slot(tp.stem, prop), mrec.role)

    for fp, meta_info in tex_meta_map.items():
        slot, mrole = tex_usage.get(fp, (classify_texture_slot(fp.stem), classify_role(fp.stem)))
        tinfo = TextureInfo(
            name=fp.stem,
            path=str(fp),
            slot=slot,
            material_role=mrole,
            srgb=meta_info.get("srgb"),
            importer_type=meta_info.get("importer_type"),
            wrap_mode=meta_info.get("wrap_mode"),
            mipmap_enabled=meta_info.get("mipmap"),
            compression=meta_info.get("compression"),
        )
        inspect_image_file(fp, tinfo)
        asset.textures.append(tinfo)

    for g in glbs:
        sub = load_glb_or_gltf(g)
        asset.parts.extend(sub.parts)

    return asset


# ---------------------------------------------------------------------------
# Loader 4: Live Unity Editor Inspector (via `unity command script eval`)
# ---------------------------------------------------------------------------

UNITY_EXPORT_CS_TEMPLATE = r'''
var outDir = @"{OUT_DIR}";
System.IO.Directory.CreateDirectory(outDir);
string targetKind = "{TARGET_KIND}";
string targetRef = @"{TARGET_REF}";
UnityEngine.GameObject root = null;
if (targetKind == "prefab")
    root = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.GameObject>(targetRef);
else
    root = UnityEngine.GameObject.Find(targetRef);
if (root == null) throw new System.Exception("Target not found: " + targetKind + "=" + targetRef);

var ctrl = root.GetComponentInChildren<VividRP.Runtime.ToonCharacter.VividToonCharacterController>(true);
bool hasCtrl = ctrl != null;
bool hasHead = false;
var headFwd = UnityEngine.Vector3.forward;
if (ctrl != null) {
    var so = new UnityEditor.SerializedObject(ctrl);
    var hp = so.FindProperty("m_HeadBone");
    hasHead = hp != null && hp.objectReferenceValue != null;
    var fp = so.FindProperty("m_HeadLocalForward");
    if (fp != null) headFwd = fp.vector3Value;
}

string Esc(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
var partsJson = new System.Collections.Generic.List<string>();
var texJson = new System.Collections.Generic.List<string>();
var seenTex = new System.Collections.Generic.HashSet<string>();

var renderers = root.GetComponentsInChildren<UnityEngine.Renderer>(true);
int pidx = 0;
foreach (var r in renderers) {
    bool isSkinned = r is UnityEngine.SkinnedMeshRenderer;
    UnityEngine.Mesh mesh = null;
    if (r is UnityEngine.SkinnedMeshRenderer smr) mesh = smr.sharedMesh;
    else if (r is UnityEngine.MeshRenderer && r.TryGetComponent<UnityEngine.MeshFilter>(out var mf)) mesh = mf.sharedMesh;
    if (mesh == null) continue;

    var mat = r.sharedMaterial;
    string matName = mat != null ? mat.name : "";
    string shName = mat != null && mat.shader != null ? mat.shader.name : "";
    string skinMode = "";
    if (mat != null && shName == "VividRP/Material/Toon/ToonSkin") {
        if (mat.IsKeywordEnabled("_TOONSKINMODE_BODY") || (mat.HasProperty("_ToonSkinMode") && mat.GetFloat("_ToonSkinMode") > 0.5f && mat.GetFloat("_ToonSkinMode") < 1.5f)) skinMode = "body";
        else if (mat.IsKeywordEnabled("_TOONSKINMODE_STOCKING") || (mat.HasProperty("_ToonSkinMode") && mat.GetFloat("_ToonSkinMode") >= 1.5f)) skinMode = "stocking";
        else skinMode = "face";
    }
    string cull = "unknown";
    if (mat != null && mat.HasProperty("_Cull")) {
        int c = UnityEngine.Mathf.RoundToInt(mat.GetFloat("_Cull"));
        cull = c == 0 ? "off" : (c == 1 ? "front" : "back");
    }
    string amode = "opaque";
    if (mat != null) {
        string rt = mat.GetTag("RenderType", false, "");
        if (rt == "Transparent") amode = "blend";
        else if (rt == "TransparentCutout" || mat.IsKeywordEnabled("_ALPHATEST_ON") || (mat.HasProperty("_AlphaClip") && mat.GetFloat("_AlphaClip") > 0.5f)) amode = "mask";
    }
    bool outlineEn = mat != null && mat.FindPass("VividToonOutline") >= 0 && mat.GetShaderPassEnabled("VividToonOutline") && (!mat.HasProperty("_OutlineWidth") || mat.GetFloat("_OutlineWidth") > 1e-4f);
    float outlineW = mat != null && mat.HasProperty("_OutlineWidth") ? mat.GetFloat("_OutlineWidth") : -1f;
    bool surfInk = mat != null && mat.HasProperty("_SurfaceInk") && mat.GetFloat("_SurfaceInk") > 0.5f;
    bool curveFit = mat != null && mat.HasProperty("_InkCurveFit") && mat.GetFloat("_InkCurveFit") > 0.5f;
    bool faceSdf = mat != null && mat.HasProperty("_FaceSDFMap") && mat.GetTexture("_FaceSDFMap") != null;
    bool faceSdfUv1 = mat != null && mat.HasProperty("_FaceSDFUseUV1") && mat.GetFloat("_FaceSDFUseUV1") > 0.5f;

    bool active = targetKind == "prefab" ? r.gameObject.activeSelf : r.gameObject.activeInHierarchy;
    if (targetKind == "prefab") {
        var cur = r.transform;
        while (cur != null && cur != root.transform) { if (!cur.gameObject.activeSelf) { active = false; break; } cur = cur.parent; }
    }
    var ls = r.transform.lossyScale;
    var l2w = root.transform.worldToLocalMatrix * r.transform.localToWorldMatrix;

    string binName = $"part_{pidx}.bin";
    pidx++;
    int nv = mesh.vertexCount;
    bool readable = mesh.isReadable;
    int hasUv4 = 0;
    int uv5Dim = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord5) ? mesh.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord5) : 0;
    int uv6Dim = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord6) ? mesh.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord6) : 0;

    if (readable) {
        var verts = mesh.vertices;
        var norms = mesh.normals;
        var tans = mesh.tangents;
        var uv0 = new System.Collections.Generic.List<UnityEngine.Vector2>(); mesh.GetUVs(0, uv0);
        var uv1 = new System.Collections.Generic.List<UnityEngine.Vector2>(); mesh.GetUVs(1, uv1);
        var uv4 = new System.Collections.Generic.List<UnityEngine.Vector4>(); mesh.GetUVs(4, uv4);
        hasUv4 = uv4.Count > 0 ? 1 : 0;
        var uv7 = new System.Collections.Generic.List<UnityEngine.Vector3>(); mesh.GetUVs(7, uv7);
        var cols = mesh.colors;
        var tris = mesh.triangles;
        var bws = mesh.boneWeights;
        int hasNor = norms != null && norms.Length == nv ? 1 : 0;
        int hasTan = tans != null && tans.Length == nv ? 1 : 0;
        int hasUv0 = uv0.Count == nv ? 1 : 0;
        int hasUv1 = uv1.Count == nv ? 1 : 0;
        int hasUv7 = uv7.Count == nv ? 1 : 0;
        int hasCol = cols != null && cols.Length == nv ? 1 : 0;
        int hasBw = bws != null && bws.Length == nv ? 1 : 0;

        using (var bw = new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(outDir, binName)))) {
            bw.Write(nv); bw.Write(tris.Length);
            bw.Write(hasNor); bw.Write(hasTan); bw.Write(hasUv0); bw.Write(hasUv1); bw.Write(hasUv7); bw.Write(hasCol); bw.Write(hasBw);
            for (int i = 0; i < nv; i++) { var p = l2w.MultiplyPoint3x4(verts[i]); bw.Write(p.x); bw.Write(p.y); bw.Write(p.z); }
            if (hasNor != 0) for (int i = 0; i < nv; i++) { var n = l2w.MultiplyVector(norms[i]).normalized; bw.Write(n.x); bw.Write(n.y); bw.Write(n.z); }
            if (hasTan != 0) for (int i = 0; i < nv; i++) { bw.Write(tans[i].x); bw.Write(tans[i].y); bw.Write(tans[i].z); bw.Write(tans[i].w); }
            if (hasUv0 != 0) for (int i = 0; i < nv; i++) { bw.Write(uv0[i].x); bw.Write(uv0[i].y); }
            if (hasUv1 != 0) for (int i = 0; i < nv; i++) { bw.Write(uv1[i].x); bw.Write(uv1[i].y); }
            if (hasUv7 != 0) for (int i = 0; i < nv; i++) { bw.Write(uv7[i].x); bw.Write(uv7[i].y); bw.Write(uv7[i].z); }
            if (hasCol != 0) for (int i = 0; i < nv; i++) { bw.Write(cols[i].r); bw.Write(cols[i].g); bw.Write(cols[i].b); bw.Write(cols[i].a); }
            if (hasBw != 0) for (int i = 0; i < nv; i++) {
                bw.Write(bws[i].weight0); bw.Write(bws[i].weight1); bw.Write(bws[i].weight2); bw.Write(bws[i].weight3);
                bw.Write(bws[i].boneIndex0); bw.Write(bws[i].boneIndex1); bw.Write(bws[i].boneIndex2); bw.Write(bws[i].boneIndex3);
            }
            for (int i = 0; i < tris.Length; i++) bw.Write(tris[i]);
        }
    }

    partsJson.Add($"{{\"name\":\"{Esc(r.name)}\",\"bin\":\"{binName}\",\"active\":{(active?"true":"false")},\"readable\":{(readable?"true":"false")},\"is_skinned\":{(isSkinned?"true":"false")},\"lossy_scale\":[{ls.x.ToString(System.Globalization.CultureInfo.InvariantCulture)},{ls.y.ToString(System.Globalization.CultureInfo.InvariantCulture)},{ls.z.ToString(System.Globalization.CultureInfo.InvariantCulture)}],\"has_uv4\":{(hasUv4!=0?"true":"false")},\"uv5_dim\":{uv5Dim},\"uv6_dim\":{uv6Dim},\"material_name\":\"{Esc(matName)}\",\"shader_name\":\"{Esc(shName)}\",\"skin_mode\":\"{skinMode}\",\"cull_mode\":\"{cull}\",\"alpha_mode\":\"{amode}\",\"outline_enabled\":{(outlineEn?"true":"false")},\"outline_width\":{outlineW.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"surface_ink_enabled\":{(surfInk?"true":"false")},\"curve_fit_enabled\":{(curveFit?"true":"false")},\"face_sdf_assigned\":{(faceSdf?"true":"false")},\"face_sdf_use_uv1\":{(faceSdfUv1?"true":"false")}}}");

    if (mat != null) {
        string[] tProps = new string[] { "_BaseMap", "_BumpMap", "_RMOMap", "_FaceSDFMap", "_FaceSDFOmniMap", "_SkinMaskMap", "_HairMaskMap", "_LightMap", "_RampAtlas", "_MatCapMap" };
        foreach (var tp in tProps) {
            if (!mat.HasProperty(tp)) continue;
            var tex = mat.GetTexture(tp);
            if (tex == null) continue;
            string ap = UnityEditor.AssetDatabase.GetAssetPath(tex);
            string key = tp + "|" + ap + "|" + matName;
            if (string.IsNullOrEmpty(ap) || !seenTex.Add(key)) continue;
            var ti = UnityEditor.AssetImporter.GetAtPath(ap) as UnityEditor.TextureImporter;
            string fullPath = System.IO.Path.GetFullPath(ap);
            string srgbS = ti != null ? (ti.sRGBTexture ? "true" : "false") : "null";
            string itype = ti != null ? ti.textureType.ToString() : "";
            string wmode = ti != null ? ti.wrapMode.ToString() : "";
            string mipS = ti != null ? (ti.mipmapEnabled ? "true" : "false") : "null";
            string compS = ti != null ? (ti.textureCompression == UnityEditor.TextureImporterCompression.Uncompressed ? "Uncompressed" : "Compressed") : "";
            texJson.Add($"{{\"name\":\"{Esc(tex.name)}\",\"path\":\"{Esc(fullPath)}\",\"prop\":\"{tp}\",\"material_name\":\"{Esc(matName)}\",\"shader_name\":\"{Esc(shName)}\",\"skin_mode\":\"{skinMode}\",\"width\":{tex.width},\"height\":{tex.height},\"srgb\":{srgbS},\"importer_type\":\"{itype}\",\"wrap_mode\":\"{wmode}\",\"mipmap_enabled\":{mipS},\"compression\":\"{compS}\"}}");
        }
    }
}

string manifest = $"{{\"name\":\"{Esc(root.name)}\",\"has_controller\":{(hasCtrl?"true":"false")},\"has_valid_head_bone\":{(hasHead?"true":"false")},\"head_forward\":[{headFwd.x.ToString(System.Globalization.CultureInfo.InvariantCulture)},{headFwd.y.ToString(System.Globalization.CultureInfo.InvariantCulture)},{headFwd.z.ToString(System.Globalization.CultureInfo.InvariantCulture)}],\"parts\":[{string.Join(",", partsJson)}],\"textures\":[{string.Join(",", texJson)}]}}";
System.IO.File.WriteAllText(System.IO.Path.Combine(outDir, "manifest.json"), manifest, System.Text.Encoding.UTF8);
return "Exported " + partsJson.Count + " parts and " + texJson.Count + " textures.";
'''


def load_unity_live(project_path: Path, prefab: str | None, scene_object: str | None) -> CharacterAsset:
    target_kind = "prefab" if prefab else "scene"
    target_ref = prefab if prefab else (scene_object or "")
    if not target_ref:
        raise ValueError("Live Unity mode requires --prefab or --scene-object.")

    with tempfile.TemporaryDirectory(prefix="vivid-toon-audit-") as tmp:
        tmp_dir = Path(tmp)
        cs_path = tmp_dir / "export_character.cs"
        out_dir = tmp_dir / "dump"
        cs_src = (
            UNITY_EXPORT_CS_TEMPLATE.replace("{OUT_DIR}", str(out_dir))
            .replace("{TARGET_KIND}", target_kind)
            .replace("{TARGET_REF}", target_ref)
        )
        cs_path.write_text(cs_src, encoding="utf-8")

        cmd = [
            "unity",
            "command",
            "script",
            "eval",
            "--project-path",
            str(project_path),
            "--file",
            str(cs_path),
            "--timeout",
            "60",
            "--format",
            "json",
        ]
        proc = subprocess.run(cmd, capture_output=True, text=True, check=False)
        if proc.returncode != 0:
            raise RuntimeError(
                f"Unity live export failed (exit {proc.returncode}): {(proc.stderr or proc.stdout).strip()}"
            )

        manifest = json.loads((out_dir / "manifest.json").read_text(encoding="utf-8-sig"))
        asset = CharacterAsset(
            name=manifest["name"],
            source_kind="unity_live",
            source_path=f"{project_path}::{target_ref}",
            has_controller=manifest["has_controller"],
            has_valid_head_bone=manifest["has_valid_head_bone"],
            head_local_forward=tuple(manifest["head_forward"]),
        )

        for pinfo in manifest["parts"]:
            role = classify_role(pinfo["name"], pinfo["material_name"], pinfo["shader_name"], pinfo.get("skin_mode", ""))
            pm = PartMesh(
                name=pinfo["name"],
                role=role,
                active=bool(pinfo["active"]),
                readable=bool(pinfo["readable"]),
                is_skinned=bool(pinfo["is_skinned"]),
                lossy_scale=tuple(pinfo["lossy_scale"]),
                has_uv4=bool(pinfo["has_uv4"]),
                uv5_dim=int(pinfo["uv5_dim"]),
                uv6_dim=int(pinfo["uv6_dim"]),
                material_name=pinfo["material_name"],
                shader_name=pinfo["shader_name"],
                cull_mode=pinfo["cull_mode"],
                alpha_mode=pinfo["alpha_mode"],
                outline_enabled=bool(pinfo["outline_enabled"]),
                outline_width=float(pinfo["outline_width"]),
                surface_ink_enabled=bool(pinfo["surface_ink_enabled"]),
                curve_fit_enabled=bool(pinfo["curve_fit_enabled"]),
                face_sdf_assigned=bool(pinfo["face_sdf_assigned"]),
                face_sdf_use_uv1=bool(pinfo["face_sdf_use_uv1"]),
            )
            bin_path = out_dir / pinfo["bin"]
            if pm.readable and bin_path.is_file():
                raw = bin_path.read_bytes()
                nv, ni, h_nor, h_tan, h_uv0, h_uv1, h_uv7, h_col, h_bw = struct.unpack_from("<9i", raw, 0)
                off = 36
                pm.positions = np.frombuffer(raw, dtype=np.float32, count=nv * 3, offset=off).reshape(nv, 3).copy()
                off += nv * 12
                if h_nor:
                    pm.normals = np.frombuffer(raw, dtype=np.float32, count=nv * 3, offset=off).reshape(nv, 3).copy()
                    off += nv * 12
                if h_tan:
                    pm.tangents = np.frombuffer(raw, dtype=np.float32, count=nv * 4, offset=off).reshape(nv, 4).copy()
                    off += nv * 16
                if h_uv0:
                    pm.uv0 = np.frombuffer(raw, dtype=np.float32, count=nv * 2, offset=off).reshape(nv, 2).copy()
                    off += nv * 8
                if h_uv1:
                    pm.uv1 = np.frombuffer(raw, dtype=np.float32, count=nv * 2, offset=off).reshape(nv, 2).copy()
                    off += nv * 8
                if h_uv7:
                    pm.uv7 = np.frombuffer(raw, dtype=np.float32, count=nv * 3, offset=off).reshape(nv, 3).copy()
                    off += nv * 12
                if h_col:
                    pm.colors = np.frombuffer(raw, dtype=np.float32, count=nv * 4, offset=off).reshape(nv, 4).copy()
                    off += nv * 16
                if h_bw:
                    bw_arr = np.empty((nv, 4), dtype=np.float32)
                    bi_arr = np.empty((nv, 4), dtype=np.int32)
                    dt = np.dtype([("w", "<4f4"), ("i", "<4i4")])
                    rec = np.frombuffer(raw, dtype=dt, count=nv, offset=off)
                    bw_arr[:] = rec["w"]
                    bi_arr[:] = rec["i"]
                    pm.bone_weights = bw_arr
                    pm.bone_indices = bi_arr
                    off += nv * 32
                pm.indices = np.frombuffer(raw, dtype=np.int32, count=ni, offset=off).reshape(-1, 3).copy()
            asset.parts.append(pm)

        for tdef in manifest["textures"]:
            tpath = Path(tdef["path"])
            mrole = classify_role("", tdef["material_name"], tdef["shader_name"], tdef.get("skin_mode", ""))
            tinfo = TextureInfo(
                name=tdef["name"],
                path=str(tpath),
                slot=classify_texture_slot(tdef["name"], tdef["prop"]),
                material_role=mrole,
                width=int(tdef["width"]),
                height=int(tdef["height"]),
                srgb=tdef["srgb"],
                importer_type=tdef["importer_type"] or None,
                wrap_mode=tdef["wrap_mode"] or None,
                mipmap_enabled=tdef["mipmap_enabled"],
                compression=tdef["compression"] or None,
            )
            inspect_image_file(tpath, tinfo)
            asset.textures.append(tinfo)

        return asset


# ---------------------------------------------------------------------------
# Geometry Analytics Helpers
# ---------------------------------------------------------------------------


def _triangle_edge_lengths_mm(pos: np.ndarray, tris: np.ndarray) -> np.ndarray:
    if len(tris) == 0:
        return np.zeros(0, dtype=np.float32)
    v0 = pos[tris[:, 0]]
    v1 = pos[tris[:, 1]]
    v2 = pos[tris[:, 2]]
    e01 = np.linalg.norm(v1 - v0, axis=1)
    e12 = np.linalg.norm(v2 - v1, axis=1)
    e20 = np.linalg.norm(v0 - v2, axis=1)
    return np.concatenate([e01, e12, e20]) * 1000.0


def _quantized_unique_pos_count(pos: np.ndarray, eps: float = 1e-4) -> int:
    if len(pos) == 0:
        return 0
    q = np.round(pos / eps).astype(np.int64)
    # Lexicographical unique via structured view
    view = np.ascontiguousarray(q).view(np.dtype((np.void, q.dtype.itemsize * 3))).ravel()
    return int(np.unique(view).size)


def _count_connected_islands(nv: int, tris: np.ndarray) -> tuple[int, int]:
    """Return (total_islands, tiny_islands_le_4_tris)."""
    if nv == 0 or len(tris) == 0:
        return 0, 0
    parent = np.arange(nv, dtype=np.int32)

    def find(x: int) -> int:
        while parent[x] != x:
            parent[x] = parent[parent[x]]
            x = int(parent[x])
        return x

    for a, b, c in tris:
        ra, rb, rc = find(int(a)), find(int(b)), find(int(c))
        if ra != rb:
            parent[rb] = ra
        if ra != rc:
            parent[rc] = ra

    tri_counts: Counter[int] = Counter()
    for a in tris[:, 0]:
        tri_counts[find(int(a))] += 1
    total = len(tri_counts)
    tiny = sum(1 for cnt in tri_counts.values() if cnt <= 4)
    return total, tiny


def _non_manifold_edge_ratio(pos: np.ndarray, tris: np.ndarray, eps: float = 1e-4) -> tuple[int, int, float]:
    """Count edges shared by > 2 triangles using position-welded vertices."""
    if len(tris) == 0 or len(pos) == 0:
        return 0, 0, 0.0
    q = np.round(pos / eps).astype(np.int64)
    view = np.ascontiguousarray(q).view(np.dtype((np.void, q.dtype.itemsize * 3))).ravel()
    _, inv = np.unique(view, return_inverse=True)
    wt = inv[tris].astype(np.int64)
    e0 = np.sort(wt[:, [0, 1]], axis=1)
    e1 = np.sort(wt[:, [1, 2]], axis=1)
    e2 = np.sort(wt[:, [2, 0]], axis=1)
    edges = np.vstack([e0, e1, e2])
    # Filter degenerate zero-length welded edges
    edges = edges[edges[:, 0] != edges[:, 1]]
    if len(edges) == 0:
        return 0, 0, 0.0
    keys = (edges[:, 0] << 32) | edges[:, 1]
    _, counts = np.unique(keys, return_counts=True)
    nm = int((counts > 2).sum())
    tot = int(len(counts))
    return nm, tot, (nm / max(tot, 1)) * 100.0


def _normal_geom_dot_stats(pos: np.ndarray, nor: np.ndarray, tris: np.ndarray) -> tuple[float, float]:
    """Return (median_dot, pct_negative) between geometric face normal and averaged vertex normal."""
    if len(tris) == 0 or nor is None or len(nor) != len(pos):
        return 1.0, 0.0
    v0, v1, v2 = pos[tris[:, 0]], pos[tris[:, 1]], pos[tris[:, 2]]
    fn = np.cross(v1 - v0, v2 - v0)
    fl = np.linalg.norm(fn, axis=1, keepdims=True)
    valid = fl[:, 0] > 1e-10
    if not np.any(valid):
        return 1.0, 0.0
    fn_u = fn[valid] / fl[valid]
    vn = nor[tris[valid]].mean(axis=1)
    vnl = np.linalg.norm(vn, axis=1, keepdims=True)
    vn_u = vn / np.maximum(vnl, 1e-8)
    dots = (fn_u * vn_u).sum(axis=1)
    return float(np.median(dots)), float((dots < 0.0).mean() * 100.0)


# ---------------------------------------------------------------------------
# Rule Engine (22 Deterministic Rules)
# ---------------------------------------------------------------------------


PROFILES = {
    "gf2-hero": {
        "hero_min_tris": 25_000,
        "hero_max_tris": 120_000,
        "hard_max_tris": 300_000,
        "require_5_roles": True,
        "check_eye_stack": True,
        "check_proportions": True,
    },
    "vivid-standard": {
        "hero_min_tris": 10_000,
        "hero_max_tris": 100_000,
        "hard_max_tris": 300_000,
        "require_5_roles": True,
        "check_eye_stack": False,
        "check_proportions": True,
    },
    "part": {
        "hero_min_tris": 1,
        "hero_max_tris": 45_000,
        "hard_max_tris": 150_000,
        "require_5_roles": False,
        "check_eye_stack": False,
        "check_proportions": False,
    },
}


def validate_character(asset: CharacterAsset, profile: str = "gf2-hero", skip_rules: set[str] | None = None) -> dict[str, Any]:
    cfg = PROFILES[profile]
    skip = skip_rules or set()
    findings: list[Finding] = []
    metrics: dict[str, Any] = {
        "partCount": len(asset.parts),
        "materialCount": len(asset.materials) or len({p.material_name for p in asset.parts if p.material_name}),
        "textureCount": len(asset.textures),
    }

    def add(rule: str, severity: str, target: str, metric: str, threshold: str, message: str, fix: str) -> None:
        if rule not in skip:
            findings.append(Finding(rule, severity, target, metric, threshold, message, fix))

    is_unity = asset.source_kind in ("unity_live", "unity_offline")
    has_geometry = any(len(p.positions) > 0 and len(p.indices) > 0 for p in asset.parts)

    # Active character geometry (excluding inactive parts, weapons, emotions)
    char_parts = [p for p in asset.parts if p.active and p.role not in ("weapon", "emotion") and len(p.positions) > 0]
    all_geom_parts = [p for p in asset.parts if len(p.positions) > 0 and len(p.indices) > 0]
    active_geom_parts = [p for p in all_geom_parts if p.active]

    total_tris = sum(len(p.indices) for p in all_geom_parts)
    active_char_tris = sum(len(p.indices) for p in char_parts)
    total_verts = sum(len(p.positions) for p in all_geom_parts)
    metrics["totalVertices"] = total_verts
    metrics["totalTriangles"] = total_tris
    metrics["activeCharacterTriangles"] = active_char_tris

    if has_geometry:
        # 1. Scale & Coordinate Checks
        if cfg["check_proportions"] and char_parts:
            all_pos = np.vstack([p.positions for p in char_parts])
            finite_mask = np.isfinite(all_pos).all(axis=1)
            if np.any(finite_mask):
                fp = all_pos[finite_mask]
                bmin = fp.min(axis=0)
                bmax = fp.max(axis=0)
                height = float(bmax[1] - bmin[1])
                width = float(bmax[0] - bmin[0])
                center_x = float(0.5 * (bmin[0] + bmax[0]))
                min_y = float(bmin[1])
                metrics["boundsMeters"] = {
                    "min": [round(float(x), 4) for x in bmin],
                    "max": [round(float(x), 4) for x in bmax],
                    "height": round(height, 4),
                    "width": round(width, 4),
                }
                if height < 0.20 or height > 10.0:
                    add(
                        "scale-meters-height",
                        "error",
                        asset.name,
                        f"height={height:.4f}m",
                        "1.35m..1.90m (meters)",
                        f"Character bounding height {height:.4f}m indicates broken unit scale (cm/mm/100x).",
                        "Apply Scale in DCC and re-export in 1 unit = 1 meter scale so character height is ~1.50m–1.75m.",
                    )
                elif height < 1.35 or height > 1.90:
                    add(
                        "scale-meters-height",
                        "warning",
                        asset.name,
                        f"height={height:.3f}m",
                        "1.35m..1.90m",
                        f"Character height {height:.3f}m is outside standard anime hero range (1.35m–1.90m).",
                        "Confirm whether Q-style/tall proportion is intentional; standard GF2 hero height is ~1.55m–1.70m.",
                    )
                if abs(min_y) > 0.15:
                    add(
                        "scale-meters-height",
                        "warning",
                        asset.name,
                        f"minY={min_y:+.3f}m",
                        "|minY| <= 0.15m",
                        f"Character feet lowest Y={min_y:+.3f}m is not grounded at origin Y=0.",
                        "Shift root geometry/rig so heel/sole rests on Y=0 in rest pose.",
                    )
                if abs(center_x) > 0.12:
                    add(
                        "symmetry-centering",
                        "warning",
                        asset.name,
                        f"centerX={center_x:+.3f}m",
                        "|centerX| <= 0.12m",
                        f"Character horizontal center X={center_x:+.3f}m is noticeably off-axis.",
                        "Center the rest-pose character around X=0 for clean symmetry and Face SDF / mirroring workflows.",
                    )

        # 2. Transform scale anomalies
        for p in all_geom_parts:
            abs_s = [abs(x) for x in p.lossy_scale]
            smax, smin = max(abs_s), min(abs_s)
            if smax > 10.0 or smin < 0.05:
                add(
                    "transform-scale-clean",
                    "error",
                    p.name,
                    f"scale=({p.lossy_scale[0]:.3g},{p.lossy_scale[1]:.3g},{p.lossy_scale[2]:.3g})",
                    "0.95..1.05",
                    f"Renderer/Node '{p.name}' has extreme transform scale (classic Blender FileScale=0.01 / 100x export bug).",
                    "Apply Scale (Ctrl+A -> Scale) in Blender/DCC before export so node lossyScale is (1,1,1).",
                )
            elif smax > 1.05 or smin < 0.95:
                add(
                    "transform-scale-clean",
                    "warning",
                    p.name,
                    f"scale=({p.lossy_scale[0]:.3g},{p.lossy_scale[1]:.3g},{p.lossy_scale[2]:.3g})",
                    "0.95..1.05",
                    f"Renderer/Node '{p.name}' has non-unit transform scale.",
                    "Freeze/apply scale to (1,1,1) in DCC to prevent physics, outline, and LOD distortion.",
                )

        # 3. Triangle Budget
        eval_tris = active_char_tris if profile != "part" else total_tris
        if eval_tris > cfg["hard_max_tris"]:
            add(
                "triangle-budget",
                "error",
                asset.name,
                f"tris={eval_tris:,}",
                f"<= {cfg['hard_max_tris']:,}",
                f"Triangle count {eval_tris:,} exceeds hard real-time ceiling ({cfg['hard_max_tris']:,}).",
                "Retopologize high-poly sculpt/AI mesh to hero budget (40k–115k tris) and bake micro-detail to Normal/RMO.",
            )
        elif eval_tris > cfg["hero_max_tris"]:
            add(
                "triangle-budget",
                "warning",
                asset.name,
                f"tris={eval_tris:,}",
                f"{cfg['hero_min_tris']:,}..{cfg['hero_max_tris']:,}",
                f"Active character triangles {eval_tris:,} exceed recommended {profile} ceiling ({cfg['hero_max_tris']:,}).",
                "Decimate hidden backfaces/over-subdivided accessories while preserving face & silhouette edge loops.",
            )
        elif eval_tris < cfg["hero_min_tris"] and eval_tris > 0:
            add(
                "triangle-budget",
                "warning",
                asset.name,
                f"tris={eval_tris:,}",
                f">= {cfg['hero_min_tris']:,}",
                f"Active character triangles {eval_tris:,} are below {profile} detail target ({cfg['hero_min_tris']:,}).",
                "Add sculpted silhouette volume (hair strips, 3D buttons/buckles/cords, folded cloth hems) rather than flat planes.",
            )

        # 4. Mesh Integrity (NaN/Inf, degenerate triangles, non-manifold edges)
        for p in all_geom_parts:
            if not p.readable:
                add(
                    "mesh-integrity",
                    "warning",
                    p.name,
                    "readable=False",
                    "readable=True",
                    f"Mesh '{p.name}' has Read/Write disabled; deep geometry audit skipped.",
                    "Enable Read/Write on the mesh/FBX importer before baking UV7 or running full audits.",
                )
                continue
            bad_pos = not np.isfinite(p.positions).all()
            bad_nor = p.normals is not None and not np.isfinite(p.normals).all()
            bad_uv0 = p.uv0 is not None and not np.isfinite(p.uv0).all()
            if bad_pos or bad_nor or bad_uv0:
                add(
                    "mesh-integrity",
                    "error",
                    p.name,
                    f"nan_inf(pos={bad_pos},nor={bad_nor},uv0={bad_uv0})",
                    "0 NaN/Inf",
                    f"Mesh '{p.name}' contains NaN or Inf vertex attributes.",
                    "Clean invalid vertices/normals/UVs in DCC and re-export.",
                )
                continue

            v0 = p.positions[p.indices[:, 0]]
            v1 = p.positions[p.indices[:, 1]]
            v2 = p.positions[p.indices[:, 2]]
            areas2 = np.linalg.norm(np.cross(v1 - v0, v2 - v0), axis=1)
            deg_pct = float((areas2 < 1e-12).mean() * 100.0)
            if p.active and p.role != "emotion":
                if deg_pct > 10.0:
                    add(
                        "mesh-integrity",
                        "error",
                        p.name,
                        f"degenerate={deg_pct:.2f}%",
                        "<= 2.0%",
                        f"Mesh '{p.name}' has {deg_pct:.2f}% zero-area degenerate triangles.",
                        "Run Degenerate Dissolve / Merge by Distance in Blender and delete zero-area slivers.",
                    )
                elif deg_pct > 2.0:
                    add(
                        "mesh-integrity",
                        "warning",
                        p.name,
                        f"degenerate={deg_pct:.2f}%",
                        "<= 2.0%",
                        f"Mesh '{p.name}' has {deg_pct:.2f}% degenerate triangles.",
                        "Dissolve degenerate faces in DCC to avoid zero-length tangent/normal artifacts.",
                    )

            # Skip heavy edge check on >400k single sculpts (already errored by triangle-budget)
            if len(p.indices) <= 250_000 and p.role not in ("fur",):
                nm, tot_e, nm_pct = _non_manifold_edge_ratio(p.positions, p.indices)
                if nm_pct > 3.0 and nm > 20:
                    add(
                        "mesh-integrity",
                        "warning",
                        p.name,
                        f"non_manifold={nm}/{tot_e} ({nm_pct:.2f}%)",
                        "<= 3.0%",
                        f"Mesh '{p.name}' has {nm} non-manifold edges ({nm_pct:.2f}%).",
                        "Remove interior T-junction faces and duplicate overlapping shells in DCC.",
                    )

        # 5. Edge-Length Density Allocation (Focal budget vs uniform AI blob)
        role_edges: dict[str, list[np.ndarray]] = {}
        all_edges_list: list[np.ndarray] = []
        for p in char_parts:
            if not p.readable or len(p.indices) == 0:
                continue
            el = _triangle_edge_lengths_mm(p.positions, p.indices)
            if len(el) > 0:
                role_edges.setdefault(p.role, []).append(el)
                all_edges_list.append(el)
        if all_edges_list:
            all_e = np.concatenate(all_edges_list)
            micro_pct = float((all_e < 0.5).mean() * 100.0)
            metrics["medianEdgeMmByRole"] = {
                r: round(float(np.median(np.concatenate(arrs))), 2) for r, arrs in sorted(role_edges.items())
            }
            metrics["microEdgeLt05MmPct"] = round(micro_pct, 2)
            if micro_pct > 15.0:
                add(
                    "density-allocation",
                    "warning",
                    asset.name,
                    f"edges<0.5mm={micro_pct:.1f}%",
                    "<= 15%",
                    f"{micro_pct:.1f}% of character edges are sub-0.5mm micro-triangles (hurts GPU 2x2 quad occupancy & outline stability).",
                    "Retopologize dense AI sculpt areas; keep micro-detail in 2048px Normal/RMO maps and reserve ~3mm edges for hero buttons/cords/face.",
                )
            if "face" in role_edges:
                face_med = float(np.median(np.concatenate(role_edges["face"])))
                if face_med > 8.5:
                    add(
                        "density-allocation",
                        "warning",
                        "face",
                        f"face_med_edge={face_med:.2f}mm",
                        "<= 8.5mm (GF2 ~4.0mm)",
                        f"Face median edge length ({face_med:.2f}mm) is too coarse for clean anime contours and blendshapes.",
                        "Refine facial topology around eye sockets, nose bridge, lips, and jawline (~3.5–5.5mm edge density).",
                    )
                if "cloth" in role_edges:
                    cloth_med = float(np.median(np.concatenate(role_edges["cloth"])))
                    if face_med > cloth_med * 1.35 and face_med > 6.0:
                        add(
                            "density-allocation",
                            "warning",
                            "face vs cloth",
                            f"face={face_med:.2f}mm > cloth={cloth_med:.2f}mm",
                            "face <= cloth * 1.35",
                            "Topology density is inverted: clothing is significantly denser than the face.",
                            "Reallocate polygon budget from flat clothing surfaces to the face, hair tips, and silhouette folds.",
                        )

        # 6. Modular Role Partitioning (Route A 5-Role Contract)
        present_roles = {p.role for p in active_geom_parts}
        metrics["presentRoles"] = sorted(present_roles)
        if cfg["require_5_roles"]:
            if len(active_geom_parts) <= 1:
                add(
                    "role-partitioning",
                    "error",
                    asset.name,
                    f"parts={len(active_geom_parts)}",
                    ">= 5 functional roles",
                    "Character is a single unpartitioned mesh/submesh; VividRP Route A BangShadow, EyeOverlay Stencil, Face SDF, and Angel Ring cannot activate.",
                    "Split character into dedicated submeshes/objects: Bang, Hair, Eye (Iris/Sclera/BrowLash), Face, Body, and Cloth/Lit sub-parts.",
                )
            else:
                missing_roles: list[str] = []
                if "bang" not in present_roles:
                    missing_roles.append("Bang")
                if "hair" not in present_roles:
                    missing_roles.append("Hair")
                if not (present_roles & {"eye_iris", "eye_sclera"}):
                    missing_roles.append("Eye")
                if "face" not in present_roles:
                    missing_roles.append("Face")
                if "cloth" not in present_roles:
                    missing_roles.append("Cloth/Lit")
                if missing_roles:
                    sev = "error" if (is_unity or len(present_roles) <= 2) else "warning"
                    add(
                        "role-partitioning",
                        sev,
                        asset.name,
                        f"present={sorted(present_roles)}",
                        "Bang, Hair, Eye, Face, Cloth",
                        f"Missing Route A functional role(s): {', '.join(missing_roles)}.",
                        "Separate and name/assign shaders for all 5 Route A roles (ToonBang, ToonHair, ToonEye, ToonSkin[Face/Body], ToonLit).",
                    )

        # 7. Eye Multi-Layer Stack & Bang-to-Eye Geometric Gap
        if cfg["check_eye_stack"] and ("face" in present_roles or "eye_iris" in present_roles):
            eye_layers = {p.role for p in asset.parts if p.role in ("eye_sclera", "eye_iris", "eye_overlay", "lash_brow")}
            metrics["eyeLayers"] = sorted(eye_layers)
            if "eye_iris" in eye_layers and len(eye_layers) < 3:
                add(
                    "eye-layer-stack",
                    "warning",
                    "Eyes",
                    f"layers={sorted(eye_layers)}",
                    ">= 3 layers (eye_sclera, eye_iris, lash_brow; +optional eye_overlay)",
                    f"Eye stack only has {len(eye_layers)} layer(s); GF2-grade eyes separate Sclera, Iris, Lashes/Brows, and optional Additive/Multiply overlays.",
                    "Split Sclera, Iris, Lashes/Brows (and optional EyeHighlight/EyeShadow overlays) with 1–6mm forward Z offsets.",
                )
            bang_parts = [p for p in active_geom_parts if p.role == "bang" and p.readable]
            iris_parts = [p for p in active_geom_parts if p.role == "eye_iris" and p.readable]
            if bang_parts and iris_parts:
                iris_pos = np.vstack([p.positions for p in iris_parts])
                bang_pos = np.vstack([p.positions for p in bang_parts])
                # Infer forward axis from face nose tip vs eye center (handles +Z or -Z facing cleanly)
                face_parts = [p for p in active_geom_parts if p.role == "face" and p.readable]
                fwd_sign = 1.0
                if asset.head_local_forward is not None and abs(asset.head_local_forward[2]) > 0.5:
                    fwd_sign = 1.0 if asset.head_local_forward[2] > 0 else -1.0
                elif face_parts:
                    fp = np.vstack([p.positions for p in face_parts])
                    # Nose tip is the most extreme Z point near X=0
                    mid_x = np.abs(fp[:, 0] - np.median(iris_pos[:, 0])) < 0.02
                    if np.any(mid_x):
                        z_med = float(np.median(fp[:, 2]))
                        z_max_d = float(fp[mid_x, 2].max() - z_med)
                        z_min_d = float(z_med - fp[mid_x, 2].min())
                        fwd_sign = 1.0 if z_max_d >= z_min_d else -1.0
                # Filter bang vertices within the eye X/Y band
                eye_xmin, eye_xmax = float(iris_pos[:, 0].min()) - 0.02, float(iris_pos[:, 0].max()) + 0.02
                eye_ymin, eye_ymax = float(iris_pos[:, 1].min()) - 0.03, float(iris_pos[:, 1].max()) + 0.04
                in_band = (
                    (bang_pos[:, 0] >= eye_xmin)
                    & (bang_pos[:, 0] <= eye_xmax)
                    & (bang_pos[:, 1] >= eye_ymin)
                    & (bang_pos[:, 1] <= eye_ymax)
                )
                if np.any(in_band):
                    eye_z = float(np.median(iris_pos[:, 2]) * fwd_sign)
                    bang_front_z = float(np.percentile(bang_pos[in_band, 2] * fwd_sign, 90))
                    gap = bang_front_z - eye_z
                    metrics["bangToEyeGapMeters"] = round(gap, 4)
                    if gap < 0.005:
                        add(
                            "eye-layer-stack",
                            "warning",
                            "Bang -> Eye",
                            f"gap={gap*1000:.1f}mm",
                            "15mm..140mm (ToonEyeOverlay max 200mm)",
                            f"Bangs appear to intersect or sit behind the eye plane (gap={gap*1000:.1f}mm).",
                            "Pull front bangs forward 20mm–80mm in front of the eye iris plane to prevent clipping and stabilize BangShadow.",
                        )
                    elif gap > 0.16:
                        add(
                            "eye-layer-stack",
                            "warning",
                            "Bang -> Eye",
                            f"gap={gap*1000:.1f}mm",
                            "15mm..140mm (ToonEyeOverlay max 200mm)",
                            f"Bang-to-eye gap ({gap*1000:.1f}mm) approaches VividRP eyeOverlayMaxDepthGapMeters (200mm).",
                            "Keep bangs within 20mm–120mm of the eye plane so Hair-Over-Eye transparency does not clip out.",
                        )

        # 8. Cull & Alpha Sub-Part Isolation
        cloth_parts = [p for p in active_geom_parts if p.role == "cloth"]
        if len(cloth_parts) == 1 and len(cloth_parts[0].indices) > 25_000 and cloth_parts[0].cull_mode == "off":
            add(
                "cull-alpha-isolation",
                "warning",
                cloth_parts[0].name,
                f"1 cloth part ({len(cloth_parts[0].indices):,} tris, Cull=Off)",
                "split NoCull thin flaps from Back-culled solid cloth/leather",
                "Entire outfit is merged into one double-sided (Cull=Off) drawcall.",
                "Split thin double-sided flaps (skirt flaps, sleeves, inner cape, lace) from Back-culled solid shells (bodice, boots, buttons, leather) to match GF2 shading & overdraw discipline.",
            )
        for p in active_geom_parts:
            if p.role in ("face", "body") and p.cull_mode == "off":
                add(
                    "cull-alpha-isolation",
                    "warning",
                    p.name,
                    "Cull=Off on closed skin mesh",
                    "Cull=Back",
                    f"Closed skin mesh '{p.name}' disables backface culling (Cull=Off).",
                    "Set _Cull = Back (2) on closed Face/Body meshes for clean depth & outline behavior.",
                )

        # 9. UV0 Quality & xatlas Soup Detection
        for p in active_geom_parts:
            if not p.readable:
                continue
            if p.uv0 is None or len(p.uv0) != len(p.positions):
                add(
                    "uv0-quality-and-xatlas",
                    "error",
                    p.name,
                    "uv0=missing",
                    "valid UV0 required",
                    f"Mesh '{p.name}' has no valid UV0 channel.",
                    "Author clean UV0 coordinates in DCC before export.",
                )
                continue
            if p.role in ("face", "body", "bang", "hair") and len(p.indices) >= 100:
                uniq_pos = _quantized_unique_pos_count(p.positions)
                seam_ratio = (len(p.positions) - uniq_pos) / max(uniq_pos, 1)
                n_islands, tiny_islands = _count_connected_islands(len(p.positions), p.indices)
                if p.role == "face" and (seam_ratio > 0.70 or tiny_islands > 25):
                    add(
                        "uv0-quality-and-xatlas",
                        "warning",
                        p.name,
                        f"seam_dup={seam_ratio:.2f}, islands={n_islands}(tiny={tiny_islands})",
                        "seam_dup <= 0.70, tiny_islands <= 25",
                        f"Face mesh '{p.name}' exhibits fragmented xatlas-style UV soup.",
                        "Re-unwrap Face with a continuous front-facing pelted UV island (minimal seams hidden behind hairline/ears).",
                    )
                elif p.role in ("bang", "hair") and p.uv1 is None and (seam_ratio > 1.35 or tiny_islands > 80):
                    add(
                        "uv0-quality-and-xatlas",
                        "warning",
                        p.name,
                        f"seam_dup={seam_ratio:.2f}, tiny_islands={tiny_islands}, uv1=None",
                        "straightened strand strips (or UV1)",
                        f"Hair mesh '{p.name}' has fragmented UVs without a straightened UV1 Angel-Ring layout.",
                        "Straighten hair cards root-to-tip along V (V=1 root -> V=0 tip) in UV0 or dedicated UV1 so Kajiya-Kay Angel Ring stays continuous.",
                    )

        # 10. UV1 Special Channels (Face SDF & Hair Angel Ring)
        for p in active_geom_parts:
            if not p.readable:
                continue
            if p.role == "face":
                if p.uv1 is None:
                    sev = "error" if (is_unity and p.face_sdf_use_uv1) else "warning"
                    add(
                        "uv1-special-channels",
                        sev,
                        p.name,
                        "uv1=missing",
                        "frontal UV1 in [0..1] for Face SDF",
                        f"Face mesh '{p.name}' lacks UV1 frontal projection channel for Face SDF.",
                        "Project symmetric frontal orthographic UV1 onto Face mesh (or disable _FaceSDFUseUV1 if UV0 is already frontal).",
                    )
                else:
                    u_min, u_max = float(p.uv1[:, 0].min()), float(p.uv1[:, 0].max())
                    v_min, v_max = float(p.uv1[:, 1].min()), float(p.uv1[:, 1].max())
                    if u_min < -0.05 or u_max > 1.05 or v_min < -0.05 or v_max > 1.05:
                        add(
                            "uv1-special-channels",
                            "warning",
                            p.name,
                            f"uv1=[{u_min:.2f}..{u_max:.2f}, {v_min:.2f}..{v_max:.2f}]",
                            "[0..1] x [0..1]",
                            f"Face UV1 extends outside [0,1]; clamped Face SDF sampling may streak at borders.",
                            "Fit Face UV1 cleanly inside [0.02, 0.98] without wrapping.",
                        )
            elif p.role in ("bang", "hair") and profile == "gf2-hero" and p.uv1 is None:
                add(
                    "uv1-special-channels",
                    "info",
                    p.name,
                    "uv1=missing",
                    "UV1 recommended for decoupled Hair Spec / Angel Ring",
                    f"Hair mesh '{p.name}' has no UV1; Angel Ring specular will share UV0.",
                    "Optionally add straightened horizontal-aligned UV1 for GF2-style _HairSpecMap Angel Ring control.",
                )

        # 11. UV4 Hard Reservation on Skinned Meshes
        for p in all_geom_parts:
            if p.is_skinned and p.has_uv4:
                add(
                    "uv4-motion-vector-reserved",
                    "error",
                    p.name,
                    "skinned + UV4 present",
                    "UV4 empty on SkinnedMesh",
                    f"Skinned mesh '{p.name}' writes custom data to UV4 (TEXCOORD4), which is strictly reserved for VividRP Skinned MotionVectors.",
                    "Remove/clear UV4 in DCC or move custom data to UV2/UV3/UV5.",
                )

        # 12. UV7 Tangent-Space Smooth Normals
        missing_uv7: list[str] = []
        for p in active_geom_parts:
            if not p.readable:
                continue
            if p.uv7 is None or len(p.uv7) != len(p.positions):
                missing_uv7.append(p.name)
                if is_unity and p.outline_enabled:
                    add(
                        "uv7-smooth-normals",
                        "error",
                        p.name,
                        "uv7=missing (outline enabled)",
                        "unit-length UV7 smooth normals",
                        f"'{p.name}' has VividToonOutline enabled but lacks UV7 smooth outline normals (causes cracked seams).",
                        "Run VividRP/Toon/Smooth Normal Baker (ToonSmoothNormalBaker.BakeToUv7) on this mesh.",
                    )
            else:
                lens = np.linalg.norm(p.uv7, axis=1)
                bad_pct = float((np.abs(lens - 1.0) > 0.15).mean() * 100.0)
                if bad_pct > 2.0:
                    add(
                        "uv7-smooth-normals",
                        "error",
                        p.name,
                        f"non_unit_uv7={bad_pct:.1f}%",
                        "<= 2% non-unit",
                        f"'{p.name}' has {bad_pct:.1f}% non-unit or zero UV7 smooth normal vectors.",
                        "Re-bake UV7 tangent-space smooth normals with normalized unit vectors.",
                    )
        if missing_uv7 and not (is_unity and any(p.outline_enabled for p in active_geom_parts if p.name in missing_uv7)):
            add(
                "uv7-smooth-normals",
                "warning",
                f"{len(missing_uv7)}/{len(active_geom_parts)} mesh(es)",
                f"missing={len(missing_uv7)}",
                "all meshes carry UV7",
                f"{len(missing_uv7)} mesh(es) lack UV7 tangent-space smooth outline normals (e.g. {', '.join(missing_uv7[:4])}).",
                "Bake position-welded smooth normals into tangent-space UV7 via Blender script or Unity ToonSmoothNormalBaker.",
            )

        # 13. Role-Specific Normal Regime (PBR faithful on Body/Cloth vs Stylized Face/Hair)
        for p in active_geom_parts:
            if not p.readable or p.normals is None or len(p.normals) != len(p.positions):
                continue
            med_dot, neg_pct = _normal_geom_dot_stats(p.positions, p.normals, p.indices)
            if p.role in ("body", "cloth", "weapon") and neg_pct > 5.0 and len(p.indices) >= 100:
                add(
                    "normal-regime-by-role",
                    "warning",
                    p.name,
                    f"N·G med={med_dot:.2f}, inverted={neg_pct:.1f}%",
                    "inverted <= 5.0% on PBR body/cloth/weapon",
                    f"PBR mesh '{p.name}' has {neg_pct:.1f}% faces whose vertex normals oppose geometric winding (breaks PBR lighting/normal maps).",
                    "Recalculate outward normals in DCC; reserve spherical/custom normal transfer for Face (and single-sided Hair).",
                )
            elif is_unity and p.role in ("bang", "hair") and p.cull_mode == "off" and neg_pct > 10.0:
                add(
                    "normal-regime-by-role",
                    "warning",
                    p.name,
                    f"Cull=Off + inverted_N={neg_pct:.1f}%",
                    "inverted <= 10.0% when Cull=Off in VividRP ToonHair",
                    f"Double-sided hair '{p.name}' has {neg_pct:.1f}% inverted spherical normals; VividToonHairCore multiplies normalWS * faceSign and will shade backfaces inconsistently.",
                    "Keep outward-consistent lighting normals on double-sided VividRP hair and store smoothed outline vectors in UV7 instead.",
                )

        # 14 & 15. Vertex Color Outline Width & VividRP Channel Contract
        missing_vc = 0
        for p in active_geom_parts:
            if not p.readable:
                continue
            if p.colors is None or len(p.colors) != len(p.positions):
                missing_vc += 1
                continue
            c = p.colors
            r_min, r_max, r_span = float(c[:, 0].min()), float(c[:, 0].max()), float(c[:, 0].max() - c[:, 0].min())
            g_min, g_max = float(c[:, 1].min()), float(c[:, 1].max())
            b_mean = float(c[:, 2].mean())
            a_min, a_max = float(c[:, 3].min()), float(c[:, 3].max())

            if p.role == "face":
                if r_span < 0.05:
                    add(
                        "vertex-color-outline-width",
                        "warning",
                        p.name,
                        f"COLOR.r=[{r_min:.2f}..{r_max:.2f}] (flat)",
                        "varied [0..1], min <= 0.2",
                        f"Face '{p.name}' has uniform COLOR.r outline width; nose/lips/inner-eye edges will draw harsh outlines.",
                        "Paint COLOR.r=0 on nose/lips/eyelids and taper to 0.5–1.0 on jawline/cheek silhouettes (GF2 uses ~30 levels).",
                    )
                if is_unity and g_max < 0.05:
                    add(
                        "vertex-color-vivid-channels",
                        "warning",
                        p.name,
                        f"COLOR.g=[{g_min:.2f}..{g_max:.2f}]",
                        "COLOR.g > 0 (Z-offset pushback)",
                        f"Face '{p.name}' has zero COLOR.g; outline depth pushback is disabled.",
                        "Set COLOR.g in [0.4..1.0] (higher on inner facial features, lower on jawline) to prevent outline self-intersection.",
                    )
            elif p.role in ("bang", "hair"):
                if r_span < 0.05:
                    add(
                        "vertex-color-outline-width",
                        "warning",
                        p.name,
                        f"COLOR.r=[{r_min:.2f}..{r_max:.2f}] (flat)",
                        "tapered tips (min <= 0.4)",
                        f"Hair '{p.name}' has flat COLOR.r outline width; sharp hair tips will bloat into dark blobs.",
                        "Taper hair tip & root COLOR.r toward 0.0–0.25 while keeping mid-strand silhouette at 0.6–1.0.",
                    )
            elif p.role in ("eye_iris", "eye_sclera", "lash_brow", "nails"):
                if p.outline_enabled and r_max > 0.05:
                    add(
                        "vertex-color-outline-width",
                        "warning",
                        p.name,
                        f"outline=ON, COLOR.r_max={r_max:.2f}",
                        "outline OFF or COLOR.r == 0",
                        f"Detail part '{p.name}' ({p.role}) draws inverted-hull outlines.",
                        "Disable VividToonOutline pass or paint COLOR.r = 0 on eyes, brows, lashes, and nails.",
                    )
            if b_mean < 0.15 and p.role != "fur":
                add(
                    "vertex-color-vivid-channels",
                    "warning",
                    p.name,
                    f"COLOR.b_mean={b_mean:.2f}",
                    "COLOR.b_mean >= 0.15 (AO)",
                    f"'{p.name}' has severely crushed COLOR.b (AO mean={b_mean:.2f}), which darkens VividRP toon shading.",
                    "Keep neutral COLOR.b = 1.0 and only darken deep crevices/roots down to 0.3–0.6.",
                )
        if missing_vc > 0:
            add(
                "vertex-color-outline-width",
                "warning",
                f"{missing_vc}/{len(active_geom_parts)} mesh(es)",
                f"missing_vertex_color={missing_vc}",
                "COLOR.rgba authored",
                f"{missing_vc} active mesh(es) lack Vertex Colors (R=OutlineWidth, G=ZOffset, B=AO, A=HairTip).",
                "Author per-vertex COLOR.rgba masks in DCC or Unity ToonOutlineWidthBaker so face/hair outlines taper cleanly.",
            )

        # 16. Skinning Max-4 Weights & Rig / Controller
        skinned_count = 0
        for p in all_geom_parts:
            if not p.is_skinned:
                continue
            skinned_count += 1
            if p.bone_weights is not None and len(p.bone_weights) > 0:
                bw = p.bone_weights
                inf_counts = (bw > 1e-4).sum(axis=1)
                max_inf = int(inf_counts.max())
                if max_inf > 4:
                    add(
                        "skinning-max4-weights",
                        "error",
                        p.name,
                        f"max_influences={max_inf}",
                        "<= 4 bones/vertex",
                        f"Skinned mesh '{p.name}' exceeds GPU 4-bone influence limit (max={max_inf}).",
                        "Limit Total bone weights to 4 per vertex and Normalize All in Blender before export.",
                    )
                wsum = bw.sum(axis=1)
                bad_w_pct = float((np.abs(wsum - 1.0) > 0.02).mean() * 100.0)
                if bad_w_pct > 1.0:
                    add(
                        "skinning-max4-weights",
                        "error",
                        p.name,
                        f"unnormalized_weights={bad_w_pct:.1f}%",
                        "<= 1.0% with |sum-1| > 0.02",
                        f"Skinned mesh '{p.name}' has {bad_w_pct:.1f}% vertices with unnormalized skin weights.",
                        "Run Normalize All Weights in DCC and re-export.",
                    )
        metrics["skinnedPartCount"] = skinned_count
        if asset.source_kind == "unity_live" and profile != "part":
            if not asset.has_controller:
                add(
                    "skinning-max4-weights",
                    "error",
                    asset.name,
                    "VividToonCharacterController=missing",
                    "attached with HeadBone",
                    "Character root is missing VividToonCharacterController (Face SDF head basis & dynamic outline scale will fall back to identity).",
                    "Attach VividToonCharacterController to character root and assign m_HeadBone + head local axes.",
                )
            elif not asset.has_valid_head_bone:
                add(
                    "skinning-max4-weights",
                    "error",
                    asset.name,
                    "m_HeadBone=null",
                    "valid HeadBone Transform",
                    "VividToonCharacterController has no assigned m_HeadBone.",
                    "Assign the character Head bone (or HeadAnchor transform for static LookDev) to m_HeadBone.",
                )
            if skinned_count == 0:
                add(
                    "skinning-max4-weights",
                    "warning",
                    asset.name,
                    "SkinnedMeshRenderer=0",
                    ">= 1 for animated characters",
                    "Character uses static MeshRenderers only (acceptable for LookDev, cannot validate animation or Skinned MotionVectors).",
                    "Bind to humanoid/GF2 skeleton with SkinnedMeshRenderer + Skinned Motion Vectors for gameplay production.",
                )

    # 17. Unity Route A Shader & SurfaceInk Contract (works in BOTH unity_live & unity_offline!)
    if is_unity:
        mat_list: list[Any] = active_geom_parts if asset.source_kind == "unity_live" else asset.materials
        valid_toon_shaders = {
            "VividRP/Material/Toon/ToonBang",
            "VividRP/Material/Toon/ToonHair",
            "VividRP/Material/Toon/ToonEye",
            "VividRP/Material/Toon/ToonSkin",
            "VividRP/Material/Toon/ToonLit",
            "VividRP/Material/Toon/ToonFur",
        }
        non_toon: list[str] = []
        for item in mat_list:
            sh = item.shader_name
            if sh and sh not in valid_toon_shaders:
                non_toon.append(f"{item.name}({sh})")
            if item.role == "face" and sh == "VividRP/Material/Toon/ToonSkin" and not item.face_sdf_assigned:
                add(
                    "unity-shader-route-a",
                    "warning",
                    item.name,
                    "_FaceSDFMap=null",
                    "4-channel Face SDF assigned",
                    f"Face material '{item.name}' uses ToonSkin without _FaceSDFMap assigned.",
                    "Assign a 4-channel Linear Face SDF texture (or bake one with VividRP/Toon/Face SDF Baker).",
                )
            if isinstance(item, PartMesh):
                if item.surface_ink_enabled and item.uv5_dim != 4:
                    add(
                        "unity-shader-route-a",
                        "error",
                        item.name,
                        f"SurfaceInk=ON, uv5_dim={item.uv5_dim}",
                        "uv5_dim == 4",
                        f"'{item.name}' enables Surface Ink without 4-component UV5 stroke data.",
                        "Bake UV5 strip data with VividRP Toon Surface Ink Baker or disable _SurfaceInk.",
                    )
                if item.surface_ink_enabled and item.curve_fit_enabled and item.uv6_dim < 3:
                    add(
                        "unity-shader-route-a",
                        "error",
                        item.name,
                        f"CurvedStrips=ON, uv6_dim={item.uv6_dim}",
                        "uv6_dim >= 3",
                        f"'{item.name}' enables Curved Strips without 3-component UV6 curve data.",
                        "Re-bake with Fit Curves enabled or disable _InkCurveFit.",
                    )
        if non_toon:
            add(
                "unity-shader-route-a",
                "warning",
                asset.name,
                f"non_toon={len(non_toon)}",
                "all character materials use VividRP/Material/Toon/*",
                f"{len(non_toon)} material(s) do not use VividRP Route A Toon shaders: {', '.join(non_toon[:4])}.",
                "Convert materials to VividRP/Material/Toon/{ToonBang,ToonHair,ToonEye,ToonSkin,ToonLit,ToonFur}.",
            )

    # 18–21. Texture Resolution, ColorSpace/Importer, Albedo De-lighting & RMO Sanity
    seen_tex_keys: set[tuple[str, str]] = set()
    for tx in asset.textures:
        tkey = (tx.name, tx.slot)
        if tkey in seen_tex_keys:
            continue
        seen_tex_keys.add(tkey)

        # 18. Texture Resolution Tier
        if tx.width > 0 and tx.height > 0:
            is_pot = (tx.width & (tx.width - 1) == 0) and (tx.height & (tx.height - 1) == 0)
            if not is_pot:
                add(
                    "texture-resolution-tier",
                    "warning",
                    tx.name,
                    f"{tx.width}x{tx.height}",
                    "power-of-two",
                    f"Texture '{tx.name}' has non-power-of-two dimensions ({tx.width}x{tx.height}).",
                    "Resize to power-of-two (e.g., 2048/1024/512/256) for clean BC7 compression and mip chain.",
                )
            max_dim = max(tx.width, tx.height)
            if max_dim > 4096:
                add(
                    "texture-resolution-tier",
                    "error",
                    tx.name,
                    f"{tx.width}x{tx.height}",
                    "<= 4096 (recommended <= 2048)",
                    f"Texture '{tx.name}' exceeds 4096px hard character texture limit.",
                    "Downscale to 2048x2048 (hero cloth/hair) or 1024x1024 (face/body/weapon).",
                )
            elif max_dim > 2048:
                add(
                    "texture-resolution-tier",
                    "warning",
                    tx.name,
                    f"{tx.width}x{tx.height}",
                    "<= 2048",
                    f"Texture '{tx.name}' ({tx.width}x{tx.height}) exceeds GF2 hero tier (2048px).",
                    "Cap hero cloth/hair at 2048x2048 and rely on dedicated 256px/512px tileable maps for cords/lace.",
                )
            elif tx.slot == "base" and tx.material_role in ("face", "body") and max_dim < 512:
                add(
                    "texture-resolution-tier",
                    "warning",
                    tx.name,
                    f"{tx.width}x{tx.height}",
                    ">= 512 (recommended 1024)",
                    f"Hero {tx.material_role} Albedo '{tx.name}' is under-resolved ({tx.width}x{tx.height}).",
                    "Author Face/Body Albedo at 1024x1024 for crisp makeup, lash line, and anatomical detail.",
                )

        # 19. Unity Importer ColorSpace / NormalMap / Clamp / Uncompressed
        # Note: per ToonCharacterAssetSpec.md, LDR PNG _RampAtlas is sRGB while HDR .exr ramps & RMO/SDF/Mask maps are Linear.
        linear_slots = {"rmo", "gltf_orm", "face_sdf", "face_sdf_omni", "skin_mask", "hair_mask", "lightmap"}
        is_hdr_ramp = tx.slot == "ramp" and tx.path.lower().endswith((".exr", ".hdr"))
        if (tx.slot in linear_slots or is_hdr_ramp) and tx.srgb is True:
            add(
                "texture-colorspace-and-importer",
                "error",
                tx.name,
                f"slot={tx.slot}, sRGB=True",
                "sRGB=False (Linear)",
                f"Linear data texture '{tx.name}' ({tx.slot}) is imported with sRGB=True.",
                "Uncheck 'sRGB (Color Texture)' in TextureImporter and reimport.",
            )
        if tx.slot == "normal" and tx.importer_type is not None and tx.importer_type != "NormalMap":
            add(
                "texture-colorspace-and-importer",
                "error",
                tx.name,
                f"textureType={tx.importer_type}",
                "NormalMap",
                f"Normal map '{tx.name}' is not imported as TextureImporterType.NormalMap.",
                "Set Texture Type = Normal Map in Unity TextureImporter and reimport.",
            )
        if tx.slot in ("face_sdf", "face_sdf_omni", "ramp"):
            issues: list[str] = []
            if tx.wrap_mode is not None and tx.wrap_mode != "Clamp":
                issues.append(f"wrap={tx.wrap_mode}(want Clamp)")
            if tx.mipmap_enabled is True:
                issues.append("mipmaps=ON(want OFF)")
            if tx.compression is not None and tx.compression != "Uncompressed":
                issues.append(f"comp={tx.compression}(want Uncompressed)")
            if issues:
                add(
                    "texture-colorspace-and-importer",
                    "warning",
                    tx.name,
                    ", ".join(issues),
                    "Clamp, NoMip, Uncompressed",
                    f"Precision lookup texture '{tx.name}' ({tx.slot}) has suboptimal importer flags: {', '.join(issues)}.",
                    "Set WrapMode=Clamp, MipMaps=Off, Compression=None to preserve crisp cel/SDF thresholds.",
                )

        # 20. Albedo De-lighting Sanity (catches AI baked pitch-black shadows on Face/Body skin!)
        if tx.slot == "base" and tx.material_role in ("face", "body") and tx.sample_rgba is not None:
            rgba = tx.sample_rgba
            vis = rgba[:, :, 3] > 0.5
            rgb = rgba[:, :, :3][vis]
            if len(rgb) > 64:
                luma = 0.2126 * rgb[:, 0] + 0.7152 * rgb[:, 1] + 0.0722 * rgb[:, 2]
                # Exclude unpadded exact-black UV background gutters; inspect active painted texels
                non_bg = luma[luma >= 0.008]
                if len(non_bg) > 64:
                    med_luma = float(np.median(non_bg))
                    deep_shadow_pct = float((non_bg < 0.08).mean() * 100.0)
                    # Real anime face atlases carry dark lashes/mouth interior (~10-25% dark), while bright skin keeps median >= 0.45
                    if med_luma < 0.35 or deep_shadow_pct > 40.0:
                        add(
                            "albedo-delighting-check",
                            "warning",
                            tx.name,
                            f"median_luma={med_luma:.2f}, dark(<8%)={deep_shadow_pct:.1f}%",
                            "median_luma >= 0.35, dark <= 40%",
                            f"Skin Albedo '{tx.name}' looks heavily darkened or has baked lighting shadows.",
                            "De-light the Albedo to flat neutral illumination and move crevice darkening into RMO.B (AO) and shader ShadowTint/Ramp.",
                        )

        # 21. RMO / glTF-ORM Channel Sanity (catches dummy constant RMO & metallic skin!)
        if tx.slot in ("rmo", "gltf_orm") and tx.sample_rgba is not None:
            rgb = tx.sample_rgba[:, :, :3]
            stds = rgb.reshape(-1, 3).std(axis=0)
            if tx.material_role in ("cloth", "body", "weapon") and float(stds.max()) < 0.005:
                add(
                    "rmo-channel-sanity",
                    "warning",
                    tx.name,
                    f"std(R,G,B)=({stds[0]:.4f},{stds[1]:.4f},{stds[2]:.4f})",
                    "max(std) >= 0.005",
                    f"PBR mask texture '{tx.name}' ({tx.slot}) is completely flat/constant (likely dummy placeholder).",
                    "Author real Roughness / Metallic / AO variation per material semantics (cloth vs leather vs metal).",
                )
            if tx.material_role in ("face", "body"):
                # VividRP/GF2 RMO stores Metallic in G (ch 1); glTF 2.0 metallicRoughnessTexture stores Metallic in B (ch 2)
                metal_ch = 2 if tx.slot == "gltf_orm" else 1
                metal_pct = float((rgb[:, :, metal_ch] > 0.25).mean() * 100.0)
                if metal_pct > 5.0:
                    ch_name = "B (glTF Metallic)" if metal_ch == 2 else "G (RMO Metallic)"
                    add(
                        "rmo-channel-sanity",
                        "warning",
                        tx.name,
                        f"skin_metallic[{ch_name}>0.25]={metal_pct:.1f}%",
                        "<= 5.0% on skin",
                        f"Skin PBR mask '{tx.name}' has {metal_pct:.1f}% high-metallic pixels in {ch_name}.",
                        "Zero out the Metallic channel on bare skin areas (unless wearing metallic body paint/piercings).",
                    )

    errors = sum(1 for f in findings if f.severity == "error")
    warnings = sum(1 for f in findings if f.severity == "warning")
    infos = sum(1 for f in findings if f.severity == "info")
    status = "FAIL" if errors > 0 else ("WARN" if warnings > 0 else "PASS")
    score = max(0, 100 - errors * 20 - warnings * 4)

    return {
        "schemaVersion": SCHEMA_VERSION,
        "status": status,
        "score": score,
        "profile": profile,
        "asset": {
            "name": asset.name,
            "sourceKind": asset.source_kind,
            "sourcePath": asset.source_path,
        },
        "summary": {
            "errors": errors,
            "warnings": warnings,
            "infos": infos,
            **metrics,
        },
        "findings": [asdict(f) for f in findings],
    }


# ---------------------------------------------------------------------------
# CLI Entrypoint
# ---------------------------------------------------------------------------


def format_human_report(rep: dict[str, Any]) -> str:
    lines: list[str] = []
    s = rep["summary"]
    lines.append(
        f"=== VividRP / GF2 Toon Character Audit: {rep['asset']['name']} "
        f"[{rep['status']} | score={rep['score']}/100 | profile={rep['profile']}] ==="
    )
    lines.append(
        f"Source: {rep['asset']['sourceKind']} ({rep['asset']['sourcePath']})"
    )
    lines.append(
        f"Stats : parts={s['partCount']}, mats={s['materialCount']}, tex={s['textureCount']}, "
        f"verts={s.get('totalVertices', 0):,}, totalTris={s.get('totalTriangles', 0):,}, "
        f"activeCharTris={s.get('activeCharacterTriangles', 0):,}"
    )
    if "boundsMeters" in s:
        bm = s["boundsMeters"]
        lines.append(f"Bounds: height={bm['height']:.3f}m, width={bm['width']:.3f}m, minY={bm['min'][1]:+.3f}m")
    if "presentRoles" in s:
        lines.append(f"Roles : {', '.join(s['presentRoles'])}")
    if "medianEdgeMmByRole" in s:
        ed = ", ".join(f"{k}={v}mm" for k, v in s["medianEdgeMmByRole"].items())
        lines.append(f"Edges : {ed} (micro<0.5mm={s.get('microEdgeLt05MmPct', 0)}%)")
    lines.append(f"Result: {s['errors']} ERROR, {s['warnings']} WARNING, {s['infos']} INFO")

    for f in rep["findings"]:
        tag = f["severity"].upper()
        lines.append(f"  [{tag:7s}] ({f['rule']}) {f['target']} | {f['metric']} (want: {f['threshold']})")
        lines.append(f"            {f['message']}")
        lines.append(f"            Fix: {f['fix']}")
    return "\n".join(lines)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "target",
        nargs="?",
        type=Path,
        help="Path to .glb, .gltf, .obj, modular part directory, or Unity character asset folder.",
    )
    parser.add_argument(
        "--unity-project",
        type=Path,
        help="Run live Unity Editor deep audit against this project path (requires --prefab or --scene-object).",
    )
    parser.add_argument("--prefab", type=str, help="Unity Prefab asset path (e.g. Assets/lookdev/.../Char.prefab).")
    parser.add_argument("--scene-object", type=str, help="Active scene GameObject name for live Unity audit.")
    parser.add_argument(
        "--profile",
        choices=sorted(PROFILES.keys()),
        default="gf2-hero",
        help="Validation profile thresholds (default: gf2-hero).",
    )
    parser.add_argument(
        "--skip-rule",
        action="append",
        default=[],
        help="Rule ID to skip (may be passed multiple times).",
    )
    parser.add_argument("--json", action="store_true", help="Emit JSON report to stdout.")
    parser.add_argument("--report", type=Path, help="Also write JSON report to this file path.")
    parser.add_argument(
        "--fail-on-warn",
        action="store_true",
        help="Exit with code 1 on warnings as well as errors (strict CI gate).",
    )
    args = parser.parse_args(argv)

    try:
        if args.unity_project is not None:
            asset = load_unity_live(args.unity_project.resolve(), args.prefab, args.scene_object)
        elif args.target is not None:
            tp = args.target.resolve()
            if not tp.exists():
                print(f"[ERROR] Path does not exist: {tp}", file=sys.stderr)
                return 2
            if tp.is_dir():
                asset = load_directory(tp)
            elif tp.suffix.lower() in (".glb", ".gltf"):
                asset = load_glb_or_gltf(tp)
            elif tp.suffix.lower() == ".obj":
                asset = load_obj(tp)
            else:
                print(
                    f"[ERROR] Unsupported file format '{tp.suffix}'. Use .glb, .gltf, .obj, a directory, or --unity-project.",
                    file=sys.stderr,
                )
                return 2
        else:
            parser.print_help()
            return 2
    except Exception as ex:
        print(f"[ERROR] Failed to load target asset: {ex}", file=sys.stderr)
        return 2

    report = validate_character(asset, profile=args.profile, skip_rules=set(args.skip_rule))

    if args.report is not None:
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    if args.json:
        print(json.dumps(report, indent=2, ensure_ascii=False))
    else:
        print(format_human_report(report))

    if report["summary"]["errors"] > 0:
        return 1
    if args.fail_on_warn and report["summary"]["warnings"] > 0:
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
