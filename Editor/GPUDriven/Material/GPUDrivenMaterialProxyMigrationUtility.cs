using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Editor.GPUDriven
{
    internal sealed class GPUDrivenMaterialProxyMigrationReport
    {
        public int LegacyProxyCount;
        public int MigratedProxyCount;
        public int ReboundRendererCount;
        public int ReboundPrefabCount;
        public int ReboundSceneCount;
        public int DeletedLegacyAssetCount;
        public readonly List<string> MigratedVgmatPaths = new();
        public readonly List<string> Warnings = new();

        public string FormatSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine(
                $"[VividRP] MaterialProxy Migration (.asset -> .vgmat): " +
                $"migrated {MigratedProxyCount}/{LegacyProxyCount} legacy proxy asset(s), " +
                $"rebound {ReboundRendererCount} MeshletRenderer(s) across {ReboundSceneCount} scene(s) and {ReboundPrefabCount} prefab(s), " +
                $"deleted {DeletedLegacyAssetCount} legacy asset(s).");
            if (Warnings.Count > 0)
            {
                sb.AppendLine($"  Warnings ({Warnings.Count}):");
                int max = Math.Min(Warnings.Count, 12);
                for (int i = 0; i < max; i++)
                    sb.AppendLine($"    - {Warnings[i]}");
                if (Warnings.Count > max)
                    sb.AppendLine($"    ... (+{Warnings.Count - max} more)");
            }

            return sb.ToString().TrimEnd();
        }
    }

    internal static class GPUDrivenMaterialProxyMigrationUtility
    {
        private const string MenuPath = "VividRP/GPUDriven/Migrate Legacy Material Proxies (.asset) to Declarative (.vgmat)";

        [MenuItem(MenuPath, false, 61)]
        private static void MigrateProjectMenu()
        {
            int choice = EditorUtility.DisplayDialogComplex(
                "Migrate Legacy Material Proxies to .vgmat",
                "Convert legacy GPUDrivenMaterialProxy (.asset) files under Assets/ to declarative .vgmat assets " +
                "and rebind MeshletRenderer references in open scenes and prefabs.\n\n" +
                "Choose whether to delete migrated legacy .asset files immediately or keep them for later Orphan Audit cleanup.",
                "Migrate & Keep Legacy .asset",
                "Cancel",
                "Migrate & Delete Legacy .asset");

            if (choice == 1)
                return;

            bool deleteLegacy = choice == 2;
            GPUDrivenMaterialProxyMigrationReport report = MigrateLegacyProxies(
                searchRootFolder: "Assets",
                rebindOpenScenes: true,
                rebindPrefabs: true,
                rebindSavedScenes: false,
                deleteMigratedLegacyAssets: deleteLegacy,
                slimMeshletRendererLegacyFields: false);
            string summary = report.FormatSummary();
            if (report.Warnings.Count > 0)
                Debug.LogWarning(summary);
            else
                Debug.Log(summary);
        }

        internal static bool MigrateSingleLegacyProxy(
            GPUDrivenMaterialProxy legacyProxy,
            bool rebindOpenScenes,
            bool rebindPrefabs,
            bool deleteLegacyAsset,
            out GPUDrivenMaterialProxy migratedProxy,
            out string vgmatPath,
            out string errorMessage)
        {
            migratedProxy = null;
            vgmatPath = string.Empty;
            errorMessage = string.Empty;

            if (legacyProxy == null)
            {
                errorMessage = "Legacy material proxy is null.";
                return false;
            }

            string legacyPath = AssetDatabase.GetAssetPath(legacyProxy);
            if (string.IsNullOrWhiteSpace(legacyPath))
            {
                errorMessage = $"Material proxy '{legacyProxy.name}' is not a persistent asset.";
                return false;
            }

            if (VividGPUDrivenMaterialImporter.IsDeclarativeProxyPath(legacyPath))
            {
                migratedProxy = legacyProxy;
                vgmatPath = legacyPath;
                return true;
            }

            var report = new GPUDrivenMaterialProxyMigrationReport { LegacyProxyCount = 1 };
            var legacyToDeclarative = new Dictionary<GPUDrivenMaterialProxy, GPUDrivenMaterialProxy>();
            var legacyGuidToDeclarativeGuid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var legacyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!TryMigrateProxyAsset(
                    legacyPath,
                    legacyProxy,
                    legacyToDeclarative,
                    legacyGuidToDeclarativeGuid,
                    legacyPaths,
                    report,
                    out migratedProxy,
                    out vgmatPath,
                    out errorMessage))
            {
                return false;
            }

            RemapMigratedParentGuids(report.MigratedVgmatPaths, legacyGuidToDeclarativeGuid);

            if (rebindOpenScenes)
                RebindOpenScenes(legacyToDeclarative, slimLegacyFields: false, report);
            if (rebindPrefabs)
                RebindPrefabs("Assets", legacyPaths, legacyToDeclarative, slimLegacyFields: false, report);

            if (deleteLegacyAsset && !string.Equals(legacyPath, vgmatPath, StringComparison.OrdinalIgnoreCase))
            {
                if (AssetDatabase.DeleteAsset(legacyPath))
                    report.DeletedLegacyAssetCount++;
            }

            return migratedProxy != null;
        }

        internal static GPUDrivenMaterialProxyMigrationReport MigrateLegacyProxies(
            string searchRootFolder = "Assets",
            bool rebindOpenScenes = true,
            bool rebindPrefabs = true,
            bool rebindSavedScenes = false,
            bool deleteMigratedLegacyAssets = false,
            bool slimMeshletRendererLegacyFields = false)
        {
            var report = new GPUDrivenMaterialProxyMigrationReport();
            if (string.IsNullOrWhiteSpace(searchRootFolder) || !AssetDatabase.IsValidFolder(searchRootFolder))
                return report;

            string normalizedRoot = searchRootFolder.Replace('\\', '/').TrimEnd('/');
            string[] searchFolders = { normalizedRoot };
            string[] proxyGuids = AssetDatabase.FindAssets($"t:{nameof(GPUDrivenMaterialProxy)}", searchFolders);

            var legacyEntries = new List<(string Path, GPUDrivenMaterialProxy Proxy)>();
            for (int i = 0; i < proxyGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(proxyGuids[i]).Replace('\\', '/');
                if (VividGPUDrivenMaterialImporter.IsDeclarativeProxyPath(path))
                    continue;
                if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                    continue;

                GPUDrivenMaterialProxy proxy = AssetDatabase.LoadAssetAtPath<GPUDrivenMaterialProxy>(path);
                if (proxy != null)
                    legacyEntries.Add((path, proxy));
            }

            report.LegacyProxyCount = legacyEntries.Count;
            if (legacyEntries.Count == 0)
                return report;

            var legacyToDeclarative = new Dictionary<GPUDrivenMaterialProxy, GPUDrivenMaterialProxy>();
            var legacyGuidToDeclarativeGuid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var migratedLegacyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < legacyEntries.Count; i++)
            {
                (string legacyPath, GPUDrivenMaterialProxy legacyProxy) = legacyEntries[i];
                if (!TryMigrateProxyAsset(
                        legacyPath,
                        legacyProxy,
                        legacyToDeclarative,
                        legacyGuidToDeclarativeGuid,
                        migratedLegacyPaths,
                        report,
                        out _,
                        out _,
                        out string error))
                {
                    if (!string.IsNullOrEmpty(error))
                        report.Warnings.Add(error);
                }
            }

            if (legacyToDeclarative.Count == 0)
                return report;

            RemapMigratedParentGuids(report.MigratedVgmatPaths, legacyGuidToDeclarativeGuid);

            if (rebindOpenScenes)
            {
                RebindOpenScenes(legacyToDeclarative, slimMeshletRendererLegacyFields, report);
            }

            if (rebindPrefabs)
            {
                RebindPrefabs(
                    normalizedRoot,
                    migratedLegacyPaths,
                    legacyToDeclarative,
                    slimMeshletRendererLegacyFields,
                    report);
            }

            if (rebindSavedScenes)
            {
                RebindSavedScenes(
                    normalizedRoot,
                    migratedLegacyPaths,
                    legacyToDeclarative,
                    slimMeshletRendererLegacyFields,
                    report);
            }

            if (deleteMigratedLegacyAssets && migratedLegacyPaths.Count > 0)
            {
                var pathsToDelete = new List<string>(migratedLegacyPaths);
                try
                {
                    AssetDatabase.StartAssetEditing();
                    for (int i = 0; i < pathsToDelete.Count; i++)
                    {
                        if (AssetDatabase.DeleteAsset(pathsToDelete[i]))
                            report.DeletedLegacyAssetCount++;
                        else
                            report.Warnings.Add($"Could not delete migrated legacy asset '{pathsToDelete[i]}'.");
                    }
                }
                finally
                {
                    AssetDatabase.StopAssetEditing();
                }
            }

            AssetDatabase.SaveAssets();
            return report;
        }

        private static bool TryMigrateProxyAsset(
            string legacyPath,
            GPUDrivenMaterialProxy legacyProxy,
            Dictionary<GPUDrivenMaterialProxy, GPUDrivenMaterialProxy> legacyToDeclarative,
            Dictionary<string, string> legacyGuidToDeclarativeGuid,
            HashSet<string> migratedLegacyPaths,
            GPUDrivenMaterialProxyMigrationReport report,
            out GPUDrivenMaterialProxy declarativeProxy,
            out string vgmatPath,
            out string errorMessage)
        {
            declarativeProxy = null;
            vgmatPath = ResolveTargetVgmatPath(legacyPath, legacyProxy);
            errorMessage = string.Empty;

            if (string.IsNullOrWhiteSpace(vgmatPath))
            {
                errorMessage = $"Could not resolve target .vgmat path for '{legacyPath}'.";
                return false;
            }

            string baseVtGuid = null;
            string normalVtGuid = null;
            string maskVtGuid = null;

            if (legacyProxy.TextureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture
                && !legacyProxy.HasPerLayerVirtualTextures
                && legacyProxy.SourceMaterial != null)
            {
                if (VividGPUDrivenMaterialImporter.ResolveAndBuildSingleLayerVtGuids(
                        legacyProxy.SourceMaterial,
                        skipIfUpToDate: true,
                        out string builtBase,
                        out string builtNormal,
                        out string builtMask,
                        createdVtPaths: null,
                        out _))
                {
                    if (!string.IsNullOrEmpty(builtBase)
                        || !string.IsNullOrEmpty(builtNormal)
                        || !string.IsNullOrEmpty(builtMask))
                    {
                        baseVtGuid = builtBase;
                        normalVtGuid = builtNormal;
                        maskVtGuid = builtMask;
                    }
                }
            }

            VividGPUDrivenMaterialImporter.Descriptor descriptor =
                VividGPUDrivenMaterialImporter.BuildDescriptorFromLegacyProxy(
                    legacyProxy,
                    baseVtGuid,
                    normalVtGuid,
                    maskVtGuid);

            VividGPUDrivenMaterialImporter.WriteDescriptorIfChanged(vgmatPath, descriptor, importSynchronously: true);
            declarativeProxy = AssetDatabase.LoadAssetAtPath<GPUDrivenMaterialProxy>(vgmatPath);
            if (declarativeProxy == null)
            {
                AssetDatabase.ImportAsset(
                    vgmatPath,
                    ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                declarativeProxy = AssetDatabase.LoadAssetAtPath<GPUDrivenMaterialProxy>(vgmatPath);
            }

            if (declarativeProxy == null)
            {
                errorMessage = $"Failed to import migrated declarative proxy '{vgmatPath}' from '{legacyPath}'.";
                return false;
            }

            legacyToDeclarative[legacyProxy] = declarativeProxy;
            string legacyGuid = AssetDatabase.AssetPathToGUID(legacyPath);
            string declarativeGuid = AssetDatabase.AssetPathToGUID(vgmatPath);
            if (!string.IsNullOrEmpty(legacyGuid) && !string.IsNullOrEmpty(declarativeGuid))
                legacyGuidToDeclarativeGuid[legacyGuid] = declarativeGuid;

            migratedLegacyPaths.Add(legacyPath);
            if (!report.MigratedVgmatPaths.Contains(vgmatPath))
                report.MigratedVgmatPaths.Add(vgmatPath);
            report.MigratedProxyCount++;
            return true;
        }

        private static string ResolveTargetVgmatPath(string legacyPath, GPUDrivenMaterialProxy legacyProxy)
        {
            if (legacyProxy.SourceMaterial != null)
            {
                string materialPath = AssetDatabase.GetAssetPath(legacyProxy.SourceMaterial);
                if (!string.IsNullOrEmpty(materialPath)
                    && materialPath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase))
                {
                    string canonicalPath = GPUDrivenMaterialProxyEditorUtility.ResolveProxyAssetPath(
                        legacyProxy.SourceMaterial,
                        null,
                        0);
                    if (!string.IsNullOrEmpty(canonicalPath))
                        return canonicalPath;
                }
            }

            return Path.ChangeExtension(legacyPath, "." + VividGPUDrivenMaterialImporter.Extension)?.Replace('\\', '/')
                   ?? string.Empty;
        }

        private static void RemapMigratedParentGuids(
            List<string> vgmatPaths,
            Dictionary<string, string> legacyGuidToDeclarativeGuid)
        {
            if (vgmatPaths == null || legacyGuidToDeclarativeGuid.Count == 0)
                return;

            for (int i = 0; i < vgmatPaths.Count; i++)
            {
                string vgmatPath = vgmatPaths[i];
                if (!VividGPUDrivenMaterialImporter.TryReadDescriptor(
                        vgmatPath,
                        out VividGPUDrivenMaterialImporter.Descriptor descriptor))
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(descriptor.ParentProxyGuid)
                    && legacyGuidToDeclarativeGuid.TryGetValue(descriptor.ParentProxyGuid, out string newParentGuid)
                    && !string.Equals(descriptor.ParentProxyGuid, newParentGuid, StringComparison.OrdinalIgnoreCase))
                {
                    descriptor.ParentProxyGuid = newParentGuid;
                    VividGPUDrivenMaterialImporter.WriteDescriptorIfChanged(vgmatPath, descriptor, importSynchronously: true);
                }
            }
        }

        private static void RebindOpenScenes(
            Dictionary<GPUDrivenMaterialProxy, GPUDrivenMaterialProxy> legacyToDeclarative,
            bool slimLegacyFields,
            GPUDrivenMaterialProxyMigrationReport report)
        {
            int sceneCount = SceneManager.sceneCount;
            for (int s = 0; s < sceneCount; s++)
            {
                Scene scene = SceneManager.GetSceneAt(s);
                if (!scene.IsValid() || !scene.isLoaded)
                    continue;

                int reboundInScene = 0;
                GameObject[] roots = scene.GetRootGameObjects();
                for (int r = 0; r < roots.Length; r++)
                {
                    MeshletRenderer[] renderers = roots[r].GetComponentsInChildren<MeshletRenderer>(includeInactive: true);
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        if (RebindRenderer(renderers[i], legacyToDeclarative, slimLegacyFields))
                            reboundInScene++;
                    }
                }

                if (reboundInScene > 0)
                {
                    EditorSceneManager.MarkSceneDirty(scene);
                    report.ReboundSceneCount++;
                    report.ReboundRendererCount += reboundInScene;
                }
            }
        }

        private static void RebindPrefabs(
            string searchRootFolder,
            HashSet<string> migratedLegacyPaths,
            Dictionary<GPUDrivenMaterialProxy, GPUDrivenMaterialProxy> legacyToDeclarative,
            bool slimLegacyFields,
            GPUDrivenMaterialProxyMigrationReport report)
        {
            string[] prefabGuids = AssetDatabase.FindAssets("t:Prefab", new[] { searchRootFolder });
            for (int i = 0; i < prefabGuids.Length; i++)
            {
                string prefabPath = AssetDatabase.GUIDToAssetPath(prefabGuids[i]).Replace('\\', '/');
                if (!HasDirectDependencyOnAny(prefabPath, migratedLegacyPaths))
                    continue;

                GameObject root = null;
                try
                {
                    root = PrefabUtility.LoadPrefabContents(prefabPath);
                    if (root == null)
                        continue;

                    int reboundInPrefab = 0;
                    MeshletRenderer[] renderers = root.GetComponentsInChildren<MeshletRenderer>(includeInactive: true);
                    for (int r = 0; r < renderers.Length; r++)
                    {
                        if (RebindRenderer(renderers[r], legacyToDeclarative, slimLegacyFields))
                            reboundInPrefab++;
                    }

                    if (reboundInPrefab > 0)
                    {
                        PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
                        report.ReboundPrefabCount++;
                        report.ReboundRendererCount += reboundInPrefab;
                    }
                }
                catch (Exception ex)
                {
                    report.Warnings.Add($"Failed to rebind prefab '{prefabPath}': {ex.Message}");
                }
                finally
                {
                    if (root != null)
                        PrefabUtility.UnloadPrefabContents(root);
                }
            }
        }

        private static void RebindSavedScenes(
            string searchRootFolder,
            HashSet<string> migratedLegacyPaths,
            Dictionary<GPUDrivenMaterialProxy, GPUDrivenMaterialProxy> legacyToDeclarative,
            bool slimLegacyFields,
            GPUDrivenMaterialProxyMigrationReport report)
        {
            var openScenePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                Scene openScene = SceneManager.GetSceneAt(s);
                if (openScene.IsValid() && !string.IsNullOrEmpty(openScene.path))
                    openScenePaths.Add(openScene.path.Replace('\\', '/'));
            }

            string[] sceneGuids = AssetDatabase.FindAssets("t:Scene", new[] { searchRootFolder });
            for (int i = 0; i < sceneGuids.Length; i++)
            {
                string scenePath = AssetDatabase.GUIDToAssetPath(sceneGuids[i]).Replace('\\', '/');
                if (openScenePaths.Contains(scenePath))
                    continue;
                if (!HasDirectDependencyOnAny(scenePath, migratedLegacyPaths))
                    continue;

                Scene openedScene = default;
                try
                {
                    openedScene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                    int reboundInScene = 0;
                    GameObject[] roots = openedScene.GetRootGameObjects();
                    for (int r = 0; r < roots.Length; r++)
                    {
                        MeshletRenderer[] renderers = roots[r].GetComponentsInChildren<MeshletRenderer>(includeInactive: true);
                        for (int k = 0; k < renderers.Length; k++)
                        {
                            if (RebindRenderer(renderers[k], legacyToDeclarative, slimLegacyFields))
                                reboundInScene++;
                        }
                    }

                    if (reboundInScene > 0)
                    {
                        EditorSceneManager.SaveScene(openedScene);
                        report.ReboundSceneCount++;
                        report.ReboundRendererCount += reboundInScene;
                    }
                }
                catch (Exception ex)
                {
                    report.Warnings.Add($"Failed to rebind saved scene '{scenePath}': {ex.Message}");
                }
                finally
                {
                    if (openedScene.IsValid())
                        EditorSceneManager.CloseScene(openedScene, removeScene: true);
                }
            }
        }

        private static bool HasDirectDependencyOnAny(string assetPath, HashSet<string> candidatePaths)
        {
            string[] deps = AssetDatabase.GetDependencies(assetPath, recursive: false);
            for (int i = 0; i < deps.Length; i++)
            {
                if (candidatePaths.Contains(deps[i].Replace('\\', '/')))
                    return true;
            }

            return false;
        }

        private static bool RebindRenderer(
            MeshletRenderer renderer,
            Dictionary<GPUDrivenMaterialProxy, GPUDrivenMaterialProxy> legacyToDeclarative,
            bool slimLegacyFields)
        {
            if (renderer == null)
                return false;

            IReadOnlyList<GPUDrivenMaterialProxy> existingProxies = renderer.materialProxies;
            if (existingProxies == null || existingProxies.Count == 0)
                return false;

            bool anyChanged = false;
            var updatedProxies = new GPUDrivenMaterialProxy[existingProxies.Count];
            for (int i = 0; i < existingProxies.Count; i++)
            {
                GPUDrivenMaterialProxy current = existingProxies[i];
                if (current != null && legacyToDeclarative.TryGetValue(current, out GPUDrivenMaterialProxy replacement))
                {
                    updatedProxies[i] = replacement;
                    anyChanged = true;
                }
                else
                {
                    updatedProxies[i] = current;
                }
            }

            if (!anyChanged)
                return false;

            Undo.RecordObject(renderer, "Migrate Material Proxy References to .vgmat");
            renderer.SetMaterialProxies(updatedProxies);
            if (slimLegacyFields)
                renderer.ClearLegacyReferences();
            EditorUtility.SetDirty(renderer);
            VividMeshletRendererDatabase.instance.UpdateRendererData(renderer);
            return true;
        }
    }
}
