using System;
using UnityEngine;

namespace VividRP.Runtime.GPUDriven.Meshlets
{
    // On disk the mesh and field bounds are UE mesh-local centimetres, and mip 0 is the finest.
    public sealed class VividSparseMeshDistanceField : ScriptableObject
    {
        [Serializable]
        internal struct Mip
        {
            public Vector3Int Dimensions;
            public Vector3 VolumeToVirtualUVScale, VolumeToVirtualUVAdd;
            public Vector2 DistanceFieldToVolumeScaleBias;
            public uint[] Indirection;
            public byte[] Bricks;
        }

        [SerializeField] internal string SourceObjectPath;
        [SerializeField] internal Bounds GeometryBoundsCm, FieldBoundsCm;
        [SerializeField] internal bool MostlyTwoSided;
        [SerializeField] internal Mip[] Mips;
        private static uint s_GlobalRevision = 1u;

        internal static uint GlobalRevision => s_GlobalRevision;
        internal uint Revision { get; private set; }

        private void MarkChanged()
        {
            unchecked
            {
                ++Revision;
                if (++s_GlobalRevision == 0u)
                    s_GlobalRevision = 1u;
            }
        }

        private void OnEnable() => MarkChanged();
        private void OnValidate() => MarkChanged();
        private void OnDestroy() => MarkChanged();
    }
}
