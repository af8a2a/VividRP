using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.GraphToolkit.Editor;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.RenderGraph
{
    /// <summary>
    /// GraphToolkit utility to splice the 4 VividRP Route A stylized character passes:
    ///   - <see cref="ToonBangDepthPass"/> (publishes FrameResourceSlots.ToonBangDepth)
    ///   - <see cref="ToonCharacterForwardPass"/> (ZTest Equal, writes Stencil Bit 6/7)
    ///   - <see cref="ToonOutlinePass"/> (Cull Front inverted hull + optional MRT MotionVectors)
    ///   - <see cref="ToonEyeOverlayPass"/> (ZTest Greater + Stencil Equal 64 + depth-window eye overlay)
    /// into any VividRP <c>.vrdg</c> asset. Idempotent and non-destructive.
    /// </summary>
    public static class ToonRenderGraphUtility
    {
        public static bool CloneAndAddToonPasses(string sourceGraphPath, string targetGraphPath)
        {
            if (string.IsNullOrEmpty(sourceGraphPath) || !File.Exists(sourceGraphPath))
                throw new ArgumentException($"Source RenderGraph asset not found: '{sourceGraphPath}'.", nameof(sourceGraphPath));

            if (string.IsNullOrEmpty(targetGraphPath))
                throw new ArgumentException("Target RenderGraph path is required.", nameof(targetGraphPath));

            string targetDir = Path.GetDirectoryName(targetGraphPath);
            if (!string.IsNullOrEmpty(targetDir) && !Directory.Exists(targetDir))
                Directory.CreateDirectory(targetDir);

            if (!string.Equals(sourceGraphPath, targetGraphPath, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(targetGraphPath))
                    AssetDatabase.DeleteAsset(targetGraphPath);

                if (!AssetDatabase.CopyAsset(sourceGraphPath, targetGraphPath))
                {
                    File.Copy(sourceGraphPath, targetGraphPath, overwrite: true);
                    AssetDatabase.ImportAsset(targetGraphPath, ImportAssetOptions.ForceSynchronousImport);
                }
                else
                {
                    AssetDatabase.ImportAsset(targetGraphPath, ImportAssetOptions.ForceSynchronousImport);
                }
            }

            return AddToonCharacterPasses(targetGraphPath);
        }

        public static bool AddToonCharacterPasses(string graphPath)
        {
            var graph = GraphDatabase.LoadGraph<RenderGraphEditorGraph>(graphPath)
                ?? throw new ArgumentException($"Expected a VividRP Render Graph asset at '{graphPath}'.", nameof(graphPath));

            var scopes = CollectOwnedScopes(graph, graphPath);
            var lightingScope = scopes.FirstOrDefault(s =>
                s.GetNodes().OfType<RenderPassNodeData>().Any(n => n.GetPassType() == typeof(DeferredLightingPass)));
            if (lightingScope == null)
                throw new InvalidOperationException($"Could not find a scope containing {nameof(DeferredLightingPass)} in '{graphPath}'.");

            var lightingNodes = lightingScope.GetNodes().OfType<RenderPassNodeData>().ToArray();
            var deferred = lightingNodes.Single(n => n.GetPassType() == typeof(DeferredLightingPass));
            var sssNode = lightingNodes.FirstOrDefault(n => n.GetPassType() == typeof(SubsurfaceScatteringPass));
            var causticsNode = lightingNodes.FirstOrDefault(n => n.GetPassType() == typeof(TransmissiveCausticsPass));
            var skyNode = lightingNodes.FirstOrDefault(n => n.GetPassType() == typeof(SkyInjectionPass));
            var lightGrid = lightingNodes.FirstOrDefault(n => n.GetPassType() == typeof(LightGridPass));
            var motionVectorNode = lightingNodes.FirstOrDefault(n => n.GetPassType() == typeof(MotionVectorPass));
            var preDepthNode = lightingNodes.FirstOrDefault(n => n.GetPassType() == typeof(PreDepthPass));

            // Splice directly after SkyInjectionPass (if in scope) or TransmissiveCaustics/SSS/Deferred,
            // so background sky + height/volumetric fog globals are ready and transparent passes run after toon characters.
            var anchorProducer = ResolveColorAnchor(deferred, sssNode, causticsNode, skyNode);
            IPort anchorColorOut = GetColorOutputPort(anchorProducer);
            IPort depthSource = ResolveDepthSource(deferred, skyNode, preDepthNode);
            IPort shadowSource = deferred.GetInputPortByName("m_DirectionalShadowTexture")?.FirstConnectedPort;

            if (anchorColorOut == null || depthSource == null)
                throw new InvalidOperationException($"Failed to resolve SceneColor or Depth source in '{graphPath}'.");

            bool changed = false;

            // 1. ToonBangDepthPass (publishes FrameResourceSlots.ToonBangDepth automatically)
            var bangDepthNode = lightingNodes.FirstOrDefault(n => n.GetPassType() == typeof(ToonBangDepthPass));
            if (bangDepthNode == null)
            {
                Vector2 bangPos = preDepthNode != null
                    ? preDepthNode.Position + new Vector2(280f, 240f)
                    : anchorProducer.Position + new Vector2(-240f, -260f);
                bangDepthNode = CreatePassNode(lightingScope, typeof(ToonBangDepthPass), bangPos);
                changed = true;
            }
            bangDepthNode.DefineNode();

            // 2. ToonCharacterForwardPass
            var toonForwardNode = lightingNodes.FirstOrDefault(n => n.GetPassType() == typeof(ToonCharacterForwardPass));
            if (toonForwardNode == null)
            {
                toonForwardNode = CreatePassNode(lightingScope, typeof(ToonCharacterForwardPass), anchorProducer.Position + new Vector2(280f, -180f));
                changed = true;
            }
            toonForwardNode.DefineNode();

            // 3. ToonOutlinePass
            var toonOutlineNode = lightingNodes.FirstOrDefault(n => n.GetPassType() == typeof(ToonOutlinePass));
            if (toonOutlineNode == null)
            {
                toonOutlineNode = CreatePassNode(lightingScope, typeof(ToonOutlinePass), toonForwardNode.Position + new Vector2(300f, 0f));
                changed = true;
            }
            toonOutlineNode.DefineNode();

            // 4. ToonEyeOverlayPass
            var toonEyeNode = lightingNodes.FirstOrDefault(n => n.GetPassType() == typeof(ToonEyeOverlayPass));
            if (toonEyeNode == null)
            {
                toonEyeNode = CreatePassNode(lightingScope, typeof(ToonEyeOverlayPass), toonOutlineNode.Position + new Vector2(300f, 0f));
                changed = true;
            }
            toonEyeNode.DefineNode();

            // Resolve Color & Depth ports across the 3-stage Toon chain
            IPort fwdColorIn = GetColorInputPort(toonForwardNode);
            IPort fwdColorOut = GetColorOutputPort(toonForwardNode);
            IPort fwdDepthIn = GetDepthInputPort(toonForwardNode);
            IPort fwdDepthOut = GetDepthOutputPort(toonForwardNode);

            IPort outColorIn = GetColorInputPort(toonOutlineNode);
            IPort outColorOut = GetColorOutputPort(toonOutlineNode);
            IPort outDepthIn = GetDepthInputPort(toonOutlineNode);
            IPort outDepthOut = GetDepthOutputPort(toonOutlineNode);

            IPort eyeColorIn = GetColorInputPort(toonEyeNode);
            IPort eyeColorOut = GetColorOutputPort(toonEyeNode);
            IPort eyeDepthIn = GetDepthInputPort(toonEyeNode);

            if (fwdColorIn == null || fwdColorOut == null || fwdDepthIn == null || fwdDepthOut == null
                || outColorIn == null || outColorOut == null || outDepthIn == null || outDepthOut == null
                || eyeColorIn == null || eyeColorOut == null || eyeDepthIn == null)
            {
                throw new InvalidOperationException($"Failed to resolve Toon pass Color/Depth ports in '{graphPath}'.");
            }

            // Splice Color: anchorColorOut -> ToonForward -> ToonOutline -> ToonEyeOverlay -> downstream consumers
            var downstreamColorConsumers = new List<IPort>();
            anchorColorOut.GetConnectedPorts(downstreamColorConsumers);
            bool alreadySpliced = downstreamColorConsumers.Any(p => ReferenceEquals(p.GetNode(), toonForwardNode));
            if (!alreadySpliced)
            {
                foreach (var consumer in downstreamColorConsumers)
                {
                    if (ReferenceEquals(consumer.GetNode(), toonForwardNode)
                        || ReferenceEquals(consumer.GetNode(), toonOutlineNode)
                        || ReferenceEquals(consumer.GetNode(), toonEyeNode))
                    {
                        continue;
                    }

                    lightingScope.Disconnect(anchorColorOut, consumer);
                    if (!lightingScope.Connect(eyeColorOut, consumer))
                    {
                        throw new InvalidOperationException(
                            $"Failed to rewire SceneColor consumer '{consumer.GetNode()}.{consumer.Name}' to ToonEyeOverlayPass.");
                    }
                }

                if (!lightingScope.Connect(anchorColorOut, fwdColorIn))
                    throw new InvalidOperationException("Failed to connect SceneColor -> ToonCharacterForwardPass.");
                changed = true;
            }

            changed |= ConnectIfMissing(lightingScope, fwdColorOut, outColorIn);
            changed |= ConnectIfMissing(lightingScope, outColorOut, eyeColorIn);

            // Wire sequential Depth/Stencil chain so Stencil Bit 6 (BangMask) written in ToonForward
            // and Depth written in ToonOutline execute strictly before ToonEyeOverlay.
            changed |= ConnectIfMissing(lightingScope, depthSource, fwdDepthIn);
            changed |= ConnectIfMissing(lightingScope, fwdDepthOut, outDepthIn);
            changed |= ConnectIfMissing(lightingScope, outDepthOut, eyeDepthIn);

            // The outline updates the existing velocity attachment in place. Earlier readers
            // (e.g. Lumen feeding Deferred) must not acquire a dependency on the outline.
            IPort outlineMvIn = toonOutlineNode.GetInputPortByName("m_MotionVectorTexture_In")
                ?? toonOutlineNode.GetInputPortByName("m_MotionVectorTexture");
            if (outlineMvIn != null && !outlineMvIn.IsConnected)
            {
                IPort source = motionVectorNode?.GetOutputPortByName("m_MotionVectorTexture_Out")
                    ?? motionVectorNode?.GetOutputPortByName("m_MotionVectorTexture")
                    ?? FindMotionVectorInput(graph, lightingScope, toonOutlineNode);
                changed |= ConnectIfMissing(lightingScope, source, outlineMvIn);
            }

            // Connect DirectionalShadow, Lumen RealtimeDiffuseGI, and Clustered LightGrid ports to ToonCharacterForwardPass
            if (shadowSource != null)
                changed |= ConnectIfMissing(lightingScope, shadowSource, toonForwardNode.GetInputPortByName("m_DirectionalShadowTexture"));

            IPort lumenDiffuseSource = deferred.GetInputPortByName("m_RealtimeDiffuseGI")?.FirstConnectedPort;
            if (lumenDiffuseSource != null)
                changed |= ConnectIfMissing(lightingScope, lumenDiffuseSource, toonForwardNode.GetInputPortByName("m_RealtimeDiffuseGI"));

            ConnectLightPort(lightingScope, deferred, lightGrid, toonForwardNode, "m_DirectionalLightBuffer", ref changed);
            ConnectLightPort(lightingScope, deferred, lightGrid, toonForwardNode, "m_PunctualLightBuffer", ref changed);
            ConnectLightPort(lightingScope, deferred, lightGrid, toonForwardNode, "m_AreaLightBuffer", ref changed);
            ConnectLightPort(lightingScope, deferred, lightGrid, toonForwardNode, "m_ReflectionProbeBuffer", ref changed);
            ConnectLightPort(lightingScope, deferred, lightGrid, toonForwardNode, "m_LayeredOffsetBuffer", ref changed);
            ConnectLightPort(lightingScope, deferred, lightGrid, toonForwardNode, "m_LayeredLightListBuffer", ref changed);
            ConnectLightPort(lightingScope, deferred, lightGrid, toonForwardNode, "m_LogBaseBuffer", ref changed);

            if (changed)
            {
                GraphDatabase.SaveGraph(graph);
                AssetDatabase.ImportAsset(graphPath, ImportAssetOptions.ForceSynchronousImport);
            }

            return changed;
        }

        // Lighting may be a subgraph. Resolve the actual upstream pass and field instead
        // of relying on display names or confusing velocity with object motion depth.
        private static IPort FindMotionVectorInput(
            RenderGraphEditorGraph graph, RenderGraphEditorGraph scope, RenderPassNodeData outline)
        {
            var flattened = RenderGraphSubSystemCompilationUtility.Flatten(graph);
            foreach (var variable in scope.GetNodes().OfType<IVariableNode>())
            {
                if (variable.Variable?.VariableKind != VariableKind.Input || variable.OutputPortCount == 0)
                    continue;

                IPort port = variable.GetOutputPort(0);
                IPort source = RenderGraphSubSystemCompilationUtility.ResolveInputConnection(flattened, outline, port);
                if (source?.GetNode() is RenderPassNodeData pass && pass.GetPassType() == typeof(MotionVectorPass)
                    && (source.Name == "m_MotionVectorTexture" || source.Name == "m_MotionVectorTexture_Out"))
                    return port;
            }

            return null;
        }

        private static RenderPassNodeData ResolveColorAnchor(
            RenderPassNodeData deferred,
            RenderPassNodeData sssNode,
            RenderPassNodeData causticsNode,
            RenderPassNodeData skyNode)
        {
            // Walk downstream from DeferredLightingPass through SSS -> Caustics -> SkyInjection if present.
            if (skyNode != null && GetColorOutputPort(skyNode) != null)
                return skyNode;
            if (causticsNode != null && GetColorOutputPort(causticsNode) != null)
                return causticsNode;
            if (sssNode != null && GetColorOutputPort(sssNode) != null)
                return sssNode;
            return deferred;
        }

        private static IPort ResolveDepthSource(
            RenderPassNodeData deferred,
            RenderPassNodeData skyNode,
            RenderPassNodeData preDepthNode)
        {
            if (skyNode != null)
            {
                IPort skyDepthOut = GetDepthOutputPort(skyNode);
                if (skyDepthOut != null && (GetDepthInputPort(skyNode)?.IsConnected ?? false))
                    return skyDepthOut;
            }

            return deferred.GetInputPortByName("m_DepthTexture")?.FirstConnectedPort
                ?? preDepthNode?.GetOutputPortByName("m_DepthAttachment_Out")
                ?? preDepthNode?.GetOutputPortByName("m_DepthAttachment");
        }

        private static IPort GetColorInputPort(RenderPassNodeData node)
        {
            return node.GetInputPortByName("m_ColorTexture_In")
                ?? node.GetInputPortByName("m_ColorTexture")
                ?? node.GetInputPortByName("m_ColorTarget_In")
                ?? node.GetInputPortByName("m_ColorTarget");
        }

        private static IPort GetColorOutputPort(RenderPassNodeData node)
        {
            return node.GetOutputPortByName("m_ColorTexture_Out")
                ?? node.GetOutputPortByName("m_ColorTexture")
                ?? node.GetOutputPortByName("m_ColorTarget_Out")
                ?? node.GetOutputPortByName("m_ColorTarget");
        }

        private static IPort GetDepthInputPort(RenderPassNodeData node)
        {
            return node.GetInputPortByName("m_DepthTexture_In")
                ?? node.GetInputPortByName("m_DepthTexture");
        }

        private static IPort GetDepthOutputPort(RenderPassNodeData node)
        {
            return node.GetOutputPortByName("m_DepthTexture_Out")
                ?? node.GetOutputPortByName("m_DepthTexture");
        }

        private static void ConnectLightPort(
            RenderGraphEditorGraph scope,
            RenderPassNodeData deferred,
            RenderPassNodeData lightGrid,
            RenderPassNodeData targetNode,
            string fieldName,
            ref bool changed)
        {
            IPort source = deferred.GetInputPortByName(fieldName)?.FirstConnectedPort
                ?? lightGrid?.GetOutputPortByName(fieldName)
                ?? lightGrid?.GetOutputPortByName($"{fieldName}_Out");
            if (source == null)
                return;

            changed |= ConnectIfMissing(scope, source, targetNode.GetInputPortByName(fieldName));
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
