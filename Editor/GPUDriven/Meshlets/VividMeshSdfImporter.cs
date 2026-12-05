using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using Object = UnityEngine.Object;

namespace VividRP.Editor.GPUDriven.Meshlets
{
    internal readonly struct VividMeshSdfSceneBakeResult
    {
        public readonly int EligibleRendererCount;
        public readonly int UniqueMeshCount;
        public readonly int AssignedRendererCount;
        public readonly int FailedMeshCount;
        public readonly bool Cancelled;
        public readonly VividSdfSurfaceCache SurfaceCache;
        public readonly VividSdfSceneSurfaceCache SceneSurfaceCache;
        public readonly string SurfaceCacheWarning;

        public VividMeshSdfSceneBakeResult(
            int eligibleRendererCount,
            int uniqueMeshCount,
            int assignedRendererCount,
            int failedMeshCount,
            bool cancelled,
            VividSdfSurfaceCache surfaceCache,
            VividSdfSceneSurfaceCache sceneSurfaceCache,
            string surfaceCacheWarning)
        {
            EligibleRendererCount = eligibleRendererCount;
            UniqueMeshCount = uniqueMeshCount;
            AssignedRendererCount = assignedRendererCount;
            FailedMeshCount = failedMeshCount;
            Cancelled = cancelled;
            SurfaceCache = surfaceCache;
            SceneSurfaceCache = sceneSurfaceCache;
            SurfaceCacheWarning = surfaceCacheWarning;
        }
    }

    [ScriptedImporter(1, Extension)]
    internal sealed class VividMeshSdfImporter : ScriptedImporter
    {
        private const string Extension = "vmeshsdf";
        private const string CreateMenu = "Assets/Create/VividRP/Mesh SDF";
        private const string BakeActiveSceneMenu = "VividRP/Lighting/Bake Active Scene Mesh SDFs";
        private const string RebakeActiveSceneMenu = "VividRP/Lighting/Rebake Active Scene Mesh SDFs & Surface Cache";

        [Min(0.0001f)] public float TargetVoxelSize = 0.1f;
        [Range(16, 256)] public int MaxAxisSamples = 256;
        public VividMeshSdfSignMode SignMode;
        [Min(0f), Tooltip("Total thickness in mesh-local units (used only when SignMode is ThinShell). Zero uses two voxels.")]
        public float ShellThickness;
        [Tooltip("Treat all triangles as two-sided during SDF sign evaluation (UE5 bGenerateDistanceFieldAsIfTwoSided, e.g. foliage).")]
        public bool GenerateAsIfTwoSided;
        [Tooltip("Optional bake geometry authored in the source mesh's local space.")]
        public Mesh ReplacementMesh;

        [Serializable]
        private sealed class Source
        {
            public string Guid;
            public long LocalFileId;
        }

        public override void OnImportAsset(AssetImportContext ctx)
        {
            var asset = ScriptableObject.CreateInstance<VividMeshSdfAsset>();
            asset.name = Path.GetFileNameWithoutExtension(ctx.assetPath);
            ctx.AddObjectToAsset("MeshSdf", asset);
            ctx.SetMainObject(asset);
            try
            {
                var source = JsonUtility.FromJson<Source>(File.ReadAllText(ctx.assetPath));
                string meshPath = AssetDatabase.GUIDToAssetPath(source?.Guid ?? string.Empty);
                if (string.IsNullOrEmpty(meshPath) || meshPath == ctx.assetPath)
                    throw new ArgumentException("Mesh SDF source asset could not be located.");

                ctx.DependsOnArtifact(meshPath);
                Mesh mesh = null;
                foreach (Object candidate in AssetDatabase.LoadAllAssetsAtPath(meshPath))
                {
                    if (candidate is Mesh sourceMesh
                        && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(sourceMesh, out _, out long localFileId)
                        && localFileId == source.LocalFileId)
                    {
                        mesh = sourceMesh;
                        break;
                    }
                }
                if (mesh == null)
                    throw new ArgumentException("Mesh SDF source Mesh could not be located in the imported asset.");

                if (ReplacementMesh != null)
                    ctx.DependsOnArtifact(AssetDatabase.GetAssetPath(ReplacementMesh));

                VividMeshSdfBaker.Bake(asset, mesh, ReplacementMesh != null ? ReplacementMesh : mesh,
                    TargetVoxelSize, MaxAxisSamples, SignMode, ShellThickness,
                    submeshTwoSided: null, generateAsIfTwoSided: GenerateAsIfTwoSided);
                asset.name = mesh.name + " Mesh SDF";
                ctx.AddObjectToAsset("DistanceField", asset.DistanceField);
            }
            catch (ArgumentException exception)
            {
                ctx.LogImportError(exception.Message);
            }
        }

        [MenuItem(CreateMenu, true)]
        private static bool CanCreate()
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
                    VividMeshSdfAsset asset = CreateForMesh(mesh);
                    if (asset != null)
                        assets.Add(asset);
                }
            }
            if (assets.Count > 0)
                Selection.objects = assets.ToArray();
        }

        [MenuItem(BakeActiveSceneMenu)]
        private static void BakeActiveScene()
        {
            var scene = SceneManager.GetActiveScene();
            var result = BakeScene(scene, bakeSurfaceCache: true, showProgress: true, forceRebake: false);
            if (result.SceneSurfaceCache != null)
                Selection.activeGameObject = result.SceneSurfaceCache.gameObject;
        }

        [MenuItem(RebakeActiveSceneMenu)]
        private static void RebakeActiveScene()
        {
            var scene = SceneManager.GetActiveScene();
            var result = BakeScene(scene, bakeSurfaceCache: true, showProgress: true, forceRebake: true);
            if (result.SceneSurfaceCache != null)
                Selection.activeGameObject = result.SceneSurfaceCache.gameObject;
        }

        internal static VividMeshSdfSceneBakeResult BakeScene(
            Scene scene,
            bool bakeSurfaceCache = true,
            bool showProgress = true,
            bool forceRebake = false)
        {
            if (!scene.IsValid() || !scene.isLoaded)
                throw new ArgumentException("A valid, loaded scene is required to bake Mesh SDFs.", nameof(scene));

            var allRenderers = new List<MeshletRenderer>();
            var roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
                allRenderers.AddRange(roots[i].GetComponentsInChildren<MeshletRenderer>(true));

            var eligibleRenderers = new List<MeshletRenderer>(allRenderers.Count);
            var renderersNeedingBake = new List<MeshletRenderer>();
            var uniqueMeshes = new List<Mesh>();
            var meshTwoSided = new Dictionary<Mesh, bool>();
            var bakedAssets = new Dictionary<Mesh, VividMeshSdfAsset>();
            for (int i = 0; i < allRenderers.Count; i++)
            {
                var renderer = allRenderers[i];
                if (renderer == null || renderer.sourceMesh == null || renderer.sourceWasSkinned)
                    continue;
                eligibleRenderers.Add(renderer);
                var existing = renderer.meshSdf;
                bool needsBake = forceRebake || existing == null || existing.SourceMesh != renderer.sourceMesh || existing.DistanceField == null;
                if (!needsBake)
                    continue;
                renderersNeedingBake.Add(renderer);
                bool isTwoSided = IsMostlyTwoSidedMaterials(renderer.sourceMaterials);
                if (!bakedAssets.ContainsKey(renderer.sourceMesh))
                {
                    bakedAssets.Add(renderer.sourceMesh, null);
                    uniqueMeshes.Add(renderer.sourceMesh);
                    meshTwoSided[renderer.sourceMesh] = isTwoSided;
                }
                else if (isTwoSided)
                {
                    meshTwoSided[renderer.sourceMesh] = true;
                }
            }

            if (eligibleRenderers.Count == 0)
            {
                Debug.LogWarning($"[VividRP] Scene '{scene.name}' has no eligible static MeshletRenderers to bake Mesh SDFs.");
                return new VividMeshSdfSceneBakeResult(0, 0, 0, 0, false, null, null, null);
            }

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Bake Active Scene Mesh SDFs");

            int assignedCount = 0;
            int failedMeshCount = 0;
            bool cancelled = false;
            VividSdfSurfaceCache surfaceCache = null;
            VividSdfSceneSurfaceCache sceneSurfaceCache = null;
            string surfaceCacheWarning = null;

            try
            {
                for (int i = 0; i < uniqueMeshes.Count; i++)
                {
                    Mesh mesh = uniqueMeshes[i];
                    if (showProgress && EditorUtility.DisplayCancelableProgressBar(
                            "Bake Active Scene Mesh SDFs",
                            $"Baking Mesh SDF ({i + 1}/{uniqueMeshes.Count}): {mesh.name}",
                            (float)i / uniqueMeshes.Count))
                    {
                        cancelled = true;
                        break;
                    }

                    VividMeshSdfAsset asset = CreateForMesh(mesh, forceRebake, meshTwoSided.TryGetValue(mesh, out bool twoSided) && twoSided);
                    if (asset != null)
                        bakedAssets[mesh] = asset;
                    else
                        failedMeshCount++;
                }

                bool sceneDirty = false;
                for (int i = 0; i < renderersNeedingBake.Count; i++)
                {
                    MeshletRenderer renderer = renderersNeedingBake[i];
                    if (!bakedAssets.TryGetValue(renderer.sourceMesh, out VividMeshSdfAsset asset) || asset == null)
                        continue;
                    if (renderer.meshSdf == asset)
                        continue;

                    var serialized = new SerializedObject(renderer);
                    serialized.FindProperty("m_MeshSdf").objectReferenceValue = asset;
                    if (serialized.ApplyModifiedProperties())
                    {
                        VividMeshletRendererDatabase.instance.UpdateRendererData(renderer);
                        assignedCount++;
                        sceneDirty = true;
                    }
                }

                if (sceneDirty)
                    EditorSceneManager.MarkSceneDirty(scene);

                if (!cancelled && bakeSurfaceCache)
                {
                    if (showProgress)
                    {
                        EditorUtility.DisplayProgressBar(
                            "Bake Active Scene Mesh SDFs",
                            "Baking Scene Surface Cache...",
                            1f);
                    }

                    VividSdfSurfaceCacheBaker.TryBakeScene(
                        scene,
                        eligibleRenderers,
                        out surfaceCache,
                        out sceneSurfaceCache,
                        out surfaceCacheWarning);
                    if (!string.IsNullOrEmpty(surfaceCacheWarning))
                        Debug.LogWarning("[VividRP] " + surfaceCacheWarning);
                }
            }
            finally
            {
                if (showProgress)
                    EditorUtility.ClearProgressBar();
                Undo.CollapseUndoOperations(undoGroup);
            }

            if (cancelled)
            {
                Debug.LogWarning(
                    $"[VividRP] Scene Mesh SDF bake cancelled for '{scene.name}'. Assigned {assignedCount} renderer(s), failed {failedMeshCount} mesh(es).");
            }
            else
            {
                string cacheSummary = sceneSurfaceCache != null
                    ? $" Created/updated VividSdfSceneSurfaceCache '{sceneSurfaceCache.name}' ({surfaceCache.Entries.Length} entries)."
                    : string.Empty;
                Debug.Log(
                    $"[VividRP] Baked Mesh SDFs for scene '{scene.name}': {uniqueMeshes.Count - failedMeshCount}/{uniqueMeshes.Count} mesh(es), assigned {assignedCount} renderer(s).{cacheSummary}",
                    sceneSurfaceCache != null ? sceneSurfaceCache.gameObject : null);
            }

            return new VividMeshSdfSceneBakeResult(
                eligibleRenderers.Count,
                uniqueMeshes.Count,
                assignedCount,
                failedMeshCount,
                cancelled,
                surfaceCache,
                sceneSurfaceCache,
                surfaceCacheWarning);
        }

        private static bool IsMostlyTwoSidedMaterials(IReadOnlyList<Material> materials)
        {
            if (materials == null || materials.Count == 0)
                return false;
            int total = 0;
            int twoSided = 0;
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

        internal static VividMeshSdfAsset CreateForMesh(Mesh mesh, bool forceReimport = false, bool generateAsIfTwoSided = false)
        {
            if (mesh == null || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long localFileId))
                return null;

            string sourcePath = AssetDatabase.GetAssetPath(mesh);
            string sourceFolder = sourcePath.StartsWith("Assets/", StringComparison.Ordinal)
                ? Path.GetDirectoryName(sourcePath)?.Replace('\\', '/')
                : "Assets";
            string folder = GPUDrivenGeneratedAssetPathUtility.EnsureMeshSdfFolder(sourceFolder);
            string path = FormattableString.Invariant($"{folder}/MeshSDF_{guid}_{localFileId}.{Extension}");
            bool created = false;
            if (!File.Exists(path))
            {
                File.WriteAllText(path, JsonUtility.ToJson(new Source { Guid = guid, LocalFileId = localFileId }, true));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                created = true;
            }

            if ((created || forceReimport) && AssetImporter.GetAtPath(path) is VividMeshSdfImporter importer)
            {
                bool changed = false;
                if (importer.GenerateAsIfTwoSided != generateAsIfTwoSided)
                {
                    importer.GenerateAsIfTwoSided = generateAsIfTwoSided;
                    changed = true;
                }
                if (changed)
                    importer.SaveAndReimport();
                else if (forceReimport)
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            }

            var asset = AssetDatabase.LoadAssetAtPath<VividMeshSdfAsset>(path);
            return asset != null && asset.SourceMesh == mesh && asset.DistanceField != null ? asset : null;
        }
    }
}
