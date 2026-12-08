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
    /// Zero-allocation scene registry for <see cref="VividShallowWaterDomain"/> and
    /// <see cref="VividShallowWaterDisturber"/> components with multi-scene / Prefab Stage isolation.
    /// </summary>
    public static class VividShallowWaterSceneRegistry
    {
        private static readonly List<VividShallowWaterDomain> s_Domains = new(4);
        private static readonly List<VividShallowWaterDisturber> s_Disturbers = new(32);

        public static int DomainCount => s_Domains.Count;
        public static int DisturberCount => s_Disturbers.Count;
        public static bool HasAnyDomain => s_Domains.Count > 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            s_Domains.Clear();
            s_Disturbers.Clear();
        }

        internal static void Register(VividShallowWaterDomain domain)
        {
            RegisterUnique(s_Domains, domain);
        }

        internal static void Unregister(VividShallowWaterDomain domain)
        {
            s_Domains.Remove(domain);
        }

        internal static void Register(VividShallowWaterDisturber disturber)
        {
            RegisterUnique(s_Disturbers, disturber);
        }

        internal static void Unregister(VividShallowWaterDisturber disturber)
        {
            s_Disturbers.Remove(disturber);
        }

        public static VividShallowWaterDomain ResolveDomain(Camera camera)
        {
            PurgeDestroyed(s_Domains);
            if (s_Domains.Count == 0)
                return null;

            bool hasCameraScene = TryGetFilterScene(camera, out Scene filterScene);
            VividShallowWaterDomain best = null;
            int bestPriority = int.MinValue;
            EntityId bestId = EntityId.None;

            for (int i = 0; i < s_Domains.Count; i++)
            {
                VividShallowWaterDomain item = s_Domains[i];
                if (item == null || !item.isActiveAndEnabled)
                    continue;

                if (!MatchesCameraScene(item.gameObject.scene, hasCameraScene, filterScene))
                    continue;

                EntityId id = item.GetEntityId();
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

        public static int CollectDisturbers(Camera camera, List<VividShallowWaterDisturber> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            PurgeDestroyed(s_Disturbers);

            bool hasCameraScene = TryGetFilterScene(camera, out Scene filterScene);
            for (int i = 0; i < s_Disturbers.Count; i++)
            {
                VividShallowWaterDisturber item = s_Disturbers[i];
                if (item == null || !item.isActiveAndEnabled)
                    continue;

                if (!MatchesCameraScene(item.gameObject.scene, hasCameraScene, filterScene))
                    continue;

                destination.Add(item);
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
