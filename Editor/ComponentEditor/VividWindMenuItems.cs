using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor
{
    internal static class VividWindMenuItems
    {
        private const string RootMenu = "GameObject/Rendering/VividRP Wind/";

        [MenuItem(RootMenu + "Global Wind", priority = 10)]
        private static void CreateGlobalWind(MenuCommand menuCommand)
        {
            CreateObject<VividGlobalWind>("Global Wind", menuCommand.context as GameObject);
        }

        [MenuItem(RootMenu + "Directional Wind Tunnel", priority = 20)]
        private static void CreateDirectionalWind(MenuCommand menuCommand)
        {
            var go = CreateObject<VividLocalWindZone>("Directional Wind Tunnel", menuCommand.context as GameObject);
            var zone = go.GetComponent<VividLocalWindZone>();
            zone.mode = VividLocalWindMode.Directional;
            zone.shape = VividLocalWindShape.Box;
            zone.boxSize = new Vector3(4.0f, 4.0f, 8.0f);
            zone.strength = 6.0f;
        }

        [MenuItem(RootMenu + "Vortex Wind Zone", priority = 21)]
        private static void CreateVortexWind(MenuCommand menuCommand)
        {
            var go = CreateObject<VividLocalWindZone>("Vortex Wind Zone", menuCommand.context as GameObject);
            var zone = go.GetComponent<VividLocalWindZone>();
            zone.mode = VividLocalWindMode.Vortex;
            zone.shape = VividLocalWindShape.Sphere;
            zone.radius = 4.5f;
            zone.strength = 7.0f;
            zone.vortexInwardPull = 1.5f;
            zone.vortexUpdraft = 2.5f;
        }

        [MenuItem(RootMenu + "Spherical Wind Blast", priority = 22)]
        private static void CreateSphericalWind(MenuCommand menuCommand)
        {
            var go = CreateObject<VividLocalWindZone>("Spherical Wind Blast", menuCommand.context as GameObject);
            var zone = go.GetComponent<VividLocalWindZone>();
            zone.mode = VividLocalWindMode.Spherical;
            zone.shape = VividLocalWindShape.Sphere;
            zone.radius = 5.0f;
            zone.strength = 8.0f;
        }

        private static GameObject CreateObject<T>(string objectName, GameObject parent) where T : Component
        {
            var go = new GameObject(objectName);
            GameObjectUtility.SetParentAndAlign(go, parent);
            go.AddComponent<T>();
            Undo.RegisterCreatedObjectUndo(go, $"Create {objectName}");
            Selection.activeGameObject = go;
            return go;
        }
    }
}
