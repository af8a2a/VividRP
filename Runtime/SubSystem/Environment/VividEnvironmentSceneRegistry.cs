using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
#if UNITY_EDITOR
using UnityEditor.SceneManagement;
#endif

namespace VividRP.Runtime
{
    /// <summary>
    /// Zero-allocation scene registry for UE5-aligned environment components
    /// (<see cref="VividSkyAtmosphere"/>, <see cref="VividSkyLight"/>,
    /// <see cref="VividExponentialHeightFog"/>, and <see cref="VividLocalFogVolume"/>).
    /// Handles multi-scene / Prefab Stage isolation and deterministic priority resolution.
    /// </summary>
    public static class VividEnvironmentSceneRegistry
    {
        private static readonly List<VividSkyAtmosphere> s_SkyAtmospheres = new(4);
        private static readonly List<VividSkyLight> s_SkyLights = new(4);
        private static readonly List<VividExponentialHeightFog> s_HeightFogs = new(4);
        private static readonly List<VividLocalFogVolume> s_LocalFogVolumes = new(64);

        public static int SkyAtmosphereCount => s_SkyAtmospheres.Count;
        public static int SkyLightCount => s_SkyLights.Count;
        public static int ExponentialHeightFogCount => s_HeightFogs.Count;
        public static int LocalFogVolumeCount => s_LocalFogVolumes.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            VividEnvironmentEcsModule.ResetForDomainReload();
            s_SkyAtmospheres.Clear();
            s_SkyLights.Clear();
            s_HeightFogs.Clear();
            s_LocalFogVolumes.Clear();
        }

        internal static void Register(VividSkyAtmosphere component)
        {
            RegisterUnique(s_SkyAtmospheres, component);
        }

        internal static void Unregister(VividSkyAtmosphere component)
        {
            s_SkyAtmospheres.Remove(component);
        }

        internal static void Register(VividSkyLight component)
        {
            RegisterUnique(s_SkyLights, component);
        }

        internal static void Unregister(VividSkyLight component)
        {
            s_SkyLights.Remove(component);
        }

        internal static void Register(VividExponentialHeightFog component)
        {
            RegisterUnique(s_HeightFogs, component);
        }

        internal static void Unregister(VividExponentialHeightFog component)
        {
            s_HeightFogs.Remove(component);
        }

        internal static void Register(VividLocalFogVolume component)
        {
            RegisterUnique(s_LocalFogVolumes, component);
            VividEnvironmentEcsModule.NotifyVolumeEnabledOrChanged(component);
        }

        internal static void Unregister(VividLocalFogVolume component)
        {
            s_LocalFogVolumes.Remove(component);
            VividEnvironmentEcsModule.NotifyVolumeDisabled(component);
        }

        internal static void MarkLocalFogVolumeDirty(VividLocalFogVolume component)
        {
            VividEnvironmentEcsModule.NotifyVolumeEnabledOrChanged(component);
        }

        public static VividSkyAtmosphere ResolveSkyAtmosphere(Camera camera)
        {
            return ResolvePrimary(s_SkyAtmospheres, camera, out _);
        }

        public static VividSkyAtmosphere ResolveSkyAtmosphere(Camera camera, out int activeCandidateCount)
        {
            return ResolvePrimary(s_SkyAtmospheres, camera, out activeCandidateCount);
        }

        public static VividSkyLight ResolveSkyLight(Camera camera)
        {
            return ResolvePrimary(s_SkyLights, camera, out _);
        }

        public static VividSkyLight ResolveSkyLight(Camera camera, out int activeCandidateCount)
        {
            return ResolvePrimary(s_SkyLights, camera, out activeCandidateCount);
        }

        public static VividExponentialHeightFog ResolveExponentialHeightFog(Camera camera)
        {
            return ResolvePrimary(s_HeightFogs, camera, out _);
        }

        public static VividExponentialHeightFog ResolveExponentialHeightFog(Camera camera, out int activeCandidateCount)
        {
            return ResolvePrimary(s_HeightFogs, camera, out activeCandidateCount);
        }

        public static int CollectLocalFogVolumes(Camera camera, List<VividLocalFogVolume> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            PurgeDestroyed(s_LocalFogVolumes);

            var hasCameraScene = TryGetFilterScene(camera, out var filterScene);
            for (int i = 0; i < s_LocalFogVolumes.Count; i++)
            {
                var volume = s_LocalFogVolumes[i];
                if (volume == null || !volume.isActiveAndEnabled || !volume.IsContributing())
                    continue;

                if (!MatchesCameraScene(volume.gameObject.scene, hasCameraScene, filterScene))
                    continue;

                destination.Add(volume);
            }

            return destination.Count;
        }

        internal static int CountActiveInSameScene(VividSkyAtmosphere reference)
        {
            return reference == null ? 0 : CountActiveInScene(s_SkyAtmospheres, reference.gameObject.scene);
        }

        internal static int CountActiveInSameScene(VividSkyLight reference)
        {
            return reference == null ? 0 : CountActiveInScene(s_SkyLights, reference.gameObject.scene);
        }

        internal static int CountActiveInSameScene(VividExponentialHeightFog reference)
        {
            return reference == null ? 0 : CountActiveInScene(s_HeightFogs, reference.gameObject.scene);
        }

        private static void RegisterUnique<T>(List<T> list, T component) where T : MonoBehaviour
        {
            if (component == null)
                return;

            PurgeDestroyed(list);
            if (!list.Contains(component))
                list.Add(component);
        }

        private static void PurgeDestroyed<T>(List<T> list) where T : MonoBehaviour
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] == null)
                    list.RemoveAt(i);
            }
        }

        private static bool TryGetFilterScene(Camera camera, out Scene filterScene)
        {
            if (camera != null && camera.scene.IsValid())
            {
                filterScene = camera.scene;
                return true;
            }

            filterScene = default;
            return false;
        }

        private static bool MatchesCameraScene(Scene componentScene, bool hasCameraScene, Scene filterScene)
        {
            if (hasCameraScene)
                return componentScene == filterScene;

#if UNITY_EDITOR
            if (componentScene.IsValid() && EditorSceneManager.IsPreviewScene(componentScene))
                return false;
#endif
            return true;
        }

        private static int CountActiveInScene<T>(List<T> list, Scene scene) where T : MonoBehaviour
        {
            PurgeDestroyed(list);
            var count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                if (item != null && item.isActiveAndEnabled && item.gameObject.scene == scene)
                    count++;
            }

            return count;
        }

        private static T ResolvePrimary<T>(List<T> list, Camera camera, out int candidateCount)
            where T : MonoBehaviour, IVividEnvironmentPriorityComponent
        {
            PurgeDestroyed(list);
            candidateCount = 0;
            if (list.Count == 0)
                return null;

            var hasCameraScene = TryGetFilterScene(camera, out var filterScene);
            T best = null;
            var bestPriority = int.MinValue;
            var bestEntityId = default(EntityId);

            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                if (item == null || !item.isActiveAndEnabled)
                    continue;

                if (!MatchesCameraScene(item.gameObject.scene, hasCameraScene, filterScene))
                    continue;

                candidateCount++;
                var priority = item.Priority;
                var entityId = item.GetEntityId();
                if (best == null
                    || priority > bestPriority
                    || (priority == bestPriority && entityId.CompareTo(bestEntityId) > 0))
                {
                    best = item;
                    bestPriority = priority;
                    bestEntityId = entityId;
                }
            }

            return best;
        }
    }

    internal interface IVividEnvironmentPriorityComponent
    {
        int Priority { get; }
    }
}
