using System.Runtime.InteropServices;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.Lighting
{
    internal enum SceneLightDomain : byte
    {
        None = 0,
        Local = 1,
        Directional = 2,
    }

    /// <summary>
    /// Compact light classification and filtering header shared across all Light ECS archetypes (16 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneLightHeader : ISceneComponentData
    {
        public SceneLightDomain Domain;
        public byte IsActiveRealtime;
        public byte IsPreviewScene;
        private byte m_Pad0;
        public VividLocalLightKind LocalKind;
        public int CullingMask;
        public float Intensity;
    }

    /// <summary>
    /// ECS value-type mirror of VividLocalLightCullGpuData (64 bytes), updated directly in Burst
    /// by VividLightEcsModule's transform fast path without managed UnityEngine.Light access.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneLocalLightCullComponent : ISceneComponentData
    {
        public VividLocalLightCullGpuData Value;
    }

    /// <summary>
    /// ECS value-type mirror of VividLocalLightShadingGpuData (128 bytes), updated directly in Burst
    /// by VividLightEcsModule's transform fast path.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneLocalLightShadingComponent : ISceneComponentData
    {
        public VividLocalLightShadingGpuData Value;
    }

    /// <summary>
    /// ECS value-type mirror of VividLocalLightCullRecord (48 bytes). Note that stableSlotIndex is
    /// stamped by VividLightScene upon consumption so SceneWorld remains decoupled from GPU slot allocation.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneLocalLightCullRecordComponent : ISceneComponentData
    {
        public VividLocalLightCullRecord Value;
    }

    /// <summary>
    /// ECS value-type mirror of VividLocalLightShadowMeta (24 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneLocalLightShadowMetaComponent : ISceneComponentData
    {
        public VividLocalLightShadowMeta Value;
    }

    /// <summary>
    /// ECS value-type mirror of VividDirectionalLightRecord (88 bytes), with directionWS updated
    /// directly in Burst by VividLightEcsModule's transform fast path.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneDirectionalLightComponent : ISceneComponentData
    {
        public VividDirectionalLightRecord Value;
    }
}
