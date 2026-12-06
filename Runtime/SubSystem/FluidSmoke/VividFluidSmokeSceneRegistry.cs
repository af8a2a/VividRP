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
    /// Zero-allocation scene registry for <see cref="VividFluidSmokeVolume"/>,
    /// <see cref="VividFluidSmokeEmitter"/>, and <see cref="VividFluidSmokeCollider"/>.
    /// Mirrors <see cref="VividEnvironmentSceneRegistry"/> multi-scene / Prefab Stage isolation
    /// and deterministic <see cref="EntityId"/> ordering.
    /// </summary>
    public static class VividFluidSmokeSceneRegistry
    {
        private static readonly List<VividFluidSmokeVolume> s_Volumes = new(16);
        private static readonly List<VividFluidSmokeEmitter> s_Emitters = new(64);
        private static readonly List<VividFluidSmokeCollider> s_Colliders = new(64);

        private static readonly Comparison<VividFluidSmokeVolume> s_VolumeComparison = CompareVolumes;

        public static int VolumeCount => s_Volumes.Count;
        public static int EmitterCount => s_Emitters.Count;
        public static int ColliderCount => s_Colliders.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            s_Volumes.Clear();
            s_Emitters.Clear();
            s_Colliders.Clear();
        }

        internal static void Register(VividFluidSmokeVolume component)
        {
            RegisterUnique(s_Volumes, component);
        }

        internal static void Unregister(VividFluidSmokeVolume component)
        {
            s_Volumes.Remove(component);
        }

        internal static void Register(VividFluidSmokeEmitter component)
        {
            RegisterUnique(s_Emitters, component);
        }

        internal static void Unregister(VividFluidSmokeEmitter component)
        {
            s_Emitters.Remove(component);
        }

        internal static void Register(VividFluidSmokeCollider component)
        {
            RegisterUnique(s_Colliders, component);
        }

        internal static void Unregister(VividFluidSmokeCollider component)
        {
            s_Colliders.Remove(component);
        }

        public static int CollectVolumes(Camera camera, List<VividFluidSmokeVolume> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            PurgeDestroyed(s_Volumes);

            var hasCameraScene = TryGetFilterScene(camera, out var filterScene);
            for (int i = 0; i < s_Volumes.Count; i++)
            {
                var volume = s_Volumes[i];
                if (volume == null || !volume.isActiveAndEnabled || !volume.IsContributing())
                    continue;

                if (!MatchesCameraScene(volume.gameObject.scene, hasCameraScene, filterScene))
                    continue;

                destination.Add(volume);
            }

            if (destination.Count > 1)
                destination.Sort(s_VolumeComparison);

            return destination.Count;
        }

        public static int CollectOverlappingEmitters(
            VividFluidSmokeVolume volume,
            List<VividFluidSmokeEmitter> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            if (volume == null)
                return 0;

            PurgeDestroyed(s_Emitters);

            var volumeScene = volume.gameObject.scene;
            var volumeBounds = volume.ComputeWorldBounds();

            for (int i = 0; i < s_Emitters.Count; i++)
            {
                var emitter = s_Emitters[i];
                if (emitter == null || !emitter.isActiveAndEnabled || !emitter.IsContributing())
                    continue;

                if (emitter.targetVolume != null)
                {
                    if (emitter.targetVolume != volume)
                        continue;
                }
                else
                {
                    if (emitter.gameObject.scene != volumeScene)
                        continue;

                    if (!volumeBounds.Intersects(emitter.ComputeWorldBounds()))
                        continue;
                }

                destination.Add(emitter);
            }

            return destination.Count;
        }

        public static int CollectOverlappingColliders(
            VividFluidSmokeVolume volume,
            List<VividFluidSmokeCollider> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            if (volume == null)
                return 0;

            PurgeDestroyed(s_Colliders);

            var volumeScene = volume.gameObject.scene;
            var volumeBounds = volume.ComputeWorldBounds();

            for (int i = 0; i < s_Colliders.Count; i++)
            {
                var collider = s_Colliders[i];
                if (collider == null || !collider.isActiveAndEnabled)
                    continue;

                if (collider.targetVolume != null)
                {
                    if (collider.targetVolume != volume)
                        continue;
                }
                else
                {
                    if (collider.gameObject.scene != volumeScene)
                        continue;

                    if (!volumeBounds.Intersects(collider.ComputeWorldBounds()))
                        continue;
                }

                destination.Add(collider);
            }

            return destination.Count;
        }

        private static int CompareVolumes(VividFluidSmokeVolume a, VividFluidSmokeVolume b)
        {
            var priorityCompare = a.sortPriority.CompareTo(b.sortPriority);
            if (priorityCompare != 0)
                return priorityCompare;

            return a.GetEntityId().CompareTo(b.GetEntityId());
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
    }
}
