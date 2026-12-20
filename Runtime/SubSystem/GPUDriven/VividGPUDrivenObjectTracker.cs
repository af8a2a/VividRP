using System;
using Unity.Collections;
using UnityEngine;
using VividRP.Runtime.GPUDriven.Bindless;
using VividRP.Runtime.GPUDriven.ObjectDispatching;

namespace VividRP.Runtime.GPUDriven
{
    internal sealed class VividGPUDrivenObjectTracker : IDisposable, IAssetRevisionListener
    {
        private readonly BindlessTextureContainer m_BindlessTextureContainer;
        private bool m_IsDisposed;

        public VividGPUDrivenObjectTracker(BindlessTextureContainer bindlessTextureContainer)
        {
            m_BindlessTextureContainer = bindlessTextureContainer
                ?? throw new ArgumentNullException(nameof(bindlessTextureContainer));

            // Unity 7 ObjectDispatcher type tracking matches exact concrete types (no subclass
            // inheritance), so subscribe to concrete Texture subtypes via shared AssetRevisionBus.
            AssetRevisionBus.Subscribe(VividTrackedAssetKind.Texture2D, this);
            AssetRevisionBus.Subscribe(VividTrackedAssetKind.Texture3D, this);
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_IsDisposed = true;
            AssetRevisionBus.Unsubscribe(VividTrackedAssetKind.Texture2D, this);
            AssetRevisionBus.Unsubscribe(VividTrackedAssetKind.Texture3D, this);
        }

        public void OnAssetChanges(
            VividTrackedAssetKind kind,
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed)
                return;

            if (changedIds.Length > 0)
                m_BindlessTextureContainer.AddPotentialDirtyTextureIdRange(changedIds);
            if (destroyedIds.Length > 0)
                m_BindlessTextureContainer.AddPotentialDestroyedDirtyTextureRange(destroyedIds);
        }
    }
}
