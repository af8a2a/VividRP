using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor
{
    internal static class VividFluidSmokeMenuItems
    {
        private const string RootMenu = "GameObject/Rendering/VividRP Fluid Smoke/";

        [MenuItem(RootMenu + "Fluid Smoke Rig (Volume + Emitter)", priority = 10)]
        private static void CreateFluidSmokeRig(MenuCommand menuCommand)
        {
            var parent = menuCommand.context as GameObject;
            var root = new GameObject("Vivid Fluid Smoke Rig");
            GameObjectUtility.SetParentAndAlign(root, parent);

            var volumeGo = CreateChildWithComponent<VividFluidSmokeVolume>("Fluid Smoke Volume", root);
            volumeGo.transform.localPosition = new Vector3(0.0f, 3.0f, 0.0f);

            var emitterGo = CreateChildWithComponent<VividFluidSmokeEmitter>("Fluid Smoke Emitter", root);
            emitterGo.transform.localPosition = new Vector3(0.0f, 0.75f, 0.0f);

            Undo.RegisterCreatedObjectUndo(root, "Create Vivid Fluid Smoke Rig");
            Selection.activeGameObject = root;
        }

        [MenuItem(RootMenu + "Fluid Smoke Volume", priority = 20)]
        private static void CreateFluidSmokeVolume(MenuCommand menuCommand)
        {
            CreateSingleComponentObject<VividFluidSmokeVolume>("Fluid Smoke Volume", menuCommand.context as GameObject);
        }

        [MenuItem(RootMenu + "Fluid Smoke Emitter", priority = 21)]
        private static void CreateFluidSmokeEmitter(MenuCommand menuCommand)
        {
            CreateSingleComponentObject<VividFluidSmokeEmitter>("Fluid Smoke Emitter", menuCommand.context as GameObject);
        }

        [MenuItem(RootMenu + "Fluid Smoke Collider", priority = 22)]
        private static void CreateFluidSmokeCollider(MenuCommand menuCommand)
        {
            CreateSingleComponentObject<VividFluidSmokeCollider>("Fluid Smoke Collider", menuCommand.context as GameObject);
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

        [MenuItem("GameObject/Rendering/VividRP Fluid Smoke/Sparse Volume (SVT / OpenVDB)", false, 44)]
        private static void CreateSparseVolume(MenuCommand menuCommand)
        {
            var go = CreateChildWithComponent<VividSparseVolumeComponent>(
                "Vivid Sparse Volume (SVT)",
                menuCommand.context as GameObject);
            Undo.RegisterCreatedObjectUndo(go, "Create Vivid Sparse Volume");
            Selection.activeGameObject = go;
        }

        private static GameObject CreateChildWithComponent<T>(string childName, GameObject parent) where T : Component
        {
            var child = new GameObject(childName);
            GameObjectUtility.SetParentAndAlign(child, parent);
            child.AddComponent<T>();
            return child;
        }
    }
}
