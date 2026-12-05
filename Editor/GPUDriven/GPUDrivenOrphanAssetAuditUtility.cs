using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Editor.GPUDriven.Meshlets;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using Object = UnityEngine.Object;

namespace VividRP.Editor.GPUDriven
{
    internal sealed class GPUDrivenOrphanAuditReport
    {
        public readonly List<string> OrphanMeshletCollections = new();
        public readonly List<string> OrphanMaterialProxies = new();
        public readonly List<string> OrphanVirtualTextures = new();
        public readonly List<string> LegacyAssetStreamFiles = new();
        public long ReclaimableBytes;

        public int TotalOrphanCount =>
            OrphanMeshletCollections.Count
            + OrphanMaterialProxies.Count
            + OrphanVirtualTextures.Count
            + LegacyAssetStreamFiles.Count;

        public string FormatSummary(int maxSamplesPerCategory = 8)
        {
            var sb = new StringBuilder();
            sb.AppendLine(
                $"[VividRP] Orphan Generated Asset Audit: {TotalOrphanCount} item(s), " +
                $"~{ReclaimableBytes / (1024.0 * 1024.0):F2} MiB reclaimable.");
            AppendCategory(sb, "Unreferenced legacy .vmeshletcollection", OrphanMeshletCollections, maxSamplesPerCategory);
            AppendCategory(sb, "Unreferenced GPUDrivenMaterialProxy", OrphanMaterialProxies, maxSamplesPerCategory);
            AppendCategory(sb, "Unreferenced generated .vividvt", OrphanVirtualTextures, maxSamplesPerCategory);
            AppendCategory(sb, "Legacy Assets/ .vividvt.stream files", LegacyAssetStreamFiles, maxSamplesPerCategory);
            return sb.ToString().TrimEnd();
        }

        private static void AppendCategory(StringBuilder sb, string label, List<string> paths, int maxSamples)
        {
            sb.AppendLine($"  • {label}: {paths.Count}");
            int sampleCount = Math.Min(paths.Count, maxSamples);
            for (int i = 0; i < sampleCount; i++)
                sb.AppendLine($"      - {paths[i]}");
            if (paths.Count > sampleCount)
                sb.AppendLine($"      ... (+{paths.Count - sampleCount} more)");
        }
    }

    internal readonly struct GPUDrivenOrphanCleanupResult
    {
        public readonly int DeletedAssetCount;
        public readonly int DeletedStreamFileCount;
        public readonly int FailedCount;

        public GPUDrivenOrphanCleanupResult(int deletedAssetCount, int deletedStreamFileCount, int failedCount)
        {
            DeletedAssetCount = deletedAssetCount;
            DeletedStreamFileCount = deletedStreamFileCount;
            FailedCount = failedCount;
        }
    }

    internal static class GPUDrivenOrphanAssetAuditUtility
    {
        private const string MenuPath = "VividRP/GPUDriven/Audit & Clean Orphan Generated Assets";

        [MenuItem(MenuPath, false, 60)]
        private static void AuditAndCleanMenu()
        {
            GPUDrivenOrphanAuditReport report = Audit();
            string summary = report.FormatSummary();
            if (report.TotalOrphanCount == 0)
            {
                Debug.Log(summary);
                EditorUtility.DisplayDialog("VividRP Orphan Asset Audit", "No orphan generated assets found.", "OK");
                return;
            }

            int choice = EditorUtility.DisplayDialogComplex(
                "VividRP Orphan Generated Asset Audit",
                $"Found {report.TotalOrphanCount} orphan/legacy generated item(s) (~{report.ReclaimableBytes / (1024.0 * 1024.0):F2} MiB):\n" +
                $"• Legacy .vmeshletcollection: {report.OrphanMeshletCollections.Count}\n" +
                $"• Orphan MaterialProxy: {report.OrphanMaterialProxies.Count}\n" +
                $"• Orphan generated .vividvt: {report.OrphanVirtualTextures.Count}\n" +
                $"• Legacy Assets/ .stream binaries: {report.LegacyAssetStreamFiles.Count}\n\n" +
                "Full details will be printed to the Console.",
                "Delete Orphans",
                "Cancel",
                "Log Report Only");

            if (choice == 1)
                return;

            Debug.LogWarning(summary);
            if (choice == 0)
            {
                GPUDrivenOrphanCleanupResult result = Clean(report);
                Debug.Log(
                    $"[VividRP] Orphan cleanup complete: deleted {result.DeletedAssetCount} asset(s) and " +
                    $"{result.DeletedStreamFileCount} legacy stream file(s) (failed: {result.FailedCount}).");
            }
        }

        internal static GPUDrivenOrphanAuditReport Audit(
            IReadOnlyList<string> rootAssetPaths = null,
            string searchRootFolder = "Assets")
        {
            var report = new GPUDrivenOrphanAuditReport();
            if (string.IsNullOrWhiteSpace(searchRootFolder) || !AssetDatabase.IsValidFolder(searchRootFolder))
                return report;

            string normalizedRoot = searchRootFolder.Replace('\\', '/').TrimEnd('/');
            string[] roots = rootAssetPaths != null
                ? NormalizePaths(rootAssetPaths)
                : CollectProjectReferenceRoots(normalizedRoot);

            var referencedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < roots.Length; i++)
                referencedPaths.Add(roots[i]);

            if (roots.Length > 0)
            {
                string[] deps = AssetDatabase.GetDependencies(roots, recursive: true);
                for (int i = 0; i < deps.Length; i++)
                {
                    if (!string.IsNullOrWhiteSpace(deps[i]))
                        referencedPaths.Add(deps[i].Replace('\\', '/'));
                }
            }

            string projectRoot = VividVirtualTextureDdcCache.GetProjectRoot();
            var activeStreamFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] searchFolders = { normalizedRoot };

            // 1. Legacy .vmeshletcollection files
            string[] meshletGuids = AssetDatabase.FindAssets($"t:{nameof(VividMeshletCollectionAsset)}", searchFolders);
            for (int i = 0; i < meshletGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(meshletGuids[i]).Replace('\\', '/');
                if (!path.EndsWith("." + VividMeshletCollectionAssetImporter.Extension, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!referencedPaths.Contains(path))
                {
                    report.OrphanMeshletCollections.Add(path);
                    report.ReclaimableBytes += GetFileSizeSafe(projectRoot, path);
                }
            }

            // 2. Unreferenced GPUDrivenMaterialProxy assets (both declarative .vgmat and legacy *_GPUDriven.asset)
            string[] proxyGuids = AssetDatabase.FindAssets($"t:{nameof(GPUDrivenMaterialProxy)}", searchFolders);
            for (int i = 0; i < proxyGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(proxyGuids[i]).Replace('\\', '/');
                if (!IsGeneratedPath(path)
                    && !path.EndsWith("_GPUDriven.asset", StringComparison.OrdinalIgnoreCase)
                    && !VividGPUDrivenMaterialImporter.IsDeclarativeProxyPath(path))
                {
                    continue;
                }
                if (!referencedPaths.Contains(path))
                {
                    report.OrphanMaterialProxies.Add(path);
                    report.ReclaimableBytes += GetFileSizeSafe(projectRoot, path);
                }
            }

            // 3. Unreferenced .vividvt assets under GPUDrivenGenerated/ & collect active legacy stream paths
            string[] vtGuids = AssetDatabase.FindAssets($"t:{nameof(VividVirtualTextureAsset)}", searchFolders);
            for (int i = 0; i < vtGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(vtGuids[i]).Replace('\\', '/');
                bool isReferenced = referencedPaths.Contains(path);
                if (!isReferenced && IsGeneratedPath(path))
                {
                    report.OrphanVirtualTextures.Add(path);
                    report.ReclaimableBytes += GetFileSizeSafe(projectRoot, path);
                    continue;
                }

                VividVirtualTextureAsset vt = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(path);
                if (vt != null && vt.BuiltData != null && !string.IsNullOrWhiteSpace(vt.BuiltData.StreamDataPath))
                {
                    activeStreamFiles.Add(VividVirtualTextureDdcCache.ResolveAbsolutePath(vt.BuiltData.StreamDataPath));
                }
            }

            // 4. Legacy .vividvt.stream files still living under Assets/
            string absoluteSearchRoot = Path.GetFullPath(Path.Combine(projectRoot, normalizedRoot));
            if (Directory.Exists(absoluteSearchRoot))
            {
                foreach (string filePath in Directory.EnumerateFiles(absoluteSearchRoot, "*.vividvt.stream", SearchOption.AllDirectories))
                {
                    string fullPath = Path.GetFullPath(filePath);
                    if (activeStreamFiles.Contains(fullPath))
                        continue;

                    string relativePath = Path.GetRelativePath(projectRoot, fullPath).Replace('\\', '/');
                    report.LegacyAssetStreamFiles.Add(relativePath);
                    report.ReclaimableBytes += GetFileSizeSafe(projectRoot, relativePath);
                }
            }

            report.OrphanMeshletCollections.Sort(StringComparer.Ordinal);
            report.OrphanMaterialProxies.Sort(StringComparer.Ordinal);
            report.OrphanVirtualTextures.Sort(StringComparer.Ordinal);
            report.LegacyAssetStreamFiles.Sort(StringComparer.Ordinal);
            return report;
        }

        internal static GPUDrivenOrphanCleanupResult Clean(GPUDrivenOrphanAuditReport report)
        {
            if (report == null)
                return default;

            int deletedAssets = 0;
            int deletedStreams = 0;
            int failed = 0;
            string projectRoot = VividVirtualTextureDdcCache.GetProjectRoot();

            try
            {
                AssetDatabase.StartAssetEditing();
                DeleteAssetPaths(report.OrphanMeshletCollections, ref deletedAssets, ref failed);
                DeleteAssetPaths(report.OrphanMaterialProxies, ref deletedAssets, ref failed);
                DeleteAssetPaths(report.OrphanVirtualTextures, ref deletedAssets, ref failed);
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            var candidateEmptyDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < report.LegacyAssetStreamFiles.Count; i++)
            {
                string relPath = report.LegacyAssetStreamFiles[i];
                string absPath = Path.GetFullPath(Path.Combine(projectRoot, relPath));
                string parentDir = Path.GetDirectoryName(absPath);
                if (!string.IsNullOrWhiteSpace(parentDir))
                    candidateEmptyDirs.Add(parentDir);

                bool removed = false;
                if (!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(relPath)))
                {
                    removed = AssetDatabase.DeleteAsset(relPath);
                }
                else if (File.Exists(absPath))
                {
                    try
                    {
                        File.Delete(absPath);
                        string metaPath = absPath + ".meta";
                        if (File.Exists(metaPath))
                            File.Delete(metaPath);
                        removed = true;
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }

                if (removed)
                    deletedStreams++;
                else
                    failed++;
            }

            const string legacyStreamBinaryFolderName = "Bin";
            foreach (string dir in candidateEmptyDirs)
            {
                if (!Directory.Exists(dir))
                    continue;
                if (!string.Equals(
                        Path.GetFileName(dir),
                        legacyStreamBinaryFolderName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (Directory.GetFiles(dir).Length == 0 && Directory.GetDirectories(dir).Length == 0)
                {
                    string relDir = Path.GetRelativePath(projectRoot, dir).Replace('\\', '/');
                    AssetDatabase.DeleteAsset(relDir);
                }
            }

            AssetDatabase.Refresh();
            return new GPUDrivenOrphanCleanupResult(deletedAssets, deletedStreams, failed);
        }

        private static void DeleteAssetPaths(List<string> paths, ref int deleted, ref int failed)
        {
            for (int i = 0; i < paths.Count; i++)
            {
                if (AssetDatabase.DeleteAsset(paths[i]))
                    deleted++;
                else
                    failed++;
            }
        }

        private static string[] CollectProjectReferenceRoots(string searchRootFolder)
        {
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] searchFolders = { searchRootFolder };

            AddGuids(roots, AssetDatabase.FindAssets("t:Scene", searchFolders));
            AddGuids(roots, AssetDatabase.FindAssets("t:Prefab", searchFolders));

            string[] allGuids = AssetDatabase.FindAssets(string.Empty, searchFolders);
            for (int i = 0; i < allGuids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(allGuids[i]).Replace('\\', '/');
                if (path.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) >= 0
                    && !AssetDatabase.IsValidFolder(path))
                {
                    roots.Add(path);
                }
            }

            Object[] preloaded = PlayerSettings.GetPreloadedAssets();
            if (preloaded != null)
            {
                for (int i = 0; i < preloaded.Length; i++)
                    AddAssetPathIfValid(roots, preloaded[i]);
            }

            AddAssetPathIfValid(roots, GraphicsSettings.defaultRenderPipeline);
            AddAssetPathIfValid(roots, QualitySettings.renderPipeline);

            var list = new List<string>(roots);
            list.Sort(StringComparer.Ordinal);
            return list.ToArray();
        }

        private static void AddGuids(HashSet<string> target, string[] guids)
        {
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (!string.IsNullOrWhiteSpace(path))
                    target.Add(path.Replace('\\', '/'));
            }
        }

        private static void AddAssetPathIfValid(HashSet<string> target, Object obj)
        {
            if (obj == null)
                return;
            string path = AssetDatabase.GetAssetPath(obj);
            if (!string.IsNullOrWhiteSpace(path))
                target.Add(path.Replace('\\', '/'));
        }

        private static string[] NormalizePaths(IReadOnlyList<string> paths)
        {
            var normalized = new List<string>(paths.Count);
            for (int i = 0; i < paths.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(paths[i]))
                    normalized.Add(paths[i].Replace('\\', '/'));
            }
            return normalized.ToArray();
        }

        private static bool IsGeneratedPath(string assetPath)
        {
            return assetPath.IndexOf(
                "/" + GPUDrivenGeneratedAssetPathUtility.RootFolderName + "/",
                StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static long GetFileSizeSafe(string projectRoot, string relativePath)
        {
            try
            {
                string absPath = Path.GetFullPath(Path.Combine(projectRoot, relativePath));
                return File.Exists(absPath) ? new FileInfo(absPath).Length : 0L;
            }
            catch
            {
                return 0L;
            }
        }
    }
}
