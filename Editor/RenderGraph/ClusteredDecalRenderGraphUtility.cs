using System;
using System.Collections.Generic;
using System.Linq;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.RenderGraph
{
    /// <summary>
    /// Idempotent GraphToolkit utility to splice the two GPU-Driven Clustered Decal passes:
    ///   Depth -> ClusteredDecalGridPass (Async Compute culling + DrawOrder LDS sort + 64-slice grid + 8x8 active tiles)
    ///   GBufferPass / VisibilityBufferGBufferResolvePass -> ClusteredDecalResolvePass -> downstream GBuffer0..3 consumers
    /// into any VividRP .vrdg graph.
    /// </summary>
    public static class ClusteredDecalRenderGraphUtility
    {
        private static readonly string[] s_GBufferFields =
        {
            "m_GBuffer0",
            "m_GBuffer1",
            "m_GBuffer2",
            "m_GBuffer3",
        };

        [MenuItem("VividRP/Render Graph/Add Clustered Decal Passes to Active Graph")]
        public static void AddClusteredDecalPassesToActiveGraph()
        {
            var asset = VividRenderPipelineAsset.GetActiveAsset();
            if (asset == null || asset.RenderGraphAsset == null)
            {
                Debug.LogWarning("[VividRP] No active VividRenderPipelineAsset or RenderGraphAsset found.");
                return;
            }

            string path = AssetDatabase.GetAssetPath(asset.RenderGraphAsset);
            if (string.IsNullOrEmpty(path))
            {
                Debug.LogWarning("[VividRP] Active RenderGraphAsset has no asset path.");
                return;
            }

            bool changed = AddClusteredDecalPasses(path);
            Debug.Log(changed
                ? $"[VividRP] Spliced ClusteredDecalGridPass + ClusteredDecalResolvePass into '{path}'."
                : $"[VividRP] '{path}' already contains wired Clustered Decal passes.");
        }

        public static bool AddClusteredDecalPasses(string graphPath)
        {
            var graph = GraphDatabase.LoadGraph<RenderGraphEditorGraph>(graphPath)
                ?? throw new ArgumentException($"Expected a VividRP Render Graph asset at '{graphPath}'.", nameof(graphPath));

            var scopes = CollectOwnedScopes(graph, graphPath);
            var gbufferScope = scopes.FirstOrDefault(s =>
                s.GetNodes().OfType<RenderPassNodeData>().Any(n =>
                    n.GetPassType() == typeof(VisibilityBufferGBufferResolvePass)
                    || n.GetPassType() == typeof(GBufferPass)));

            if (gbufferScope == null)
                throw new InvalidOperationException($"Could not find a scope containing GBufferPass or VisibilityBufferGBufferResolvePass in '{graphPath}'.");

            var nodes = gbufferScope.GetNodes().OfType<RenderPassNodeData>().ToArray();
            var visResolve = nodes.FirstOrDefault(n => n.GetPassType() == typeof(VisibilityBufferGBufferResolvePass) && ((INode)n).IsConnected)
                ?? nodes.FirstOrDefault(n => n.GetPassType() == typeof(VisibilityBufferGBufferResolvePass));
            var gbufferPass = nodes.FirstOrDefault(n => n.GetPassType() == typeof(GBufferPass) && ((INode)n).IsConnected)
                ?? nodes.FirstOrDefault(n => n.GetPassType() == typeof(GBufferPass));
            var gbufferProducer = visResolve ?? gbufferPass;
            if (gbufferProducer == null)
                throw new InvalidOperationException($"No GBuffer producer node found in '{graphPath}'.");

            IPort depthSource = ResolveDepthSource(nodes, gbufferProducer);
            if (depthSource == null)
                throw new InvalidOperationException($"Failed to resolve Depth source port in '{graphPath}'.");

            bool changed = false;

            // 1. ClusteredDecalGridPass (reads Depth, publishes ClusteredDecalGrid frame slot; async-compute eligible)
            var gridNode = nodes.FirstOrDefault(n => n.GetPassType() == typeof(ClusteredDecalGridPass));
            if (gridNode == null)
            {
                gridNode = CreatePassNode(gbufferScope, typeof(ClusteredDecalGridPass), gbufferProducer.Position + new Vector2(0.0f, -320.0f));
                changed = true;
            }
            gridNode.DefineNode();

            IPort gridDepthIn = gridNode.GetInputPortByName("m_DepthTexture");
            changed |= ConnectIfMissing(gbufferScope, depthSource, gridDepthIn);

            // 2. ClusteredDecalResolvePass (spliced right after GBuffer producer for GBuffer0..3)
            var resolveNode = nodes.FirstOrDefault(n => n.GetPassType() == typeof(ClusteredDecalResolvePass));
            if (resolveNode == null)
            {
                resolveNode = CreatePassNode(gbufferScope, typeof(ClusteredDecalResolvePass), gbufferProducer.Position + new Vector2(420.0f, 0.0f));
                changed = true;
            }
            resolveNode.DefineNode();

            IPort resolveDepthIn = resolveNode.GetInputPortByName("m_DepthTexture");
            changed |= ConnectIfMissing(gbufferScope, depthSource, resolveDepthIn);

            for (int i = 0; i < s_GBufferFields.Length; ++i)
            {
                string field = s_GBufferFields[i];
                IPort producerOut = gbufferProducer.GetOutputPortByName(field + "_Out")
                    ?? gbufferProducer.GetOutputPortByName(field);
                IPort resolveIn = resolveNode.GetInputPortByName(field + "_In")
                    ?? resolveNode.GetInputPortByName(field);
                IPort resolveOut = resolveNode.GetOutputPortByName(field + "_Out")
                    ?? resolveNode.GetOutputPortByName(field);

                if (producerOut == null || resolveIn == null || resolveOut == null)
                    throw new InvalidOperationException($"Failed to resolve {field} ports while splicing ClusteredDecalResolvePass in '{graphPath}'.");

                var consumers = new List<IPort>();
                producerOut.GetConnectedPorts(consumers);
                bool alreadySpliced = consumers.Any(p => ReferenceEquals(p.GetNode(), resolveNode));
                if (!alreadySpliced)
                {
                    foreach (var consumer in consumers)
                    {
                        if (ReferenceEquals(consumer.GetNode(), resolveNode))
                            continue;

                        gbufferScope.Disconnect(producerOut, consumer);
                        if (!gbufferScope.Connect(resolveOut, consumer))
                            throw new InvalidOperationException($"Failed to rewire {field} consumer '{consumer.GetNode()}.{consumer.Name}' to ClusteredDecalResolvePass.");
                    }

                    if (!gbufferScope.Connect(producerOut, resolveIn))
                        throw new InvalidOperationException($"Failed to connect {field} -> ClusteredDecalResolvePass.");
                    changed = true;
                }
            }

            if (changed)
            {
                GraphDatabase.SaveGraph(graph);
                AssetDatabase.ImportAsset(graphPath, ImportAssetOptions.ForceUpdate);
            }

            return changed;
        }

        private static IPort ResolveDepthSource(RenderPassNodeData[] nodes, RenderPassNodeData gbufferProducer)
        {
            var visPass = nodes.FirstOrDefault(n => n.GetPassType() == typeof(VisibilityBufferPass) && ((INode)n).IsConnected);
            IPort visDepthOut = visPass?.GetOutputPortByName("m_Depth_Out") ?? visPass?.GetOutputPortByName("m_Depth");
            if (visDepthOut != null)
                return visDepthOut;

            IPort producerDepthIn = gbufferProducer.GetInputPortByName("m_DepthTexture")
                ?? gbufferProducer.GetInputPortByName("m_GBufferDepth_In")
                ?? gbufferProducer.GetInputPortByName("m_Depth_In");
            if (producerDepthIn?.FirstConnectedPort != null)
                return producerDepthIn.FirstConnectedPort;

            var preDepth = nodes.FirstOrDefault(n => n.GetPassType() == typeof(PreDepthPass) && ((INode)n).IsConnected);
            return preDepth?.GetOutputPortByName("m_DepthAttachment_Out")
                ?? preDepth?.GetOutputPortByName("m_DepthAttachment");
        }

        private static bool ConnectIfMissing(RenderGraphEditorGraph scope, IPort from, IPort to)
        {
            if (from == null || to == null || to.IsConnected)
                return false;

            if (!scope.Connect(from, to))
                throw new InvalidOperationException($"Failed to connect '{from.GetNode()}.{from.Name}' -> '{to.GetNode()}.{to.Name}'.");

            return true;
        }

        private static RenderPassNodeData CreatePassNode(RenderGraphEditorGraph scope, Type passType, Vector2 position)
        {
            var nodeType = RenderPassNodeRegistry.GetNodeType(passType)
                ?? throw new InvalidOperationException($"No generated RenderGraph node registered for pass type '{passType.FullName}'.");
            var node = (RenderPassNodeData)Activator.CreateInstance(nodeType);
            node.Position = position;
            scope.AddNode(node);
            return node;
        }

        private static List<RenderGraphEditorGraph> CollectOwnedScopes(RenderGraphEditorGraph root, string graphPath)
        {
            var result = new List<RenderGraphEditorGraph> { root };
            var queue = new Queue<RenderGraphEditorGraph>();
            queue.Enqueue(root);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var sgNode in current.GetNodes().OfType<ISubgraphNode>())
                {
                    if (sgNode.GetSubgraph() is RenderGraphEditorGraph child
                        && string.Equals(GraphDatabase.GetGraphAssetPath(child), graphPath, StringComparison.OrdinalIgnoreCase)
                        && !result.Contains(child))
                    {
                        result.Add(child);
                        queue.Enqueue(child);
                    }
                }
            }

            return result;
        }
    }
}
