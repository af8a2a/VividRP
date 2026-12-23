using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.ObjectDispatching;

namespace VividRP.Runtime.VirtualShadowMap
{
    internal enum VirtualShadowMapUnityCasterFailureReason : byte
    {
        None,
        MissingTerrainMaterial,
        UnsupportedShadowCasterPass,
    }

    internal readonly struct VirtualShadowMapUnityCasterFailure
        : IEquatable<VirtualShadowMapUnityCasterFailure>
    {
        internal VirtualShadowMapUnityCasterFailure(
            Component caster,
            Material material,
            Shader shader,
            int materialSlot,
            string passName,
            VirtualShadowMapUnityCasterFailureReason reason)
        {
            Caster = caster;
            Material = material;
            Shader = shader;
            MaterialSlot = materialSlot;
            PassName = passName;
            Reason = reason;
        }

        internal Component Caster { get; }
        internal Material Material { get; }
        internal Shader Shader { get; }
        internal int MaterialSlot { get; }
        internal string PassName { get; }
        internal VirtualShadowMapUnityCasterFailureReason Reason { get; }

        internal bool IsValid => Caster != null
            && Reason != VirtualShadowMapUnityCasterFailureReason.None;

        public bool Equals(VirtualShadowMapUnityCasterFailure other)
        {
            return Caster == other.Caster
                && Material == other.Material
                && Shader == other.Shader
                && MaterialSlot == other.MaterialSlot
                && string.Equals(PassName, other.PassName, StringComparison.Ordinal)
                && Reason == other.Reason;
        }

        public override bool Equals(object obj)
        {
            return obj is VirtualShadowMapUnityCasterFailure other
                && Equals(other);
        }

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Caster);
            hash.Add(Material);
            hash.Add(Shader);
            hash.Add(MaterialSlot);
            hash.Add(PassName);
            hash.Add(Reason);
            return hash.ToHashCode();
        }
    }

    internal static class VirtualShadowMapUnityCasterCompatibility
    {
        internal const string CapabilityTagName = "VividVSMCaster";
        internal const string CapabilityTagValue = "2";
        internal const string CasterKeywordName = "VIVID_VSM_CASTER";
        internal const string PageCasterLightModeName = "VividVSMUnityPageCaster";
        internal const string PageCasterCapabilityTagName = "VividVSMPageCaster";
        internal const string PageCasterCapabilityTagValue = "1";
        // Opt-in contract: the ShadowCaster vertex path stays inside the
        // renderer's culling bounds, including any vertex deformation.
        internal const string ConservativeBoundsTagName = "VividVSMConservativeBounds";

        private const string ShadowCasterLightModeName = "ShadowCaster";
        private const string InstancingKeywordName = "INSTANCING_ON";
        private static readonly int CullPropertyId = Shader.PropertyToID("_Cull");
        private static readonly int DoubleSidedEnablePropertyId = Shader.PropertyToID("_DoubleSidedEnable");
        private static readonly ShaderTagId s_LightModeTag = new("LightMode");
        private static readonly ShaderTagId s_ShadowCasterLightMode =
            new(ShadowCasterLightModeName);
        private static readonly ShaderTagId s_PageCasterLightMode =
            new(PageCasterLightModeName);
        private static readonly ShaderTagId s_CapabilityTag =
            new(CapabilityTagName);
        private static readonly ShaderTagId s_CapabilityValue =
            new(CapabilityTagValue);
        private static readonly ShaderTagId s_PageCasterCapabilityTag =
            new(PageCasterCapabilityTagName);
        private static readonly ShaderTagId s_PageCasterCapabilityValue =
            new(PageCasterCapabilityTagValue);
        private static readonly ShaderTagId s_ConservativeBoundsTag = new(ConservativeBoundsTagName);
        private static readonly ShaderTagId s_ConservativeBoundsValue = new("1");
        private static readonly List<Material> s_SharedMaterials = new(8);
        private static readonly Dictionary<ulong, ShaderVsmMetadata> s_ShaderMetadataById = new(32);
        private static readonly Dictionary<ulong, CachedMaterialRenderType> s_MaterialRenderTypeById = new(64);
        private static readonly List<ShadowCasterPassInfo> s_ScratchShadowCasterPasses = new(4);
        private static readonly List<PageCasterPassInfo> s_ScratchPageCasterPasses = new(4);
        private static uint s_ShaderMetadataVersion = 1u;

        private struct ShadowCasterPassInfo
        {
            public int PassIndex;
            public string PassName;
            public bool HasCapabilityTag;
            public bool HasConservativeBoundsTag;
        }

        private struct PageCasterPassInfo
        {
            public int PassIndex;
            public string PassName;
            public bool HasPageCasterCapabilityTag;
        }

        private sealed class ShaderVsmMetadata
        {
            public Shader Shader;
            public int PassCount;
            public int ShaderMaximumLOD;
            public int GlobalMaximumLOD;
            public uint AssetRevision;
            public bool HasCasterKeyword;
            public bool SupportsInstancing;
            public bool AllShadowCasterPassesHaveConservativeBounds;
            public ShadowCasterPassInfo[] ShadowCasterPasses;
            public PageCasterPassInfo[] PageCasterPasses;
        }

        private struct CachedMaterialRenderType
        {
            public Material Material;
            public ulong ShaderKey;
            public uint AssetRevision;
            public uint ShaderMetadataVersion;
            public bool IsOpaque;
        }

        internal struct UnityLocalCasterEntry
        {
            internal Renderer Renderer;
            internal Material Material;
            internal Mesh SharedMesh;
            internal int SubmeshIndex;
            internal int ShadowCasterPassIndex;
            internal int PageCasterPassIndex;
            internal int Layer;
            internal float WpoPadding;
            internal bool SupportsInstancing;
            internal bool MaterialDoubleSided;
        }

        internal static void EnsureUpdated()
        {
            VividUnityCasterEcsModule.EnsureCompatibilityUpdated();
        }

        internal static bool IsReady()
        {
            VividUnityCasterEcsModule.EnsureCompatibilityUpdated();
            return IsCompatible;
        }

        internal static bool IsCompatible => VividUnityCasterEcsModule.ActiveIsCompatible;
        internal static bool HasUnboundedCasters => VividUnityCasterEcsModule.ActiveHasUnboundedCasters;
        internal static bool HasActiveTerrainCasters => VividUnityCasterEcsModule.ActiveHasActiveTerrainCasters;
        internal static bool HasUnboundedTerrainCasters => VividUnityCasterEcsModule.ActiveHasUnboundedTerrainCasters;
        internal static uint ValidationRevision => VividUnityCasterEcsModule.ActiveValidationRevision;
        internal static VirtualShadowMapUnityCasterFailure LastFailure => VividUnityCasterEcsModule.ActiveLastFailure;
        internal static int ActiveCompatibleLocalCasterCount => VividUnityCasterEcsModule.ActiveCompatibleLocalCasterCount;
        internal static UnityLocalCasterEntry[] ActiveCompatibleLocalCasters => VividUnityCasterEcsModule.ActiveCompatibleLocalCasters;
        internal static int ActiveCompatibleTerrainCount => VividUnityCasterEcsModule.ActiveCompatibleTerrainCount;
        internal static Terrain[] ActiveCompatibleTerrains => VividUnityCasterEcsModule.ActiveCompatibleTerrains;

        internal static bool TryValidateRenderer(
            Renderer renderer,
            bool activeOnly,
            out VirtualShadowMapUnityCasterFailure failure)
        {
            failure = default;
            if (renderer == null
                || !IsSceneCaster(renderer)
                || renderer.shadowCastingMode == ShadowCastingMode.Off
                || (activeOnly
                    && (!renderer.enabled
                        || renderer.forceRenderingOff
                        || renderer.gameObject == null
                        || !renderer.gameObject.activeInHierarchy)))
            {
                return true;
            }

            s_SharedMaterials.Clear();
            renderer.GetSharedMaterials(s_SharedMaterials);
            for (int materialIndex = 0;
                 materialIndex < s_SharedMaterials.Count;
                 materialIndex++)
            {
                Material material = s_SharedMaterials[materialIndex];
                if (TryValidateMaterial(
                        material,
                        out Shader shader,
                        out string passName))
                {
                    continue;
                }

                failure = new VirtualShadowMapUnityCasterFailure(
                    renderer,
                    material,
                    shader,
                    materialIndex,
                    passName,
                    VirtualShadowMapUnityCasterFailureReason.UnsupportedShadowCasterPass);
                s_SharedMaterials.Clear();
                return false;
            }

            s_SharedMaterials.Clear();
            return true;
        }

        internal static bool TryValidateTerrain(
            Terrain terrain,
            bool activeOnly,
            out VirtualShadowMapUnityCasterFailure failure)
        {
            failure = default;
            if (terrain == null
                || !IsSceneCaster(terrain)
                || terrain.shadowCastingMode == ShadowCastingMode.Off
                || (activeOnly
                    && (!terrain.enabled
                        || terrain.gameObject == null
                        || !terrain.gameObject.activeInHierarchy)))
            {
                return true;
            }

            Material material = terrain.materialTemplate;
            if (material == null)
            {
                failure = new VirtualShadowMapUnityCasterFailure(
                    terrain,
                    null,
                    null,
                    0,
                    string.Empty,
                    VirtualShadowMapUnityCasterFailureReason.MissingTerrainMaterial);
                return false;
            }

            if (TryValidateMaterial(material, out Shader shader, out string passName))
                return true;

            failure = new VirtualShadowMapUnityCasterFailure(
                terrain,
                material,
                shader,
                0,
                passName,
                VirtualShadowMapUnityCasterFailureReason.UnsupportedShadowCasterPass);
            return false;
        }

        internal static bool HasConservativeBounds(Renderer renderer)
        {
            // Skinned/particle/trail bounds and procedural expansion are not
            // covered by the rigid-mesh contract, even with a tagged material.
            if (renderer is not MeshRenderer)
                return false;
            s_SharedMaterials.Clear();
            renderer.GetSharedMaterials(s_SharedMaterials);
            bool bounded = true;
            for (int i = 0; i < s_SharedMaterials.Count && bounded; i++)
            {
                Material material = s_SharedMaterials[i];
                Shader shader = material != null ? material.shader : null;
                ShaderVsmMetadata meta = GetOrBuildShaderMetadata(shader, material);
                if (meta != null && !meta.AllShadowCasterPassesHaveConservativeBounds)
                    bounded = false;
            }
            s_SharedMaterials.Clear();
            return bounded;
        }

        internal static bool IsMaterialRenderTypeOpaque(Material material)
        {
            if (material == null)
                return false;

            if (!VividUnityCasterEcsModule.IsRegistered)
                return string.Equals(material.GetTag("RenderType", false), "Opaque", StringComparison.Ordinal);

            EntityId matEntityId = material.GetEntityId();
            ulong matKey = EntityId.ToULong(matEntityId);
            if (matKey == 0ul)
                return string.Equals(material.GetTag("RenderType", false), "Opaque", StringComparison.Ordinal);

            Shader shader = material.shader;
            ulong shaderKey = shader != null ? EntityId.ToULong(shader.GetEntityId()) : 0ul;
            AssetRevisionBus.TryGetAssetRevision(matEntityId, out uint assetRevision);

            if (s_MaterialRenderTypeById.TryGetValue(matKey, out CachedMaterialRenderType cached)
                && ReferenceEquals(cached.Material, material)
                && cached.ShaderKey == shaderKey
                && cached.AssetRevision == assetRevision
                && cached.ShaderMetadataVersion == s_ShaderMetadataVersion)
            {
                return cached.IsOpaque;
            }

            bool isOpaque = string.Equals(material.GetTag("RenderType", false), "Opaque", StringComparison.Ordinal);
            s_MaterialRenderTypeById[matKey] = new CachedMaterialRenderType
            {
                Material = material,
                ShaderKey = shaderKey,
                AssetRevision = assetRevision,
                ShaderMetadataVersion = s_ShaderMetadataVersion,
                IsOpaque = isOpaque,
            };
            return isOpaque;
        }

        internal static bool TryValidateMaterial(
            Material material,
            out Shader unsupportedShader,
            out string unsupportedPassName)
        {
            unsupportedShader = null;
            unsupportedPassName = string.Empty;
            Shader shader = material != null ? material.shader : null;
            ShaderVsmMetadata meta = GetOrBuildShaderMetadata(shader, material);
            if (meta == null)
                return true;

            return TryValidateMaterialWithMeta(material, shader, meta, out unsupportedShader, out unsupportedPassName);
        }

        internal static int FindCompatibleShadowCasterPassIndex(Material material)
        {
            Shader shader = material != null ? material.shader : null;
            ShaderVsmMetadata meta = GetOrBuildShaderMetadata(shader, material);
            return meta != null ? FindCompatibleShadowCasterPassIndexWithMeta(material, meta) : -1;
        }

        internal static int FindCompatiblePageCasterPassIndex(Material material)
        {
            Shader shader = material != null ? material.shader : null;
            ShaderVsmMetadata meta = GetOrBuildShaderMetadata(shader, material);
            return meta != null ? FindCompatiblePageCasterPassIndexWithMeta(material, meta) : -1;
        }

        /// <summary>
        /// Zero-GC consolidated material evaluation shared by VividUnityCasterEcsModule during
        /// incremental validation so shader metadata is fetched once per material slot.
        /// </summary>
        internal static bool EvaluateMaterialForCaster(
            Material material,
            bool checkCompatibility,
            out bool allShadowCasterPassesConservative,
            out bool isCompatible,
            out Shader unsupportedShader,
            out string unsupportedPassName,
            out int shadowCasterPassIndex,
            out int pageCasterPassIndex,
            out bool supportsInstancing,
            out bool materialDoubleSided,
            out float wpoPadding)
        {
            allShadowCasterPassesConservative = true;
            isCompatible = true;
            unsupportedShader = null;
            unsupportedPassName = string.Empty;
            shadowCasterPassIndex = -1;
            pageCasterPassIndex = -1;
            supportsInstancing = false;
            materialDoubleSided = false;
            wpoPadding = 0.0f;

            Shader shader = material != null ? material.shader : null;
            ShaderVsmMetadata meta = GetOrBuildShaderMetadata(shader, material);
            if (meta == null)
                return false;

            allShadowCasterPassesConservative = meta.AllShadowCasterPassesHaveConservativeBounds;
            if (checkCompatibility)
            {
                isCompatible = TryValidateMaterialWithMeta(
                    material,
                    shader,
                    meta,
                    out unsupportedShader,
                    out unsupportedPassName);
            }

            shadowCasterPassIndex = FindCompatibleShadowCasterPassIndexWithMeta(material, meta);
            if (shadowCasterPassIndex < 0)
                return true;

            pageCasterPassIndex = FindCompatiblePageCasterPassIndexWithMeta(material, meta);
            supportsInstancing = meta.SupportsInstancing;
            materialDoubleSided =
                (material.HasProperty(DoubleSidedEnablePropertyId)
                    && material.GetFloat(DoubleSidedEnablePropertyId) > 0.5f)
                || (material.HasProperty(CullPropertyId)
                    && Mathf.RoundToInt(material.GetFloat(CullPropertyId)) == 0);
            wpoPadding = VividSlabProgramDescriptor.ResolveMaterialWorldPositionOffsetPadding(material);
            return true;
        }

        internal static bool IsActiveSceneRendererCaster(Renderer renderer)
        {
            if (renderer == null || renderer.shadowCastingMode == ShadowCastingMode.Off)
                return false;
            if (!renderer.enabled || renderer.forceRenderingOff)
                return false;
            GameObject gameObject = renderer.gameObject;
            return gameObject != null
                && gameObject.activeInHierarchy
                && gameObject.scene.IsValid()
                && gameObject.scene.isLoaded
                && (renderer.hideFlags & HideFlags.DontSave) == 0
                && (gameObject.hideFlags & HideFlags.DontSave) == 0;
        }

        internal static bool IsActiveSceneTerrainCaster(Terrain terrain)
        {
            if (terrain == null || terrain.shadowCastingMode == ShadowCastingMode.Off)
                return false;
            if (!terrain.enabled)
                return false;
            bool drawsHeightmap = terrain.drawHeightmap;
            bool drawsTreesOrDetails = terrain.drawTreesAndFoliage
                && terrain.terrainData != null
                && HasTerrainTreesOrDetails(terrain.terrainData);
            if (!drawsHeightmap && !drawsTreesOrDetails)
                return false;
            GameObject gameObject = terrain.gameObject;
            return gameObject != null
                && gameObject.activeInHierarchy
                && gameObject.scene.IsValid()
                && gameObject.scene.isLoaded
                && (terrain.hideFlags & HideFlags.DontSave) == 0
                && (gameObject.hideFlags & HideFlags.DontSave) == 0;
        }

        internal static bool HasTerrainTreesOrDetails(TerrainData td)
        {
            if (td == null)
                return false;
            if (td.treeInstanceCount > 0)
                return true;
            if (td.detailResolution <= 0)
                return false;
            DetailPrototype[] details = td.detailPrototypes;
            return details != null && details.Length > 0;
        }

        internal static void InvalidateShaderCaches(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            bool anyRemoved = false;
            for (int i = 0; i < changedIds.Length; i++)
            {
                if (s_ShaderMetadataById.Remove(EntityId.ToULong(changedIds[i])))
                    anyRemoved = true;
            }

            for (int i = 0; i < destroyedIds.Length; i++)
            {
                if (s_ShaderMetadataById.Remove(EntityId.ToULong(destroyedIds[i])))
                    anyRemoved = true;
            }

            if (anyRemoved || changedIds.Length > 0 || destroyedIds.Length > 0)
            {
                unchecked
                {
                    s_ShaderMetadataVersion++;
                    if (s_ShaderMetadataVersion == 0u)
                        s_ShaderMetadataVersion = 1u;
                }
            }
        }

        internal static void InvalidateMaterialCaches(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            for (int i = 0; i < changedIds.Length; i++)
                s_MaterialRenderTypeById.Remove(EntityId.ToULong(changedIds[i]));
            for (int i = 0; i < destroyedIds.Length; i++)
                s_MaterialRenderTypeById.Remove(EntityId.ToULong(destroyedIds[i]));
        }

        internal static string FormatFailure(
            in VirtualShadowMapUnityCasterFailure failure)
        {
            if (!failure.IsValid)
                return "No incompatible Unity VSM shadow caster was found.";

            string gameObjectName = failure.Caster.gameObject != null
                ? failure.Caster.gameObject.name
                : "<missing GameObject>";
            if (failure.Reason
                == VirtualShadowMapUnityCasterFailureReason.MissingTerrainMaterial)
            {
                return $"Unity VSM caster '{gameObjectName}' ({failure.Caster.GetType().Name}) has no Terrain material template. Assign a VSM-compatible TerrainLit material or disable its shadow casting.";
            }

            string materialName = failure.Material != null
                ? failure.Material.name
                : "<missing Material>";
            string shaderName = failure.Shader != null
                ? failure.Shader.name
                : "<missing Shader>";
            string passName = string.IsNullOrEmpty(failure.PassName)
                ? ShadowCasterLightModeName
                : failure.PassName;
            return $"Unity VSM caster '{gameObjectName}' ({failure.Caster.GetType().Name}) material slot {failure.MaterialSlot} uses material '{materialName}', shader '{shaderName}', pass '{passName}' without the required {CapabilityTagName}={CapabilityTagValue} and {CasterKeywordName} variant contract. Implement the V2 tiled projection through VividRP Core.hlsl and the shared VSM depth writer, then add the variant and capability tag; otherwise disable this caster's shadows.";
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetTracking()
        {
            VividUnityCasterEcsModule.ResetForDomainReload();
            s_ShaderMetadataById.Clear();
            s_MaterialRenderTypeById.Clear();
            s_ScratchShadowCasterPasses.Clear();
            s_ScratchPageCasterPasses.Clear();
            s_SharedMaterials.Clear();
            s_ShaderMetadataVersion = 1u;
        }

        private static bool IsSceneCaster(Component caster)
        {
            GameObject gameObject = caster != null ? caster.gameObject : null;
            return gameObject != null
                && gameObject.scene.IsValid()
                && gameObject.scene.isLoaded
                && (caster.hideFlags & HideFlags.DontSave) == 0
                && (gameObject.hideFlags & HideFlags.DontSave) == 0;
        }

        private static ShaderVsmMetadata GetOrBuildShaderMetadata(Shader shader, Material material)
        {
            if (shader == null || material == null)
                return null;

            EntityId shaderEntityId = shader.GetEntityId();
            ulong shaderKey = EntityId.ToULong(shaderEntityId);
            int passCount = material.passCount;
            int shaderMaxLod = shader.maximumLOD;
            int globalMaxLod = Shader.globalMaximumLOD;
            AssetRevisionBus.TryGetAssetRevision(shaderEntityId, out uint assetRevision);

            if (shaderKey != 0ul
                && s_ShaderMetadataById.TryGetValue(shaderKey, out ShaderVsmMetadata cached)
                && ReferenceEquals(cached.Shader, shader)
                && cached.PassCount == passCount
                && cached.ShaderMaximumLOD == shaderMaxLod
                && cached.GlobalMaximumLOD == globalMaxLod
                && cached.AssetRevision == assetRevision)
            {
                return cached;
            }

            s_ScratchShadowCasterPasses.Clear();
            s_ScratchPageCasterPasses.Clear();
            bool allConservative = true;
            for (int passIndex = 0; passIndex < passCount; passIndex++)
            {
                ShaderTagId lightMode = shader.FindPassTagValue(passIndex, s_LightModeTag);
                if (lightMode.Equals(s_ShadowCasterLightMode))
                {
                    bool hasConservative = shader.FindPassTagValue(passIndex, s_ConservativeBoundsTag)
                        .Equals(s_ConservativeBoundsValue);
                    if (!hasConservative)
                        allConservative = false;

                    s_ScratchShadowCasterPasses.Add(new ShadowCasterPassInfo
                    {
                        PassIndex = passIndex,
                        PassName = material.GetPassName(passIndex) ?? string.Empty,
                        HasCapabilityTag = shader.FindPassTagValue(passIndex, s_CapabilityTag)
                            .Equals(s_CapabilityValue),
                        HasConservativeBoundsTag = hasConservative,
                    });
                }
                else if (lightMode.Equals(s_PageCasterLightMode))
                {
                    s_ScratchPageCasterPasses.Add(new PageCasterPassInfo
                    {
                        PassIndex = passIndex,
                        PassName = material.GetPassName(passIndex) ?? string.Empty,
                        HasPageCasterCapabilityTag = shader.FindPassTagValue(passIndex, s_PageCasterCapabilityTag)
                            .Equals(s_PageCasterCapabilityValue),
                    });
                }
            }

            var built = new ShaderVsmMetadata
            {
                Shader = shader,
                PassCount = passCount,
                ShaderMaximumLOD = shaderMaxLod,
                GlobalMaximumLOD = globalMaxLod,
                AssetRevision = assetRevision,
                HasCasterKeyword = shader.keywordSpace.FindKeyword(CasterKeywordName).isValid,
                SupportsInstancing = shader.keywordSpace.FindKeyword(InstancingKeywordName).isValid,
                AllShadowCasterPassesHaveConservativeBounds = allConservative,
                ShadowCasterPasses = s_ScratchShadowCasterPasses.Count > 0
                    ? s_ScratchShadowCasterPasses.ToArray()
                    : Array.Empty<ShadowCasterPassInfo>(),
                PageCasterPasses = s_ScratchPageCasterPasses.Count > 0
                    ? s_ScratchPageCasterPasses.ToArray()
                    : Array.Empty<PageCasterPassInfo>(),
            };
            s_ScratchShadowCasterPasses.Clear();
            s_ScratchPageCasterPasses.Clear();

            if (shaderKey != 0ul)
                s_ShaderMetadataById[shaderKey] = built;

            return built;
        }

        private static bool TryValidateMaterialWithMeta(
            Material material,
            Shader shader,
            ShaderVsmMetadata meta,
            out Shader unsupportedShader,
            out string unsupportedPassName)
        {
            unsupportedShader = null;
            unsupportedPassName = string.Empty;

            ShadowCasterPassInfo[] passes = meta.ShadowCasterPasses;
            for (int i = 0; i < passes.Length; i++)
            {
                ref readonly ShadowCasterPassInfo pass = ref passes[i];
                if (!string.IsNullOrEmpty(pass.PassName)
                    && !material.GetShaderPassEnabled(pass.PassName))
                {
                    continue;
                }

                if (pass.HasCapabilityTag && meta.HasCasterKeyword)
                    continue;

                unsupportedShader = shader;
                unsupportedPassName = pass.PassName;
                return false;
            }

            return true;
        }

        private static int FindCompatibleShadowCasterPassIndexWithMeta(
            Material material,
            ShaderVsmMetadata meta)
        {
            if (!meta.HasCasterKeyword)
                return -1;

            ShadowCasterPassInfo[] passes = meta.ShadowCasterPasses;
            for (int i = 0; i < passes.Length; i++)
            {
                ref readonly ShadowCasterPassInfo pass = ref passes[i];
                if (!pass.HasCapabilityTag)
                    continue;

                if (!string.IsNullOrEmpty(pass.PassName)
                    && !material.GetShaderPassEnabled(pass.PassName))
                {
                    continue;
                }

                return pass.PassIndex;
            }

            return -1;
        }

        private static int FindCompatiblePageCasterPassIndexWithMeta(
            Material material,
            ShaderVsmMetadata meta)
        {
            PageCasterPassInfo[] passes = meta.PageCasterPasses;
            for (int i = 0; i < passes.Length; i++)
            {
                ref readonly PageCasterPassInfo pass = ref passes[i];
                if (!pass.HasPageCasterCapabilityTag)
                    continue;

                if (!string.IsNullOrEmpty(pass.PassName)
                    && !material.GetShaderPassEnabled(pass.PassName))
                {
                    continue;
                }

                return pass.PassIndex;
            }

            return -1;
        }
    }
}
