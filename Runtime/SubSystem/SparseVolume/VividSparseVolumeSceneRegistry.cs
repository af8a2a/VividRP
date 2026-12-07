using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VividRP.Runtime
{
    /// <summary>
    /// Zero-allocation scene-isolated registry for active <see cref="VividSparseVolumeComponent"/> instances.
    /// Mirrors <see cref="VividFluidSmokeSceneRegistry"/> scene/Prefab-Stage isolation and deterministic EntityId sorting.
    /// </summary>
    public static class VividSparseVolumeSceneRegistry
    {
        private static readonly List<VividSparseVolumeComponent> s_Volumes = new(16);

        public static int VolumeCount
        {
            get
            {
                PurgeDestroyed(s_Volumes);
                return s_Volumes.Count;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_Volumes.Clear();
        }

        public static void Register(VividSparseVolumeComponent volume)
        {
            if (volume == null || s_Volumes.Contains(volume))
                return;
            s_Volumes.Add(volume);
        }

        public static void Unregister(VividSparseVolumeComponent volume)
        {
            if (volume == null)
                return;
            s_Volumes.Remove(volume);
        }

        public static int CollectVolumes(Camera camera, List<VividSparseVolumeComponent> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            PurgeDestroyed(s_Volumes);
            if (s_Volumes.Count == 0)
                return 0;

            bool hasExplicitScene = TryResolveCameraScene(camera, out var cameraScene);
            for (int i = 0; i < s_Volumes.Count; i++)
            {
                var vol = s_Volumes[i];
                if (vol == null || !vol.isActiveAndEnabled || !vol.IsContributing())
                    continue;
                if (hasExplicitScene && vol.gameObject.scene != cameraScene)
                    continue;

                destination.Add(vol);
            }

            // Deterministic insertion sort by EntityId (0 B GC)
            for (int i = 1; i < destination.Count; i++)
            {
                var key = destination[i];
                var keyId = key.GetEntityId();
                int j = i - 1;
                while (j >= 0 && destination[j].GetEntityId() > keyId)
                {
                    destination[j + 1] = destination[j];
                    j--;
                }
                destination[j + 1] = key;
            }

            return destination.Count;
        }

        private static bool TryResolveCameraScene(Camera camera, out Scene scene)
        {
            if (camera != null && camera.scene.IsValid())
            {
                scene = camera.scene;
                return true;
            }
            scene = default;
            return false;
        }

        private static void PurgeDestroyed<T>(List<T> list) where T : UnityEngine.Object
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] == null)
                    list.RemoveAt(i);
            }
        }
    }
}
