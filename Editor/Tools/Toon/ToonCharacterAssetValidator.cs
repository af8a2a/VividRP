using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.ToonCharacter;

namespace VividRP.Editor.Toon
{
    public enum ToonAssetAuditSeverity
    {
        Pass,
        Warning,
        Error,
    }

    public readonly struct ToonAssetAuditFinding
    {
        public readonly ToonAssetAuditSeverity Severity;
        public readonly string Category;
        public readonly string Message;

        public ToonAssetAuditFinding(ToonAssetAuditSeverity severity, string category, string message)
        {
            Severity = severity;
            Category = category;
            Message = message;
        }
    }

    public sealed class ToonAssetAuditReport
    {
        public string RootName;
        public int RendererCount;
        public int SkinnedRendererCount;
        public int TotalVertices;
        public int TotalTriangles;
        public int SubMeshCount;
        public bool HasToonBang;
        public bool HasToonHair;
        public bool HasToonEye;
        public bool HasToonSkinFace;
        public bool HasToonSkinBody;
        public bool HasToonLit;
        public bool HasController;
        public bool HasValidHeadBone;
        public readonly List<ToonAssetAuditFinding> Findings = new();

        public int ErrorCount { get; private set; }
        public int WarningCount { get; private set; }
        public int PassCount { get; private set; }

        public void Add(ToonAssetAuditSeverity severity, string category, string message)
        {
            Findings.Add(new ToonAssetAuditFinding(severity, category, message));
            if (severity == ToonAssetAuditSeverity.Error) ErrorCount++;
            else if (severity == ToonAssetAuditSeverity.Warning) WarningCount++;
            else PassCount++;
        }

        public string FormatSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"=== VividRP Toon Character Asset Audit: {RootName} ===");
            sb.AppendLine($"Renderers={RendererCount} (Skinned={SkinnedRendererCount}), SubMeshes={SubMeshCount}, Verts={TotalVertices:N0}, Tris={TotalTriangles:N0}");
            sb.AppendLine($"Roles: Bang={HasToonBang}, Hair={HasToonHair}, Eye={HasToonEye}, SkinFace={HasToonSkinFace}, SkinBody={HasToonSkinBody}, Lit={HasToonLit}");
            sb.AppendLine($"Rig/Controller: Controller={HasController}, HeadBone={HasValidHeadBone}");
            sb.AppendLine($"Result: {PassCount} PASS, {WarningCount} WARN, {ErrorCount} ERROR");
            for (int i = 0; i < Findings.Count; i++)
            {
                var f = Findings[i];
                sb.AppendLine($"  [{f.Severity.ToString().ToUpperInvariant()}] ({f.Category}) {f.Message}");
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Audits a character prefab, FBX root, or scene GameObject against the
    /// VividRP Route A Stylized Character Asset Specification.
    /// </summary>
    public static class ToonCharacterAssetValidator
    {
        private const int RecommendedHeroMaxTriangles = 100_000;
        private const int HardRealtimeMaxTriangles = 300_000;

        private static readonly string[] s_LinearTextureProps =
        {
            "_RMOMap",
            "_LightMap",
            "_FaceSDFMap",
            "_FaceSDFOmniMap",
            "_SkinMaskMap",
            "_HairMaskMap",
            "_ILMMap",
            "_MetallicGlossMap",
            "_RoughnessMap",
        };

        private static readonly string[] s_NormalTextureProps =
        {
            "_BumpMap",
        };

        [MenuItem("VividRP/Toon/Audit Selected Character Asset")]
        public static void AuditSelectedMenu()
        {
            var go = Selection.activeGameObject;
            if (go == null)
            {
                Debug.LogWarning("[VividRP ToonAssetValidator] Select a character GameObject or FBX/Prefab asset in Hierarchy or Project first.");
                return;
            }

            var report = Audit(go);
            string formatted = report.FormatSummary();
            if (report.ErrorCount > 0)
                Debug.LogError(formatted, go);
            else if (report.WarningCount > 0)
                Debug.LogWarning(formatted, go);
            else
                Debug.Log(formatted, go);
        }

        public static ToonAssetAuditReport Audit(GameObject root)
        {
            var report = new ToonAssetAuditReport
            {
                RootName = root != null ? root.name : "<null>",
            };

            if (root == null)
            {
                report.Add(ToonAssetAuditSeverity.Error, "Root", "Target GameObject is null.");
                return report;
            }

            var renderers = root.GetComponentsInChildren<Renderer>(true);
            report.RendererCount = renderers.Length;
            if (renderers.Length == 0)
            {
                report.Add(ToonAssetAuditSeverity.Error, "Mesh", "No Renderer components found under character root.");
                return report;
            }

            var uniqueMeshes = new HashSet<Mesh>();
            var uniqueMaterials = new HashSet<Material>();
            var checkedTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var uvTemp = new List<Vector4>();
            var uv7Temp = new List<Vector3>();

            int nonToonMatCount = 0;
            int missingUv7Meshes = 0;
            int missingVertexColorMeshes = 0;
            int uv4ConflictSkinnedMeshes = 0;
            int scaleAnomalyRenderers = 0;
            int unreadableMeshes = 0;

            for (int rIdx = 0; rIdx < renderers.Length; rIdx++)
            {
                var r = renderers[rIdx];
                bool isSkinned = r is SkinnedMeshRenderer;
                if (isSkinned)
                    report.SkinnedRendererCount++;

                Vector3 lossy = r.transform.lossyScale;
                float maxScale = Mathf.Max(Mathf.Abs(lossy.x), Mathf.Max(Mathf.Abs(lossy.y), Mathf.Abs(lossy.z)));
                float minScale = Mathf.Min(Mathf.Abs(lossy.x), Mathf.Min(Mathf.Abs(lossy.y), Mathf.Abs(lossy.z)));
                if (maxScale > 10.0f || minScale < 0.05f)
                    scaleAnomalyRenderers++;

                Mesh mesh = null;
                if (r is SkinnedMeshRenderer smr)
                    mesh = smr.sharedMesh;
                else if (r is MeshRenderer mr && mr.TryGetComponent<MeshFilter>(out var mf))
                    mesh = mf.sharedMesh;

                if (mesh != null)
                {
                    report.TotalVertices += mesh.vertexCount;
                    report.SubMeshCount += mesh.subMeshCount;
                    if (mesh.isReadable)
                    {
                        for (int s = 0; s < mesh.subMeshCount; s++)
                            report.TotalTriangles += (int)(mesh.GetIndexCount(s) / 3);
                    }
                    else
                    {
                        unreadableMeshes++;
                    }

                    if (uniqueMeshes.Add(mesh))
                    {
                        uv7Temp.Clear();
                        mesh.GetUVs(ToonSmoothNormalBaker.TargetUvChannel, uv7Temp);
                        if (uv7Temp.Count != mesh.vertexCount)
                            missingUv7Meshes++;

                        if (mesh.colors32 == null || mesh.colors32.Length != mesh.vertexCount)
                            missingVertexColorMeshes++;

                        if (isSkinned)
                        {
                            uvTemp.Clear();
                            mesh.GetUVs(ToonSmoothNormalBaker.ReservedMotionVectorUvChannel, uvTemp);
                            if (uvTemp.Count > 0)
                                uv4ConflictSkinnedMeshes++;
                        }
                    }
                }

                var mats = r.sharedMaterials;
                for (int mIdx = 0; mIdx < mats.Length; mIdx++)
                {
                    var mat = mats[mIdx];
                    if (mat == null || mat.shader == null)
                        continue;

                    uniqueMaterials.Add(mat);
                    bool usesInk = mat.HasProperty("_SurfaceInk") && mat.GetFloat("_SurfaceInk") > .5f;
                    if (usesInk &&
                        (!mesh || !mesh.HasVertexAttribute(VertexAttribute.TexCoord5)
                            || mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord5) != 4))
                    {
                        report.Add(ToonAssetAuditSeverity.Error, "SurfaceInk",
                            $"{r.name} uses {mat.name} with surface ink enabled but has no four-component UV5 strip data.");
                    }

                    if (usesInk && mat.HasProperty("_InkCurveFit") && mat.GetFloat("_InkCurveFit") > .5f &&
                        (!mesh || !mesh.HasVertexAttribute(VertexAttribute.TexCoord6)
                            || mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord6) < 3))
                    {
                        report.Add(ToonAssetAuditSeverity.Error, "SurfaceInk",
                            $"{r.name} uses {mat.name} with curved strips enabled but lacks UV6 curve data.");
                    }

                    string shaderName = mat.shader.name;
                    if (shaderName == "VividRP/Material/Toon/ToonBang")
                        report.HasToonBang = true;
                    else if (shaderName == "VividRP/Material/Toon/ToonHair")
                        report.HasToonHair = true;
                    else if (shaderName == "VividRP/Material/Toon/ToonEye")
                        report.HasToonEye = true;
                    else if (shaderName == "VividRP/Material/Toon/ToonSkin")
                    {
                        if (mat.IsKeywordEnabled("_TOONSKINMODE_BODY")
                            || mat.IsKeywordEnabled("_TOONSKINMODE_STOCKING")
                            || (mat.HasProperty("_ToonSkinMode") && mat.GetFloat("_ToonSkinMode") > 0.5f))
                            report.HasToonSkinBody = true;
                        else
                            report.HasToonSkinFace = true;
                    }
                    else if (shaderName == "VividRP/Material/Toon/ToonLit")
                        report.HasToonLit = true;
                    else
                        nonToonMatCount++;

                    AuditMaterialTextures(mat, checkedTextures, report);
                }
            }

            // 1. Triangle budget
            if (unreadableMeshes > 0)
                report.Add(ToonAssetAuditSeverity.Warning, "Mesh", $"{unreadableMeshes} mesh(es) have Read/Write disabled; triangle audit and UV7 smooth-normal baking require Read/Write enabled.");

            if (report.TotalTriangles > HardRealtimeMaxTriangles)
                report.Add(ToonAssetAuditSeverity.Error, "Budget", $"Total triangle count {report.TotalTriangles:N0} exceeds hard real-time character ceiling ({HardRealtimeMaxTriangles:N0}); retopology required (hero target: 40k–80k tris).");
            else if (report.TotalTriangles > RecommendedHeroMaxTriangles)
                report.Add(ToonAssetAuditSeverity.Warning, "Budget", $"Total triangle count {report.TotalTriangles:N0} exceeds recommended hero target ({RecommendedHeroMaxTriangles:N0}).");
            else if (report.TotalTriangles > 0)
                report.Add(ToonAssetAuditSeverity.Pass, "Budget", $"Total triangle count {report.TotalTriangles:N0} is within real-time character budget.");

            // 2. Transform scale (Blender 100x / FileScale=0.01 check)
            if (scaleAnomalyRenderers > 0)
                report.Add(ToonAssetAuditSeverity.Warning, "Scale", $"{scaleAnomalyRenderers} renderer(s) have abnormal lossyScale (>10x or <0.05x, e.g. Blender FileScale=0.01 / localScale=100). Export in clean 1 unit = 1m scale with applied transforms.");
            else
                report.Add(ToonAssetAuditSeverity.Pass, "Scale", "Renderer transform scales are within clean meter-scale bounds.");

            // 3. 5-Role Material Partitioning
            if (report.SubMeshCount <= 1 && report.RendererCount <= 1)
            {
                report.Add(ToonAssetAuditSeverity.Error, "Partitioning", "Character is a single unpartitioned mesh/submesh. Must split into 5 material roles (ToonBang, ToonHair, ToonEye, ToonSkin, ToonLit) to activate BangShadow, Hair-Over-Eye Stencil Bit 6, Face SDF, and Angel Ring.");
            }
            else
            {
                var missingRoles = new List<string>();
                if (!report.HasToonBang) missingRoles.Add("ToonBang");
                if (!report.HasToonHair) missingRoles.Add("ToonHair");
                if (!report.HasToonEye) missingRoles.Add("ToonEye");
                if (!report.HasToonSkinFace) missingRoles.Add("ToonSkin(Face)");
                if (!report.HasToonLit) missingRoles.Add("ToonLit");

                if (missingRoles.Count > 0)
                    report.Add(ToonAssetAuditSeverity.Warning, "Partitioning", $"Missing Route A material role(s): {string.Join(", ", missingRoles)}.");
                else
                    report.Add(ToonAssetAuditSeverity.Pass, "Partitioning", "All 5 Route A character material roles (ToonBang, ToonHair, ToonEye, ToonSkin, ToonLit) are assigned.");
            }

            if (nonToonMatCount > 0)
                report.Add(ToonAssetAuditSeverity.Warning, "Shaders", $"{nonToonMatCount} material slot(s) use non-Toon shaders; stylized lighting/outline/stencil consistency may break.");

            // 4. UV7 Smooth Normals & UV4 Reservation & Vertex Colors
            if (missingUv7Meshes > 0)
                report.Add(ToonAssetAuditSeverity.Warning, "UV7", $"{missingUv7Meshes}/{uniqueMeshes.Count} mesh(es) lack UV7 tangent-space smooth normals. Run ToonSmoothNormalBaker to prevent outline seam cracks.");
            else
                report.Add(ToonAssetAuditSeverity.Pass, "UV7", $"All {uniqueMeshes.Count} unique mesh(es) carry UV7 tangent-space smooth normals.");

            if (uv4ConflictSkinnedMeshes > 0)
                report.Add(ToonAssetAuditSeverity.Error, "UV4", $"{uv4ConflictSkinnedMeshes} SkinnedMeshRenderer mesh(es) contain authored UV4 data; UV4 (TEXCOORD4) is strictly reserved for VividRP SkinnedMesh MotionVectors.");

            if (missingVertexColorMeshes > 0)
                report.Add(ToonAssetAuditSeverity.Warning, "VertexColor", $"{missingVertexColorMeshes}/{uniqueMeshes.Count} mesh(es) lack Vertex Colors (R=OutlineWidth, G=OutlineZOffset, B=AO, A=HairTip); fine details (lips/nose/hair tips) cannot taper outlines per-vertex.");
            else
                report.Add(ToonAssetAuditSeverity.Pass, "VertexColor", $"All {uniqueMeshes.Count} unique mesh(es) provide Vertex Color masks.");

            // 5. Rig & VividToonCharacterController
            var controller = root.GetComponentInChildren<VividToonCharacterController>(true);
            report.HasController = controller != null;
            if (controller != null)
            {
                var so = new SerializedObject(controller);
                var headProp = so.FindProperty("m_HeadBone");
                report.HasValidHeadBone = headProp != null && headProp.objectReferenceValue != null;
            }

            if (!report.HasController)
                report.Add(ToonAssetAuditSeverity.Error, "Controller", "Missing VividToonCharacterController; per-character Head basis (Face SDF), dynamic outline/rim scale, and hit-flash will fall back to identity defaults.");
            else if (!report.HasValidHeadBone)
                report.Add(ToonAssetAuditSeverity.Error, "Controller", "VividToonCharacterController is present but HeadBone is unassigned.");
            else
                report.Add(ToonAssetAuditSeverity.Pass, "Controller", "VividToonCharacterController is attached with a valid HeadBone reference.");

            if (report.SkinnedRendererCount == 0)
                report.Add(ToonAssetAuditSeverity.Warning, "Rig", "No SkinnedMeshRenderer found (static mesh only); skeletal animation and skinned MotionVectors cannot be validated.");

            return report;
        }

        private static void AuditMaterialTextures(Material mat, HashSet<string> checkedPaths, ToonAssetAuditReport report)
        {
            for (int i = 0; i < s_LinearTextureProps.Length; i++)
            {
                string prop = s_LinearTextureProps[i];
                if (!mat.HasProperty(prop))
                    continue;
                var tex = mat.GetTexture(prop);
                if (tex == null)
                    continue;

                string path = AssetDatabase.GetAssetPath(tex);
                if (string.IsNullOrEmpty(path) || !checkedPaths.Add(path))
                    continue;

                if (AssetImporter.GetAtPath(path) is TextureImporter ti)
                {
                    if (ti.sRGBTexture)
                        report.Add(ToonAssetAuditSeverity.Error, "Textures", $"Data texture '{tex.name}' ({prop}) has sRGB=True; must be imported as Linear (sRGB=False).");

                    if (prop == "_FaceSDFMap" || prop == "_FaceSDFOmniMap")
                    {
                        if (ti.wrapMode != TextureWrapMode.Clamp)
                            report.Add(ToonAssetAuditSeverity.Warning, "Textures", $"Face SDF texture '{tex.name}' ({prop}) should use WrapMode.Clamp to prevent edge wrap artifacts.");
                        if (prop == "_FaceSDFOmniMap")
                        {
                            if (ti.textureCompression != TextureImporterCompression.Uncompressed)
                                report.Add(ToonAssetAuditSeverity.Warning, "Textures", $"Face SDF Omni texture '{tex.name}' ({prop}) should use Uncompressed RGBA8 to preserve crisp cel thresholds and octahedral bent normals.");
                            if (ti.mipmapEnabled)
                                report.Add(ToonAssetAuditSeverity.Warning, "Textures", $"Face SDF Omni texture '{tex.name}' ({prop}) should disable MipMaps to avoid border bleed.");
                        }
                    }
                }
            }

            for (int i = 0; i < s_NormalTextureProps.Length; i++)
            {
                string prop = s_NormalTextureProps[i];
                if (!mat.HasProperty(prop))
                    continue;
                var tex = mat.GetTexture(prop);
                if (tex == null)
                    continue;

                string path = AssetDatabase.GetAssetPath(tex);
                if (string.IsNullOrEmpty(path) || !checkedPaths.Add(path))
                    continue;

                if (AssetImporter.GetAtPath(path) is TextureImporter ti && ti.textureType != TextureImporterType.NormalMap)
                    report.Add(ToonAssetAuditSeverity.Error, "Textures", $"Normal texture '{tex.name}' ({prop}) is not imported as TextureImporterType.NormalMap.");
            }
        }
    }
}
