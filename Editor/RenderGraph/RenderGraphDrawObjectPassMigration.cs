using System.Collections.Generic;
using System.Linq;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.RenderGraph
{
    public static class VividRenderGraphMigrationUtility
    {
        private const int MaxMigrationPassCount = 4;
        private const string MigrateSelectedMenuPath =
            "VividRP/Render Graph/Migrate Selected Assets";

        public static bool MigrateAsset(string assetPath)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
                throw new System.ArgumentException("A RenderGraph asset path is required.", nameof(assetPath));

            var changed = false;
            for (var passIndex = 0; passIndex < MaxMigrationPassCount; passIndex++)
            {
                var graph = GraphDatabase.LoadGraph<RenderGraphEditorGraph>(assetPath);
                if (graph == null)
                    return changed;

                if (!RenderGraphDrawObjectPassMigration.Migrate(graph, assetPath))
                    break;

                GraphDatabase.SaveGraph(graph);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
                changed = true;
            }

            return changed;
        }

        [MenuItem(MigrateSelectedMenuPath)]
        private static void MigrateSelectedAssets()
        {
            var migratedAssetCount = 0;
            foreach (var selectedObject in Selection.objects)
            {
                var assetPath = AssetDatabase.GetAssetPath(selectedObject);
                if (!assetPath.EndsWith(
                        $".{RenderGraphEditorGraph.AssetExtension}",
                        System.StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (MigrateAsset(assetPath))
                    migratedAssetCount++;
            }

            Debug.Log($"[VividRP] Persisted RenderGraph migration for {migratedAssetCount} selected asset(s).");
        }
    }

    internal static class RenderGraphDrawObjectPassMigration
    {
        private const int DrawObjectPassSchemaVersion = 1;
        private const string RenderListFieldName = "m_RenderList";
        private const string RenderListDescFieldName = "m_RenderListDesc";

        private static readonly HashSet<string> s_PendingAssetPaths = new();
        private static readonly HashSet<string> s_PersistenceAttempts = new();

        internal static bool Migrate(RenderGraphEditorGraph graph, string assetPath)
        {
            if (graph == null)
                return false;

            return MigrateRecursive(graph, assetPath, new HashSet<RenderGraphEditorGraph>());
        }

        internal static void SchedulePersistence(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)
                || s_PersistenceAttempts.Contains(assetPath)
                || !s_PendingAssetPaths.Add(assetPath))
            {
                return;
            }

            EditorApplication.delayCall += () => PersistMigration(assetPath);
        }

        internal static bool MigrateShadowReceiverInputs(RenderGraphEditorGraph graph)
        {
            bool changed = false;
            foreach (var resolve in graph.GetNodes().OfType<RenderPassNodeData>().ToArray())
            {
                if (resolve.GetPassType() != typeof(ScreenSpaceShadowPass)) continue;
                var atlas = resolve.GetInputPortByName("m_CSMShadowAtlas")?.FirstConnectedPort;
                if (!(atlas?.GetNode() is RenderPassNodeData shadow)
                    || shadow.GetPassType() != typeof(CSMShadowPass)) continue;
                var prerequisite = shadow.GetInputPortByName("m_VSMPageTable");
                if (prerequisite == null) continue;
                var virtualShadow = prerequisite.FirstConnectedPort?.GetNode() as RenderPassNodeData;
                if (virtualShadow == null && !prerequisite.IsConnected)
                {
                    var nodeType = RenderPassNodeRegistry.GetNodeType(typeof(VSMShadowPass));
                    if (nodeType == null) continue;
                    virtualShadow = (RenderPassNodeData)System.Activator.CreateInstance(nodeType);
                    virtualShadow.Position = shadow.Position + new Vector2(-300, 0);
                    graph.AddNode(virtualShadow);
                    changed = true;
                    changed |= graph.Connect(virtualShadow.GetOutputPortByName("m_PageTable_Out"), prerequisite);
                }
                if (virtualShadow?.GetPassType() != typeof(VSMShadowPass)) continue;
                changed |= ConnectReceiverInput(graph, resolve, virtualShadow, "m_DepthTexture");
                changed |= ConnectReceiverInput(graph, resolve, virtualShadow, "m_GBuffer1");
            }
            return changed;
        }

        private static bool ConnectReceiverInput(RenderGraphEditorGraph graph,
            RenderPassNodeData resolve, RenderPassNodeData shadow, string field)
        {
            var source = resolve.GetInputPortByName(field)?.FirstConnectedPort;
            var input = shadow.GetInputPortByName(field);
            return source != null && input != null && !input.IsConnected && graph.Connect(source, input);
        }

        private static bool MigrateRecursive(
            RenderGraphEditorGraph graph,
            string assetPath,
            ISet<RenderGraphEditorGraph> visited)
        {
            if (graph == null || !visited.Add(graph))
                return false;

            var changed = false;
            if (graph.SchemaVersion < DrawObjectPassSchemaVersion)
            {
                changed |= MigrateLegacyDrawObjectConnections(graph, assetPath);
            }

            // Standard opaque migration is intentionally re-entrant. GraphToolkit
            // requires connected legacy nodes to be disconnected and persisted
            // before they can be removed safely on the next import.
            if (RenderGraphGBufferOrderMigration.IsHybridGraph(graph))
                changed |= RenderGraphGBufferOrderMigration.Migrate(graph);
            else
                changed |= RenderGraphStandardOpaqueMigration.Migrate(graph, assetPath);
            changed |= MigrateShadowReceiverInputs(graph);

            changed |= RenderGraphPostProcessMigration.Migrate(graph);

            if (graph.SchemaVersion < RenderGraphEditorGraph.CurrentSchemaVersion)
            {
                graph.SchemaVersion = RenderGraphEditorGraph.CurrentSchemaVersion;
                foreach (var pass in graph.GetNodes().OfType<RenderPassNodeData>())
                {
                    if (pass.GetPassType() == typeof(FinalBlitPass))
                        pass.DefineNode();
                }
                changed = true;
            }

            foreach (var subgraphNode in graph.GetNodes().OfType<ISubgraphNode>())
            {
                if (subgraphNode.GetSubgraph() is RenderGraphEditorGraph childGraph)
                    changed |= MigrateRecursive(childGraph, assetPath, visited);
            }

            return changed;
        }

        private static bool MigrateLegacyDrawObjectConnections(RenderGraphEditorGraph graph, string assetPath)
        {
            var changed = false;
            var candidateResourceNodes = new HashSet<RenderListResourceNodeData>();
            var passNodes = graph.GetNodes().OfType<RenderPassNodeData>().ToArray();

            foreach (var passNode in passNodes)
            {
                var passType = passNode.GetPassType();
                if (passType == null || !typeof(DrawObjectPass).IsAssignableFrom(passType))
                    continue;

                var legacyInput = passNode.GetInputPortByName(RenderListFieldName);
                if (legacyInput?.IsConnected != true)
                    continue;

                var connectedOutput = legacyInput.FirstConnectedPort;
                if (connectedOutput?.GetNode() is RenderListResourceNodeData resourceNode)
                {
                    if (!TrySetDescriptor(passNode, resourceNode.GetDescriptor()))
                    {
                        LogMigrationWarning(
                            assetPath,
                            passNode,
                            "could not copy the connected RenderList descriptor; the pass will keep its embedded default descriptor");
                        continue;
                    }

                    graph.Disconnect(connectedOutput, legacyInput);
                    TrySetOverride(passNode, false);
                    candidateResourceNodes.Add(resourceNode);
                    changed = true;
                    continue;
                }

                if (connectedOutput != null)
                {
                    if (TrySetOverride(passNode, true))
                        changed = true;

                    continue;
                }

                LogMigrationWarning(
                    assetPath,
                    passNode,
                    "contains an unresolved legacy RenderList connection; the pass will keep its embedded default descriptor");
            }

            foreach (var resourceNode in candidateResourceNodes)
            {
                if (resourceNode == null || HasAnyConnection(resourceNode))
                    continue;

                graph.RemoveNode(resourceNode);
                changed = true;
            }

            return changed;
        }

        private static bool TrySetDescriptor(RenderPassNodeData passNode, RenderGraphRenderListDesc descriptor)
        {
            var option = passNode?.GetNodeOptionByName(
                RenderGraphPassRenderListDescParameterUtility.GetOptionName(RenderListDescFieldName));
            return option != null
                   && option.TrySetValue(descriptor != null
                       ? descriptor.Clone()
                       : RenderGraphRenderListDesc.CreateOpaque());
        }

        private static bool TrySetOverride(RenderPassNodeData passNode, bool enabled)
        {
            var option = passNode?.GetNodeOptionByName(
                RenderPassPortUtility.GetOverrideOptionName(RenderListFieldName));
            if (option == null || !option.TrySetValue(enabled))
                return false;

            passNode.DefineNode();
            return true;
        }

        private static bool HasAnyConnection(RenderListResourceNodeData resourceNode)
        {
            var input = resourceNode.GetInputPortByName(RenderListResourceNodeData.InputPortName);
            var output = resourceNode.GetOutputPortByName(RenderListResourceNodeData.OutputPortName);
            return input?.IsConnected == true || output?.IsConnected == true;
        }

        private static void PersistMigration(string assetPath)
        {
            s_PendingAssetPaths.Remove(assetPath);
            if (!s_PersistenceAttempts.Add(assetPath))
                return;

            var graph = GraphDatabase.LoadGraph<RenderGraphEditorGraph>(assetPath);
            if (graph == null)
            {
                Debug.LogWarning($"[VividRP] Failed to persist RenderGraph migration for '{assetPath}' because the graph could not be loaded.");
                return;
            }

            Migrate(graph, assetPath);
            GraphDatabase.SaveGraph(graph);
            s_PersistenceAttempts.Remove(assetPath);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        }

        private static void LogMigrationWarning(
            string assetPath,
            RenderPassNodeData passNode,
            string message)
        {
            var graphPath = string.IsNullOrEmpty(assetPath) ? "<unknown asset>" : assetPath;
            var passName = passNode?.GetAuthoredPassName(
                passNode.GetPassType()?.Name ?? nameof(DrawObjectPass))
                ?? nameof(DrawObjectPass);
            Debug.LogWarning($"[VividRP] RenderGraph migration: '{graphPath}', pass '{passName}' ({passNode?.ID}) {message}.");
        }
    }
}
