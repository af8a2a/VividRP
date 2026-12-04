using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.RenderGraph
{
    /// <summary>
    /// Audits and safely removes redundant standalone debug pass nodes (<see cref="MaterialDebugPass"/>,
    /// <see cref="ClusterDebugPass"/>, <see cref="TileDebugPass"/>) from RenderGraph (.vrdg) assets.
    /// These views are now served directly via RenderingDebugger -&gt; Debug View without wiring nodes.
    /// Generic custom-port nodes (<see cref="OverlayDebugPass"/>, <see cref="SliderDebugPass"/>) are preserved.
    /// </summary>
    internal static class RenderGraphLegacyDebugCleanupUtility
    {
        private const string AuditMenuPath = "VividRP/RenderGraph/Audit Legacy Debug Nodes";
        private const string RemoveSelectedMenuPath = "Assets/VividRP/Remove Redundant Legacy Debug Nodes";

        private static readonly HashSet<Type> s_RedundantPassTypes = new()
        {
            typeof(MaterialDebugPass),
            typeof(ClusterDebugPass),
            typeof(TileDebugPass),
        };

        private static readonly HashSet<Type> s_CustomPortPassTypes = new()
        {
            typeof(OverlayDebugPass),
            typeof(SliderDebugPass),
        };

        [MenuItem(AuditMenuPath)]
        internal static void AuditAllGraphsMenu()
        {
            Debug.Log(BuildAuditReport());
        }

        internal static string BuildAuditReport()
        {
            string[] guids = AssetDatabase.FindAssets("t:RenderGraphEditorGraph");
            var vrdgPaths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (!string.IsNullOrEmpty(path) && path.EndsWith(".vrdg", StringComparison.OrdinalIgnoreCase))
                    vrdgPaths.Add(path);
            }

            // Fallback scan for any .vrdg assets not indexed by type filter.
            foreach (string path in AssetDatabase.GetAllAssetPaths())
            {
                if (path.EndsWith(".vrdg", StringComparison.OrdinalIgnoreCase))
                    vrdgPaths.Add(path);
            }

            var sb = new StringBuilder();
            sb.AppendLine($"[VividRP] Legacy Debug Node Audit ({vrdgPaths.Count} .vrdg assets):");

            int redundantTotal = 0;
            int customPortTotal = 0;
            foreach (string assetPath in vrdgPaths)
            {
                var graph = GraphDatabase.LoadGraph<RenderGraphEditorGraph>(assetPath);
                if (graph == null)
                    continue;

                var redundantNames = new List<string>();
                var customPortNames = new List<string>();
                foreach (var node in graph.GetNodes().OfType<RenderPassNodeData>())
                {
                    Type passType = node.GetPassType();
                    if (passType == null)
                        continue;

                    if (s_RedundantPassTypes.Contains(passType))
                        redundantNames.Add(passType.Name);
                    else if (s_CustomPortPassTypes.Contains(passType))
                        customPortNames.Add(passType.Name);
                }

                redundantTotal += redundantNames.Count;
                customPortTotal += customPortNames.Count;

                if (redundantNames.Count > 0 || customPortNames.Count > 0)
                {
                    sb.Append("  - ").Append(assetPath).Append(": ");
                    if (redundantNames.Count > 0)
                        sb.Append("redundant=[").Append(string.Join(", ", redundantNames)).Append("] ");
                    if (customPortNames.Count > 0)
                        sb.Append("customPort=[").Append(string.Join(", ", customPortNames)).Append("]");
                    sb.AppendLine();
                }
            }

            sb.AppendLine($"Summary: redundant={redundantTotal}, customPort(Overlay/Slider)={customPortTotal}");
            return sb.ToString();
        }

        [MenuItem(RemoveSelectedMenuPath, true)]
        private static bool ValidateRemoveSelected()
        {
            return GetSelectedRenderGraphPaths().Count > 0;
        }

        [MenuItem(RemoveSelectedMenuPath)]
        private static void RemoveRedundantFromSelected()
        {
            var paths = GetSelectedRenderGraphPaths();
            int modifiedGraphs = 0;
            int removedNodes = 0;

            foreach (string assetPath in paths)
            {
                int removed = RemoveRedundantNodes(assetPath);
                if (removed > 0)
                {
                    modifiedGraphs++;
                    removedNodes += removed;
                }
            }

            if (modifiedGraphs > 0)
                AssetDatabase.SaveAssets();

            Debug.Log($"[VividRP] Removed {removedNodes} redundant legacy debug node(s) across {modifiedGraphs}/{paths.Count} selected RenderGraph asset(s).");
        }

        internal static int RemoveRedundantNodes(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
                return 0;

            var graph = GraphDatabase.LoadGraph<RenderGraphEditorGraph>(assetPath);
            if (graph == null)
                return 0;

            int removedCount = RemoveRedundantNodes(graph);
            if (removedCount > 0)
                GraphDatabase.SaveGraph(graph);

            return removedCount;
        }

        internal static int RemoveRedundantNodes(RenderGraphEditorGraph graph)
        {
            if (graph == null)
                return 0;

            var candidates = graph.GetNodes()
                .OfType<RenderPassNodeData>()
                .Where(node =>
                {
                    Type passType = node.GetPassType();
                    return passType != null && s_RedundantPassTypes.Contains(passType);
                })
                .ToArray();

            int removedCount = 0;
            foreach (var node in candidates)
            {
                var sourcePort = node.GetInputPortByName("m_SourceTexture")
                    ?? node.GetInputPortByName("SourceTexture");
                var outputPort = node.GetOutputPortByName("m_OutputTexture")
                    ?? node.GetOutputPortByName("OutputTexture");

                IPort upstreamOutput = sourcePort?.FirstConnectedPort;
                if (upstreamOutput != null && outputPort != null)
                {
                    var downstreamInputs = new List<IPort>();
                    outputPort.GetConnectedPorts(downstreamInputs);
                    foreach (var downstreamInput in downstreamInputs)
                    {
                        if (downstreamInput == null)
                            continue;
                        graph.Disconnect(outputPort, downstreamInput);
                        graph.Connect(upstreamOutput, downstreamInput);
                    }
                }

                graph.RemoveNode(node);
                removedCount++;
            }

            return removedCount;
        }

        private static List<string> GetSelectedRenderGraphPaths()
        {
            var result = new List<string>();
            foreach (var obj in Selection.objects)
            {
                string path = AssetDatabase.GetAssetPath(obj);
                if (!string.IsNullOrEmpty(path) && path.EndsWith(".vrdg", StringComparison.OrdinalIgnoreCase))
                    result.Add(path);
            }
            return result;
        }
    }
}
