using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace VividRP.Runtime.Lighting
{
    [StructLayout(LayoutKind.Sequential)]
    public struct VividLightCameraCullSummary
    {
        public int InputLocalLightCount;
        public int VisibleLocalLightCount;
        public int ShadowedPunctualCount;
        public int ShadowedAreaCount;
        public int UnshadowedPunctualCount;
        public int UnshadowedAreaCount;
        public int ReGIRLightCount;
        public int ShadowCandidateCount;

        public int ShadowedTotalCount => ShadowedPunctualCount + ShadowedAreaCount;
        public int PunctualTotalCount => ShadowedPunctualCount + UnshadowedPunctualCount;
        public int AreaTotalCount => ShadowedAreaCount + UnshadowedAreaCount;
    }

    /// <summary>
    /// Parallel per-light classification: scene/preview isolation, camera cullingMask,
    /// conservative frustum (single or stereo union) sphere test, and world-space ReGIR box test.
    /// </summary>
    [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
    internal struct VividLightCameraClassifyJob : IJobParallelFor
    {
        public const byte FlagFrustumVisible = 1 << 0;
        public const byte FlagReGIRVisible = 1 << 1;
        public const int PlanesPerFrustum = 6;

        [ReadOnly] public NativeArray<VividLocalLightCullRecord> CullingRecords;
        [ReadOnly] public NativeArray<float4> FrustumPlanes;

        [WriteOnly] public NativeArray<byte> ClassifyMask;

        public int FrustumCount;
        public int CameraCullingMask;
        public int CameraSceneHandle;
        public float3 ReGIRBoxCenterWS;
        public float3 ReGIRBoxHalfExtents;

        public void Execute(int index)
        {
            VividLocalLightCullRecord rec = CullingRecords[index];
            uint flags = rec.flagsAndKind;

            if ((flags & (uint) VividLocalLightFlags.Active) == 0u)
            {
                ClassifyMask[index] = 0;
                return;
            }

            // Scene / PreviewScene isolation
            if (CameraSceneHandle != 0)
            {
                if (rec.sceneHandle != CameraSceneHandle
                    && !(rec.sceneHandle == 0 && !VividLocalLightFlagUtility.IsPreviewScene(flags)))
                {
                    ClassifyMask[index] = 0;
                    return;
                }
            }
            else if (VividLocalLightFlagUtility.IsPreviewScene(flags))
            {
                ClassifyMask[index] = 0;
                return;
            }

            // Camera cullingMask vs Light cullingMask
            if ((rec.cullingMask & CameraCullingMask) == 0)
            {
                ClassifyMask[index] = 0;
                return;
            }

            byte result = 0;
            if (IsSphereInAnyFrustum(rec.cullingCenterWS, rec.cullingRadius))
                result |= FlagFrustumVisible;

            if (VividLocalLightFlagUtility.IsReGIREligible(flags)
                && SphereIntersectsAabb(rec.cullingCenterWS, rec.cullingRadius, ReGIRBoxCenterWS, ReGIRBoxHalfExtents))
            {
                result |= FlagReGIRVisible;
            }

            ClassifyMask[index] = result;
        }

        private bool IsSphereInAnyFrustum(float3 center, float radius)
        {
            for (int f = 0; f < FrustumCount; f++)
            {
                int planeBase = f * PlanesPerFrustum;
                bool inside = true;
                for (int p = 0; p < PlanesPerFrustum; p++)
                {
                    float4 plane = FrustumPlanes[planeBase + p];
                    if (math.all(plane == 0.0f))
                        continue;

                    if (math.dot(plane.xyz, center) + plane.w < -radius)
                    {
                        inside = false;
                        break;
                    }
                }

                if (inside)
                    return true;
            }

            return false;
        }

        private static bool SphereIntersectsAabb(
            float3 sphereCenter,
            float sphereRadius,
            float3 boxCenter,
            float3 boxHalfExtents)
        {
            float3 delta = math.abs(sphereCenter - boxCenter) - boxHalfExtents;
            float3 outside = math.max(delta, float3.zero);
            return math.lengthsq(outside) <= sphereRadius * sphereRadius;
        }
    }

    /// <summary>
    /// Deterministic single-pass 4-bucket compaction producing:
    /// 1) VisibleLocalLightSlots strictly ordered [SP | SA | UP | UA] (zero GPU sorting cost for LightGrid!)
    /// 2) ShadowCandidates with precomputed screen diameter for VirtualShadowMapLocalLightGrid
    /// 3) ReGIRLightSlots for ReGIR & Lumen Surface Cache
    /// </summary>
    [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
    internal struct VividLightCameraCompactJob : IJob
    {
        [ReadOnly] public NativeArray<VividLocalLightCullRecord> CullingRecords;
        [ReadOnly] public NativeArray<byte> ClassifyMask;
        [ReadOnly] public NativeArray<VividLocalLightCullGpuData> CullGpuMirror;
        [ReadOnly] public NativeArray<VividLocalLightShadowMeta> ShadowMetaMirror;

        [WriteOnly] public NativeArray<uint> VisibleLocalLightSlots;
        [WriteOnly] public NativeArray<uint> ReGIRLightSlots;
        [WriteOnly] public NativeArray<VividShadowLightCandidate> ShadowCandidates;
        [WriteOnly] public NativeArray<VividLightCameraCullSummary> Summary;

        public int InputCount;
        public float3 CameraPosWS;
        public float TanHalfFovY;
        public int ViewportHeight;
        public int IsOrthographic;
        public float OrthoHeightWorld;

        public void Execute()
        {
            int c0 = 0; // ShadowedPunctual
            int c1 = 0; // ShadowedArea
            int c2 = 0; // UnshadowedPunctual
            int c3 = 0; // UnshadowedArea

            for (int i = 0; i < InputCount; i++)
            {
                if ((ClassifyMask[i] & VividLightCameraClassifyJob.FlagFrustumVisible) == 0)
                    continue;

                VividLightBucket bucket = VividLocalLightFlagUtility.GetBucket(CullingRecords[i].flagsAndKind);
                switch (bucket)
                {
                    case VividLightBucket.ShadowedPunctual: c0++; break;
                    case VividLightBucket.ShadowedArea: c1++; break;
                    case VividLightBucket.UnshadowedPunctual: c2++; break;
                    default: c3++; break;
                }
            }

            int cursor0 = 0;
            int cursor1 = c0;
            int cursor2 = c0 + c1;
            int cursor3 = c0 + c1 + c2;
            int regirCount = 0;
            int shadowCount = 0;

            for (int i = 0; i < InputCount; i++)
            {
                byte mask = ClassifyMask[i];
                if (mask == 0)
                    continue;

                VividLocalLightCullRecord rec = CullingRecords[i];
                int slot = rec.stableSlotIndex;

                if ((mask & VividLightCameraClassifyJob.FlagFrustumVisible) != 0)
                {
                    VividLightBucket bucket = VividLocalLightFlagUtility.GetBucket(rec.flagsAndKind);
                    int writeIdx = bucket switch
                    {
                        VividLightBucket.ShadowedPunctual => cursor0++,
                        VividLightBucket.ShadowedArea => cursor1++,
                        VividLightBucket.UnshadowedPunctual => cursor2++,
                        _ => cursor3++,
                    };
                    VisibleLocalLightSlots[writeIdx] = (uint) slot;

                    if (VividLocalLightFlagUtility.CastsShadows(rec.flagsAndKind)
                        && (uint) slot < (uint) ShadowMetaMirror.Length
                        && (uint) slot < (uint) CullGpuMirror.Length)
                    {
                        VividLocalLightShadowMeta meta = ShadowMetaMirror[slot];
                        VividLocalLightCullGpuData cullGpu = CullGpuMirror[slot];
                        float projectedDiameter = ComputeProjectedScreenDiameter(
                            rec.positionWS,
                            rec.vsmEffectiveRadius);

                        ShadowCandidates[shadowCount++] = new VividShadowLightCandidate
                        {
                            lightEntityId = meta.lightEntityId,
                            localLightSlot = slot,
                            typeAndFlags = rec.flagsAndKind,
                            positionWS = rec.positionWS,
                            effectiveRange = rec.vsmEffectiveRadius,
                            rotationWS = cullGpu.rotationWS,
                            spotAngle = meta.spotAngle,
                            sourceRadius = meta.sourceRadius,
                            shadowStrength = meta.shadowStrength,
                            projectedScreenDiameterPx = projectedDiameter,
                        };
                    }
                }

                if ((mask & VividLightCameraClassifyJob.FlagReGIRVisible) != 0)
                    ReGIRLightSlots[regirCount++] = (uint) slot;
            }

            Summary[0] = new VividLightCameraCullSummary
            {
                InputLocalLightCount = InputCount,
                VisibleLocalLightCount = c0 + c1 + c2 + c3,
                ShadowedPunctualCount = c0,
                ShadowedAreaCount = c1,
                UnshadowedPunctualCount = c2,
                UnshadowedAreaCount = c3,
                ReGIRLightCount = regirCount,
                ShadowCandidateCount = shadowCount,
            };
        }

        private float ComputeProjectedScreenDiameter(float3 lightPosWS, float radius)
        {
            if (ViewportHeight <= 0 || radius <= 0.0f)
                return 0.0f;

            if (IsOrthographic != 0)
                return OrthoHeightWorld > 1e-5f ? (2.0f * radius / OrthoHeightWorld) * ViewportHeight : ViewportHeight;

            float dist = math.length(lightPosWS - CameraPosWS);
            if (dist <= radius + 1e-4f)
                return ViewportHeight * 2.0f;

            float halfHeightAtDist = math.max(dist * TanHalfFovY, 1e-4f);
            return (radius / halfHeightAtDist) * ViewportHeight;
        }
    }
}
