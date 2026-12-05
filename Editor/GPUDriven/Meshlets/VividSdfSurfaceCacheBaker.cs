using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.RenderPass.Core;
using Object = UnityEngine.Object;

namespace VividRP.Editor.GPUDriven.Meshlets
{
    public static class VividSdfSurfaceCacheBaker
    {
        private const GraphicsFormat AlbedoDepthFormat = GraphicsFormat.R16G16B16A16_SFloat;
        private const GraphicsFormat NormalFormat = GraphicsFormat.R8G8B8A8_UNorm;
        private static readonly int BaseMap = Shader.PropertyToID("_CardBaseMap");
        private static readonly int BaseMapST = Shader.PropertyToID("_CardBaseMapST");
        private static readonly int BaseColor = Shader.PropertyToID("_CardBaseColor");
        private static readonly int MetallicMap = Shader.PropertyToID("_CardMetallicMap");
        private static readonly int Metallic = Shader.PropertyToID("_CardMetallic");
        private static readonly int MinAndFace = Shader.PropertyToID("_CardMinAndFace");
        private static readonly int InverseExtent = Shader.PropertyToID("_CardInverseExtent");
        private static readonly int AlphaCutoff = Shader.PropertyToID("_CardAlphaCutoff");

        /// <summary>Mesh-space capture bounds. Faces are -X, +X, -Y, +Y, -Z, +Z.</summary>
        public readonly struct LocalCardCapture
        {
            public Mesh Mesh { get; }
            public Material Material { get; }
            public Bounds Bounds { get; }
            public int Face { get; }

            public LocalCardCapture(Mesh mesh, Material material, Bounds bounds, int face)
            {
                Mesh = mesh;
                Material = material;
                Bounds = bounds;
                Face = face;
            }
        }

        [MenuItem("Assets/Create/VividRP/SDF Surface Cache from Selection")]
        private static void BakeSelection()
        {
            var renderers = Selection.gameObjects.SelectMany(root => root.GetComponentsInChildren<MeshletRenderer>()).ToArray();
            if (renderers.Length == 0)
                throw new InvalidOperationException("Select GameObjects with MeshletRenderer and baked Mesh SDFs.");
            var scene = renderers[0].gameObject.scene;
            if (renderers.Any(renderer => renderer.gameObject.scene != scene))
                throw new InvalidOperationException("Bake the renderers in one scene at a time.");
            Selection.activeObject = BakeScene(scene, renderers);
        }

        [MenuItem("VividRP/Lighting/Bake Active Scene Surface Cache")]
        private static void BakeActiveScene()
        {
            var scene = SceneManager.GetActiveScene();
            var renderers = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MeshletRenderer>()).ToArray();
            Selection.activeObject = BakeScene(scene, renderers);
        }

        [MenuItem("VividRP/Lighting/Migrate Active Scene Surface Cache")]
        private static void MigrateActiveScene()
        {
            var scene = SceneManager.GetActiveScene();
            var settings = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Volume>(true))
                .Where(volume => volume.sharedProfile != null)
                .Select(volume => volume.sharedProfile.TryGet<LumenIndirectDiffuse>(out var gi) ? gi : null)
                .Where(gi => gi != null && gi.surfaceCache.value != null).Distinct().ToArray();
            var caches = settings.Select(gi => gi.surfaceCache.value).Where(cache => cache.IsUsable).Distinct().ToArray();
            var cache = Selection.activeObject as VividSdfSurfaceCache;
            if (cache == null && caches.Length == 1)
                cache = caches[0];
            if (cache == null || !cache.IsUsable)
                throw new InvalidOperationException("Select a usable baked cache, or use a scene with one legacy Volume cache.");

            string source = AssetDatabase.GetAssetPath(cache);
            string folder = EnsureSceneCacheFolder(scene.path);
            if (!source.StartsWith(folder + "/", StringComparison.Ordinal))
            {
                // Keep the baked asset's GUID so any scene that already shares it still resolves it.
                string destination = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + Path.GetFileName(source));
                string error = AssetDatabase.MoveAsset(source, destination);
                if (!string.IsNullOrEmpty(error))
                    throw new InvalidOperationException(error);
            }
            BindSceneCache(scene, cache);
            foreach (var gi in settings)
            {
                if (gi.surfaceCache.value != cache)
                    continue;
                Undo.RecordObject(gi, "Remove Legacy Volume Surface Cache");
                gi.surfaceCache.value = null;
                gi.surfaceCache.overrideState = false;
                EditorUtility.SetDirty(gi);
            }
            Selection.activeObject = cache;
        }

        private static VividSdfSurfaceCache BakeScene(Scene scene, IReadOnlyList<MeshletRenderer> renderers)
        {
            var folder = EnsureSceneCacheFolder(scene.path);
            string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/Surface Cache.asset");
            var autoLocalCards = BuildAutomaticLocalCards(renderers);
            var cache = Bake(renderers, path, 64, autoLocalCards, prioritizeWithinSliceLimit: true);
            BindSceneCache(scene, cache);
            return cache;
        }

        internal static bool TryBakeScene(
            Scene scene,
            IReadOnlyList<MeshletRenderer> renderers,
            out VividSdfSurfaceCache cache,
            out VividSdfSceneSurfaceCache binding,
            out string warning)
        {
            cache = null;
            binding = null;
            warning = null;

            if (!scene.IsValid() || !scene.isLoaded)
            {
                warning = "Active scene is not valid or loaded; skipped automatic VividSdfSceneSurfaceCache creation.";
                return false;
            }

            if (string.IsNullOrEmpty(scene.path) || !scene.path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            {
                warning = "Save the scene before baking to automatically create a VividSdfSceneSurfaceCache.";
                return false;
            }

            var entries = CollectEntries(renderers, out _, out _);
            if (entries.Count == 0)
            {
                warning = "No eligible opaque StandardLit/StandardLitSlab MeshletRenderers with baked Mesh SDFs were found; skipped VividSdfSceneSurfaceCache creation.";
                return false;
            }

            var folder = EnsureSceneCacheFolder(scene.path);
            string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/Surface Cache.asset");
            var autoLocalCards = BuildAutomaticLocalCards(renderers);
            cache = Bake(renderers, path, 64, autoLocalCards, prioritizeWithinSliceLimit: true);
            binding = BindSceneCache(scene, cache);
            return true;
        }

        public static string EnsureSceneCacheFolder(string scenePath)
        {
            if (string.IsNullOrEmpty(scenePath) || !scenePath.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Save the scene before creating its Surface Cache folder.", nameof(scenePath));
            int slash = scenePath.LastIndexOf('/');
            string parent = scenePath.Substring(0, slash);
            string sceneFolder = parent + "/" + Path.GetFileNameWithoutExtension(scenePath);
            if (!AssetDatabase.IsValidFolder(sceneFolder))
                AssetDatabase.CreateFolder(parent, Path.GetFileName(sceneFolder));
            string folder = sceneFolder + "/SurfaceCache";
            if (!AssetDatabase.IsValidFolder(folder))
                AssetDatabase.CreateFolder(sceneFolder, "SurfaceCache");
            if (!AssetDatabase.IsValidFolder(folder))
                throw new IOException("Could not create " + folder);
            return folder;
        }

        public static VividSdfSceneSurfaceCache BindSceneCache(Scene scene, VividSdfSurfaceCache cache)
        {
            if (!scene.IsValid() || !scene.isLoaded || cache == null || !cache.IsUsable)
                throw new ArgumentException("A loaded scene and a usable baked Surface Cache are required.");
            var bindings = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<VividSdfSceneSurfaceCache>(true)).ToArray();
            VividSdfSceneSurfaceCache binding = bindings.Length > 0 ? bindings[0] : null;
            if (bindings.Length > 1)
                Debug.LogWarning($"[VividRP] Scene '{scene.name}' has {bindings.Length} VividSdfSceneSurfaceCache components; updating '{binding.name}'.", binding);
            if (binding == null)
            {
                var owner = new GameObject("Vivid Scene Surface Cache");
                SceneManager.MoveGameObjectToScene(owner, scene);
                Undo.RegisterCreatedObjectUndo(owner, "Add Scene Surface Cache");
                binding = Undo.AddComponent<VividSdfSceneSurfaceCache>(owner);
            }
            Undo.RecordObject(binding, "Assign Scene Surface Cache");
            binding.Cache = cache;
            EditorSceneManager.MarkSceneDirty(scene);
            return binding;
        }

        public static VividSdfSurfaceCache Bake(IReadOnlyList<MeshletRenderer> renderers, string path, int resolution = 64)
        {
            return Bake(renderers, path, resolution, Array.Empty<LocalCardCapture>());
        }

        /// <summary>Adds one local capture in mesh space. Faces are -X, +X, -Y, +Y, -Z, +Z.</summary>
        public static VividSdfSurfaceCache Bake(IReadOnlyList<MeshletRenderer> renderers, string path, int resolution,
            MeshletRenderer localCardRenderer, Bounds localCardBounds, int localCardFace)
        {
            if (localCardRenderer == null)
                return Bake(renderers, path, resolution);
            if (localCardRenderer.sourceMaterials.Count != 1)
                throw new ArgumentException("A local card needs a renderer with one material.", nameof(localCardRenderer));
            return Bake(renderers, path, resolution, new[]
            {
                new LocalCardCapture(localCardRenderer.sourceMesh, localCardRenderer.sourceMaterials[0], localCardBounds, localCardFace)
            });
        }

        public static VividSdfSurfaceCache Bake(IReadOnlyList<MeshletRenderer> renderers, string path, int resolution,
            IReadOnlyList<LocalCardCapture> localCards)
        {
            return Bake(renderers, path, resolution, localCards, prioritizeWithinSliceLimit: false);
        }

        public static VividSdfSurfaceCache Bake(IReadOnlyList<MeshletRenderer> renderers, string path, int resolution,
            IReadOnlyList<LocalCardCapture> localCards, bool prioritizeWithinSliceLimit)
        {
            if (localCards == null)
                throw new ArgumentNullException(nameof(localCards));
            if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || AssetDatabase.LoadMainAssetAtPath(path) != null)
                throw new ArgumentException("Choose an unused .asset path for the surface cache.", nameof(path));

            var shader = Shader.Find("Hidden/VividRP/SDF Surface Card Capture");
            if (shader == null || !shader.isSupported || !SystemInfo.supports2DArrayTextures || !SystemInfo.supportsAsyncGPUReadback
                || SystemInfo.supportedRenderTargetCount < 2)
                throw new InvalidOperationException("Surface cards require MRT raster capture and texture array readback.");

            var entries = CollectEntries(renderers, out var scores, out var submeshMaterials);
            int maxEntries = (SystemInfo.maxTextureArraySlices - localCards.Count) / VividSdfSurfaceCache.CardsPerMesh;
            if (prioritizeWithinSliceLimit && maxEntries > 0 && entries.Count > maxEntries)
            {
                int totalEntries = entries.Count;
                int[] selectedIndices = SelectIndicesWithinLimit(entries, scores, localCards, maxEntries);
                var filteredEntries = new List<VividSdfSurfaceCache.Entry>(selectedIndices.Length);
                var filteredMaterials = new List<Material[]>(selectedIndices.Length);
                for (int i = 0; i < selectedIndices.Length; i++)
                {
                    int idx = selectedIndices[i];
                    filteredEntries.Add(entries[idx]);
                    filteredMaterials.Add(submeshMaterials[idx]);
                }
                entries = filteredEntries;
                submeshMaterials = filteredMaterials;
                Debug.LogWarning(
                    $"[VividRP] Scene has {totalEntries} eligible Surface Cache mesh/material pairs ({totalEntries * VividSdfSurfaceCache.CardsPerMesh} slices), " +
                    $"exceeding the GPU Texture2DArray limit of {SystemInfo.maxTextureArraySlices} slices. " +
                    $"Prioritized top {entries.Count} entries by world-space surface area; remaining SDFs still provide occlusion.");
            }
            int baseSlices = entries.Count * VividSdfSurfaceCache.CardsPerMesh;
            int sliceCount = checked(baseSlices + localCards.Count);
            if (baseSlices == 0 || sliceCount > SystemInfo.maxTextureArraySlices)
                throw new InvalidOperationException($"Surface cache needs a supported number of array slices, found {sliceCount}.");

            var cards = new VividSdfSurfaceCache.LocalCard[localCards.Count];
            for (int i = 0; i < cards.Length; i++)
            {
                var card = localCards[i];
                int entry = entries.FindIndex(item => item.Mesh == card.Mesh && item.Material == card.Material);
                if (entry < 0 || (uint)card.Face >= VividSdfSurfaceCache.CardsPerMesh
                    || !VividSdfSurfaceCache.IsValidLocalCardBounds(card.Bounds))
                    throw new ArgumentException($"Local card {i} needs an eligible mesh and material, a face from 0 to 5 and finite mesh-space bounds.", nameof(localCards));
                cards[i] = new VividSdfSurfaceCache.LocalCard { EntryIndex = entry, Bounds = card.Bounds, Face = card.Face };
            }

            resolution = Mathf.Clamp(resolution, 16, 128);
            var albedo = new Texture2DArray(resolution, resolution, sliceCount, AlbedoDepthFormat, TextureCreationFlags.None)
                { name = "Surface Card Albedo and Depth", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var normal = new Texture2DArray(resolution, resolution, sliceCount, NormalFormat, TextureCreationFlags.None)
                { name = "Surface Card Normal and Coverage", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            var cache = ScriptableObject.CreateInstance<VividSdfSurfaceCache>();
            try
            {
                Capture(entries, submeshMaterials, shader, resolution, albedo, normal, cards);
                cache.Initialize(entries.ToArray(), albedo, normal, cards);
                AssetDatabase.CreateAsset(cache, path);
                AssetDatabase.AddObjectToAsset(albedo, cache);
                AssetDatabase.AddObjectToAsset(normal, cache);
                AssetDatabase.SaveAssetIfDirty(cache);
                return cache;
            }
            catch
            {
                if (AssetDatabase.Contains(cache))
                    AssetDatabase.DeleteAsset(path);
                if (albedo != null)
                    Object.DestroyImmediate(albedo);
                if (normal != null)
                    Object.DestroyImmediate(normal);
                if (cache != null)
                    Object.DestroyImmediate(cache);
                throw;
            }
        }

        public static void Recapture(VividSdfSurfaceCache cache)
        {
            if (cache == null || !cache.IsUsable)
                throw new ArgumentException("A usable surface cache is required.", nameof(cache));
            var shader = Shader.Find("Hidden/VividRP/SDF Surface Card Capture");
            if (shader == null) throw new InvalidOperationException("Surface card capture shader unavailable.");
            cache.GetRecaptureData(out var entries, out var cards, out var albedo, out var normals);
            Capture(new List<VividSdfSurfaceCache.Entry>(entries), null, shader, albedo.width, albedo, normals, cards);
            cache.MarkOriginalNormalsCaptured();
            EditorUtility.SetDirty(albedo);
            EditorUtility.SetDirty(normals);
            EditorUtility.SetDirty(cache);
            AssetDatabase.SaveAssetIfDirty(cache);
        }

        private static bool IsSupportedSurfaceCacheMaterial(Material material)
        {
            return material != null && material.shader != null
                && (material.shader.name == "VividRP/Material/Archived/StandardLit (Archived)"
                    || material.shader.name == "VividRP/Material/StandardLitSlab")
                && (!material.HasProperty("_Surface") || material.GetFloat("_Surface") == 0f);
        }

        internal static List<LocalCardCapture> BuildAutomaticLocalCards(
            IReadOnlyList<MeshletRenderer> renderers,
            int maxTotalLocalCards = 192,
            int maxCardsPerMesh = 12,
            float minWorldExtentMeters = 2.0f)
        {
            var result = new List<LocalCardCapture>();
            if (renderers == null || renderers.Count == 0 || maxTotalLocalCards <= 0)
                return result;

            var entries = CollectEntries(renderers, out var scores, out var submeshMaterials, out var maxWorldScales, out var maxWorldExtents, out var staticMeshes);
            if (entries.Count == 0)
                return result;

            int maxSlices = SystemInfo.maxTextureArraySlices;
            int baseSlices = entries.Count * VividSdfSurfaceCache.CardsPerMesh;
            int budget = baseSlices < maxSlices
                ? Math.Min(maxTotalLocalCards, maxSlices - baseSlices)
                : Math.Min(maxTotalLocalCards, Math.Max(0, maxSlices / 8));
            if (budget <= 0)
                return result;

            // Only build inner LocalCards for large multi-meter meshes (sorted by total world surface area).
            var candidateIndices = new List<int>();
            for (int i = 0; i < entries.Count; i++)
            {
                if (maxWorldExtents[i] >= minWorldExtentMeters)
                    candidateIndices.Add(i);
            }
            candidateIndices.Sort((a, b) => scores[b].CompareTo(scores[a]));

            var ranked = new List<(LocalCardCapture card, double priority)>();
            int inspectLimit = Math.Min(candidateIndices.Count, 48);
            for (int k = 0; k < inspectLimit; k++)
            {
                int idx = candidateIndices[k];
                var entry = entries[idx];
                double scoreWeight = Math.Sqrt(Math.Max(scores[idx], 1.0));
                var staticMesh = staticMeshes[idx];
                if (staticMesh != null && staticMesh.LocalCards.Count > 0)
                {
                    int prebakedCount = Math.Min(staticMesh.LocalCards.Count, maxCardsPerMesh);
                    for (int g = 0; g < prebakedCount; g++)
                    {
                        var card = staticMesh.LocalCards[g];
                        ranked.Add((new LocalCardCapture(entry.Mesh, entry.Material, card.Bounds, card.Face),
                            card.WeightedCoverage * scoreWeight));
                    }
                    continue;
                }

                var mats = submeshMaterials[idx];
                bool[] submeshTwoSided = null;
                if (mats != null && mats.Length > 0)
                {
                    submeshTwoSided = new bool[mats.Length];
                    for (int m = 0; m < mats.Length; m++)
                        submeshTwoSided[m] = mats[m] != null && mats[m].HasProperty("_Cull") && mats[m].GetFloat("_Cull") == 0f;
                }

                var generated = VividMeshCardBuilder.BuildInnerLocalCards(
                    entry.Mesh, entry.Bounds, maxWorldScales[idx], submeshTwoSided,
                    generateAsIfTwoSided: false, maxLumenMeshCards: maxCardsPerMesh);
                for (int g = 0; g < generated.Count; g++)
                {
                    var card = generated[g];
                    ranked.Add((new LocalCardCapture(entry.Mesh, entry.Material, card.Bounds, card.Face),
                        card.WeightedCoverage * scoreWeight));
                }
            }

            ranked.Sort((a, b) => b.priority.CompareTo(a.priority));
            int keep = Math.Min(budget, ranked.Count);
            for (int i = 0; i < keep; i++)
                result.Add(ranked[i].card);
            return result;
        }

        private static List<VividSdfSurfaceCache.Entry> CollectEntries(
            IReadOnlyList<MeshletRenderer> renderers,
            out List<double> scores,
            out List<Material[]> submeshMaterials)
        {
            return CollectEntries(renderers, out scores, out submeshMaterials, out _, out _, out _);
        }

        private static List<VividSdfSurfaceCache.Entry> CollectEntries(
            IReadOnlyList<MeshletRenderer> renderers,
            out List<double> scores,
            out List<Material[]> submeshMaterials,
            out List<float> maxWorldScales,
            out List<float> maxWorldExtents,
            out List<VividStaticMesh> staticMeshes)
        {
            var indexByKey = new Dictionary<(Mesh, Material), int>();
            var entries = new List<VividSdfSurfaceCache.Entry>();
            scores = new List<double>();
            submeshMaterials = new List<Material[]>();
            maxWorldScales = new List<float>();
            maxWorldExtents = new List<float>();
            staticMeshes = new List<VividStaticMesh>();
            for (int i = 0; i < renderers.Count; i++)
            {
                var renderer = renderers[i];
                if (renderer == null || renderer.meshSdf == null || renderer.sourceMaterials.Count == 0)
                    continue;
                var mesh = renderer.sourceMesh;
                if (mesh == null)
                    continue;

                var sourceMaterials = renderer.sourceMaterials;
                Material primaryMaterial = null;
                for (int m = 0; m < sourceMaterials.Count; m++)
                {
                    if (IsSupportedSurfaceCacheMaterial(sourceMaterials[m]))
                    {
                        primaryMaterial = sourceMaterials[m];
                        break;
                    }
                }
                if (primaryMaterial == null)
                    continue;

                Vector3 lossy = renderer.transform.lossyScale;
                float worldScale = Mathf.Max(Mathf.Abs(lossy.x), Mathf.Max(Mathf.Abs(lossy.y), Mathf.Abs(lossy.z)));
                Vector3 meshSize = mesh.bounds.size;
                float worldExtent = Mathf.Max(
                    Mathf.Abs(meshSize.x * lossy.x),
                    Mathf.Max(Mathf.Abs(meshSize.y * lossy.y), Mathf.Abs(meshSize.z * lossy.z)));

                double area = ComputeWorldBoundsSurfaceArea(mesh.bounds, lossy);
                var key = (mesh, primaryMaterial);
                if (indexByKey.TryGetValue(key, out int existingIndex))
                {
                    scores[existingIndex] += area;
                    if (worldScale > maxWorldScales[existingIndex]) maxWorldScales[existingIndex] = worldScale;
                    if (worldExtent > maxWorldExtents[existingIndex]) maxWorldExtents[existingIndex] = worldExtent;
                    if (renderer.staticMesh != null
                        && (staticMeshes[existingIndex] == null || staticMeshes[existingIndex].LocalCards.Count == 0))
                    {
                        staticMeshes[existingIndex] = renderer.staticMesh;
                    }
                    continue;
                }

                var mats = new Material[sourceMaterials.Count];
                for (int m = 0; m < sourceMaterials.Count; m++)
                    mats[m] = sourceMaterials[m];

                var bounds = mesh.bounds;
                bounds.Expand(0.002f);
                indexByKey.Add(key, entries.Count);
                entries.Add(new VividSdfSurfaceCache.Entry { Mesh = mesh, Material = primaryMaterial, Bounds = bounds });
                scores.Add(area);
                submeshMaterials.Add(mats);
                maxWorldScales.Add(worldScale);
                maxWorldExtents.Add(worldExtent);
                staticMeshes.Add(renderer.staticMesh);
            }
            return entries;
        }

        internal static double ComputeWorldBoundsSurfaceArea(Bounds meshBounds, Vector3 lossyScale)
        {
            Vector3 size = meshBounds.size;
            double sx = Math.Abs((double)size.x * lossyScale.x);
            double sy = Math.Abs((double)size.y * lossyScale.y);
            double sz = Math.Abs((double)size.z * lossyScale.z);
            double area = 2.0 * (sx * sy + sy * sz + sz * sx);
            return double.IsFinite(area) && area > 0.0 ? area : 0.0;
        }

        internal static List<VividSdfSurfaceCache.Entry> SelectEntriesWithinLimit(
            IReadOnlyList<VividSdfSurfaceCache.Entry> entries,
            IReadOnlyList<double> scores,
            IReadOnlyList<LocalCardCapture> localCards,
            int maxEntries)
        {
            int[] selectedIndices = SelectIndicesWithinLimit(entries, scores, localCards, maxEntries);
            var selected = new List<VividSdfSurfaceCache.Entry>(selectedIndices.Length);
            for (int i = 0; i < selectedIndices.Length; i++)
                selected.Add(entries[selectedIndices[i]]);
            return selected;
        }

        private static int[] SelectIndicesWithinLimit(
            IReadOnlyList<VividSdfSurfaceCache.Entry> entries,
            IReadOnlyList<double> scores,
            IReadOnlyList<LocalCardCapture> localCards,
            int maxEntries)
        {
            if (entries.Count <= maxEntries)
            {
                var all = new int[entries.Count];
                for (int i = 0; i < all.Length; i++) all[i] = i;
                return all;
            }

            var required = new HashSet<(Mesh, Material)>();
            if (localCards != null)
            {
                for (int i = 0; i < localCards.Count; i++)
                    required.Add((localCards[i].Mesh, localCards[i].Material));
            }

            var indices = new int[entries.Count];
            for (int i = 0; i < indices.Length; i++)
                indices[i] = i;

            Array.Sort(indices, (left, right) =>
            {
                bool leftReq = required.Contains((entries[left].Mesh, entries[left].Material));
                bool rightReq = required.Contains((entries[right].Mesh, entries[right].Material));
                if (leftReq != rightReq)
                    return leftReq ? -1 : 1;
                int cmp = scores[right].CompareTo(scores[left]);
                return cmp != 0 ? cmp : left.CompareTo(right);
            });

            int keepCount = Math.Max(0, Math.Min(maxEntries, indices.Length));
            var selected = new int[keepCount];
            Array.Copy(indices, selected, keepCount);
            return selected;
        }

        private static void Capture(List<VividSdfSurfaceCache.Entry> entries, List<Material[]> submeshMaterials, Shader shader,
            int resolution, Texture2DArray albedo, Texture2DArray normal, VividSdfSurfaceCache.LocalCard[] localCards)
        {
            var albedoTarget = RenderTexture.GetTemporary(new RenderTextureDescriptor(resolution, resolution, AlbedoDepthFormat, 24));
            var normalTarget = RenderTexture.GetTemporary(new RenderTextureDescriptor(resolution, resolution, NormalFormat, 0));
            var capture = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            using var cmd = new CommandBuffer { name = "Bake SDF Surface Cards" };
            var targets = new RenderTargetIdentifier[] { albedoTarget, normalTarget };
            var properties = new MaterialPropertyBlock();
            try
            {
                for (int entryIndex = 0; entryIndex < entries.Count; entryIndex++)
                {
                    var entry = entries[entryIndex];
                    var materials = submeshMaterials != null && entryIndex < submeshMaterials.Count
                        ? submeshMaterials[entryIndex]
                        : null;
                    for (int face = 0; face < VividSdfSurfaceCache.CardsPerMesh; face++)
                        CaptureCard(entry.Mesh, entry.Material, materials, entry.Bounds, face, entryIndex * VividSdfSurfaceCache.CardsPerMesh + face);
                }
                int firstLocalSlice = entries.Count * VividSdfSurfaceCache.CardsPerMesh;
                for (int i = 0; i < localCards.Length; i++)
                {
                    var card = localCards[i];
                    var entry = entries[card.EntryIndex];
                    var materials = submeshMaterials != null && card.EntryIndex < submeshMaterials.Count
                        ? submeshMaterials[card.EntryIndex]
                        : null;
                    CaptureCard(entry.Mesh, entry.Material, materials, card.Bounds, card.Face, firstLocalSlice + i);
                }
                Graphics.ExecuteCommandBuffer(cmd);
                var albedoReadback = AsyncGPUReadback.Request(albedo, 0);
                var normalReadback = AsyncGPUReadback.Request(normal, 0);
                albedoReadback.WaitForCompletion();
                normalReadback.WaitForCompletion();
                if (albedoReadback.hasError || normalReadback.hasError
                    || albedoReadback.layerCount != albedo.depth || normalReadback.layerCount != normal.depth)
                    throw new InvalidOperationException("Could not read back all captured surface cards.");

                for (int slice = 0; slice < albedo.depth; slice++)
                {
                    albedo.SetPixelData(albedoReadback.GetData<ushort>(slice), 0, slice);
                    normal.SetPixelData(normalReadback.GetData<Color32>(slice), 0, slice);
                }
                albedo.Apply(false, false);
                normal.Apply(false, false);
            }
            finally
            {
                Object.DestroyImmediate(capture);
                RenderTexture.ReleaseTemporary(albedoTarget);
                RenderTexture.ReleaseTemporary(normalTarget);
            }

            void CaptureCard(Mesh mesh, Material fallbackMaterial, Material[] materials, Bounds bounds, int face, int slice)
            {
                var size = bounds.size;
                var min = bounds.min;
                properties.SetVector(InverseExtent, new Vector4(1f / size.x, 1f / size.y, 1f / size.z, 0f));
                properties.SetVector(MinAndFace, new Vector4(min.x, min.y, min.z, face));
                cmd.SetRenderTarget(targets, albedoTarget);
                cmd.SetViewport(new Rect(0f, 0f, resolution, resolution));
                cmd.DisableScissorRect();
                cmd.ClearRenderTarget(true, true, Color.clear);
                int subMeshCount = Math.Max(1, mesh.subMeshCount);
                if (materials != null && materials.Length > 1 && subMeshCount > 1)
                {
                    int count = Math.Min(subMeshCount, materials.Length);
                    for (int subMesh = 0; subMesh < count; subMesh++)
                    {
                        var mat = materials[subMesh];
                        if (!IsSupportedSurfaceCacheMaterial(mat))
                            continue;
                        SetMaterialProperties(mat, properties);
                        cmd.DrawMesh(mesh, Matrix4x4.identity, capture, subMesh, 0, properties);
                    }
                }
                else
                {
                    SetMaterialProperties(fallbackMaterial, properties);
                    for (int subMesh = 0; subMesh < subMeshCount; subMesh++)
                        cmd.DrawMesh(mesh, Matrix4x4.identity, capture, subMesh, 0, properties);
                }
                cmd.CopyTexture(albedoTarget, 0, 0, albedo, slice, 0);
                cmd.CopyTexture(normalTarget, 0, 0, normal, slice, 0);
            }
        }

        private static void SetMaterialProperties(Material material, MaterialPropertyBlock properties)
        {
            var tiling = material.GetTextureScale("_BaseMap");
            var offset = material.GetTextureOffset("_BaseMap");
            var color = GPUDrivenMaterialCompiler.ConvertMaterialColorForGPU(material.GetColor("_BaseColor"));
            properties.SetVector(BaseColor, new Vector4(color.x, color.y, color.z, color.w));
            properties.SetVector(BaseMapST, new Vector4(tiling.x, tiling.y, offset.x, offset.y));
            properties.SetTexture(BaseMap, material.GetTexture("_BaseMap") ?? Texture2D.whiteTexture);

            bool rmo = material.IsKeywordEnabled("_RMOMAP");
            bool legacy = material.IsKeywordEnabled("_METALLICSPECGLOSSMAP");
            var map = rmo ? material.GetTexture("_RMOMap") : legacy ? material.GetTexture("_MetallicGlossMap") : null;
            properties.SetTexture(MetallicMap, map ?? Texture2D.whiteTexture);
            properties.SetVector(Metallic, new Vector4(material.GetFloat("_Metallic"),
                material.GetFloat("_MetallicRemapMin"), material.GetFloat("_MetallicRemapMax"),
                rmo ? 1f : legacy ? 2f : 0f));
            bool alphaClip = material.HasProperty("_AlphaClip") && material.GetFloat("_AlphaClip") > 0.5f;
            float cutoff = alphaClip && material.HasProperty("_Cutoff") ? material.GetFloat("_Cutoff") : -1f;
            properties.SetFloat(AlphaCutoff, cutoff);
        }
    }
}
