using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace VividRP.Editor.GPUDriven.Meshlets
{
    internal readonly struct VividStaticMeshSceneConversionResult
    {
        public readonly int EligibleRendererCount;
        public readonly int UniqueMeshCount;
        public readonly int ConvertedRendererCount;
        public readonly int FailedMeshCount;
        public readonly bool Cancelled;

        public VividStaticMeshSceneConversionResult(
            int eligibleRendererCount,
            int uniqueMeshCount,
            int convertedRendererCount,
            int failedMeshCount,
            bool cancelled)
        {
            EligibleRendererCount = eligibleRendererCount;
            UniqueMeshCount = uniqueMeshCount;
            ConvertedRendererCount = convertedRendererCount;
            FailedMeshCount = failedMeshCount;
            Cancelled = cancelled;
        }
    }

    [ScriptedImporter(1, Extension)]
    internal sealed class VividStaticMeshImporter : ScriptedImporter
    {
        internal const string Extension = "vstaticmesh";
        private const string CreateMenu = "Assets/Create/VividRP/Static Mesh";
        private const string ConvertSceneMenu = "VividRP/GPUDriven/Convert Active Scene Renderers to VividStaticMesh";
        private const string AutoSyncFbxMenu = "VividRP/GPUDriven/Auto-Generate VividStaticMesh on FBX Import";
        private const string AutoSyncPrefKey = "VividRP.GPUDriven.AutoGenerateStaticMeshOnFbxImport";

        [Header("Meshlets / Cluster LOD")]
        public bool OptimizeVertexCache;

        [Range(0.0f, 0.25f)]
        public float TargetError = 0.01f;

        [Range(0.0f, 0.25f)]
        public float TargetErrorSloppy = 0.001f;

        [Min(0.0f), Tooltip("Normal importance during simplification. Zero disables normal weighting.")]
        public float NormalWeight = VividMeshOptimizer.DefaultNormalWeight;

        [Min(0.0f), Tooltip("UV importance, scaled by source triangle UV density. Zero disables UV weighting.")]
        public float UVWeight = VividMeshOptimizer.DefaultUVWeight;

        [Range(0.0f, 1.0f)]
        public float MinTriangleReductionPerStep = 0.8f;

        [Range(0, 10)]
        public int MaxMeshLODLevelCount;

        [Tooltip("Preserve foliage/open-card surface area during LOD simplification.")]
        public bool PreserveArea;

        [Tooltip("Lock vertices shared across adjacent submeshes so multi-material LOD transitions stay crack-free.")]
        public bool PreserveSubmeshSeams = true;

        [Header("Mesh Distance Field (SDF)")]
        public bool GenerateMeshSdf = true;

        [Min(0.0001f)]
        public float SdfTargetVoxelSize = 0.1f;

        [Range(16, 256)]
        public int SdfMaxAxisSamples = 128;

        public VividMeshSdfSignMode SdfSignMode = VividMeshSdfSignMode.Auto;

        [Min(0f), Tooltip("Total thickness in mesh-local units (used only when SdfSignMode is ThinShell). Zero uses two voxels.")]
        public float SdfShellThickness;

        [Tooltip("Treat all triangles as two-sided during SDF sign evaluation (UE5 bGenerateDistanceFieldAsIfTwoSided, e.g. foliage).")]
        public bool SdfGenerateAsIfTwoSided;

        [Tooltip("Optional bake geometry authored in the source mesh's local space.")]
        public Mesh SdfReplacementMesh;

        [Header("Lumen Mesh Cards (LocalCards)")]
        public bool GenerateLocalCards = true;

        [Min(0.0001f), Tooltip("Representative world scale used when converting UE5 10cm surfel voxel size into mesh-local units.")]
        public float LocalCardReferenceWorldScale = 1.0f;

        [Range(6, 32)]
        public int MaxLumenMeshCards = 12;

        [Serializable]
        private sealed class SourceDescriptor
        {
            public string Guid;
            public long LocalFileId;
        }

        internal static bool AutoGenerateOnFbxImport
        {
            get => EditorPrefs.GetBool(AutoSyncPrefKey, false);
            set => EditorPrefs.SetBool(AutoSyncPrefKey, value);
        }

        public override void OnImportAsset(AssetImportContext ctx)
        {
            var staticMesh = ScriptableObject.CreateInstance<VividStaticMesh>();
            staticMesh.name = Path.GetFileNameWithoutExtension(ctx.assetPath);
            ctx.AddObjectToAsset("StaticMesh", staticMesh);
            ctx.SetMainObject(staticMesh);

            try
            {
                var source = JsonUtility.FromJson<SourceDescriptor>(File.ReadAllText(ctx.assetPath));
                string meshPath = AssetDatabase.GUIDToAssetPath(source?.Guid ?? string.Empty);
                if (string.IsNullOrEmpty(meshPath) || meshPath == ctx.assetPath)
                    throw new ArgumentException("VividStaticMesh source asset could not be located.");

                ctx.DependsOnArtifact(meshPath);
                Mesh mesh = ResolveSourceMesh(meshPath, source.LocalFileId);
                if (mesh == null)
                    throw new ArgumentException("VividStaticMesh source Mesh could not be located in the imported asset.");

                var timer = Stopwatch.StartNew();

                // 1. Build per-submesh Meshlet / ClusterLOD sub-assets.
                int subMeshCount = Mathf.Max(1, mesh.subMeshCount);
                var collections = new VividMeshletCollectionAsset[subMeshCount];
                for (int subMeshIndex = 0; subMeshIndex < subMeshCount; subMeshIndex++)
                {
                    var collection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                    collection.name = subMeshCount > 1 ? $"{mesh.name}_SubMesh{subMeshIndex}_Meshlets" : $"{mesh.name}_Meshlets";
                    VividMeshletCollectionBuilder.Generate(collection, new VividMeshletCollectionBuilder.Parameters
                    {
                        Mesh = mesh,
                        SourceMeshGUID = source.Guid,
                        SourceMeshLocalFileID = source.LocalFileId,
                        SubMeshIndex = subMeshIndex,
                        OptimizeVertexCache = OptimizeVertexCache,
                        MaxMeshLODLevelCount = MaxMeshLODLevelCount,
                        TargetError = TargetError,
                        TargetErrorSloppy = TargetErrorSloppy,
                        NormalWeight = NormalWeight,
                        UVWeight = UVWeight,
                        MinTriangleReductionPerStep = MinTriangleReductionPerStep,
                        PreserveArea = PreserveArea,
                        PreserveSubmeshSeams = PreserveSubmeshSeams,
                        LogErrorHandler = message => ctx.LogImportError(message),
                    });
                    ctx.AddObjectToAsset($"Meshlets_{subMeshIndex}", collection);
                    collections[subMeshIndex] = collection;
                }

                // 2. Bake UE5-aligned signed Mesh SDF sub-asset.
                VividMeshSdfAsset sdfAsset = null;
                if (GenerateMeshSdf)
                {
                    if (SdfReplacementMesh != null)
                        ctx.DependsOnArtifact(AssetDatabase.GetAssetPath(SdfReplacementMesh));

                    sdfAsset = ScriptableObject.CreateInstance<VividMeshSdfAsset>();
                    VividMeshSdfBaker.Bake(
                        sdfAsset,
                        mesh,
                        SdfReplacementMesh != null ? SdfReplacementMesh : mesh,
                        SdfTargetVoxelSize,
                        SdfMaxAxisSamples,
                        SdfSignMode,
                        SdfShellThickness,
                        submeshTwoSided: null,
                        generateAsIfTwoSided: SdfGenerateAsIfTwoSided);
                    sdfAsset.name = $"{mesh.name}_MeshSDF";
                    ctx.AddObjectToAsset("MeshSdf", sdfAsset);
                    ctx.AddObjectToAsset("DistanceField", sdfAsset.DistanceField);
                }

                // 3. Pre-cluster UE5 inner LocalCards metadata.
                var bakedLocalCards = Array.Empty<VividStaticMesh.BakedLocalCard>();
                if (GenerateLocalCards && !SdfGenerateAsIfTwoSided)
                {
                    var bounds = mesh.bounds;
                    bounds.Expand(0.002f);
                    var generated = VividMeshCardBuilder.BuildInnerLocalCards(
                        mesh,
                        bounds,
                        Mathf.Max(LocalCardReferenceWorldScale, 1e-4f),
                        submeshTwoSided: null,
                        generateAsIfTwoSided: SdfGenerateAsIfTwoSided,
                        maxLumenMeshCards: MaxLumenMeshCards);
                    if (generated.Count > 0)
                    {
                        bakedLocalCards = new VividStaticMesh.BakedLocalCard[generated.Count];
                        for (int i = 0; i < generated.Count; i++)
                        {
                            bakedLocalCards[i] = new VividStaticMesh.BakedLocalCard
                            {
                                Bounds = generated[i].Bounds,
                                Face = generated[i].Face,
                                WeightedCoverage = generated[i].WeightedCoverage,
                            };
                        }
                    }
                }

                staticMesh.name = mesh.name + " Static Mesh";
                staticMesh.Initialize(mesh, collections, sdfAsset, bakedLocalCards);

                timer.Stop();
                Debug.Log(
                    $"[VividRP] Imported VividStaticMesh '{ctx.assetPath}' ({subMeshCount} submesh(es), " +
                    $"SDF={(sdfAsset != null ? sdfAsset.SignMode.ToString() : "Off")}, LocalCards={bakedLocalCards.Length}) " +
                    $"in {timer.Elapsed.TotalMilliseconds:F1} ms.",
                    staticMesh);
            }
            catch (ArgumentException exception)
            {
                ctx.LogImportError(exception.Message);
            }
        }

        private static Mesh ResolveSourceMesh(string meshPath, long localFileId)
        {
            foreach (Object candidate in AssetDatabase.LoadAllAssetsAtPath(meshPath))
            {
                if (candidate is Mesh sourceMesh
                    && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(sourceMesh, out _, out long id)
                    && id == localFileId)
                {
                    return sourceMesh;
                }
            }
            return null;
        }

        [MenuItem(CreateMenu, true)]
        private static bool CanCreateSelected()
        {
            return Selection.activeObject != null
                && VividMeshletCollectionAssetImporter.ResolveMeshesFromSelection(Selection.activeObject).Length > 0;
        }

        [MenuItem(CreateMenu)]
        private static void CreateSelected()
        {
            var meshes = new HashSet<Mesh>();
            var assets = new List<Object>();
            foreach (Object selected in Selection.objects)
            {
                foreach (Mesh mesh in VividMeshletCollectionAssetImporter.ResolveMeshesFromSelection(selected))
                {
                    if (!meshes.Add(mesh))
                        continue;
                    VividStaticMesh asset = CreateOrLoadForMesh(mesh);
                    if (asset != null)
                        assets.Add(asset);
                }
            }
            if (assets.Count > 0)
                Selection.objects = assets.ToArray();
        }

        [MenuItem(ConvertSceneMenu)]
        private static void ConvertActiveSceneMenu()
        {
            var scene = SceneManager.GetActiveScene();
            ConvertSceneRenderers(scene, clearLegacyReferences: true, showProgress: true);
        }

        [MenuItem(AutoSyncFbxMenu)]
        private static void ToggleAutoGenerateOnFbxImport()
        {
            AutoGenerateOnFbxImport = !AutoGenerateOnFbxImport;
            Menu.SetChecked(AutoSyncFbxMenu, AutoGenerateOnFbxImport);
        }

        [MenuItem(AutoSyncFbxMenu, true)]
        private static bool ValidateAutoGenerateOnFbxImport()
        {
            Menu.SetChecked(AutoSyncFbxMenu, AutoGenerateOnFbxImport);
            return true;
        }

        internal static VividStaticMesh CreateOrLoadForMesh(
            Mesh mesh,
            float referenceWorldScale = 1.0f,
            bool generateAsIfTwoSided = false,
            bool forceReimport = false)
        {
            if (mesh == null || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long localFileId))
                return null;

            string sourcePath = AssetDatabase.GetAssetPath(mesh);
            if (string.IsNullOrEmpty(sourcePath))
                return null;

            string sourceFolder = sourcePath.StartsWith("Assets/", StringComparison.Ordinal)
                ? Path.GetDirectoryName(sourcePath)?.Replace('\\', '/')
                : "Assets";
            string folder = GPUDrivenGeneratedAssetPathUtility.EnsureStaticMeshFolder(sourceFolder);
            string safeName = SanitizeFileName(string.IsNullOrEmpty(mesh.name) ? "Mesh" : mesh.name);
            string path = FormattableString.Invariant($"{folder}/{safeName}_{guid}_{localFileId}.{Extension}");

            bool created = false;
            if (!File.Exists(path))
            {
                File.WriteAllText(path, JsonUtility.ToJson(new SourceDescriptor { Guid = guid, LocalFileId = localFileId }, true));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                created = true;
            }

            if ((created || forceReimport) && AssetImporter.GetAtPath(path) is VividStaticMeshImporter importer)
            {
                float safeScale = Mathf.Max(referenceWorldScale, 1e-4f);
                float scaledTargetVoxel = Mathf.Clamp(0.10f / safeScale, 0.001f, 100f);
                bool changed = false;
                if (importer.SdfGenerateAsIfTwoSided != generateAsIfTwoSided)
                {
                    importer.SdfGenerateAsIfTwoSided = generateAsIfTwoSided;
                    changed = true;
                }
                if (created && !Mathf.Approximately(importer.LocalCardReferenceWorldScale, safeScale))
                {
                    importer.LocalCardReferenceWorldScale = safeScale;
                    importer.SdfTargetVoxelSize = scaledTargetVoxel;
                    changed = true;
                }
                if (changed)
                    importer.SaveAndReimport();
                else if (forceReimport)
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            }

            var asset = AssetDatabase.LoadAssetAtPath<VividStaticMesh>(path);
            return asset != null && asset.SourceMesh == mesh ? asset : null;
        }

        internal static VividStaticMeshSceneConversionResult ConvertSceneRenderers(
            Scene scene,
            bool clearLegacyReferences = true,
            bool showProgress = true)
        {
            if (!scene.IsValid() || !scene.isLoaded)
                throw new ArgumentException("A valid, loaded scene is required.", nameof(scene));

            var allRenderers = new List<MeshletRenderer>();
            var roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
                allRenderers.AddRange(roots[i].GetComponentsInChildren<MeshletRenderer>(true));

            var eligible = new List<MeshletRenderer>();
            var uniqueMeshes = new List<Mesh>();
            var maxScaleByMesh = new Dictionary<Mesh, float>();
            var twoSidedByMesh = new Dictionary<Mesh, bool>();

            for (int i = 0; i < allRenderers.Count; i++)
            {
                var r = allRenderers[i];
                if (r == null || r.sourceMesh == null || r.sourceWasSkinned)
                    continue;
                eligible.Add(r);

                Mesh mesh = r.sourceMesh;
                Vector3 lossy = r.transform.lossyScale;
                float scale = Mathf.Max(Mathf.Abs(lossy.x), Mathf.Max(Mathf.Abs(lossy.y), Mathf.Abs(lossy.z)));
                bool twoSided = IsMostlyTwoSided(r.sourceMaterials);

                if (!maxScaleByMesh.TryGetValue(mesh, out float prevScale))
                {
                    uniqueMeshes.Add(mesh);
                    maxScaleByMesh[mesh] = scale;
                    twoSidedByMesh[mesh] = twoSided;
                }
                else
                {
                    if (scale > prevScale) maxScaleByMesh[mesh] = scale;
                    if (twoSided) twoSidedByMesh[mesh] = true;
                }
            }

            if (eligible.Count == 0)
                return new VividStaticMeshSceneConversionResult(0, 0, 0, 0, false);

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Convert Renderers to VividStaticMesh");

            var assetByMesh = new Dictionary<Mesh, VividStaticMesh>(uniqueMeshes.Count);
            int converted = 0, failed = 0;
            bool cancelled = false;

            try
            {
                for (int i = 0; i < uniqueMeshes.Count; i++)
                {
                    Mesh mesh = uniqueMeshes[i];
                    if (showProgress && EditorUtility.DisplayCancelableProgressBar(
                            "Convert Renderers to VividStaticMesh",
                            $"Building VividStaticMesh ({i + 1}/{uniqueMeshes.Count}): {mesh.name}",
                            (float)i / uniqueMeshes.Count))
                    {
                        cancelled = true;
                        break;
                    }

                    var staticMesh = CreateOrLoadForMesh(
                        mesh,
                        maxScaleByMesh[mesh],
                        twoSidedByMesh[mesh],
                        forceReimport: false);
                    if (staticMesh != null)
                        assetByMesh[mesh] = staticMesh;
                    else
                        failed++;
                }

                bool sceneDirty = false;
                for (int i = 0; i < eligible.Count; i++)
                {
                    var renderer = eligible[i];
                    if (!assetByMesh.TryGetValue(renderer.sourceMesh, out var staticMesh) || staticMesh == null)
                        continue;

                    Undo.RecordObject(renderer, "Bind VividStaticMesh");
                    if (renderer.SetStaticMesh(staticMesh, clearLegacyReferences))
                    {
                        EditorUtility.SetDirty(renderer);
                        VividMeshletRendererDatabase.instance.UpdateRendererData(renderer);
                        converted++;
                        sceneDirty = true;
                    }
                }

                if (sceneDirty)
                    EditorSceneManager.MarkSceneDirty(scene);
            }
            finally
            {
                if (showProgress)
                    EditorUtility.ClearProgressBar();
                Undo.CollapseUndoOperations(undoGroup);
            }

            Debug.Log(
                $"[VividRP] VividStaticMesh conversion for '{scene.name}': " +
                $"built {uniqueMeshes.Count - failed}/{uniqueMeshes.Count} asset(s), bound {converted}/{eligible.Count} renderer(s).");

            return new VividStaticMeshSceneConversionResult(eligible.Count, uniqueMeshes.Count, converted, failed, cancelled);
        }

        private static bool IsMostlyTwoSided(IReadOnlyList<Material> materials)
        {
            if (materials == null || materials.Count == 0)
                return false;
            int total = 0, twoSided = 0;
            for (int i = 0; i < materials.Count; i++)
            {
                var mat = materials[i];
                if (mat == null) continue;
                total++;
                if (mat.HasProperty("_Cull") && mat.GetFloat("_Cull") == 0f)
                    twoSided++;
            }
            return total > 0 && twoSided * 4 >= total;
        }

        private static string SanitizeFileName(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] == '/' || chars[i] == '\\')
                    chars[i] = '_';
            }
            return new string(chars);
        }
    }

    internal sealed class VividStaticMeshAutoSyncPostprocessor : AssetPostprocessor
    {
        private static readonly HashSet<string> s_PendingModelPaths = new(StringComparer.OrdinalIgnoreCase);
        private static bool s_Scheduled;

        private static void OnPostprocessAllAssets(
            string[] importedAssets,
            string[] deletedAssets,
            string[] movedAssets,
            string[] movedFromAssetPaths)
        {
            if (!VividStaticMeshImporter.AutoGenerateOnFbxImport || importedAssets == null)
                return;

            bool queued = false;
            for (int i = 0; i < importedAssets.Length; i++)
            {
                string path = importedAssets[i];
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
                {
                    s_PendingModelPaths.Add(path);
                    queued = true;
                }
            }

            if (queued && !s_Scheduled)
            {
                s_Scheduled = true;
                EditorApplication.delayCall += ProcessPendingModels;
            }
        }

        private static void ProcessPendingModels()
        {
            s_Scheduled = false;
            if (!VividStaticMeshImporter.AutoGenerateOnFbxImport || s_PendingModelPaths.Count == 0)
            {
                s_PendingModelPaths.Clear();
                return;
            }

            var paths = new string[s_PendingModelPaths.Count];
            s_PendingModelPaths.CopyTo(paths);
            s_PendingModelPaths.Clear();

            for (int p = 0; p < paths.Length; p++)
            {
                string path = paths[p];
                var all = AssetDatabase.LoadAllAssetsAtPath(path);
                if (all == null) continue;
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] is Mesh mesh)
                        VividStaticMeshImporter.CreateOrLoadForMesh(mesh);
                }
            }
        }
    }
}
