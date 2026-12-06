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
    /// Zero-allocation scene registry for <see cref="VividGlobalWind"/> and <see cref="VividLocalWindZone"/>.
    /// Provides deterministic priority resolution and multi-scene / Prefab Stage isolation.
    /// </summary>
    public static class VividWindSceneRegistry
    {
        private static readonly List<VividGlobalWind> s_GlobalWinds = new(4);
        private static readonly List<VividLocalWindZone> s_LocalZones = new(64);

        public static int GlobalWindCount => s_GlobalWinds.Count;
        public static int LocalWindZoneCount => s_LocalZones.Count;
        public static bool HasAnyWind => s_GlobalWinds.Count > 0 || s_LocalZones.Count > 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            s_GlobalWinds.Clear();
            s_LocalZones.Clear();
        }

        internal static void Register(VividGlobalWind component)
        {
            RegisterUnique(s_GlobalWinds, component);
        }

        internal static void Unregister(VividGlobalWind component)
        {
            s_GlobalWinds.Remove(component);
        }

        internal static void Register(VividLocalWindZone component)
        {
            RegisterUnique(s_LocalZones, component);
        }

        internal static void Unregister(VividLocalWindZone component)
        {
            s_LocalZones.Remove(component);
        }

        public static VividGlobalWind ResolveGlobalWind(Camera camera)
        {
            PurgeDestroyed(s_GlobalWinds);
            if (s_GlobalWinds.Count == 0)
                return null;

            var hasCameraScene = TryGetFilterScene(camera, out var filterScene);
            VividGlobalWind best = null;
            int bestPriority = int.MinValue;
            EntityId bestId = EntityId.None;

            for (int i = 0; i < s_GlobalWinds.Count; i++)
            {
                var item = s_GlobalWinds[i];
                if (item == null || !item.isActiveAndEnabled)
                    continue;

                if (!MatchesCameraScene(item.gameObject.scene, hasCameraScene, filterScene))
                    continue;

                var id = item.GetEntityId();
                if (best == null
                    || item.priority > bestPriority
                    || (item.priority == bestPriority && id.CompareTo(bestId) > 0))
                {
                    best = item;
                    bestPriority = item.priority;
                    bestId = id;
                }
            }

            return best;
        }

        public static int CollectLocalWindZones(Camera camera, List<VividLocalWindZone> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            PurgeDestroyed(s_LocalZones);

            var hasCameraScene = TryGetFilterScene(camera, out var filterScene);
            for (int i = 0; i < s_LocalZones.Count; i++)
            {
                var zone = s_LocalZones[i];
                if (zone == null || !zone.isActiveAndEnabled || !zone.IsContributing())
                    continue;

                if (!MatchesCameraScene(zone.gameObject.scene, hasCameraScene, filterScene))
                    continue;

                destination.Add(zone);
            }

            return destination.Count;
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
