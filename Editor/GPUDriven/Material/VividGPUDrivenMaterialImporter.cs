using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using Object = UnityEngine.Object;

namespace VividRP.Editor.GPUDriven
{
    [ScriptedImporter(1, Extension)]
    internal sealed class VividGPUDrivenMaterialImporter : ScriptedImporter
    {
        internal const string Extension = "vgmat";
        internal const int CurrentSchemaVersion = 1;

        [Serializable]
        internal sealed class ParameterOverrideRecord
        {
            public string Symbol = string.Empty;
            public GPUDrivenMaterialParameterType Type;
            public Vector4 Value;
        }

        [Serializable]
        internal sealed class TextureOverrideRecord
        {
            public string Symbol = string.Empty;
            public string TextureGuid = string.Empty;
            public long TextureLocalFileId;
            public string StreamedVTGuid = string.Empty;
            public Vector4 TilingOffset = new(1.0f, 1.0f, 0.0f, 0.0f);
        }

        [Serializable]
        internal sealed class Descriptor
        {
            public int SchemaVersion = CurrentSchemaVersion;
            public string SourceMaterialGuid = string.Empty;
            public long SourceMaterialLocalFileId;
            public GPUDrivenMaterialProxyTextureMode TextureMode = GPUDrivenMaterialProxyTextureMode.VirtualTexture;
            public string BaseVTGuid = string.Empty;
            public string NormalVTGuid = string.Empty;
            public string MaskVTGuid = string.Empty;
            public string LegacyStreamedVTGuid = string.Empty;
            public string ParentProxyGuid = string.Empty;
            public string MaterialGraphGuid = string.Empty;
            public GPUDrivenMaterialProxyModel Model = GPUDrivenMaterialProxyModel.StandardLit;
            public string DualSlabDefinitionGuid = string.Empty;
            public float LayerWeight = 0.5f;
            public bool DisableLighting;
            public List<ParameterOverrideRecord> ParameterOverrides = new();
            public List<TextureOverrideRecord> TextureOverrides = new();
        }

        public override void OnImportAsset(AssetImportContext ctx)
        {
            var proxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
            proxy.name = Path.GetFileNameWithoutExtension(ctx.assetPath);
            ctx.AddObjectToAsset("MaterialProxy", proxy);
            ctx.SetMainObject(proxy);

            if (!TryReadDescriptor(ctx.assetPath, out Descriptor descriptor))
            {
                ctx.LogImportError($"Failed to parse declarative GPUDriven material descriptor '{ctx.assetPath}'.");
                return;
            }

            string selfGuid = AssetDatabase.AssetPathToGUID(ctx.assetPath);

            Material sourceMaterial = null;
            if (!string.IsNullOrEmpty(descriptor.SourceMaterialGuid))
            {
                string sourceMaterialPath = AssetDatabase.GUIDToAssetPath(descriptor.SourceMaterialGuid);
                if (!string.IsNullOrEmpty(sourceMaterialPath) && !string.Equals(sourceMaterialPath, ctx.assetPath, StringComparison.OrdinalIgnoreCase))
                {
                    ctx.DependsOnArtifact(sourceMaterialPath);
                    sourceMaterial = ResolveSourceMaterial(sourceMaterialPath, descriptor.SourceMaterialLocalFileId);
                }
            }

            if (sourceMaterial != null)
            {
                GPUDrivenMaterialProxySyncUtility.ApplySourceMaterialData(
                    proxy,
                    sourceMaterial,
                    descriptor.TextureMode);
            }
            else
            {
                proxy.TextureMode = descriptor.TextureMode;
                if (!string.IsNullOrEmpty(descriptor.SourceMaterialGuid))
                {
                    ctx.LogImportWarning(
                        $"Source Material (GUID={descriptor.SourceMaterialGuid}) referenced by '{ctx.assetPath}' could not be resolved.");
                }
            }

            // Apply author-owned overrides and topology metadata.
            proxy.Model = descriptor.Model;
            proxy.LayerWeight = Mathf.Clamp01(descriptor.LayerWeight);
            proxy.DisableLighting = descriptor.DisableLighting;

            if (!string.IsNullOrEmpty(descriptor.ParentProxyGuid)
                && !string.Equals(descriptor.ParentProxyGuid, selfGuid, StringComparison.OrdinalIgnoreCase))
            {
                var parentProxy = LoadReferencedAsset<GPUDrivenMaterialProxy>(ctx, descriptor.ParentProxyGuid, dependOnArtifact: true);
                if (parentProxy != null && !proxy.WouldCreateParentCycle(parentProxy))
                {
                    proxy.ParentProxy = parentProxy;
                }
            }

            if (!string.IsNullOrEmpty(descriptor.MaterialGraphGuid))
            {
                proxy.MaterialGraph = LoadReferencedAsset<MaterialGraphImportAsset>(ctx, descriptor.MaterialGraphGuid, dependOnArtifact: true);
            }

            if (!string.IsNullOrEmpty(descriptor.DualSlabDefinitionGuid))
            {
                proxy.DualSlabDefinition = LoadReferencedAsset<GPUDrivenDualSlabMaterialDefinition>(
                    ctx,
                    descriptor.DualSlabDefinitionGuid,
                    dependOnArtifact: true);
            }

            // Apply VT bindings when operating in VirtualTexture mode.
            if (descriptor.TextureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture)
            {
                VividVirtualTextureAsset baseVt = LoadReferencedAsset<VividVirtualTextureAsset>(ctx, descriptor.BaseVTGuid, dependOnArtifact: true);
                VividVirtualTextureAsset normalVt = LoadReferencedAsset<VividVirtualTextureAsset>(ctx, descriptor.NormalVTGuid, dependOnArtifact: true);
                VividVirtualTextureAsset maskVt = LoadReferencedAsset<VividVirtualTextureAsset>(ctx, descriptor.MaskVTGuid, dependOnArtifact: true);
                VividVirtualTextureAsset legacyVt = (baseVt == null && normalVt == null && maskVt == null)
                    ? LoadReferencedAsset<VividVirtualTextureAsset>(ctx, descriptor.LegacyStreamedVTGuid, dependOnArtifact: true)
                    : null;

                proxy.TextureMode = GPUDrivenMaterialProxyTextureMode.VirtualTexture;
                proxy.BaseVirtualTexture = baseVt;
                proxy.NormalVirtualTexture = normalVt;
                proxy.MaskVirtualTexture = maskVt;
                proxy.StreamedVirtualTexture = legacyVt;
            }
            else
            {
                proxy.StreamedVirtualTexture = null;
                proxy.BaseVirtualTexture = null;
                proxy.NormalVirtualTexture = null;
                proxy.MaskVirtualTexture = null;
            }

            if (descriptor.ParameterOverrides != null)
            {
                for (int i = 0; i < descriptor.ParameterOverrides.Count; i++)
                {
                    ParameterOverrideRecord record = descriptor.ParameterOverrides[i];
                    if (record == null || string.IsNullOrWhiteSpace(record.Symbol))
                        continue;
                    proxy.SetParameterOverride(record.Symbol, record.Type, record.Value);
                }
            }

            if (descriptor.TextureOverrides != null)
            {
                for (int i = 0; i < descriptor.TextureOverrides.Count; i++)
                {
                    TextureOverrideRecord record = descriptor.TextureOverrides[i];
                    if (record == null || string.IsNullOrWhiteSpace(record.Symbol))
                        continue;

                    if (!string.IsNullOrEmpty(record.StreamedVTGuid))
                    {
                        var overrideVt = LoadReferencedAsset<VividVirtualTextureAsset>(ctx, record.StreamedVTGuid, dependOnArtifact: true);
                        proxy.SetVirtualTextureOverride(record.Symbol, overrideVt, record.TilingOffset);
                    }
                    else
                    {
                        Texture2D overrideTex = ResolveTextureAsset(ctx, record.TextureGuid, record.TextureLocalFileId);
                        proxy.SetTextureOverride(record.Symbol, overrideTex, record.TilingOffset);
                    }
                }
            }
        }

        internal static bool IsDeclarativeProxyPath(string assetPath)
        {
            return !string.IsNullOrWhiteSpace(assetPath)
                   && assetPath.EndsWith("." + Extension, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsDeclarativeProxy(GPUDrivenMaterialProxy proxy, out string vgmatPath)
        {
            vgmatPath = string.Empty;
            if (proxy == null)
                return false;

            string path = AssetDatabase.GetAssetPath(proxy);
            if (!IsDeclarativeProxyPath(path))
                return false;

            vgmatPath = path.Replace('\\', '/');
            return true;
        }

        internal static bool TryReadDescriptor(string vgmatPath, out Descriptor descriptor)
        {
            descriptor = null;
            if (string.IsNullOrWhiteSpace(vgmatPath) || !File.Exists(vgmatPath))
                return false;

            try
            {
                string json = File.ReadAllText(vgmatPath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                    return false;

                descriptor = JsonUtility.FromJson<Descriptor>(json);
                if (descriptor == null)
                    return false;

                descriptor.ParameterOverrides ??= new List<ParameterOverrideRecord>();
                descriptor.TextureOverrides ??= new List<TextureOverrideRecord>();
                return true;
            }
            catch (Exception)
            {
                descriptor = null;
                return false;
            }
        }

        internal static bool WriteDescriptorIfChanged(string vgmatPath, Descriptor descriptor, bool importSynchronously = true)
        {
            if (string.IsNullOrWhiteSpace(vgmatPath) || descriptor == null)
                return false;

            descriptor.SchemaVersion = CurrentSchemaVersion;
            descriptor.ParameterOverrides ??= new List<ParameterOverrideRecord>();
            descriptor.TextureOverrides ??= new List<TextureOverrideRecord>();

            string normalizedPath = vgmatPath.Replace('\\', '/');
            string directory = Path.GetDirectoryName(normalizedPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                Directory.CreateDirectory(directory);

            string serialized = JsonUtility.ToJson(descriptor, prettyPrint: true);
            bool existed = File.Exists(normalizedPath);
            if (existed)
            {
                string existing = File.ReadAllText(normalizedPath, Encoding.UTF8);
                if (string.Equals(existing, serialized, StringComparison.Ordinal))
                    return false;
            }

            File.WriteAllText(normalizedPath, serialized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            if (importSynchronously)
            {
                AssetDatabase.ImportAsset(
                    normalizedPath,
                    ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            }

            return true;
        }

        internal static bool UpdateDescriptorOverrides(
            string vgmatPath,
            Action<Descriptor> mutate,
            bool importSynchronously = true)
        {
            if (string.IsNullOrWhiteSpace(vgmatPath) || mutate == null)
                return false;

            if (!TryReadDescriptor(vgmatPath, out Descriptor descriptor))
                return false;

            mutate(descriptor);
            return WriteDescriptorIfChanged(vgmatPath, descriptor, importSynchronously);
        }

        internal static GPUDrivenMaterialProxy CreateOrLoadForMaterial(
            string vgmatPath,
            Material sourceMaterial,
            GPUDrivenMaterialProxyTextureMode textureMode,
            bool ensureSingleLayerVts,
            bool skipVtRebuildIfUpToDate,
            out bool wasCreated,
            out List<string> createdVtPaths,
            out string errorMessage)
        {
            wasCreated = false;
            createdVtPaths = new List<string>();
            errorMessage = string.Empty;

            if (string.IsNullOrWhiteSpace(vgmatPath))
            {
                errorMessage = "Declarative material proxy path is empty.";
                return null;
            }

            if (sourceMaterial == null)
            {
                errorMessage = "Source Material is required to create a declarative .vgmat proxy.";
                return null;
            }

            if (!TryGetObjectIdentifier(sourceMaterial, out string sourceGuid, out long sourceLocalFileId))
            {
                errorMessage = $"Source Material '{sourceMaterial.name}' is not a persistent asset.";
                return null;
            }

            bool existed = File.Exists(vgmatPath);
            Descriptor descriptor = existed && TryReadDescriptor(vgmatPath, out Descriptor existing)
                ? existing
                : new Descriptor();

            descriptor.SourceMaterialGuid = sourceGuid;
            descriptor.SourceMaterialLocalFileId = sourceLocalFileId;
            descriptor.TextureMode = textureMode;

            if (textureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture && ensureSingleLayerVts)
            {
                if (!ResolveAndBuildSingleLayerVtGuids(
                        sourceMaterial,
                        skipVtRebuildIfUpToDate,
                        out string baseVtGuid,
                        out string normalVtGuid,
                        out string maskVtGuid,
                        createdVtPaths,
                        out errorMessage))
                {
                    return null;
                }

                descriptor.BaseVTGuid = baseVtGuid;
                descriptor.NormalVTGuid = normalVtGuid;
                descriptor.MaskVTGuid = maskVtGuid;
                if (!string.IsNullOrEmpty(baseVtGuid) || !string.IsNullOrEmpty(normalVtGuid) || !string.IsNullOrEmpty(maskVtGuid))
                {
                    descriptor.LegacyStreamedVTGuid = string.Empty;
                }
            }
            else if (textureMode != GPUDrivenMaterialProxyTextureMode.VirtualTexture)
            {
                descriptor.BaseVTGuid = string.Empty;
                descriptor.NormalVTGuid = string.Empty;
                descriptor.MaskVTGuid = string.Empty;
                descriptor.LegacyStreamedVTGuid = string.Empty;
            }

            bool wrote = WriteDescriptorIfChanged(vgmatPath, descriptor, importSynchronously: true);
            wasCreated = !existed;

            GPUDrivenMaterialProxy loaded = AssetDatabase.LoadAssetAtPath<GPUDrivenMaterialProxy>(vgmatPath);
            if (loaded == null && !wrote)
            {
                AssetDatabase.ImportAsset(
                    vgmatPath,
                    ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                loaded = AssetDatabase.LoadAssetAtPath<GPUDrivenMaterialProxy>(vgmatPath);
            }

            if (loaded == null)
            {
                errorMessage = $"Failed to import declarative material proxy '{vgmatPath}'.";
            }

            return loaded;
        }

        internal static bool SyncDescriptorFromMaterial(
            string vgmatPath,
            Material sourceMaterial,
            GPUDrivenMaterialProxyTextureMode textureMode,
            bool ensureSingleLayerVts,
            bool skipVtRebuildIfUpToDate,
            out string errorMessage,
            List<string> createdVtPaths = null)
        {
            errorMessage = string.Empty;
            if (string.IsNullOrWhiteSpace(vgmatPath) || sourceMaterial == null)
                return false;

            if (!TryReadDescriptor(vgmatPath, out Descriptor descriptor))
            {
                descriptor = new Descriptor();
            }

            if (TryGetObjectIdentifier(sourceMaterial, out string sourceGuid, out long sourceLocalFileId))
            {
                descriptor.SourceMaterialGuid = sourceGuid;
                descriptor.SourceMaterialLocalFileId = sourceLocalFileId;
            }

            descriptor.TextureMode = textureMode;
            if (textureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture && ensureSingleLayerVts)
            {
                if (!ResolveAndBuildSingleLayerVtGuids(
                        sourceMaterial,
                        skipVtRebuildIfUpToDate,
                        out string baseVtGuid,
                        out string normalVtGuid,
                        out string maskVtGuid,
                        createdVtPaths,
                        out errorMessage))
                {
                    return false;
                }

                descriptor.BaseVTGuid = baseVtGuid;
                descriptor.NormalVTGuid = normalVtGuid;
                descriptor.MaskVTGuid = maskVtGuid;
                if (!string.IsNullOrEmpty(baseVtGuid) || !string.IsNullOrEmpty(normalVtGuid) || !string.IsNullOrEmpty(maskVtGuid))
                {
                    descriptor.LegacyStreamedVTGuid = string.Empty;
                }
            }
            else if (textureMode != GPUDrivenMaterialProxyTextureMode.VirtualTexture)
            {
                descriptor.BaseVTGuid = string.Empty;
                descriptor.NormalVTGuid = string.Empty;
                descriptor.MaskVTGuid = string.Empty;
                descriptor.LegacyStreamedVTGuid = string.Empty;
            }

            bool changed = WriteDescriptorIfChanged(vgmatPath, descriptor, importSynchronously: true);
            if (!changed)
            {
                // Descriptor JSON unchanged (e.g., scalar properties edited on .mat):
                // reimport so Unity pulls the latest Material values immediately on explicit Sync.
                AssetDatabase.ImportAsset(
                    vgmatPath,
                    ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            }

            return changed;
        }

        internal static Descriptor BuildDescriptorFromLegacyProxy(
            GPUDrivenMaterialProxy legacyProxy,
            string baseVtGuidOverride = null,
            string normalVtGuidOverride = null,
            string maskVtGuidOverride = null)
        {
            var descriptor = new Descriptor();
            if (legacyProxy == null)
                return descriptor;

            if (legacyProxy.SourceMaterial != null
                && TryGetObjectIdentifier(legacyProxy.SourceMaterial, out string matGuid, out long matLocalId))
            {
                descriptor.SourceMaterialGuid = matGuid;
                descriptor.SourceMaterialLocalFileId = matLocalId;
            }

            descriptor.TextureMode = legacyProxy.TextureMode;
            descriptor.Model = legacyProxy.Model;
            descriptor.LayerWeight = legacyProxy.LayerWeight;
            descriptor.DisableLighting = legacyProxy.DisableLighting;
            descriptor.ParentProxyGuid = GetAssetGuid(legacyProxy.ParentProxy);
            descriptor.MaterialGraphGuid = GetAssetGuid(legacyProxy.MaterialGraph);
            descriptor.DualSlabDefinitionGuid = GetAssetGuid(legacyProxy.DualSlabDefinition);

            if (legacyProxy.TextureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture)
            {
                descriptor.BaseVTGuid = baseVtGuidOverride ?? GetAssetGuid(legacyProxy.BaseVirtualTexture);
                descriptor.NormalVTGuid = normalVtGuidOverride ?? GetAssetGuid(legacyProxy.NormalVirtualTexture);
                descriptor.MaskVTGuid = maskVtGuidOverride ?? GetAssetGuid(legacyProxy.MaskVirtualTexture);
                if (string.IsNullOrEmpty(descriptor.BaseVTGuid)
                    && string.IsNullOrEmpty(descriptor.NormalVTGuid)
                    && string.IsNullOrEmpty(descriptor.MaskVTGuid))
                {
                    descriptor.LegacyStreamedVTGuid = GetAssetGuid(legacyProxy.StreamedVirtualTexture);
                }
            }

            IReadOnlyList<GPUDrivenMaterialParameterOverride> paramOverrides = legacyProxy.ParameterOverrides;
            if (paramOverrides != null)
            {
                for (int i = 0; i < paramOverrides.Count; i++)
                {
                    GPUDrivenMaterialParameterOverride item = paramOverrides[i];
                    if (string.IsNullOrWhiteSpace(item.Symbol))
                        continue;
                    descriptor.ParameterOverrides.Add(new ParameterOverrideRecord
                    {
                        Symbol = item.Symbol,
                        Type = item.Type,
                        Value = item.Value,
                    });
                }
            }

            IReadOnlyList<GPUDrivenMaterialTextureOverride> texOverrides = legacyProxy.TextureOverrides;
            if (texOverrides != null)
            {
                for (int i = 0; i < texOverrides.Count; i++)
                {
                    GPUDrivenMaterialTextureOverride item = texOverrides[i];
                    if (string.IsNullOrWhiteSpace(item.Symbol))
                        continue;

                    var record = new TextureOverrideRecord
                    {
                        Symbol = item.Symbol,
                        TilingOffset = item.TilingOffset,
                        StreamedVTGuid = GetAssetGuid(item.StreamedVirtualTexture),
                    };
                    if (item.Texture != null
                        && TryGetObjectIdentifier(item.Texture, out string texGuid, out long texLocalId))
                    {
                        record.TextureGuid = texGuid;
                        record.TextureLocalFileId = texLocalId;
                    }

                    descriptor.TextureOverrides.Add(record);
                }
            }

            return descriptor;
        }

        internal static bool ResolveAndBuildSingleLayerVtGuids(
            Material sourceMaterial,
            bool skipIfUpToDate,
            out string baseVtGuid,
            out string normalVtGuid,
            out string maskVtGuid,
            List<string> createdVtPaths,
            out string errorMessage)
        {
            baseVtGuid = string.Empty;
            normalVtGuid = string.Empty;
            maskVtGuid = string.Empty;
            errorMessage = string.Empty;

            if (sourceMaterial == null)
                return true;

            GPUDrivenMaterialProxySourceTextures textures =
                GPUDrivenMaterialProxySyncUtility.ExtractSourceTextures(sourceMaterial);
            if (!textures.HasAnyTexture)
                return true;

            Texture addressSource = textures.BaseMap != null
                ? textures.BaseMap
                : textures.BumpMap != null
                    ? textures.BumpMap
                    : textures.MaskMap;
            VividVirtualTextureAddressMode addressMode =
                addressSource != null && addressSource.wrapMode == TextureWrapMode.Clamp
                    ? VividVirtualTextureAddressMode.Clamp
                    : VividVirtualTextureAddressMode.Repeat;

            if (textures.BaseMap != null)
            {
                if (!GPUDrivenMaterialProxyEditorUtility.BuildOrRefreshSingleLayerVirtualTexture(
                        textures.BaseMap,
                        VividVirtualTextureSingleLayerSemantic.BaseColor,
                        addressMode,
                        out _,
                        out string basePath,
                        out bool created,
                        out errorMessage,
                        skipIfUpToDate))
                {
                    return false;
                }

                if (created)
                    createdVtPaths?.Add(basePath);
                baseVtGuid = AssetDatabase.AssetPathToGUID(basePath);
            }

            if (textures.BumpMap != null)
            {
                if (!GPUDrivenMaterialProxyEditorUtility.BuildOrRefreshSingleLayerVirtualTexture(
                        textures.BumpMap,
                        VividVirtualTextureSingleLayerSemantic.Normal,
                        addressMode,
                        out _,
                        out string normalPath,
                        out bool created,
                        out errorMessage,
                        skipIfUpToDate))
                {
                    return false;
                }

                if (created)
                    createdVtPaths?.Add(normalPath);
                normalVtGuid = AssetDatabase.AssetPathToGUID(normalPath);
            }

            if (textures.MaskMap != null)
            {
                VividVirtualTextureSingleLayerSemantic maskSemantic =
                    textures.MaskMode == GPUDrivenMaterialMaskMode.Roughness
                        ? VividVirtualTextureSingleLayerSemantic.ScalarMask
                        : VividVirtualTextureSingleLayerSemantic.Mask;
                if (!GPUDrivenMaterialProxyEditorUtility.BuildOrRefreshSingleLayerVirtualTexture(
                        textures.MaskMap,
                        maskSemantic,
                        addressMode,
                        out _,
                        out string maskPath,
                        out bool created,
                        out errorMessage,
                        skipIfUpToDate))
                {
                    return false;
                }

                if (created)
                    createdVtPaths?.Add(maskPath);
                maskVtGuid = AssetDatabase.AssetPathToGUID(maskPath);
            }

            return true;
        }

        internal static void ResolveExpectedSingleLayerVtGuids(
            Material sourceMaterial,
            out string expectedBaseVtGuid,
            out string expectedNormalVtGuid,
            out string expectedMaskVtGuid)
        {
            expectedBaseVtGuid = string.Empty;
            expectedNormalVtGuid = string.Empty;
            expectedMaskVtGuid = string.Empty;

            if (sourceMaterial == null)
                return;

            GPUDrivenMaterialProxySourceTextures textures =
                GPUDrivenMaterialProxySyncUtility.ExtractSourceTextures(sourceMaterial);
            if (!textures.HasAnyTexture)
                return;

            Texture addressSource = textures.BaseMap != null
                ? textures.BaseMap
                : textures.BumpMap != null
                    ? textures.BumpMap
                    : textures.MaskMap;
            VividVirtualTextureAddressMode addressMode =
                addressSource != null && addressSource.wrapMode == TextureWrapMode.Clamp
                    ? VividVirtualTextureAddressMode.Clamp
                    : VividVirtualTextureAddressMode.Repeat;

            if (textures.BaseMap != null)
            {
                string path = GPUDrivenMaterialProxyEditorUtility.ResolveSingleLayerVirtualTextureAssetPath(
                    textures.BaseMap,
                    VividVirtualTextureSingleLayerSemantic.BaseColor,
                    addressMode);
                expectedBaseVtGuid = !string.IsNullOrEmpty(path) ? AssetDatabase.AssetPathToGUID(path) : string.Empty;
            }

            if (textures.BumpMap != null)
            {
                string path = GPUDrivenMaterialProxyEditorUtility.ResolveSingleLayerVirtualTextureAssetPath(
                    textures.BumpMap,
                    VividVirtualTextureSingleLayerSemantic.Normal,
                    addressMode);
                expectedNormalVtGuid = !string.IsNullOrEmpty(path) ? AssetDatabase.AssetPathToGUID(path) : string.Empty;
            }

            if (textures.MaskMap != null)
            {
                VividVirtualTextureSingleLayerSemantic maskSemantic =
                    textures.MaskMode == GPUDrivenMaterialMaskMode.Roughness
                        ? VividVirtualTextureSingleLayerSemantic.ScalarMask
                        : VividVirtualTextureSingleLayerSemantic.Mask;
                string path = GPUDrivenMaterialProxyEditorUtility.ResolveSingleLayerVirtualTextureAssetPath(
                    textures.MaskMap,
                    maskSemantic,
                    addressMode);
                expectedMaskVtGuid = !string.IsNullOrEmpty(path) ? AssetDatabase.AssetPathToGUID(path) : string.Empty;
            }
        }

        internal static bool TryGetObjectIdentifier(Object asset, out string guid, out long localFileId)
        {
            guid = string.Empty;
            localFileId = 0L;
            if (asset == null)
                return false;

            if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string resolvedGuid, out long resolvedId)
                && !string.IsNullOrEmpty(resolvedGuid))
            {
                guid = resolvedGuid;
                localFileId = resolvedId;
                return true;
            }

            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path))
                return false;

            guid = AssetDatabase.AssetPathToGUID(path);
            return !string.IsNullOrEmpty(guid);
        }

        internal static string GetAssetGuid(Object asset)
        {
            if (asset == null)
                return string.Empty;

            string path = AssetDatabase.GetAssetPath(asset);
            return string.IsNullOrEmpty(path) ? string.Empty : AssetDatabase.AssetPathToGUID(path);
        }

        private static Material ResolveSourceMaterial(string materialPath, long localFileId)
        {
            if (localFileId != 0L)
            {
                Object[] allAssets = AssetDatabase.LoadAllAssetsAtPath(materialPath);
                for (int i = 0; i < allAssets.Length; i++)
                {
                    if (allAssets[i] is Material candidate
                        && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(candidate, out _, out long id)
                        && id == localFileId)
                    {
                        return candidate;
                    }
                }
            }

            return AssetDatabase.LoadAssetAtPath<Material>(materialPath);
        }

        private static Texture2D ResolveTextureAsset(AssetImportContext ctx, string guid, long localFileId)
        {
            if (string.IsNullOrEmpty(guid))
                return null;

            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || string.Equals(path, ctx.assetPath, StringComparison.OrdinalIgnoreCase))
                return null;

            ctx.DependsOnArtifact(path);
            if (localFileId != 0L)
            {
                Object[] allAssets = AssetDatabase.LoadAllAssetsAtPath(path);
                for (int i = 0; i < allAssets.Length; i++)
                {
                    if (allAssets[i] is Texture2D candidate
                        && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(candidate, out _, out long id)
                        && id == localFileId)
                    {
                        return candidate;
                    }
                }
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        private static T LoadReferencedAsset<T>(AssetImportContext ctx, string guid, bool dependOnArtifact)
            where T : Object
        {
            if (string.IsNullOrEmpty(guid))
                return null;

            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path) || string.Equals(path, ctx.assetPath, StringComparison.OrdinalIgnoreCase))
                return null;

            if (dependOnArtifact)
                ctx.DependsOnArtifact(path);

            return AssetDatabase.LoadAssetAtPath<T>(path);
        }
    }

    /// <summary>
    /// Lightweight AssetPostprocessor for declarative <c>.vgmat</c> assets.
    /// Scalar/color parameter edits on source <c>.mat</c> files are already synchronized
    /// natively by Unity via <c>AssetImportContext.DependsOnArtifact</c>. This postprocessor
    /// only reacts when a tracked <c>.mat</c> changes its texture bindings, ensuring the
    /// corresponding deduplicated single-layer <c>.vividvt</c> exists and refreshing the
    /// <c>.vgmat</c> VT GUIDs without any background EditorApplication.update polling.
    /// </summary>
    internal sealed class VividGPUDrivenMaterialTextureSyncPostprocessor : AssetPostprocessor
    {
        private static readonly Dictionary<string, HashSet<string>> s_VgmatPathsBySourceMaterialGuid =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> s_SourceMaterialGuidByVgmatPath =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> s_DeferredMaterialPaths =
            new(StringComparer.OrdinalIgnoreCase);
        private static bool s_IndexInitialized;
        private static bool s_DeferredSyncScheduled;
        private static bool s_IsSyncing;

        internal static void ResetCacheForTests()
        {
            s_VgmatPathsBySourceMaterialGuid.Clear();
            s_SourceMaterialGuidByVgmatPath.Clear();
            s_DeferredMaterialPaths.Clear();
            s_IndexInitialized = false;
            s_DeferredSyncScheduled = false;
            s_IsSyncing = false;
        }

        internal static int SyncReferencedDeclarativeProxiesForMaterialPathNow(string materialPath)
        {
            EnsureIndexInitialized();
            return SyncDeclarativeProxiesForMaterialPath(materialPath);
        }

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            bool anyVgmatImported = false;
            if (deletedAssets != null)
            {
                for (int i = 0; i < deletedAssets.Length; i++)
                {
                    if (VividGPUDrivenMaterialImporter.IsDeclarativeProxyPath(deletedAssets[i]))
                        UnindexVgmat(deletedAssets[i]);
                }
            }

            if (movedFromAssetPaths != null)
            {
                for (int i = 0; i < movedFromAssetPaths.Length; i++)
                {
                    if (VividGPUDrivenMaterialImporter.IsDeclarativeProxyPath(movedFromAssetPaths[i]))
                        UnindexVgmat(movedFromAssetPaths[i]);
                }
            }

            if (movedAssets != null)
            {
                for (int i = 0; i < movedAssets.Length; i++)
                {
                    if (VividGPUDrivenMaterialImporter.IsDeclarativeProxyPath(movedAssets[i]))
                    {
                        IndexVgmat(movedAssets[i]);
                        anyVgmatImported = true;
                    }
                }
            }

            if (importedAssets != null)
            {
                for (int i = 0; i < importedAssets.Length; i++)
                {
                    string assetPath = importedAssets[i];
                    if (VividGPUDrivenMaterialImporter.IsDeclarativeProxyPath(assetPath))
                    {
                        IndexVgmat(assetPath);
                        anyVgmatImported = true;
                    }
                    else if (!s_IsSyncing && IsMaterialContainerPath(assetPath))
                    {
                        s_DeferredMaterialPaths.Add(assetPath);
                    }
                }
            }

            if (anyVgmatImported)
            {
                VividMeshletRendererDatabase.MarkAllDirtyFromEditor();
            }

            if (s_DeferredMaterialPaths.Count > 0 && !s_DeferredSyncScheduled)
            {
                s_DeferredSyncScheduled = true;
                EditorApplication.delayCall += ProcessDeferredMaterialTextureSync;
            }
        }

        private static void ProcessDeferredMaterialTextureSync()
        {
            s_DeferredSyncScheduled = false;
            if (s_IsSyncing || EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode)
                return;

            if (s_DeferredMaterialPaths.Count == 0)
                return;

            var paths = new List<string>(s_DeferredMaterialPaths);
            s_DeferredMaterialPaths.Clear();

            EnsureIndexInitialized();
            if (s_VgmatPathsBySourceMaterialGuid.Count == 0)
                return;

            s_IsSyncing = true;
            try
            {
                for (int i = 0; i < paths.Count; i++)
                {
                    SyncDeclarativeProxiesForMaterialPath(paths[i]);
                }
            }
            finally
            {
                s_IsSyncing = false;
            }
        }

        private static int SyncDeclarativeProxiesForMaterialPath(string materialPath)
        {
            if (string.IsNullOrWhiteSpace(materialPath))
                return 0;

            string materialGuid = AssetDatabase.AssetPathToGUID(materialPath);
            if (string.IsNullOrEmpty(materialGuid)
                || !s_VgmatPathsBySourceMaterialGuid.TryGetValue(materialGuid, out HashSet<string> vgmatPaths)
                || vgmatPaths.Count == 0)
            {
                return 0;
            }

            var pathSnapshot = new List<string>(vgmatPaths);
            int updatedCount = 0;
            for (int i = 0; i < pathSnapshot.Count; i++)
            {
                string vgmatPath = pathSnapshot[i];
                if (!VividGPUDrivenMaterialImporter.TryReadDescriptor(vgmatPath, out VividGPUDrivenMaterialImporter.Descriptor descriptor))
                {
                    UnindexVgmat(vgmatPath);
                    continue;
                }

                if (descriptor.TextureMode != GPUDrivenMaterialProxyTextureMode.VirtualTexture)
                    continue;

                Material sourceMaterial = ResolveMaterialByLocalFileId(materialPath, descriptor.SourceMaterialLocalFileId);
                if (sourceMaterial == null)
                    continue;

                GPUDrivenMaterialProxySourceTextures textures =
                    GPUDrivenMaterialProxySyncUtility.ExtractSourceTextures(sourceMaterial);
                if (!textures.HasAnyTexture)
                {
                    if (!string.IsNullOrEmpty(descriptor.BaseVTGuid)
                        || !string.IsNullOrEmpty(descriptor.NormalVTGuid)
                        || !string.IsNullOrEmpty(descriptor.MaskVTGuid)
                        || !string.IsNullOrEmpty(descriptor.LegacyStreamedVTGuid))
                    {
                        descriptor.BaseVTGuid = string.Empty;
                        descriptor.NormalVTGuid = string.Empty;
                        descriptor.MaskVTGuid = string.Empty;
                        descriptor.LegacyStreamedVTGuid = string.Empty;
                        if (VividGPUDrivenMaterialImporter.WriteDescriptorIfChanged(vgmatPath, descriptor))
                            updatedCount++;
                    }

                    continue;
                }

                VividGPUDrivenMaterialImporter.ResolveExpectedSingleLayerVtGuids(
                    sourceMaterial,
                    out string expectedBaseGuid,
                    out string expectedNormalGuid,
                    out string expectedMaskGuid);

                bool baseMatches = (textures.BaseMap == null && string.IsNullOrEmpty(descriptor.BaseVTGuid))
                                   || (textures.BaseMap != null
                                       && !string.IsNullOrEmpty(expectedBaseGuid)
                                       && string.Equals(descriptor.BaseVTGuid, expectedBaseGuid, StringComparison.OrdinalIgnoreCase));
                bool normalMatches = (textures.BumpMap == null && string.IsNullOrEmpty(descriptor.NormalVTGuid))
                                     || (textures.BumpMap != null
                                         && !string.IsNullOrEmpty(expectedNormalGuid)
                                         && string.Equals(descriptor.NormalVTGuid, expectedNormalGuid, StringComparison.OrdinalIgnoreCase));
                bool maskMatches = (textures.MaskMap == null && string.IsNullOrEmpty(descriptor.MaskVTGuid))
                                   || (textures.MaskMap != null
                                       && !string.IsNullOrEmpty(expectedMaskGuid)
                                       && string.Equals(descriptor.MaskVTGuid, expectedMaskGuid, StringComparison.OrdinalIgnoreCase));

                if (baseMatches && normalMatches && maskMatches && string.IsNullOrEmpty(descriptor.LegacyStreamedVTGuid))
                {
                    // Texture bindings are unchanged; scalar/color changes are handled natively by DependsOnArtifact.
                    continue;
                }

                if (VividGPUDrivenMaterialImporter.ResolveAndBuildSingleLayerVtGuids(
                        sourceMaterial,
                        skipIfUpToDate: true,
                        out string builtBaseGuid,
                        out string builtNormalGuid,
                        out string builtMaskGuid,
                        createdVtPaths: null,
                        out string errorMessage))
                {
                    descriptor.BaseVTGuid = builtBaseGuid;
                    descriptor.NormalVTGuid = builtNormalGuid;
                    descriptor.MaskVTGuid = builtMaskGuid;
                    descriptor.LegacyStreamedVTGuid = string.Empty;
                    if (VividGPUDrivenMaterialImporter.WriteDescriptorIfChanged(vgmatPath, descriptor))
                        updatedCount++;
                }
                else if (!string.IsNullOrEmpty(errorMessage))
                {
                    Debug.LogWarning(
                        $"[VividRP] Failed to refresh single-layer VT links for declarative material '{vgmatPath}': {errorMessage}");
                }
            }

            return updatedCount;
        }

        private static void EnsureIndexInitialized()
        {
            if (s_IndexInitialized)
                return;

            s_IndexInitialized = true;
            s_VgmatPathsBySourceMaterialGuid.Clear();
            s_SourceMaterialGuidByVgmatPath.Clear();

            string[] proxyGuids = AssetDatabase.FindAssets($"t:{nameof(GPUDrivenMaterialProxy)}");
            for (int i = 0; i < proxyGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(proxyGuids[i]);
                if (VividGPUDrivenMaterialImporter.IsDeclarativeProxyPath(path))
                    IndexVgmat(path);
            }
        }

        private static void IndexVgmat(string vgmatPath)
        {
            string normalizedPath = vgmatPath.Replace('\\', '/');
            UnindexVgmat(normalizedPath);

            if (!VividGPUDrivenMaterialImporter.TryReadDescriptor(normalizedPath, out VividGPUDrivenMaterialImporter.Descriptor descriptor)
                || string.IsNullOrEmpty(descriptor.SourceMaterialGuid))
            {
                return;
            }

            if (!s_VgmatPathsBySourceMaterialGuid.TryGetValue(descriptor.SourceMaterialGuid, out HashSet<string> set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                s_VgmatPathsBySourceMaterialGuid.Add(descriptor.SourceMaterialGuid, set);
            }

            set.Add(normalizedPath);
            s_SourceMaterialGuidByVgmatPath[normalizedPath] = descriptor.SourceMaterialGuid;
        }

        private static void UnindexVgmat(string vgmatPath)
        {
            string normalizedPath = vgmatPath.Replace('\\', '/');
            if (!s_SourceMaterialGuidByVgmatPath.TryGetValue(normalizedPath, out string previousGuid))
                return;

            s_SourceMaterialGuidByVgmatPath.Remove(normalizedPath);
            if (s_VgmatPathsBySourceMaterialGuid.TryGetValue(previousGuid, out HashSet<string> set))
            {
                set.Remove(normalizedPath);
                if (set.Count == 0)
                    s_VgmatPathsBySourceMaterialGuid.Remove(previousGuid);
            }
        }

        private static bool IsMaterialContainerPath(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                return false;

            if (assetPath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
                return true;

            Type mainType = AssetDatabase.GetMainAssetTypeAtPath(assetPath);
            return mainType == typeof(Material);
        }

        private static Material ResolveMaterialByLocalFileId(string materialPath, long localFileId)
        {
            if (localFileId != 0L)
            {
                Object[] allAssets = AssetDatabase.LoadAllAssetsAtPath(materialPath);
                for (int i = 0; i < allAssets.Length; i++)
                {
                    if (allAssets[i] is Material candidate
                        && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(candidate, out _, out long id)
                        && id == localFileId)
                    {
                        return candidate;
                    }
                }
            }

            return AssetDatabase.LoadAssetAtPath<Material>(materialPath);
        }
    }
}
