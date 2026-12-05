using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor
{
    internal static class VividEnvironmentMenuItems
    {
        private const string RootMenu = "GameObject/Rendering/VividRP Environment/";

        [MenuItem(RootMenu + "Environment Rig (Atmosphere + Sky Light + Height Fog)", priority = 10)]
        private static void CreateEnvironmentRig(MenuCommand menuCommand)
        {
            var parent = menuCommand.context as GameObject;
            var root = new GameObject("Vivid Environment Rig");
            GameObjectUtility.SetParentAndAlign(root, parent);

            CreateChildWithComponent<VividSkyAtmosphere>("Sky Atmosphere", root);
            CreateChildWithComponent<VividSkyLight>("Sky Light", root);
            CreateChildWithComponent<VividExponentialHeightFog>("Exponential Height Fog", root);

            Undo.RegisterCreatedObjectUndo(root, "Create Vivid Environment Rig");
            Selection.activeGameObject = root;
        }

        [MenuItem(RootMenu + "Sky Atmosphere", priority = 20)]
        private static void CreateSkyAtmosphere(MenuCommand menuCommand)
        {
            CreateSingleComponentObject<VividSkyAtmosphere>("Sky Atmosphere", menuCommand.context as GameObject);
        }

        [MenuItem(RootMenu + "Sky Light", priority = 21)]
        private static void CreateSkyLight(MenuCommand menuCommand)
        {
            CreateSingleComponentObject<VividSkyLight>("Sky Light", menuCommand.context as GameObject);
        }

        [MenuItem(RootMenu + "Exponential Height Fog", priority = 22)]
        private static void CreateExponentialHeightFog(MenuCommand menuCommand)
        {
            CreateSingleComponentObject<VividExponentialHeightFog>("Exponential Height Fog", menuCommand.context as GameObject);
        }

        [MenuItem(RootMenu + "Local Fog Volume", priority = 23)]
        private static void CreateLocalFogVolume(MenuCommand menuCommand)
        {
            CreateSingleComponentObject<VividLocalFogVolume>("Local Fog Volume", menuCommand.context as GameObject);
        }

        private static GameObject CreateSingleComponentObject<T>(string objectName, GameObject parent) where T : Component
        {
            var gameObject = new GameObject(objectName);
            GameObjectUtility.SetParentAndAlign(gameObject, parent);
            gameObject.AddComponent<T>();

            Undo.RegisterCreatedObjectUndo(gameObject, $"Create {objectName}");
            Selection.activeGameObject = gameObject;
            return gameObject;
        }

        private static void CreateChildWithComponent<T>(string childName, GameObject parent) where T : Component
        {
            var child = new GameObject(childName);
            GameObjectUtility.SetParentAndAlign(child, parent);
            child.AddComponent<T>();
        }
    }
}
