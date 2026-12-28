using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Editor
{
    /// <summary>
    /// Submits lightweight SceneView-only picking and selection-outline proxy draws for active
    /// <see cref="VividFurShellRenderer"/> components.
    /// <para>
    /// Because <see cref="VividFurShellRenderer"/> disables its sibling <see cref="MeshRenderer"/> to prevent
    /// Z-fighting with shell h = 0 and submits GPU-instanced shells during
    /// <see cref="RenderPipelineManager.beginCameraRendering"/> (which is flushed at the end of camera render),
    /// Unity's SceneView picking pass otherwise sees no geometry for the GameObject. The hidden proxy shader only
    /// implements <c>Picking</c> and <c>SceneSelectionPass</c>, so VividRP's RenderGraph ignores it completely
    /// (zero visual overdraw, zero Z-fighting, zero runtime cost).
    /// </para>
    /// </summary>
    [InitializeOnLoad]
    internal static class VividFurShellRendererScenePicking
    {
        private const string k_PickingShaderName = "Hidden/VividRP/Editor/FurShellPicking";

        private static readonly HashSet<EntityId> s_SubmittedSceneCameras = new();
        private static Material s_PickingMaterial;
        private static MaterialPropertyBlock s_PickingPropertyBlock;

        static VividFurShellRendererScenePicking()
        {
            SceneView.beforeSceneGui -= OnBeforeSceneGui;
            SceneView.beforeSceneGui += OnBeforeSceneGui;

            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            RenderPipelineManager.endCameraRendering += OnEndCameraRendering;

            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
        }

        private static void OnBeforeAssemblyReload()
        {
            SceneView.beforeSceneGui -= OnBeforeSceneGui;
            RenderPipelineManager.endCameraRendering -= OnEndCameraRendering;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            s_SubmittedSceneCameras.Clear();

            if (s_PickingMaterial != null)
            {
                Object.DestroyImmediate(s_PickingMaterial);
                s_PickingMaterial = null;
            }
        }

        private static void OnEndCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (camera != null && camera.cameraType == CameraType.SceneView)
                s_SubmittedSceneCameras.Remove(camera.GetEntityId());
        }

        private static void OnBeforeSceneGui(SceneView sceneView)
        {
            if (sceneView == null)
                return;

            Camera camera = sceneView.camera;
            if (camera == null)
                return;

            Event evt = Event.current;
            if (evt == null)
                return;

            EventType eventType = evt.type;
            if (eventType != EventType.Repaint
                && eventType != EventType.MouseDown
                && eventType != EventType.MouseUp
                && eventType != EventType.MouseDrag
                && eventType != EventType.MouseMove
                && eventType != EventType.DragUpdated
                && eventType != EventType.DragPerform
                && eventType != EventType.ContextClick)
            {
                return;
            }

            IReadOnlyList<VividFurShellRenderer> renderers = VividFurShellRenderer.ActiveEditorRenderers;
            if (renderers.Count == 0)
                return;

            EntityId camId = camera.GetEntityId();
            if (!s_SubmittedSceneCameras.Add(camId))
                return;

            SubmitPickingProxies(camera, renderers);
        }

        private static void SubmitPickingProxies(Camera camera, IReadOnlyList<VividFurShellRenderer> renderers)
        {
            Material pickingMaterial = EnsurePickingMaterial();
            if (pickingMaterial == null)
                return;

            s_PickingPropertyBlock ??= new MaterialPropertyBlock();
            SceneVisibilityManager visibility = SceneVisibilityManager.instance;
            int cameraMask = camera.cullingMask;

            for (int i = 0; i < renderers.Count; i++)
            {
                VividFurShellRenderer furRenderer = renderers[i];
                if (furRenderer == null || !furRenderer.isActiveAndEnabled)
                    continue;

                GameObject go = furRenderer.gameObject;
                if (go == null || !go.activeInHierarchy)
                    continue;

                int objectLayer = go.layer;
                if ((cameraMask & (1 << objectLayer)) == 0)
                    continue;

                if (!StageUtility.IsGameObjectRenderedByCamera(go, camera))
                    continue;

                if (visibility != null && visibility.IsHidden(go))
                    continue;

                bool pickingDisabled = visibility != null && visibility.IsPickingDisabled(go);
                if (pickingDisabled && !Selection.Contains(go))
                    continue;

                if (!furRenderer.TryGetEditorPickingGeometry(
                        out Mesh mesh,
                        out int subMeshIndex,
                        out Material sourceMaterial,
                        out Bounds worldBounds,
                        out Matrix4x4 localToWorld))
                {
                    continue;
                }

                furRenderer.CopyEditorPickingProperties(s_PickingPropertyBlock, mesh, sourceMaterial);

                RenderParams renderParams = new RenderParams(pickingMaterial)
                {
                    entityId = pickingDisabled ? EntityId.None : go.GetEntityId(),
                    layer = objectLayer,
                    worldBounds = worldBounds,
                    camera = camera,
                    matProps = s_PickingPropertyBlock,
                    shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false,
                    reflectionProbeUsage = ReflectionProbeUsage.Off,
                    lightProbeUsage = LightProbeUsage.Off,
                    motionVectorMode = MotionVectorGenerationMode.ForceNoMotion,
                };

                Graphics.RenderMesh(renderParams, mesh, subMeshIndex, localToWorld);
            }
        }

        private static Material EnsurePickingMaterial()
        {
            if (s_PickingMaterial != null)
                return s_PickingMaterial;

            Shader shader = Shader.Find(k_PickingShaderName);
            if (shader == null)
                return null;

            s_PickingMaterial = new Material(shader)
            {
                name = "VividFurShellEditorPicking",
                hideFlags = HideFlags.HideAndDontSave,
            };
            return s_PickingMaterial;
        }
    }
}
