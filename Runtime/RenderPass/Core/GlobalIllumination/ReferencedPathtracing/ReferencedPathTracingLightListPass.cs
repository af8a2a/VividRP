using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// Builds the deterministic, camera-independent light inventory used by the
    /// reference path tracer. Sampling and visibility are integrated separately.
    /// </summary>
    public sealed class ReferencedPathTracingLightListPass : ComputePass
    {
        private static readonly ReferencedPathTracingLightRecord[]
            s_EmptyLightUpload = new ReferencedPathTracingLightRecord[1];

        [RenderGraphResource(Name = "ReferenceLightList", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_ReferenceLightList;

        [RenderGraphResource(
            Name = "ReferenceLightListParameters",
            Access = AccessFlags.Write)]
        private RenderGraphBuffer m_ReferenceLightListParameters;

        private readonly ReferencedPathTracingLightListBuilder.BuildWorkspace
            m_BuildWorkspace = new();
        private ReferencedPathTracingLightListBuildResult m_BuildResult;
        private uint m_LastSceneToken;
        private uint m_LastSceneRevision;
        private bool m_HasBuiltList;

        public ReferencedPathTracingLightListPass()
        {
            profilingSampler =
                new ProfilingSampler(nameof(ReferencedPathTracingLightListPass));
            m_ReferenceLightList = RenderGraphBuffer.CreateStructured(
                "ReferenceLightList",
                1,
                ReferencedPathTracingLightRecord.Stride);
            m_ReferenceLightListParameters = RenderGraphBuffer.CreateStructured(
                "ReferenceLightListParameters",
                ReferencedPathTracingLightSpatialIndexBuilder
                    .EmptyStorageBlockCount,
                ReferencedPathTracingLightListStorageBlock.Stride);
        }

        public override void Create()
        {
            Lighting.VividLightSystem.EnsureInitialized();
        }

        public override void Prepare(ContextContainer frameData)
        {
            var lightScene = Lighting.VividLightSystem.Scene;
            bool buffersReady = m_ReferenceLightList?.ImportedGraphicsBuffer != null
                && m_ReferenceLightList.ImportedGraphicsBuffer.IsValid()
                && m_ReferenceLightListParameters?.ImportedGraphicsBuffer != null
                && m_ReferenceLightListParameters.ImportedGraphicsBuffer.IsValid();

            if (m_HasBuiltList
                && buffersReady
                && lightScene != null
                && lightScene.SceneToken == m_LastSceneToken
                && lightScene.SceneRevision == m_LastSceneRevision)
            {
                return;
            }

            var lightDatabase = VividLightRenderDatabase.instance;
            lightDatabase.BuildSceneLightSnapshotAndSchedulePrepare(false);
            lightDatabase.CompleteSceneLightPrepare();
            m_BuildResult =
                ReferencedPathTracingLightListBuilder.Build(
                    lightDatabase.sceneLightData,
                    m_BuildWorkspace);

            ConfigureBuffer(
                m_ReferenceLightList,
                Mathf.Max(m_BuildResult.recordCount, 1),
                ReferencedPathTracingLightRecord.Stride,
                "ReferenceLightList");
            ConfigureBuffer(
                m_ReferenceLightListParameters,
                Mathf.Max(m_BuildResult.storageBlockCount, 1),
                ReferencedPathTracingLightListStorageBlock.Stride,
                "ReferenceLightListParameters");
            m_ReferenceLightList.EnsureImportedBuffer();
            m_ReferenceLightListParameters.EnsureImportedBuffer();
            if (m_BuildResult.recordCount > 0)
            {
                m_ReferenceLightList.SetData(
                    m_BuildResult.records,
                    0,
                    0,
                    m_BuildResult.recordCount);
            }
            else
            {
                m_ReferenceLightList.SetData(s_EmptyLightUpload);
            }

            m_ReferenceLightListParameters.SetData(
                m_BuildResult.storageBlocks,
                0,
                0,
                m_BuildResult.storageBlockCount);

            if (lightScene != null)
            {
                m_LastSceneToken = lightScene.SceneToken;
                m_LastSceneRevision = lightScene.SceneRevision;
                m_HasBuiltList = true;
            }
        }

        public override void Record(ComputePassContext context)
        {
        }

        public override void Dispose()
        {
            m_ReferenceLightList?.ClearImportedBuffer();
            m_ReferenceLightListParameters?.ClearImportedBuffer();
            m_BuildResult = default;
            m_HasBuiltList = false;
            m_LastSceneToken = 0u;
            m_LastSceneRevision = 0u;
        }

        private static void ConfigureBuffer(
            RenderGraphBuffer buffer,
            int count,
            int stride,
            string name)
        {
            if (buffer?.desc == null)
                return;

            buffer.desc.Count = Mathf.Max(count, 1);
            buffer.desc.Stride = stride;
            buffer.desc.Target = GraphicsBuffer.Target.Structured;
            buffer.desc.Name = name;
        }
    }
}
