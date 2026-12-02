using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.VirtualTexture;

namespace VividRP.Editor.GPUDriven
{
    internal enum MeshletRendererAuditSeverity
    {
        Info,
        Warning,
        Error,
    }

    internal enum MeshletRendererAuditIssueKind
    {
        MissingSourceMesh,
        MissingSourceMaterial,
        DefaultOrFallbackMaterial,
        EmbeddedModelMaterial,
        TransparentMaterial,
        UnsupportedShader,
        MissingMaterialProxy,
        ProxySourceMaterialMismatch,
        MissingStreamedVirtualTexture,
        SuspectedMissingAlphaClip,
    }

    internal readonly struct MeshletRendererAuditIssue
    {
        public MeshletRendererAuditIssue(
            MeshletRendererAuditIssueKind kind,
            MeshletRendererAuditSeverity severity,
            string objectPath,
            int subMeshIndex,
            string materialName,
            string assetPath,
            string message,
            UnityEngine.Object contextObject)
        {
            Kind = kind;
            Severity = severity;
            ObjectPath = objectPath ?? string.Empty;
            SubMeshIndex = subMeshIndex;
            MaterialName = materialName ?? string.Empty;
            AssetPath = assetPath ?? string.Empty;
            Message = message ?? string.Empty;
            ContextObject = contextObject;
        }

        public MeshletRendererAuditIssueKind Kind { get; }
        public MeshletRendererAuditSeverity Severity { get; }
        public string ObjectPath { get; }
        public int SubMeshIndex { get; }
        public string MaterialName { get; }
        public string AssetPath { get; }
        public string Message { get; }
        public UnityEngine.Object ContextObject { get; }
    }

    internal sealed class MeshletRendererAuditReport
    {
        private readonly List<MeshletRendererAuditIssue> m_Issues = new();
        private readonly Dictionary<MeshletRendererAuditIssueKind, int> m_CountsByKind = new();

        public int InspectedRendererCount { get; internal set; }
        public int InspectedSlotCount { get; internal set; }
        public IReadOnlyList<MeshletRendererAuditIssue> Issues => m_Issues;
        public int ErrorCount { get; private set; }
        public int WarningCount { get; private set; }

        public bool HasIssues => m_Issues.Count > 0;
        public bool HasErrorsOrWarnings => ErrorCount > 0 || WarningCount > 0;

        public void AddIssue(MeshletRendererAuditIssue issue)
        {
            m_Issues.Add(issue);
            m_CountsByKind.TryGetValue(issue.Kind, out int count);
            m_CountsByKind[issue.Kind] = count + 1;

            if (issue.Severity == MeshletRendererAuditSeverity.Error)
            {
                ErrorCount++;
            }
            else if (issue.Severity == MeshletRendererAuditSeverity.Warning)
            {
                WarningCount++;
            }
        }

        public int GetCount(MeshletRendererAuditIssueKind kind)
        {
            return m_CountsByKind.TryGetValue(kind, out int count) ? count : 0;
        }

        public string FormatGroupedSummary(string title, int maxSamplesPerCategory = 5)
        {
            var sb = new StringBuilder();
            sb.Append("[VividRP] ");
            sb.Append(title);
            sb.Append(": inspected ");
            sb.Append(InspectedRendererCount);
            sb.Append(" renderer(s), ");
            sb.Append(InspectedSlotCount);
            sb.Append(" material slot(s).");

            if (m_Issues.Count == 0)
            {
                sb.Append(" No issues found.");
                return sb.ToString();
            }

            sb.Append(" Found ");
            sb.Append(ErrorCount);
            sb.Append(" error(s), ");
            sb.Append(WarningCount);
            sb.Append(" warning(s) across ");
            sb.Append(m_Issues.Count);
            sb.Append(" finding(s):");

            MeshletRendererAuditIssueKind[] order =
            {
                MeshletRendererAuditIssueKind.MissingSourceMesh,
                MeshletRendererAuditIssueKind.MissingSourceMaterial,
                MeshletRendererAuditIssueKind.DefaultOrFallbackMaterial,
                MeshletRendererAuditIssueKind.EmbeddedModelMaterial,
                MeshletRendererAuditIssueKind.TransparentMaterial,
                MeshletRendererAuditIssueKind.MissingMaterialProxy,
                MeshletRendererAuditIssueKind.ProxySourceMaterialMismatch,
                MeshletRendererAuditIssueKind.MissingStreamedVirtualTexture,
                MeshletRendererAuditIssueKind.SuspectedMissingAlphaClip,
                MeshletRendererAuditIssueKind.UnsupportedShader,
            };

            int clampedMaxSamples = Mathf.Max(0, maxSamplesPerCategory);
            for (int kindIndex = 0; kindIndex < order.Length; kindIndex++)
            {
                MeshletRendererAuditIssueKind kind = order[kindIndex];
                int count = GetCount(kind);
                if (count <= 0)
                {
                    continue;
                }

                sb.AppendLine();
                sb.Append("- ");
                sb.Append(GetCategoryLabel(kind));
                sb.Append(": ");
                sb.Append(count);

                int shown = 0;
                for (int i = 0; i < m_Issues.Count && shown < clampedMaxSamples; i++)
                {
                    MeshletRendererAuditIssue issue = m_Issues[i];
                    if (issue.Kind != kind)
                    {
                        continue;
                    }

                    sb.AppendLine();
                    sb.Append("    • ");
                    sb.Append(issue.ObjectPath);
                    if (issue.SubMeshIndex >= 0)
                    {
                        sb.Append($" [submesh {issue.SubMeshIndex}]");
                    }

                    if (!string.IsNullOrEmpty(issue.MaterialName))
                    {
                        sb.Append($" '{issue.MaterialName}'");
                    }

                    if (!string.IsNullOrEmpty(issue.Message))
                    {
                        sb.Append(" — ");
                        sb.Append(issue.Message);
                    }

                    shown++;
                }

                if (count > shown)
                {
                    sb.AppendLine();
                    sb.Append($"    • ... and {count - shown} more.");
                }
            }

            return sb.ToString();
        }

        private static string GetCategoryLabel(MeshletRendererAuditIssueKind kind)
        {
            return kind switch
            {
                MeshletRendererAuditIssueKind.MissingSourceMesh => "Missing Source Mesh",
                MeshletRendererAuditIssueKind.MissingSourceMaterial => "Missing Source Material",
                MeshletRendererAuditIssueKind.DefaultOrFallbackMaterial => "Default / Fallback Material",
                MeshletRendererAuditIssueKind.EmbeddedModelMaterial => "Embedded Non-.mat Material (e.g. FBX sub-asset)",
                MeshletRendererAuditIssueKind.TransparentMaterial => "Transparent Material (Not Opaque GPUDriven)",
                MeshletRendererAuditIssueKind.UnsupportedShader => "Unsupported / Unregistered Shader",
                MeshletRendererAuditIssueKind.MissingMaterialProxy => "Missing GPUDriven Material Proxy",
                MeshletRendererAuditIssueKind.ProxySourceMaterialMismatch => "Proxy Source Material Mismatch",
                MeshletRendererAuditIssueKind.MissingStreamedVirtualTexture => "Missing / Invalid Streamed Virtual Texture",
                MeshletRendererAuditIssueKind.SuspectedMissingAlphaClip => "Suspected Missing AlphaClip (Foliage/DoubleSided)",
                _ => kind.ToString(),
            };
        }
    }

    internal readonly struct MeshletRendererConversionOptions
    {
        public static readonly MeshletRendererConversionOptions Default = new(
            skipDefaultOrFallbackMaterials: false,
            skipEmbeddedModelMaterials: false,
            skipTransparentMaterials: false);

        public static readonly MeshletRendererConversionOptions SafeOnly = new(
            skipDefaultOrFallbackMaterials: true,
            skipEmbeddedModelMaterials: true,
            skipTransparentMaterials: true);

        public MeshletRendererConversionOptions(
            bool skipDefaultOrFallbackMaterials,
            bool skipEmbeddedModelMaterials,
            bool skipTransparentMaterials)
        {
            SkipDefaultOrFallbackMaterials = skipDefaultOrFallbackMaterials;
            SkipEmbeddedModelMaterials = skipEmbeddedModelMaterials;
            SkipTransparentMaterials = skipTransparentMaterials;
        }

        public bool SkipDefaultOrFallbackMaterials { get; }
        public bool SkipEmbeddedModelMaterials { get; }
        public bool SkipTransparentMaterials { get; }
        public bool HasAnyMaterialFilter =>
            SkipDefaultOrFallbackMaterials || SkipEmbeddedModelMaterials || SkipTransparentMaterials;
    }

    internal readonly struct MeshletRendererModelResyncResult
    {
        public MeshletRendererModelResyncResult(
            int inspectedRendererCount,
            int updatedRendererCount,
            int updatedSlotCount,
            int reboundProxyCount,
            string[] warnings)
        {
            InspectedRendererCount = inspectedRendererCount;
            UpdatedRendererCount = updatedRendererCount;
            UpdatedSlotCount = updatedSlotCount;
            ReboundProxyCount = reboundProxyCount;
            Warnings = warnings ?? Array.Empty<string>();
        }

        public int InspectedRendererCount { get; }
        public int UpdatedRendererCount { get; }
        public int UpdatedSlotCount { get; }
        public int ReboundProxyCount { get; }
        public string[] Warnings { get; }
    }

    internal static class MeshletRendererConversionAuditUtility
    {
        private static readonly int s_SurfaceId = Shader.PropertyToID("_Surface");
        private static readonly int s_BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int s_MainTexId = Shader.PropertyToID("_MainTex");

        internal static bool IsDefaultOrFallbackMaterial(Material material)
        {
            if (material == null)
            {
                return false;
            }

            VividRenderPipelineAsset activeAsset = VividRenderPipelineAsset.GetActiveAsset();
            if (activeAsset != null && activeAsset.defaultMaterial == material)
            {
                return true;
            }

            string name = material.name;
            return string.Equals(name, "DefaultMaterial", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "Default-Material", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsEmbeddedModelMaterial(Material material, out string assetPath)
        {
            assetPath = material != null ? AssetDatabase.GetAssetPath(material) : string.Empty;
            if (material == null || string.IsNullOrEmpty(assetPath))
            {
                return false;
            }

            return !string.Equals(
                Path.GetExtension(assetPath),
                ".mat",
                StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsTransparentMaterial(Material material)
        {
            if (material == null)
            {
                return false;
            }

            if (material.renderQueue >= (int)RenderQueue.Transparent)
            {
                return true;
            }

            if (material.HasProperty(s_SurfaceId) && material.GetFloat(s_SurfaceId) > 0.5f)
            {
                return true;
            }

            string renderType = material.GetTag("RenderType", false, string.Empty);
            return string.Equals(renderType, "Transparent", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsSuspectedMissingAlphaClip(Material material)
        {
            if (material == null || GPUDrivenMaterialProxySyncUtility.IsAlphaClipEnabled(material))
            {
                return false;
            }

            string name = material.name ?? string.Empty;
            bool looksLikeFoliageOrDoubleSided =
                name.IndexOf(".DoubleSided", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Foliage", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Leaves", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!looksLikeFoliageOrDoubleSided)
            {
                return false;
            }

            int baseMapId = material.HasProperty(s_BaseMapId) ? s_BaseMapId : s_MainTexId;
            if (!material.HasProperty(baseMapId) || material.GetTexture(baseMapId) is not Texture2D baseMap)
            {
                return false;
            }

            return HasAlphaCapableFormat(baseMap.format);
        }

        internal static bool ShouldSkipMeshRendererConversion(
            MeshRenderer meshRenderer,
            MeshletRendererConversionOptions options,
            out string skipReason)
        {
            skipReason = string.Empty;
            if (meshRenderer == null || !options.HasAnyMaterialFilter)
            {
                return false;
            }

            Material[] materials = meshRenderer.sharedMaterials;
            if (materials == null || materials.Length == 0)
            {
                return false;
            }

            for (int subMeshIndex = 0; subMeshIndex < materials.Length; subMeshIndex++)
            {
                Material material = materials[subMeshIndex];
                if (material == null)
                {
                    continue;
                }

                if (options.SkipDefaultOrFallbackMaterials && IsDefaultOrFallbackMaterial(material))
                {
                    skipReason = $"submesh {subMeshIndex} uses fallback material '{material.name}'.";
                    return true;
                }

                if (options.SkipEmbeddedModelMaterials && IsEmbeddedModelMaterial(material, out string assetPath))
                {
                    skipReason =
                        $"submesh {subMeshIndex} uses embedded non-.mat material '{material.name}' inside '{Path.GetFileName(assetPath)}'.";
                    return true;
                }

                if (options.SkipTransparentMaterials && IsTransparentMaterial(material))
                {
                    skipReason = $"submesh {subMeshIndex} uses transparent material '{material.name}' (renderQueue={material.renderQueue}).";
                    return true;
                }
            }

            return false;
        }

        internal static MeshletRendererAuditReport AuditMeshRenderersForConversion(IReadOnlyList<GameObject> roots)
        {
            var report = new MeshletRendererAuditReport();
            if (roots == null || roots.Count == 0)
            {
                return report;
            }

            var seenRenderers = new HashSet<MeshRenderer>();
            for (int rootIndex = 0; rootIndex < roots.Count; rootIndex++)
            {
                GameObject root = roots[rootIndex];
                if (root == null)
                {
                    continue;
                }

                MeshRenderer[] meshRenderers = root.GetComponentsInChildren<MeshRenderer>(true);
                for (int i = 0; i < meshRenderers.Length; i++)
                {
                    MeshRenderer meshRenderer = meshRenderers[i];
                    if (meshRenderer == null || !seenRenderers.Add(meshRenderer))
                    {
                        continue;
                    }

                    AuditSingleMeshRenderer(meshRenderer, report);
                }
            }

            return report;
        }

        internal static MeshletRendererAuditReport AuditActiveScenes()
        {
            var renderers = new List<MeshletRenderer>();
            int sceneCount = SceneManager.sceneCount;
            for (int sceneIndex = 0; sceneIndex < sceneCount; sceneIndex++)
            {
                Scene scene = SceneManager.GetSceneAt(sceneIndex);
                if (!scene.isLoaded)
                {
                    continue;
                }

                GameObject[] rootObjects = scene.GetRootGameObjects();
                for (int rootIndex = 0; rootIndex < rootObjects.Length; rootIndex++)
                {
                    renderers.AddRange(rootObjects[rootIndex].GetComponentsInChildren<MeshletRenderer>(true));
                }
            }

            return AuditMeshletRenderers(renderers);
        }

        internal static MeshletRendererAuditReport AuditMeshletRenderers(IReadOnlyList<MeshletRenderer> renderers)
        {
            var report = new MeshletRendererAuditReport();
            if (renderers == null || renderers.Count == 0)
            {
                return report;
            }

            GPUDrivenMaterialProxyTextureMode activeTextureMode =
                GPUDrivenMaterialProxyEditorUtility.ResolveActiveTextureMode();
            var seenRenderers = new HashSet<MeshletRenderer>();

            for (int i = 0; i < renderers.Count; i++)
            {
                MeshletRenderer meshletRenderer = renderers[i];
                if (meshletRenderer == null || !seenRenderers.Add(meshletRenderer))
                {
                    continue;
                }

                AuditSingleMeshletRenderer(meshletRenderer, activeTextureMode, report);
            }

            return report;
        }

        internal static bool HasSlotHealthWarning(
            Material sourceMaterial,
            GPUDrivenMaterialProxy materialProxy,
            out string warningMessage)
        {
            warningMessage = string.Empty;

            if (sourceMaterial != null)
            {
                if (IsDefaultOrFallbackMaterial(sourceMaterial))
                {
                    string extra = IsEmbeddedModelMaterial(sourceMaterial, out string assetPath)
                        ? $" (embedded inside '{Path.GetFileName(assetPath)}')"
                        : string.Empty;
                    warningMessage =
                        $"Source material is fallback '{sourceMaterial.name}'{extra}. Extract or assign the real .mat asset and rebind its GPUDriven proxy.";
                    return true;
                }

                if (IsEmbeddedModelMaterial(sourceMaterial, out string embeddedPath))
                {
                    warningMessage =
                        $"Source material '{sourceMaterial.name}' is embedded inside '{Path.GetFileName(embeddedPath)}' rather than a standalone .mat asset.";
                    return true;
                }

                if (IsTransparentMaterial(sourceMaterial))
                {
                    warningMessage =
                        $"Source material '{sourceMaterial.name}' is transparent (renderQueue={sourceMaterial.renderQueue}) and not suited for opaque GPUDriven Meshlet rendering.";
                    return true;
                }

                if (IsSuspectedMissingAlphaClip(sourceMaterial))
                {
                    warningMessage =
                        $"Source material '{sourceMaterial.name}' looks like foliage/double-sided geometry with an alpha-capable BaseMap, but AlphaClip is disabled.";
                    return true;
                }
            }

            if (materialProxy != null
                && materialProxy.TextureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture
                && sourceMaterial != null)
            {
                GPUDrivenMaterialProxySourceTextures textures =
                    GPUDrivenMaterialProxySyncUtility.ExtractSourceTextures(sourceMaterial);
                if (textures.HasAnyTexture && !HasValidStreamedVirtualTexture(materialProxy.StreamedVirtualTexture))
                {
                    warningMessage =
                        $"Proxy '{materialProxy.name}' is in VirtualTexture mode and its source material has textures, but StreamedVirtualTexture is missing or invalid. Click 'Sync Proxy' to rebuild.";
                    return true;
                }
            }

            return false;
        }

        internal static MeshletRendererModelResyncResult ResyncSourceMaterialsFromModelAssets(
            IReadOnlyList<MeshletRenderer> renderers,
            bool rebindProxiesAndVirtualTextures = true,
            bool onlyReplaceProblematicSlots = true)
        {
            if (renderers == null || renderers.Count == 0)
            {
                return new MeshletRendererModelResyncResult(0, 0, 0, 0, null);
            }

            var warnings = new List<string>();
            var modelMaterialsByMesh = new Dictionary<Mesh, Material[]>();
            var modelMaterialsByPathAndName = new Dictionary<(string modelPath, string meshName), Material[]>();
            var scannedModelPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int inspectedRendererCount = 0;
            int updatedRendererCount = 0;
            int updatedSlotCount = 0;
            int reboundProxyCount = 0;

            for (int i = 0; i < renderers.Count; i++)
            {
                MeshletRenderer meshletRenderer = renderers[i];
                if (meshletRenderer == null)
                {
                    continue;
                }

                inspectedRendererCount++;
                Mesh sourceMesh = meshletRenderer.sourceMesh;
                if (sourceMesh == null)
                {
                    continue;
                }

                string meshPath = AssetDatabase.GetAssetPath(sourceMesh);
                if (string.IsNullOrEmpty(meshPath)
                    || AssetImporter.GetAtPath(meshPath) is not ModelImporter)
                {
                    continue;
                }

                EnsureModelMaterialMapIndexed(
                    meshPath,
                    scannedModelPaths,
                    modelMaterialsByMesh,
                    modelMaterialsByPathAndName);

                if (!modelMaterialsByMesh.TryGetValue(sourceMesh, out Material[] modelMaterials)
                    && !modelMaterialsByPathAndName.TryGetValue((meshPath, sourceMesh.name), out modelMaterials))
                {
                    continue;
                }

                if (modelMaterials == null || modelMaterials.Length == 0)
                {
                    continue;
                }

                int slotCount = meshletRenderer.subMeshCount;
                var updatedMaterials = new Material[slotCount];
                bool rendererChanged = false;
                for (int subMeshIndex = 0; subMeshIndex < slotCount; subMeshIndex++)
                {
                    Material currentMaterial = meshletRenderer.GetSourceMaterial(subMeshIndex);
                    updatedMaterials[subMeshIndex] = currentMaterial;

                    if (subMeshIndex >= modelMaterials.Length)
                    {
                        continue;
                    }

                    Material modelMaterial = modelMaterials[subMeshIndex];
                    if (modelMaterial == null || modelMaterial == currentMaterial)
                    {
                        continue;
                    }

                    if (onlyReplaceProblematicSlots && !ShouldReplaceSlotWithModelMaterial(currentMaterial, modelMaterial))
                    {
                        continue;
                    }

                    updatedMaterials[subMeshIndex] = modelMaterial;
                    rendererChanged = true;
                    updatedSlotCount++;
                }

                if (!rendererChanged)
                {
                    continue;
                }

                Undo.RecordObject(meshletRenderer, "Resync MeshletRenderer Materials From Source Model");
                meshletRenderer.SetSourceMaterials(updatedMaterials);
                EditorUtility.SetDirty(meshletRenderer);
                updatedRendererCount++;

                if (rebindProxiesAndVirtualTextures)
                {
                    GPUDrivenMaterialProxyBindingResult bindResult =
                        GPUDrivenMaterialProxyEditorUtility.CreateOrBindMaterialProxies(
                            meshletRenderer,
                            skipStreamedVirtualTextureRebuildIfUpToDate: true);
                    if (!bindResult.Success && !string.IsNullOrEmpty(bindResult.ErrorMessage))
                    {
                        warnings.Add($"{GetHierarchyPath(meshletRenderer.transform)}: {bindResult.ErrorMessage}");
                    }
                    else
                    {
                        reboundProxyCount++;
                    }

                    for (int w = 0; w < bindResult.Warnings.Length; w++)
                    {
                        warnings.Add($"{GetHierarchyPath(meshletRenderer.transform)}: {bindResult.Warnings[w]}");
                    }
                }
                else
                {
                    VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);
                }
            }

            if (updatedRendererCount > 0 && rebindProxiesAndVirtualTextures)
            {
                AssetDatabase.SaveAssets();
            }

            return new MeshletRendererModelResyncResult(
                inspectedRendererCount,
                updatedRendererCount,
                updatedSlotCount,
                reboundProxyCount,
                warnings.ToArray());
        }

        private static bool ShouldReplaceSlotWithModelMaterial(Material currentMaterial, Material modelMaterial)
        {
            bool modelIsDefault = IsDefaultOrFallbackMaterial(modelMaterial);
            bool modelIsEmbedded = IsEmbeddedModelMaterial(modelMaterial, out _);
            if (modelIsDefault && modelIsEmbedded)
            {
                return false;
            }

            if (currentMaterial == null)
            {
                return true;
            }

            bool currentIsDefault = IsDefaultOrFallbackMaterial(currentMaterial);
            bool currentIsEmbedded = IsEmbeddedModelMaterial(currentMaterial, out _);
            if (!currentIsDefault && !currentIsEmbedded)
            {
                return false;
            }

            // Replace when the model asset now provides a non-default or standalone .mat material.
            return !modelIsDefault || !modelIsEmbedded;
        }

        private static void EnsureModelMaterialMapIndexed(
            string modelPath,
            HashSet<string> scannedModelPaths,
            Dictionary<Mesh, Material[]> materialsByMesh,
            Dictionary<(string modelPath, string meshName), Material[]> materialsByPathAndName)
        {
            if (!scannedModelPaths.Add(modelPath))
            {
                return;
            }

            GameObject modelRoot = AssetDatabase.LoadMainAssetAtPath(modelPath) as GameObject;
            if (modelRoot == null)
            {
                return;
            }

            MeshRenderer[] modelRenderers = modelRoot.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < modelRenderers.Length; i++)
            {
                MeshRenderer modelRenderer = modelRenderers[i];
                if (modelRenderer == null || !modelRenderer.TryGetComponent(out MeshFilter meshFilter))
                {
                    continue;
                }

                Mesh mesh = meshFilter.sharedMesh;
                if (mesh == null)
                {
                    continue;
                }

                Material[] sharedMaterials = modelRenderer.sharedMaterials;
                if (!materialsByMesh.ContainsKey(mesh))
                {
                    materialsByMesh[mesh] = sharedMaterials;
                }

                (string modelPath, string name) key = (modelPath, mesh.name);
                if (!materialsByPathAndName.ContainsKey(key))
                {
                    materialsByPathAndName[key] = sharedMaterials;
                }
            }
        }

        private static void AuditSingleMeshRenderer(MeshRenderer meshRenderer, MeshletRendererAuditReport report)
        {
            report.InspectedRendererCount++;
            string path = GetHierarchyPath(meshRenderer.transform);

            if (!MeshletRenderer.TryExtractMesh(meshRenderer, out Mesh mesh) || mesh == null)
            {
                report.AddIssue(new MeshletRendererAuditIssue(
                    MeshletRendererAuditIssueKind.MissingSourceMesh,
                    MeshletRendererAuditSeverity.Error,
                    path,
                    -1,
                    string.Empty,
                    string.Empty,
                    "Missing MeshFilter or sharedMesh.",
                    meshRenderer));
                return;
            }

            Material[] materials = meshRenderer.sharedMaterials ?? Array.Empty<Material>();
            int slotCount = Mathf.Max(1, mesh.subMeshCount);
            for (int subMeshIndex = 0; subMeshIndex < slotCount; subMeshIndex++)
            {
                report.InspectedSlotCount++;
                Material material = subMeshIndex < materials.Length ? materials[subMeshIndex] : null;
                AuditMaterialSlot(path, subMeshIndex, material, meshRenderer, report);
            }
        }

        private static void AuditSingleMeshletRenderer(
            MeshletRenderer meshletRenderer,
            GPUDrivenMaterialProxyTextureMode activeTextureMode,
            MeshletRendererAuditReport report)
        {
            report.InspectedRendererCount++;
            string path = GetHierarchyPath(meshletRenderer.transform);

            if (meshletRenderer.sourceMesh == null)
            {
                report.AddIssue(new MeshletRendererAuditIssue(
                    MeshletRendererAuditIssueKind.MissingSourceMesh,
                    MeshletRendererAuditSeverity.Error,
                    path,
                    -1,
                    string.Empty,
                    string.Empty,
                    "Source Mesh is not captured.",
                    meshletRenderer));
                return;
            }

            int slotCount = meshletRenderer.subMeshCount;
            for (int subMeshIndex = 0; subMeshIndex < slotCount; subMeshIndex++)
            {
                report.InspectedSlotCount++;
                Material sourceMaterial = meshletRenderer.GetSourceMaterial(subMeshIndex);
                GPUDrivenMaterialProxy materialProxy = meshletRenderer.GetMaterialProxy(subMeshIndex);

                AuditMaterialSlot(path, subMeshIndex, sourceMaterial, meshletRenderer, report);

                if (meshletRenderer.takeOverSourceRenderer && materialProxy == null)
                {
                    report.AddIssue(new MeshletRendererAuditIssue(
                        MeshletRendererAuditIssueKind.MissingMaterialProxy,
                        MeshletRendererAuditSeverity.Error,
                        path,
                        subMeshIndex,
                        sourceMaterial != null ? sourceMaterial.name : string.Empty,
                        string.Empty,
                        "Takeover is enabled but GPUDrivenMaterialProxy is null.",
                        meshletRenderer));
                    continue;
                }

                if (materialProxy == null)
                {
                    continue;
                }

                if (sourceMaterial != null && materialProxy.SourceMaterial != sourceMaterial)
                {
                    report.AddIssue(new MeshletRendererAuditIssue(
                        MeshletRendererAuditIssueKind.ProxySourceMaterialMismatch,
                        MeshletRendererAuditSeverity.Warning,
                        path,
                        subMeshIndex,
                        sourceMaterial.name,
                        AssetDatabase.GetAssetPath(materialProxy),
                        $"Proxy '{materialProxy.name}' points to '{materialProxy.SourceMaterial?.name ?? "<null>"}' instead of slot material.",
                        meshletRenderer));
                }

                if (activeTextureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture
                    && materialProxy.TextureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture
                    && sourceMaterial != null)
                {
                    GPUDrivenMaterialProxySourceTextures textures =
                        GPUDrivenMaterialProxySyncUtility.ExtractSourceTextures(sourceMaterial);
                    if (textures.HasAnyTexture && !HasValidStreamedVirtualTexture(materialProxy.StreamedVirtualTexture))
                    {
                        report.AddIssue(new MeshletRendererAuditIssue(
                            MeshletRendererAuditIssueKind.MissingStreamedVirtualTexture,
                            MeshletRendererAuditSeverity.Error,
                            path,
                            subMeshIndex,
                            sourceMaterial.name,
                            AssetDatabase.GetAssetPath(materialProxy),
                            $"Source material has textures but proxy '{materialProxy.name}' has no valid StreamedVirtualTexture.",
                            meshletRenderer));
                    }
                }
            }
        }

        private static void AuditMaterialSlot(
            string objectPath,
            int subMeshIndex,
            Material material,
            UnityEngine.Object contextObject,
            MeshletRendererAuditReport report)
        {
            if (material == null)
            {
                report.AddIssue(new MeshletRendererAuditIssue(
                    MeshletRendererAuditIssueKind.MissingSourceMaterial,
                    MeshletRendererAuditSeverity.Error,
                    objectPath,
                    subMeshIndex,
                    string.Empty,
                    string.Empty,
                    "Material slot is null.",
                    contextObject));
                return;
            }

            string assetPath = AssetDatabase.GetAssetPath(material);
            bool isDefault = IsDefaultOrFallbackMaterial(material);
            bool isEmbedded = IsEmbeddedModelMaterial(material, out _);

            if (isDefault)
            {
                report.AddIssue(new MeshletRendererAuditIssue(
                    MeshletRendererAuditIssueKind.DefaultOrFallbackMaterial,
                    MeshletRendererAuditSeverity.Error,
                    objectPath,
                    subMeshIndex,
                    material.name,
                    assetPath,
                    isEmbedded
                        ? $"Fallback material embedded in '{Path.GetFileName(assetPath)}' (often caused by failed FBX material/texture import)."
                        : "Assigned default/fallback material.",
                    contextObject));
            }
            else if (isEmbedded)
            {
                report.AddIssue(new MeshletRendererAuditIssue(
                    MeshletRendererAuditIssueKind.EmbeddedModelMaterial,
                    MeshletRendererAuditSeverity.Warning,
                    objectPath,
                    subMeshIndex,
                    material.name,
                    assetPath,
                    $"Material is embedded in '{Path.GetFileName(assetPath)}'; consider Extract Materials before conversion.",
                    contextObject));
            }

            if (IsTransparentMaterial(material))
            {
                report.AddIssue(new MeshletRendererAuditIssue(
                    MeshletRendererAuditIssueKind.TransparentMaterial,
                    MeshletRendererAuditSeverity.Warning,
                    objectPath,
                    subMeshIndex,
                    material.name,
                    assetPath,
                    $"Transparent material (renderQueue={material.renderQueue}) is not intended for opaque GPUDriven Meshlet takeover.",
                    contextObject));
            }

            if (material.shader == null || !GPUDrivenMaterialProxySyncUtility.IsSupportedGPUDrivenShader(material.shader))
            {
                report.AddIssue(new MeshletRendererAuditIssue(
                    MeshletRendererAuditIssueKind.UnsupportedShader,
                    MeshletRendererAuditSeverity.Warning,
                    objectPath,
                    subMeshIndex,
                    material.name,
                    assetPath,
                    $"Shader '{material.shader?.name ?? "<null>"}' is neither StandardLit nor a registered VividSlab shader.",
                    contextObject));
            }

            if (IsSuspectedMissingAlphaClip(material))
            {
                report.AddIssue(new MeshletRendererAuditIssue(
                    MeshletRendererAuditIssueKind.SuspectedMissingAlphaClip,
                    MeshletRendererAuditSeverity.Warning,
                    objectPath,
                    subMeshIndex,
                    material.name,
                    assetPath,
                    "Material looks like foliage/double-sided geometry with an alpha-capable BaseMap, but _AlphaClip is disabled.",
                    contextObject));
            }
        }

        private static bool HasValidStreamedVirtualTexture(VividVirtualTextureAsset streamedAsset)
        {
            if (streamedAsset == null)
            {
                return false;
            }

            VividVirtualTextureBuiltData builtData = streamedAsset.BuiltData;
            return builtData != null
                && builtData.HasStreamData
                && !string.IsNullOrWhiteSpace(builtData.StreamDataPath)
                && File.Exists(builtData.StreamDataPath);
        }

        private static bool HasAlphaCapableFormat(TextureFormat format)
        {
            return format == TextureFormat.DXT5
                || format == TextureFormat.DXT5Crunched
                || format == TextureFormat.BC7
                || format == TextureFormat.RGBA32
                || format == TextureFormat.ARGB32
                || format == TextureFormat.RGBAHalf
                || format == TextureFormat.RGBAFloat
                || format == TextureFormat.BGRA32
                || format == TextureFormat.ETC2_RGBA8
                || format == TextureFormat.ASTC_4x4
                || format == TextureFormat.ASTC_6x6
                || format == TextureFormat.ASTC_8x8;
        }

        private static string GetHierarchyPath(Transform transform)
        {
            if (transform == null)
            {
                return string.Empty;
            }

            var segments = new List<string>();
            Transform current = transform;
            while (current != null)
            {
                segments.Add(current.name);
                current = current.parent;
            }

            segments.Reverse();
            return string.Join("/", segments);
        }
    }
}
