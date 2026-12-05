using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;

namespace VividRP.Editor.GPUDriven
{
    internal static class MeshletRendererGameObjectMenu
    {
        private const string ConvertRecursiveMenuPath = "GameObject/VividRP/GPUDriven/Convert MeshRenderers To MeshletRenderers Recursively";
        private const string AuditBeforeConvertMenuPath = "GameObject/VividRP/GPUDriven/Audit Selected MeshRenderers Before Conversion";
        private const string AuditSceneMenuPath = "Tools/VividRP/GPUDriven/Audit Scene MeshletRenderers";
        private const string ResyncSceneFromModelsMenuPath = "Tools/VividRP/GPUDriven/Resync Problematic MeshletRenderer Materials From Source Models";
        private const int MaxLoggedWarningsInSummary = 25;

        [MenuItem(ConvertRecursiveMenuPath, false, 20)]
        private static void ConvertMeshRenderersRecursively(MenuCommand command)
        {
            GameObject[] roots = ResolveSelectedRoots(command);
            if (roots.Length == 0)
            {
                return;
            }

            MeshletRendererConversionOptions options = MeshletRendererConversionOptions.Default;
            MeshletRendererAuditReport preflightReport =
                MeshletRendererConversionAuditUtility.AuditMeshRenderersForConversion(roots);
            if (preflightReport.HasErrorsOrWarnings)
            {
                Debug.LogWarning(
                    preflightReport.FormatGroupedSummary("Pre-flight MeshRenderer Conversion Audit", maxSamplesPerCategory: 5),
                    roots[0]);

                int defaultCount = preflightReport.GetCount(MeshletRendererAuditIssueKind.DefaultOrFallbackMaterial);
                int embeddedCount = preflightReport.GetCount(MeshletRendererAuditIssueKind.EmbeddedModelMaterial);
                int transparentCount = preflightReport.GetCount(MeshletRendererAuditIssueKind.TransparentMaterial);
                int missingAlphaClipCount = preflightReport.GetCount(MeshletRendererAuditIssueKind.SuspectedMissingAlphaClip);

                if (defaultCount > 0 || embeddedCount > 0 || transparentCount > 0)
                {
                    var dialogBody = new StringBuilder();
                    dialogBody.AppendLine("Pre-flight audit found material issues that can cause broken GPUDriven rendering or orphan proxies:");
                    if (defaultCount > 0) dialogBody.AppendLine($"• Default / fallback material slots: {defaultCount}");
                    if (embeddedCount > 0) dialogBody.AppendLine($"• Embedded non-.mat (e.g. FBX) material slots: {embeddedCount}");
                    if (transparentCount > 0) dialogBody.AppendLine($"• Transparent material slots: {transparentCount}");
                    if (missingAlphaClipCount > 0) dialogBody.AppendLine($"• Suspected missing AlphaClip (foliage) slots: {missingAlphaClipCount}");
                    dialogBody.AppendLine();
                    dialogBody.Append("See the Console for grouped details. How would you like to proceed?");

                    int choice = EditorUtility.DisplayDialogComplex(
                        "MeshletRenderer Conversion Pre-flight Warnings",
                        dialogBody.ToString(),
                        "Convert Safe Only (Skip Problematic)",
                        "Cancel",
                        "Convert All Anyway");

                    if (choice == 1)
                    {
                        return;
                    }

                    if (choice == 0)
                    {
                        options = MeshletRendererConversionOptions.SafeOnly;
                    }
                }
            }

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Convert MeshRenderers To MeshletRenderers Recursively");

            int convertedRendererCount = 0;
            int addedMeshletRendererCount = 0;
            int failedRendererCount = 0;
            int skippedRendererCount = 0;
            var warnings = new List<string>();
            var meshletCollectionCache = new Dictionary<Mesh, VividMeshletCollectionAsset[]>();
            var staticMeshCache = new Dictionary<Mesh, VividStaticMesh>();

            try
            {
                for (int rootIndex = 0; rootIndex < roots.Length; rootIndex++)
                {
                    MeshletRendererRecursiveConversionResult result =
                        MeshletRendererEditorUtility.TakeOverAndRemoveSourceMeshRenderersRecursively(
                            roots[rootIndex],
                            meshletCollectionCache,
                            staticMeshCache,
                            options);

                    convertedRendererCount += result.ConvertedRendererCount;
                    addedMeshletRendererCount += result.AddedMeshletRendererCount;
                    failedRendererCount += result.FailedRendererCount;
                    skippedRendererCount += result.SkippedRendererCount;

                    if (!string.IsNullOrEmpty(result.ErrorMessage))
                    {
                        warnings.Add(result.ErrorMessage);
                    }

                    warnings.AddRange(result.Warnings);
                }
            }
            finally
            {
                Undo.CollapseUndoOperations(undoGroup);
            }

            Selection.objects = roots;
            LogSummary(roots, convertedRendererCount, addedMeshletRendererCount, failedRendererCount, skippedRendererCount, warnings);
        }

        [MenuItem(ConvertRecursiveMenuPath, true)]
        private static bool ValidateConvertMeshRenderersRecursively(MenuCommand command)
        {
            GameObject[] roots = ResolveSelectedRoots(command);
            for (int rootIndex = 0; rootIndex < roots.Length; rootIndex++)
            {
                if (MeshletRendererEditorUtility.HasConvertibleMeshRendererInHierarchy(roots[rootIndex]))
                {
                    return true;
                }
            }

            return false;
        }

        [MenuItem(AuditBeforeConvertMenuPath, false, 21)]
        private static void AuditSelectedMeshRenderersBeforeConversion(MenuCommand command)
        {
            GameObject[] roots = ResolveSelectedRoots(command);
            if (roots.Length == 0)
            {
                return;
            }

            MeshletRendererAuditReport report =
                MeshletRendererConversionAuditUtility.AuditMeshRenderersForConversion(roots);
            string summary = report.FormatGroupedSummary("MeshRenderer Pre-flight Audit", maxSamplesPerCategory: 8);
            if (report.HasErrorsOrWarnings)
            {
                Debug.LogWarning(summary, roots[0]);
            }
            else
            {
                Debug.Log(summary, roots[0]);
            }
        }

        [MenuItem(AuditBeforeConvertMenuPath, true)]
        private static bool ValidateAuditSelectedMeshRenderersBeforeConversion(MenuCommand command)
        {
            return ValidateConvertMeshRenderersRecursively(command);
        }

        [MenuItem(AuditSceneMenuPath, false, 30)]
        private static void AuditSceneMeshletRenderers()
        {
            MeshletRendererAuditReport report = MeshletRendererConversionAuditUtility.AuditActiveScenes();
            string summary = report.FormatGroupedSummary("Scene MeshletRenderer Health Audit", maxSamplesPerCategory: 10);
            UnityEngine.Object context = report.Issues.Count > 0 ? report.Issues[0].ContextObject : null;
            if (report.HasErrorsOrWarnings)
            {
                Debug.LogWarning(summary, context);
            }
            else
            {
                Debug.Log(summary);
            }
        }

        [MenuItem(ResyncSceneFromModelsMenuPath, false, 31)]
        private static void ResyncSceneProblematicMaterialsFromModels()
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

                GameObject[] roots = scene.GetRootGameObjects();
                for (int i = 0; i < roots.Length; i++)
                {
                    renderers.AddRange(roots[i].GetComponentsInChildren<MeshletRenderer>(true));
                }
            }

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Resync MeshletRenderer Materials From Source Models");

            MeshletRendererModelResyncResult result;
            try
            {
                result = MeshletRendererConversionAuditUtility.ResyncSourceMaterialsFromModelAssets(
                    renderers,
                    rebindProxiesAndVirtualTextures: true,
                    onlyReplaceProblematicSlots: true);
            }
            finally
            {
                Undo.CollapseUndoOperations(undoGroup);
            }

            var sb = new StringBuilder();
            sb.Append($"[VividRP] Model material resync inspected {result.InspectedRendererCount} MeshletRenderer(s): ");
            sb.Append($"updated {result.UpdatedSlotCount} slot(s) across {result.UpdatedRendererCount} renderer(s), ");
            sb.Append($"rebound {result.ReboundProxyCount} renderer proxy set(s).");

            if (result.Warnings.Length > 0)
            {
                AppendBoundedWarnings(sb, result.Warnings);
                Debug.LogWarning(sb.ToString());
            }
            else
            {
                Debug.Log(sb.ToString());
            }
        }

        private static GameObject[] ResolveSelectedRoots(MenuCommand command)
        {
            var candidates = new List<GameObject>();
            if (command.context is GameObject contextObject)
            {
                candidates.Add(contextObject);
            }

            GameObject[] selectedObjects = Selection.gameObjects;
            for (int index = 0; index < selectedObjects.Length; index++)
            {
                GameObject selectedObject = selectedObjects[index];
                if (selectedObject != null && !candidates.Contains(selectedObject))
                {
                    candidates.Add(selectedObject);
                }
            }

            if (candidates.Count == 0 && Selection.activeGameObject != null)
            {
                candidates.Add(Selection.activeGameObject);
            }

            if (candidates.Count <= 1)
            {
                return candidates.ToArray();
            }

            var candidateSet = new HashSet<GameObject>(candidates);
            var roots = new List<GameObject>(candidates.Count);
            for (int index = 0; index < candidates.Count; index++)
            {
                GameObject candidate = candidates[index];
                if (candidate == null || HasSelectedAncestor(candidate.transform, candidateSet))
                {
                    continue;
                }

                roots.Add(candidate);
            }

            return roots.ToArray();
        }

        private static bool HasSelectedAncestor(Transform transform, HashSet<GameObject> candidates)
        {
            Transform parent = transform != null ? transform.parent : null;
            while (parent != null)
            {
                if (candidates.Contains(parent.gameObject))
                {
                    return true;
                }

                parent = parent.parent;
            }

            return false;
        }

        private static void LogSummary(
            GameObject[] roots,
            int convertedRendererCount,
            int addedMeshletRendererCount,
            int failedRendererCount,
            int skippedRendererCount,
            List<string> warnings)
        {
            var messageBuilder = new StringBuilder();
            messageBuilder.Append("[VividRP] Recursively converted ");
            messageBuilder.Append(convertedRendererCount);
            messageBuilder.Append(" MeshRenderer(s) to MeshletRenderer(s) across ");
            messageBuilder.Append(roots.Length);
            messageBuilder.Append(" root object(s).");

            if (addedMeshletRendererCount > 0 || failedRendererCount > 0 || skippedRendererCount > 0)
            {
                messageBuilder.Append(" Added ");
                messageBuilder.Append(addedMeshletRendererCount);
                messageBuilder.Append(", skipped ");
                messageBuilder.Append(skippedRendererCount);
                messageBuilder.Append(", failed ");
                messageBuilder.Append(failedRendererCount);
                messageBuilder.Append('.');
            }

            if (warnings != null && warnings.Count > 0)
            {
                AppendBoundedWarnings(messageBuilder, warnings);
            }

            if (failedRendererCount > 0 || (warnings != null && warnings.Count > 0))
            {
                Debug.LogWarning(messageBuilder.ToString(), roots.Length > 0 ? roots[0] : null);
                return;
            }

            Debug.Log(messageBuilder.ToString(), roots.Length > 0 ? roots[0] : null);
        }

        private static void AppendBoundedWarnings(StringBuilder messageBuilder, IReadOnlyList<string> warnings)
        {
            messageBuilder.AppendLine();
            messageBuilder.AppendLine($"Warnings ({warnings.Count} total):");
            int countToPrint = Mathf.Min(warnings.Count, MaxLoggedWarningsInSummary);
            for (int warningIndex = 0; warningIndex < countToPrint; warningIndex++)
            {
                messageBuilder.Append("- ");
                messageBuilder.AppendLine(warnings[warningIndex]);
            }

            if (warnings.Count > countToPrint)
            {
                messageBuilder.AppendLine($"- ... and {warnings.Count - countToPrint} more warning(s) omitted to prevent Console truncation.");
            }
        }
    }
}
