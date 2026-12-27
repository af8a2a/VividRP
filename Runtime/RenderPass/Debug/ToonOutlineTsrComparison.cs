using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Runtime
{
    /// <summary>
    /// A disabled reference camera per source view. Its own ID isolates motion, exposure and
    /// TSR history. The main camera never sees a split, a substituted material or a history reset.
    /// </summary>
    internal sealed class ToonOutlineTsrComparison : CameraRelativeState
    {
        private static readonly int s_HullOnlyId = Shader.PropertyToID("_VividToonHullOnly");
        private VividAdditionalCameraData m_Data;
        private TSRUpscalerPass m_Tsr;
        private EntityId m_ReferenceId;
        private Vector2Int m_RenderSize;
        private Vector2Int m_OutputSize;
        private Vector2 m_Jitter;
        private bool m_ReferenceResolved;
        private bool m_Dragging;

        internal Camera Reference { get; private set; }
        internal RTHandle Target { get; private set; }
        internal bool HasReference { get; private set; }
        internal bool CanPresent { get; private set; }

        internal static bool IsRequested => VividRenderingDebugDisplaySettings.Data?.EffectiveToonOutlineDebugMode
            == ToonOutlineDebugMode.TsrCompare;

        internal static bool CanCompare(Camera camera, out VividAdditionalCameraData data)
        {
            data = null;
            return camera != null && !DebugPassCameraUtility.ShouldSkipExecution(camera)
                && camera.pixelWidth > 0 && camera.pixelHeight > 0 && !camera.stereoEnabled
                && !VividHDROutputUtility.HDROutputActiveForCamera(camera)
                && camera.TryGetComponent(out data) && data.enableTSR
                && VividAntialiasingRuntimeUtility.IsTsrSupported();
        }

        internal void Prepare(Camera source, VividAdditionalCameraData data)
        {
            if (Reference == null)
            {
                if (Target != null)
                    Dispose();

                var go = new GameObject("VividRP TSR Hull Reference") { hideFlags = HideFlags.HideAndDontSave };
                go.SetActive(false);
                Reference = go.AddComponent<Camera>();
                Reference.enabled = false;
                m_ReferenceId = Reference.GetEntityId();
                m_Data = go.AddComponent<VividAdditionalCameraData>();
                go.SetActive(true);
            }

            int width = source.pixelWidth;
            int height = source.pixelHeight;
            if (Target == null || Target.rt.width != width || Target.rt.height != height)
            {
                Reference.targetTexture = null;
                Target?.Release();
                Target = RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R16G16B16A16_SFloat,
                    filterMode: FilterMode.Bilinear, name: "Toon Outline TSR Hull");
            }

            Reference.CopyFrom(source);
            Reference.enabled = false;
            // CoreUtils resolves the Scene View post-processing toggle by camera identity.
            // A detached view can only use that pipeline through a game camera rendering to an RT.
            if (source.cameraType == CameraType.SceneView)
                Reference.cameraType = CoreUtils.ArePostProcessesEnabled(source) ? CameraType.Game : CameraType.SceneView;
            if (source.targetTexture != null || source.cameraType == CameraType.SceneView)
            {
                Reference.targetTexture = Target.rt;
                Reference.rect = new Rect(0f, 0f, 1f, 1f);
            }
            Reference.aspect = source.aspect;
            Reference.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
            Reference.worldToCameraMatrix = source.worldToCameraMatrix;
            var projection = source.GetNonJitteredProjectionMatrix();
            Reference.SetProjectionMatrices(projection, projection);

            m_Data.renderType = data.renderType;
            m_Data.clearDepth = data.clearDepth;
            m_Data.volumeLayerMask = data.volumeLayerMask;
            m_Data.exposureTarget = data.exposureTarget;
            m_Data.stopNaNs = data.stopNaNs;
            m_Data.dithering = data.dithering;
            m_Data.antialiasing = data.antialiasing;
            m_Data.tsrQuality = data.tsrQuality;
            m_Data.tsrHistorySampleCount = data.tsrHistorySampleCount;
            m_Data.tsrEnableSharpening = data.tsrEnableSharpening;
            m_Data.tsrSharpness = data.tsrSharpness;
            // A pipeline token can advance for a different view between two visits to this camera.
            // Keep valid histories across that gap, but never reuse an unsuccessful comparison.
            if (data.postProcessingHistoryResetRequested || !CanPresent)
                m_Data.ResetPostProcessingHistory();
            if (!CanPresent)
            {
                VividAntialiasingRuntimeUtility.ReleaseHistoryKey(m_ReferenceId);
                m_Dragging = false;
            }

            HasReference = false;
            CanPresent = false;
            m_ReferenceResolved = false;
        }

        internal void RecordTsr(Camera camera, TSRUpscalerPass tsr, Vector2Int renderSize,
            Vector2Int outputSize, Vector2 jitter)
        {
            if (camera == Reference)
            {
                m_Tsr = tsr;
                m_RenderSize = renderSize;
                m_OutputSize = outputSize;
                m_Jitter = jitter;
                m_ReferenceResolved = true;
            }
            else
            {
                CanPresent = HasReference && m_RenderSize == renderSize && m_OutputSize == outputSize
                    && m_Jitter.Equals(jitter);
            }
        }

        internal void MarkReferenceWritten() => HasReference = m_ReferenceResolved;

        internal void UpdatePointer(Camera camera)
        {
            if (!Application.isPlaying || !Application.isFocused || camera.cameraType != CameraType.Game
                || camera.targetTexture != null || camera.targetDisplay != 0 || Cursor.lockState == CursorLockMode.Locked)
            {
                m_Dragging = false;
                return;
            }

#if ENABLE_INPUT_SYSTEM && VIVIDRP_HAS_INPUT_SYSTEM
            var mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse == null)
            {
                m_Dragging = false;
                return;
            }

            Drag(camera.pixelRect, mouse.position.ReadValue(), mouse.leftButton.wasPressedThisFrame, mouse.leftButton.isPressed);
#elif ENABLE_LEGACY_INPUT_MANAGER
            Drag(camera.pixelRect, Input.mousePosition, Input.GetMouseButtonDown(0), Input.GetMouseButton(0));
#endif
        }

        private void Drag(Rect viewport, Vector2 position, bool pressed, bool held)
        {
            var settings = VividRenderingDebugDisplaySettings.Data;
            float x = position.x - viewport.x;
            if (pressed)
                m_Dragging = viewport.Contains(position)
                    && Mathf.Abs(x - viewport.width * settings.toonOutlineSplit * 0.01f) <= 12f;
            if (m_Dragging && viewport.width > 0f)
                settings.toonOutlineSplit = 100f * x / viewport.width;
            if (!held)
                m_Dragging = false;
        }

        internal static void DrawToonList(UnsafePassContext context, CommandBuffer cmd, RenderGraphRenderList list)
        {
            var data = context.Get<VividCameraData>();
            bool hullOnly = data.toonOutlineComparison != null && data.toonOutlineComparison.Reference == data.camera;
            if (hullOnly)
                cmd.SetGlobalFloat(s_HullOnlyId, 1f);
            cmd.DrawRendererList(list);
            if (hullOnly)
                cmd.SetGlobalFloat(s_HullOnlyId, 0f);
        }

        public override void Dispose()
        {
            if (m_ReferenceId != EntityId.None)
            {
                m_Tsr?.ReleaseCameraState(m_ReferenceId);
                Lighting.VividLightSystem.CameraCuller?.ReleaseCameraState(m_ReferenceId);
                VividAntialiasingRuntimeUtility.ReleaseHistoryKey(m_ReferenceId);
                m_ReferenceId = EntityId.None;
            }

            m_Tsr = null;
            m_Data = null;
            CanPresent = false;
            HasReference = false;
            if (Reference != null)
            {
                Reference.targetTexture = null;
                CoreUtils.Destroy(Reference.gameObject);
                Reference = null;
            }

            Target?.Release();
            Target = null;
        }
    }
}
