using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.RenderPass.Core
{
    // Some raster graphs do not run RTASBuildPass. Only the opt-in contact path needs a
    // local structure on those graphs. Keep it across frames and refresh native instances
    // rather than retaining scene objects or CPU-readable mesh data.
    internal sealed class SdfContactScene : IDisposable
    {
        private readonly RayTracingInstanceCullingTest[] tests = new RayTracingInstanceCullingTest[1];
        private VividRayTracingSettingsData shared;
        private RayTracingAccelerationStructure local;

        internal void Prepare(ContextContainer frameData, Camera camera)
        {
            shared = frameData.Contains<VividRayTracingSettingsData>()
                ? frameData.Get<VividRayTracingSettingsData>() : null;
            if (shared?.sceneAccelerationStructure != null)
                return;

            shared = null;
            local ??= new RayTracingAccelerationStructure(new RayTracingAccelerationStructure.Settings
            {
                managementMode = RayTracingAccelerationStructure.ManagementMode.Manual,
                rayTracingModeMask = RayTracingAccelerationStructure.RayTracingModeMask.Everything,
                layerMask = ~0
            });

            // Keep occluders just outside the view, including those hidden by the receiver.
            tests[0] = new RayTracingInstanceCullingTest
            {
                allowOpaqueMaterials = true,
                layerMask = camera.cullingMask,
                shadowCastingModeMask = (1 << (int)ShadowCastingMode.On) | (1 << (int)ShadowCastingMode.TwoSided)
                    | (1 << (int)ShadowCastingMode.ShadowsOnly),
                instanceMask = 0xff
            };
            var config = new RayTracingInstanceCullingConfig
            {
                flags = RayTracingInstanceCullingFlags.IgnoreReflectionProbes
                    | RayTracingInstanceCullingFlags.EnableLODCulling | RayTracingInstanceCullingFlags.EnableMeshLOD,
                instanceTests = tests
            };
            config.lodParameters.cameraPosition = camera.transform.position;
            config.lodParameters.fieldOfView = camera.fieldOfView;
            config.lodParameters.cameraPixelHeight = Mathf.Max(1, camera.pixelHeight);
            config.lodParameters.orthoSize = camera.orthographicSize;
            config.lodParameters.isOrthographic = camera.orthographic;
            config.triangleCullingConfig.forceDoubleSided = true;
            config.subMeshFlagsConfig.opaqueMaterials = RayTracingSubMeshFlags.Enabled | RayTracingSubMeshFlags.ClosestHitOnly;
            local.ClearInstances();
            local.CullInstances(ref config);
        }

        internal RayTracingAccelerationStructure Resolve(ComputeCommandBuffer cmd)
        {
            if (shared != null)
                return shared.hasBuiltAccelerationStructure ? shared.sceneAccelerationStructure : null;
            if (local == null || local.GetInstanceCount() == 0)
                return null;
            cmd.BuildRayTracingAccelerationStructure(local);
            return local;
        }

        public void Dispose()
        {
            shared = null;
            local?.Dispose();
            local = null;
        }
    }
}
