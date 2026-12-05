using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEditor.Build;
using UnityEngine;
using VividRP.Editor.GPUDriven;
using VividRP.Editor.TerrainTools;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven.VirtualTexture;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace VividRP.Editor
{
    [ScriptedImporter(9, Extension)]
    internal sealed class VividVirtualTextureAssetImporter : ScriptedImporter
    {
        internal const string Extension = "vividvt";
        internal const string Version3Marker = "VIVIDVT3";

        public Texture2D SourceTexture;

        public Texture2D NormalTexture;

        public Texture2D MaskTexture;

        public VividVirtualTextureBuildProfile BuildProfile;

        public VividVirtualTextureSingleLayerSemantic SingleLayerSemantic = VividVirtualTextureSingleLayerSemantic.BaseColor;

        public VividVirtualTextureAddressMode AddressMode = VividVirtualTextureAddressMode.Clamp;

        public VividVirtualTextureStorageProfile StorageProfile = VividVirtualTextureStorageProfile.DesktopBCn;

        public VividVirtualTextureStreamCompression StreamCompression = VividVirtualTextureStreamCompression.Zstd;

        public VividVirtualTextureMaskStorage MaskStorage;

        public VividVirtualTextureBCQuality BCQuality = VividVirtualTextureBCQuality.Normal;

        [Range(1, 3)]
        public int ZstdLevel = 3;

        [Range(128, 256)]
        public int ChunkTargetKiB = 256;

        [SerializeField, HideInInspector]
        private bool m_StorageSettingsInitialized;

        [SerializeField, HideInInspector]
        private VividVirtualTextureImportSourceKind m_SourceKind;

        [SerializeField, HideInInspector]
        private VividTerrainCompositeSource m_TerrainCompositeSource;

        [Min(1)]
        public int PageSize = 128;

        [Min(0)]
        public int BorderSize = 4;

        [Min(0)]
        public int MipCount;

        public Color FallbackColor = Color.black;

        public Color NormalFallbackColor = new(0.5f, 0.5f, 1f, 0.5f);

        public Color MaskFallbackColor = Color.white;

        public override void OnImportAsset(AssetImportContext ctx)
        {
            var asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            asset.name = Path.GetFileNameWithoutExtension(ctx.assetPath);
            ctx.AddObjectToAsset(nameof(VividVirtualTextureAsset), asset);
            ctx.SetMainObject(asset);

            bool terrainComposite = m_SourceKind == VividVirtualTextureImportSourceKind.TerrainComposite;
            if (terrainComposite)
            {
                if (!m_TerrainCompositeSource.IsValid)
                    return;
                RegisterTerrainCompositeDependencies(ctx, m_TerrainCompositeSource);
            }
            else
            {
                if ((BuildProfile == VividVirtualTextureBuildProfile.Generic && SourceTexture == null)
                    || (SourceTexture == null && NormalTexture == null && MaskTexture == null))
                    return;
                RegisterTextureDependency(ctx, SourceTexture);
                RegisterTextureDependency(ctx, NormalTexture);
                RegisterTextureDependency(ctx, MaskTexture);
            }

            var builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            builtData.name = $"{asset.name}_BuiltData";
            ctx.AddObjectToAsset(nameof(VividVirtualTextureBuiltData), builtData);

            var timer = Stopwatch.StartNew();
            string virtualTextureGUID = AssetDatabase.AssetPathToGUID(ctx.assetPath);
            bool useVersion3Defaults = BuildProfile == VividVirtualTextureBuildProfile.GPUDrivenSurface
                                       || BuildProfile == VividVirtualTextureBuildProfile.SingleTextureLayer
                                       || m_StorageSettingsInitialized
                                       || HasVersion3Marker(ctx.assetPath);
            int buildBorderSize = ResolveBuildBorderSize(ctx);
            VividTerrainCompositeTextureSet generatedTextures = null;
            try
            {
                Texture2D baseColor = SourceTexture;
                Texture2D normal = NormalTexture;
                Texture2D mask = MaskTexture;
                string sourceTextureGUID;
                string sourceTexturePath;
                if (terrainComposite)
                {
                    generatedTextures = VividTerrainCompositeVirtualTextureBuilder.Generate(
                        m_TerrainCompositeSource);
                    baseColor = generatedTextures.BaseColor;
                    normal = generatedTextures.Normal;
                    mask = generatedTextures.Mask;
                    sourceTextureGUID = m_TerrainCompositeSource.SourceTerrainDataGUID;
                    sourceTexturePath = AssetDatabase.GUIDToAssetPath(sourceTextureGUID);
                }
                else
                {
                    Texture2D primaryTexture = baseColor != null ? baseColor : normal != null ? normal : mask;
                    sourceTexturePath = AssetDatabase.GetAssetPath(primaryTexture);
                    sourceTextureGUID = AssetDatabase.AssetPathToGUID(sourceTexturePath);
                }

                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = baseColor,
                    NormalTexture = normal,
                    MaskTexture = mask,
                    SourceTextureGUID = sourceTextureGUID,
                    SourceTexturePath = sourceTexturePath,
                    PageSize = PageSize,
                    BorderSize = buildBorderSize,
                    MipCount = MipCount,
                    FallbackColor = (Color32)FallbackColor,
                    NormalFallbackColor = (Color32)NormalFallbackColor,
                    MaskFallbackColor = (Color32)MaskFallbackColor,
                    UseDdcCache = true,
                    LogErrorHandler = message => ctx.LogImportError(message),
                    BuildProfile = BuildProfile,
                    SingleLayerSemantic = SingleLayerSemantic,
                    AddressMode = AddressMode,
                    RuntimeStreamDataPath = GetRuntimeStreamDataPath(virtualTextureGUID),
                    StorageProfile = useVersion3Defaults
                        ? StorageProfile
                        : VividVirtualTextureStorageProfile.LegacyRGBA32,
                    StreamCompression = useVersion3Defaults
                        ? StreamCompression
                        : VividVirtualTextureStreamCompression.None,
                    MaskStorage = MaskStorage,
                    BCQuality = terrainComposite
                        ? VividVirtualTextureBCQuality.High
                        : useVersion3Defaults
                            ? BCQuality
                            : VividVirtualTextureBCQuality.Normal,
                    ZstdLevel = Mathf.Clamp(ZstdLevel, 1, 3),
                    ChunkTargetKiB = Mathf.Clamp(ChunkTargetKiB, 128, 256),
                    LogWarningHandler = message => ctx.LogImportWarning(message),
                });
            }
            finally
            {
                generatedTextures?.Dispose();
            }

            timer.Stop();
            Debug.Log($"Building virtual texture for {ctx.assetPath} took {timer.Elapsed.TotalMilliseconds:F3} ms.", asset);
        }

        private int ResolveBuildBorderSize(AssetImportContext ctx)
        {
            if (BuildProfile != VividVirtualTextureBuildProfile.GPUDrivenSurface
                && BuildProfile != VividVirtualTextureBuildProfile.SingleTextureLayer)
                return BorderSize;

            ctx.DependsOnCustomDependency(GPUDrivenVirtualTextureBorderDependency.Name);
            return GPUDrivenVirtualTextureBorderDependency.ResolveActiveBorderSize();
        }

        internal void ConfigureTerrainCompositeSource(in VividTerrainCompositeSource source)
        {
            m_SourceKind = VividVirtualTextureImportSourceKind.TerrainComposite;
            m_TerrainCompositeSource = source;
            SourceTexture = null;
            NormalTexture = null;
            MaskTexture = null;
            BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface;
            AddressMode = VividVirtualTextureAddressMode.Clamp;
            StorageProfile = VividVirtualTextureStorageProfile.DesktopBCn;
            StreamCompression = VividVirtualTextureStreamCompression.Zstd;
            MaskStorage = VividVirtualTextureMaskStorage.PackedRGBA;
            BCQuality = VividVirtualTextureBCQuality.High;
            ZstdLevel = 3;
            ChunkTargetKiB = 256;
            PageSize = 128;
            BorderSize = VirtualTextureGPUDrivenTextureBackend.ResolveDescriptorProfile(
                    VirtualTextureGPUDrivenTextureBackend.ResolveActivePhysicalPoolQuality())
                .BorderSize;
            MipCount = 0;
            FallbackColor = Color.white;
            NormalFallbackColor = new Color(0.5f, 0.5f, 1.0f, 0.5f);
            MaskFallbackColor = Color.white;
            m_StorageSettingsInitialized = true;
        }

        private static void RegisterTerrainCompositeDependencies(
            AssetImportContext ctx,
            in VividTerrainCompositeSource source)
        {
            string[] computePaths = VividPackagePathUtility.GetCandidateAssetPaths(
                VividTerrainCompositeVirtualTextureBuilder.ComputeRelativePath);
            for (int pathIndex = 0; pathIndex < computePaths.Length; pathIndex++)
            {
                if (AssetDatabase.LoadAssetAtPath<ComputeShader>(computePaths[pathIndex]) == null)
                    continue;

                ctx.DependsOnSourceAsset(computePaths[pathIndex]);
                break;
            }

            VividTerrainCompositeLayerSource[] layers = source.Layers;
            for (int layerIndex = 0; layerIndex < layers.Length; layerIndex++)
            {
                RegisterTextureDependency(ctx, layers[layerIndex].BaseColor);
                RegisterTextureDependency(ctx, layers[layerIndex].Normal);
                RegisterTextureDependency(ctx, layers[layerIndex].Mask);
            }

            Texture2D[] controlMaps = source.ControlMaps;
            for (int controlIndex = 0; controlIndex < controlMaps.Length; controlIndex++)
                RegisterTextureDependency(ctx, controlMaps[controlIndex]);
        }

        private static void RegisterTextureDependency(AssetImportContext ctx, Texture texture)
        {
            if (texture == null)
                return;
            string texturePath = AssetDatabase.GetAssetPath(texture);
            if (!string.IsNullOrEmpty(texturePath))
                ctx.DependsOnSourceAsset(texturePath);
        }

        [MenuItem("Assets/Create/VividRP/Virtual Texture Asset")]
        private static void CreateNewAsset(MenuCommand menuCommand)
        {
            string[] createdAssetPaths = CreateAssetsForSelection(Selection.objects);
            if (createdAssetPaths.Length > 0)
            {
                Selection.activeObject = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(createdAssetPaths[^1]);
                return;
            }

            ProjectWindowUtil.CreateAssetWithTextContent("New Virtual Texture." + Extension, Version3Marker);
        }

        internal static string[] CreateAssetsForSelection(IEnumerable<Object> selection)
        {
            var createdAssetPaths = new List<string>();
            foreach (Object selectedObject in selection)
            {
                if (selectedObject is not Texture2D texture)
                    continue;

                string assetPath = CreateAssetForTexture(texture);
                if (!string.IsNullOrEmpty(assetPath))
                    createdAssetPaths.Add(assetPath);
            }

            return createdAssetPaths.ToArray();
        }

        internal static string CreateAssetForTexture(Texture2D texture)
        {
            if (texture == null)
                return string.Empty;

            string sourcePath = AssetDatabase.GetAssetPath(texture);
            string folder = File.Exists(sourcePath) ? Path.GetDirectoryName(sourcePath) : sourcePath;
            if (string.IsNullOrEmpty(folder))
                folder = "Assets";
            folder = folder.Replace('\\', '/');

            string assetBaseName = !string.IsNullOrWhiteSpace(texture.name)
                ? texture.name
                : "VirtualTexture";
            string assetPath = AssetDatabase.GenerateUniqueAssetPath(
                Path.Combine(folder, assetBaseName + "." + Extension).Replace('\\', '/'));

            File.WriteAllText(assetPath, Version3Marker);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);

            if (AssetImporter.GetAtPath(assetPath) is not VividVirtualTextureAssetImporter importer)
                return string.Empty;

            importer.SourceTexture = texture;
            importer.m_StorageSettingsInitialized = true;
            importer.StorageProfile = VividVirtualTextureStorageProfile.DesktopBCn;
            importer.StreamCompression = VividVirtualTextureStreamCompression.Zstd;
            importer.BCQuality = VividVirtualTextureBCQuality.Normal;
            importer.ZstdLevel = 3;
            importer.ChunkTargetKiB = 256;
            Save(assetPath, importer);
            return assetPath;
        }

        [MenuItem("Assets/VividRP/Virtual Texture/Upgrade To Desktop BCn", true)]
        private static bool CanUpgradeSelectedAsset()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            return AssetImporter.GetAtPath(path) is VividVirtualTextureAssetImporter;
        }

        [MenuItem("Assets/VividRP/Virtual Texture/Upgrade To Desktop BCn")]
        private static void UpgradeSelectedAsset()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (AssetImporter.GetAtPath(path) is not VividVirtualTextureAssetImporter importer)
                return;

            importer.m_StorageSettingsInitialized = true;
            importer.StorageProfile = VividVirtualTextureStorageProfile.DesktopBCn;
            importer.StreamCompression = VividVirtualTextureStreamCompression.Zstd;
            importer.BCQuality = VividVirtualTextureBCQuality.Normal;
            importer.ZstdLevel = 3;
            importer.ChunkTargetKiB = 256;
            Save(path, importer);
        }

        [MenuItem("Assets/VividRP/Virtual Texture/Rebuild For GPUDriven Surface", true)]
        private static bool CanRebuildSelectedAssetForGPUDrivenSurface()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            return AssetImporter.GetAtPath(path) is VividVirtualTextureAssetImporter importer
                   && importer.SourceTexture != null;
        }

        [MenuItem("Assets/VividRP/Virtual Texture/Rebuild For GPUDriven Surface")]
        private static void RebuildSelectedAssetForGPUDrivenSurface()
        {
            string path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (AssetImporter.GetAtPath(path) is not VividVirtualTextureAssetImporter importer)
                return;

            Undo.RecordObject(importer, "Rebuild VVT For GPUDriven Surface");
            if (!importer.TryRebuildForGPUDrivenSurface(out _, out string reason))
                Debug.LogWarning($"[VividRP] Could not rebuild '{path}' for GPUDriven Surface: {reason}");
        }

        internal bool TryRebuildForGPUDrivenSurface(
            out VividVirtualTextureAsset rebuiltAsset,
            out string reason)
        {
            rebuiltAsset = null;
            if (SourceTexture == null)
            {
                reason = "A BaseColor source texture is required.";
                return false;
            }

            BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface;
            StorageProfile = VividVirtualTextureStorageProfile.DesktopBCn;
            StreamCompression = VividVirtualTextureStreamCompression.Zstd;
            MaskStorage = VividVirtualTextureMaskStorage.PackedRGBA;
            BCQuality = VividVirtualTextureBCQuality.Normal;
            ZstdLevel = 3;
            ChunkTargetKiB = 256;
            PageSize = 128;
            BorderSize = VirtualTextureGPUDrivenTextureBackend.ResolveDescriptorProfile(
                    VirtualTextureGPUDrivenTextureBackend.ResolveActivePhysicalPoolQuality())
                .BorderSize;
            MipCount = 0;
            FallbackColor = Color.white;
            NormalFallbackColor = new Color(0.5f, 0.5f, 1.0f, 0.5f);
            MaskFallbackColor = Color.white;
            m_StorageSettingsInitialized = true;
            EditorUtility.SetDirty(this);
            string rebuiltAssetPath = assetPath;
            SaveAndReimport();
            rebuiltAsset = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(rebuiltAssetPath);
            if (rebuiltAsset == null)
            {
                reason = "The rebuilt VVT main asset could not be loaded.";
                return false;
            }
            reason = string.Empty;
            return true;
        }

        private static bool HasVersion3Marker(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath) || !File.Exists(assetPath))
                return false;

            using var reader = new StreamReader(assetPath);
            char[] marker = new char[Version3Marker.Length];
            return reader.Read(marker, 0, marker.Length) == marker.Length
                   && new string(marker).Equals(Version3Marker, StringComparison.Ordinal);
        }

        private static void Save(string assetPath, AssetImporter importer)
        {
            EditorUtility.SetDirty(importer);
            importer.SaveAndReimport();
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
        }

        internal static string GetRuntimeStreamDataPath(string virtualTextureGUID)
        {
            string fileName = !string.IsNullOrWhiteSpace(virtualTextureGUID)
                ? virtualTextureGUID
                : "UnidentifiedVirtualTexture";
            return $"VividRP/VirtualTextures/{fileName}.stream";
        }
    }

    [InitializeOnLoad]
    internal static class GPUDrivenVirtualTextureBorderDependency
    {
        internal const string Name = "VividRP/GPUDrivenVirtualTexture/BorderSize";

        private static int s_RegisteredBorderSize = -1;

        static GPUDrivenVirtualTextureBorderDependency()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess())
                return;

            // Register before the initial import so cached assets can match this dependency.
            RegisterIfChanged();
            EditorApplication.update += RefreshIfChanged;
        }

        internal static int ResolveActiveBorderSize()
        {
            return VirtualTextureGPUDrivenTextureBackend.ResolveDescriptorProfile(
                    VirtualTextureGPUDrivenTextureBackend.ResolveActivePhysicalPoolQuality())
                .BorderSize;
        }

        private static void RefreshIfChanged()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating
                || EditorApplication.isPlayingOrWillChangePlaymode)
                return;

            if (RegisterIfChanged())
                AssetDatabase.Refresh();
        }

        private static bool RegisterIfChanged()
        {
            // Only the effective border affects the imported pages. Track it outside
            // the importer so saves and pipeline switches with the same border are no-ops.
            int borderSize = ResolveActiveBorderSize();
            if (s_RegisteredBorderSize == borderSize)
                return false;

            AssetDatabase.RegisterCustomDependency(Name, new Hash128((ulong)borderSize, 0));
            s_RegisteredBorderSize = borderSize;
            return true;
        }
    }

    internal sealed class VividVirtualTextureBuildPlayerProcessor : BuildPlayerProcessor
    {
        public override void PrepareForBuild(BuildPlayerContext buildPlayerContext)
        {
            if (buildPlayerContext == null)
                throw new ArgumentNullException(nameof(buildPlayerContext));

            List<string> roots = CollectDefaultBuildRootAssetPaths();
            PrepareStreamsForRoots(roots, buildPlayerContext.AddAdditionalPathToStreamingAssets);
        }

        internal static List<string> CollectDefaultBuildRootAssetPaths()
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes;
            for (int i = 0; i < scenes.Length; i++)
            {
                if (scenes[i] != null && scenes[i].enabled && !string.IsNullOrWhiteSpace(scenes[i].path))
                    roots.Add(scenes[i].path.Replace('\\', '/'));
            }

            Object[] preloaded = PlayerSettings.GetPreloadedAssets();
            if (preloaded != null)
            {
                for (int i = 0; i < preloaded.Length; i++)
                    AddAssetPathIfValid(roots, preloaded[i]);
            }

            AddAssetPathIfValid(roots, UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline);
            AddAssetPathIfValid(roots, QualitySettings.renderPipeline);
            int qualityCount = QualitySettings.names != null ? QualitySettings.names.Length : 0;
            for (int q = 0; q < qualityCount; q++)
                AddAssetPathIfValid(roots, QualitySettings.GetRenderPipelineAssetAt(q));

            if (AssetDatabase.IsValidFolder("Assets"))
            {
                string[] allAssetGuids = AssetDatabase.FindAssets(string.Empty, new[] { "Assets" });
                for (int i = 0; i < allAssetGuids.Length; i++)
                {
                    string path = AssetDatabase.GUIDToAssetPath(allAssetGuids[i]);
                    if (!string.IsNullOrEmpty(path)
                        && path.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) >= 0
                        && !AssetDatabase.IsValidFolder(path))
                    {
                        roots.Add(path.Replace('\\', '/'));
                    }
                }
            }

            var result = new List<string>(roots);
            result.Sort(StringComparer.Ordinal);
            return result;
        }

        internal static List<string> CollectReachableVirtualTextureAssetPaths(IEnumerable<string> rootAssetPaths)
        {
            var reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (rootAssetPaths == null)
                return new List<string>();

            var validRoots = new List<string>();
            foreach (string root in rootAssetPaths)
            {
                if (string.IsNullOrWhiteSpace(root))
                    continue;
                string normalized = root.Replace('\\', '/');
                validRoots.Add(normalized);
                if (string.Equals(
                        Path.GetExtension(normalized),
                        "." + VividVirtualTextureAssetImporter.Extension,
                        StringComparison.OrdinalIgnoreCase))
                {
                    reachable.Add(normalized);
                }
            }

            if (validRoots.Count == 0)
                return new List<string>();

            string[] dependencies = AssetDatabase.GetDependencies(validRoots.ToArray(), recursive: true);
            for (int i = 0; i < dependencies.Length; i++)
            {
                string dep = dependencies[i];
                if (!string.IsNullOrWhiteSpace(dep)
                    && string.Equals(
                        Path.GetExtension(dep),
                        "." + VividVirtualTextureAssetImporter.Extension,
                        StringComparison.OrdinalIgnoreCase))
                {
                    reachable.Add(dep.Replace('\\', '/'));
                }
            }

            var sorted = new List<string>(reachable);
            sorted.Sort(StringComparer.Ordinal);
            return sorted;
        }

        internal static int PrepareStreamsForRoots(
            IEnumerable<string> rootAssetPaths,
            Action<string, string> addStreamingAsset)
        {
            if (addStreamingAsset == null)
                throw new ArgumentNullException(nameof(addStreamingAsset));

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            List<string> reachablePaths = CollectReachableVirtualTextureAssetPaths(rootAssetPaths);
            int packagedCount = 0;
            for (int i = 0; i < reachablePaths.Count; i++)
            {
                string assetPath = reachablePaths[i];
                VividVirtualTextureAsset asset = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(assetPath);
                VividVirtualTextureBuiltData builtData = asset != null ? asset.BuiltData : null;
                if (builtData == null || !builtData.HasStreamData)
                    continue;

                string sourcePath = ResolveSourcePath(projectRoot, builtData.StreamDataPath);
                if (!File.Exists(sourcePath))
                {
                    VividVirtualTextureDdcCache.TryEnsureStreamExistsFromSharedDdc(sourcePath);
                }

                if (!File.Exists(sourcePath))
                {
                    throw new BuildFailedException(
                        $"Virtual texture asset '{assetPath}' is missing stream data '{sourcePath}'. Reimport the asset before building the Player.");
                }

                string assetGuid = AssetDatabase.AssetPathToGUID(assetPath);
                string runtimePath = !string.IsNullOrWhiteSpace(builtData.RuntimeStreamDataPath)
                    ? builtData.RuntimeStreamDataPath
                    : VividVirtualTextureAssetImporter.GetRuntimeStreamDataPath(assetGuid);
                addStreamingAsset(sourcePath, runtimePath);
                packagedCount++;
            }

            return packagedCount;
        }

        private static void AddAssetPathIfValid(HashSet<string> target, Object asset)
        {
            if (asset == null)
                return;
            string path = AssetDatabase.GetAssetPath(asset);
            if (!string.IsNullOrWhiteSpace(path))
                target.Add(path.Replace('\\', '/'));
        }

        private static string ResolveSourcePath(string projectRoot, string streamDataPath)
        {
            string normalizedPath = streamDataPath.Replace('\\', '/');
            return Path.IsPathRooted(normalizedPath)
                ? Path.GetFullPath(normalizedPath)
                : Path.GetFullPath(Path.Combine(projectRoot, normalizedPath));
        }
    }
}
