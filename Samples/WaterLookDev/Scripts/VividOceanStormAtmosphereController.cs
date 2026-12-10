using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Samples.WaterLookDev
{
    /// <summary>
    /// Zero-GC runtime & Edit-Mode controller for Sea-of-Thieves style storm ocean atmosphere:
    ///   - Modulates overcast storm <see cref="VividSkyAtmosphere"/>, <see cref="VividExponentialHeightFog"/>,
    ///     and main directional light with realistic double-flicker lightning pulses.
    ///   - Regenerates a jagged forked distant lightning bolt ribbon (<see cref="MeshRenderer"/>) on each strike
    ///     using preallocated scratch arrays (0 B steady-state GC, 100% native VividForward support).
    ///   - Keeps a wind-slanted storm rain <see cref="ParticleSystem"/> centered on the active camera.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Water/Ocean Storm Atmosphere Controller")]
    public sealed class VividOceanStormAtmosphereController : MonoBehaviour
    {
        private const int BoltMainSegments = 18;
        private const int BoltBranchSegments = 7;
        private const int TotalBoltVerts = (BoltMainSegments + 1) * 2 + (BoltBranchSegments + 1) * 2;
        private const int TotalBoltTris = (BoltMainSegments + BoltBranchSegments) * 6;

        [Header("Scene References")]
        public Light mainDirectionalLight;
        public VividSkyAtmosphere skyAtmosphere;
        public VividExponentialHeightFog heightFog;
        public VividGlobalWind globalWind;
        public ParticleSystem rainParticleSystem;
        public MeshFilter lightningBoltMeshFilter;
        public MeshRenderer lightningBoltRenderer;

        [Header("Overcast Storm Baseline")]
        [ColorUsage(false, false)]
        public Color baseLightColor = new Color(0.72f, 0.82f, 0.86f, 1.0f);
        [Range(0.2f, 6.0f)]
        public float baseLightIntensity = 2.15f;
        [ColorUsage(false, true)]
        public Color baseSkyLuminance = new Color(0.72f, 0.84f, 0.90f, 1.0f);
        [ColorUsage(false, true)]
        public Color baseSkyAndAerialLuminance = new Color(0.78f, 0.90f, 0.96f, 1.0f);
        [ColorUsage(false, true)]
        public Color baseFogInscattering = new Color(0.14f, 0.19f, 0.22f, 1.0f);

        [Header("Lightning Pulses & Forked Bolt")]
        public bool enableAutomaticLightning = true;
        [Range(2.0f, 20.0f)]
        public float minStrikeIntervalSeconds = 5.5f;
        [Range(3.0f, 30.0f)]
        public float maxStrikeIntervalSeconds = 11.5f;
        [Range(0.2f, 1.5f)]
        public float strikeDurationSeconds = 0.58f;
        [ColorUsage(false, false)]
        public Color lightningLightColor = new Color(0.86f, 0.94f, 1.0f, 1.0f);
        [Range(1.0f, 18.0f)]
        public float lightningLightIntensityBoost = 1.45f;
        [ColorUsage(false, true)]
        public Color lightningSkyLuminanceBoost = new Color(0.24f, 0.27f, 0.30f, 1.0f);
        [ColorUsage(false, true)]
        public Color lightningFogBoost = new Color(0.065f, 0.080f, 0.095f, 1.0f);
        [Range(30.0f, 260.0f)]
        public float boltDistanceMeters = 72.0f;
        [Range(24.0f, 160.0f)]
        public float boltHeightMeters = 42.0f;
        [Range(0.2f, 4.0f)]
        public float boltHalfWidthMeters = 0.45f;

        [Header("LookDev Override (Edit Mode & Screenshot Verification)")]
        [Range(0.0f, 1.0f)]
        [Tooltip("When > 0, overrides live lightning flash strength deterministically for LookDev & screenshot capture.")]
        public float previewLightningOverride = 0.0f;

        [Header("Camera-Following Gale Rain")]
        public bool followCameraWithRain = true;
        public Vector3 rainOffsetFromCamera = new Vector3(0.0f, 14.0f, 10.0f);

        // Preallocated zero-GC scratch arrays for procedural forked lightning ribbon mesh
        private readonly Vector3[] m_MainCenterline = new Vector3[BoltMainSegments + 1];
        private readonly Vector3[] m_BranchCenterline = new Vector3[BoltBranchSegments + 1];
        private readonly Vector3[] m_Verts = new Vector3[TotalBoltVerts];
        private readonly Vector2[] m_Uvs = new Vector2[TotalBoltVerts];
        private readonly Color[] m_Colors = new Color[TotalBoltVerts];
        private readonly int[] m_Indices = new int[TotalBoltTris];

        private Mesh m_RuntimeBoltMesh;
        private bool m_IndicesInitialized;
        private float m_TimeUntilNextStrike = 4.0f;
        private float m_ActiveStrikeElapsed = -1.0f;
        private uint m_RngState = 0x51A7F00Du;
        private float m_LastAppliedFlash = -1.0f;
        private bool m_HasBuiltPreviewBolt;

        [ContextMenu("Trigger Lightning Strike Now")]
        public void TriggerLightningStrikeNow()
        {
            m_ActiveStrikeElapsed = 0.0f;
            RebuildForkedBoltGeometry(ResolveAnchorCamera());
            m_HasBuiltPreviewBolt = true;
        }

        private void OnEnable()
        {
            m_LastAppliedFlash = -1.0f;
            m_HasBuiltPreviewBolt = false;
            EnsureBoltMesh();
            ApplyAtmosphereState(Mathf.Clamp01(previewLightningOverride), showBolt: previewLightningOverride > 0.08f);
        }

        private void OnDisable()
        {
            if (m_RuntimeBoltMesh != null)
            {
                if (lightningBoltMeshFilter != null && lightningBoltMeshFilter.sharedMesh == m_RuntimeBoltMesh)
                    lightningBoltMeshFilter.sharedMesh = null;

                if (Application.isPlaying)
                    Destroy(m_RuntimeBoltMesh);
                else
                    DestroyImmediate(m_RuntimeBoltMesh);
                m_RuntimeBoltMesh = null;
            }
        }

        private void Update()
        {
            Camera anchorCam = ResolveAnchorCamera();
            UpdateRainFollowCamera(anchorCam);

            float flash = 0.0f;
            bool showBolt = false;

            if (previewLightningOverride > 1e-4f)
            {
                flash = Mathf.Clamp01(previewLightningOverride);
                showBolt = flash > 0.08f;
                if (!m_HasBuiltPreviewBolt)
                {
                    RebuildForkedBoltGeometry(anchorCam);
                    m_HasBuiltPreviewBolt = true;
                }
            }
            else
            {
                m_HasBuiltPreviewBolt = false;
                if (Application.isPlaying && enableAutomaticLightning)
                {
                    float dt = Mathf.Clamp(Time.deltaTime, 0.0f, 0.1f);
                    if (m_ActiveStrikeElapsed >= 0.0f)
                    {
                        m_ActiveStrikeElapsed += dt;
                        float dur = Mathf.Max(strikeDurationSeconds, 0.15f);
                        if (m_ActiveStrikeElapsed >= dur)
                        {
                            m_ActiveStrikeElapsed = -1.0f;
                            m_TimeUntilNextStrike = Mathf.Lerp(
                                Mathf.Min(minStrikeIntervalSeconds, maxStrikeIntervalSeconds),
                                Mathf.Max(minStrikeIntervalSeconds, maxStrikeIntervalSeconds),
                                NextRandom01());
                        }
                        else
                        {
                            float u = m_ActiveStrikeElapsed / dur;
                            // Realistic double-flicker storm lightning envelope (sharp initial bolt + brief dip + re-strike + decay)
                            float p1 = Mathf.Exp(-Mathf.Pow((u - 0.10f) / 0.09f, 2.0f));
                            float p2 = 0.78f * Mathf.Exp(-Mathf.Pow((u - 0.34f) / 0.11f, 2.0f));
                            float tail = 0.32f * Mathf.Exp(-Mathf.Max(u - 0.35f, 0.0f) * 5.2f);
                            flash = Mathf.Clamp01(Mathf.Max(p1, p2) + tail * (u > 0.28f ? 1.0f : 0.0f));
                            showBolt = flash > 0.18f;
                        }
                    }
                    else
                    {
                        m_TimeUntilNextStrike -= dt;
                        if (m_TimeUntilNextStrike <= 0.0f)
                        {
                            m_ActiveStrikeElapsed = 0.0f;
                            RebuildForkedBoltGeometry(anchorCam);
                            flash = 0.95f;
                            showBolt = true;
                        }
                    }
                }
            }

            if (Mathf.Abs(flash - m_LastAppliedFlash) > 1e-4f || (lightningBoltRenderer != null && lightningBoltRenderer.enabled != showBolt))
            {
                ApplyAtmosphereState(flash, showBolt);
                m_LastAppliedFlash = flash;
            }
        }

        private void UpdateRainFollowCamera(Camera anchorCam)
        {
            if (!followCameraWithRain || rainParticleSystem == null || anchorCam == null)
                return;

            Transform camTr = anchorCam.transform;
            Vector3 fwdHoriz = new Vector3(camTr.forward.x, 0.0f, camTr.forward.z);
            if (fwdHoriz.sqrMagnitude < 1e-4f)
                fwdHoriz = Vector3.forward;
            else
                fwdHoriz.Normalize();

            Vector3 targetPos = camTr.position + fwdHoriz * rainOffsetFromCamera.z + Vector3.up * rainOffsetFromCamera.y;
            rainParticleSystem.transform.position = targetPos;
        }

        public void ApplyAtmosphereState(float flash, bool showBolt)
        {
            flash = Mathf.Clamp01(flash);

            if (mainDirectionalLight != null)
            {
                mainDirectionalLight.color = Color.Lerp(baseLightColor, lightningLightColor, flash);
                mainDirectionalLight.intensity = baseLightIntensity + lightningLightIntensityBoost * flash;
            }

            if (skyAtmosphere != null)
            {
                skyAtmosphere.skyLuminanceFactor = baseSkyLuminance + lightningSkyLuminanceBoost * flash;
                skyAtmosphere.skyAndAerialPerspectiveLuminanceFactor = baseSkyAndAerialLuminance + lightningSkyLuminanceBoost * (flash * 0.85f);
            }

            if (heightFog != null)
            {
                heightFog.fogInscatteringLuminance = baseFogInscattering + lightningFogBoost * flash;
            }

            if (lightningBoltRenderer != null)
            {
                lightningBoltRenderer.enabled = showBolt;
            }
        }

        public void RebuildForkedBoltGeometry(Camera anchorCam)
        {
            if (lightningBoltMeshFilter == null)
                return;

            EnsureBoltMesh();

            Vector3 origin = anchorCam != null ? anchorCam.transform.position : Vector3.zero;
            Vector3 fwd = anchorCam != null ? anchorCam.transform.forward : Vector3.forward;
            fwd.y = 0.0f;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            else fwd.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, fwd);

            float lateralOffset = previewLightningOverride > 1e-4f
                ? 8.0f
                : Mathf.Lerp(-boltDistanceMeters * 0.42f, boltDistanceMeters * 0.42f, NextRandom01());

            Vector3 seaHit = new Vector3(
                origin.x + fwd.x * boltDistanceMeters + right.x * lateralOffset,
                0.0f,
                origin.z + fwd.z * boltDistanceMeters + right.z * lateralOffset);
            Vector3 skyTop = seaHit + new Vector3(right.x * 5.0f, boltHeightMeters, right.z * 5.0f);

            uint seed = previewLightningOverride > 1e-4f ? 0x13579BDFu : NextRandomUInt();
            for (int i = 0; i <= BoltMainSegments; i++)
            {
                float t = (float)i / BoltMainSegments;
                Vector3 p = Vector3.Lerp(skyTop, seaHit, t);
                float envelope = Mathf.Sin(t * Mathf.PI);
                float jX = (HashFloat(seed + (uint)i * 17u) - 0.5f) * 12.0f * envelope;
                float jZ = (HashFloat(seed + (uint)i * 31u + 7u) - 0.5f) * 5.0f * envelope;
                m_MainCenterline[i] = p + right * jX + fwd * jZ;
            }

            int branchIdx = BoltMainSegments / 3;
            Vector3 branchStart = m_MainCenterline[branchIdx];
            Vector3 branchEnd = branchStart + right * 18.0f - Vector3.up * (boltHeightMeters * 0.38f) + fwd * 3.0f;
            for (int i = 0; i <= BoltBranchSegments; i++)
            {
                float t = (float)i / BoltBranchSegments;
                Vector3 p = Vector3.Lerp(branchStart, branchEnd, t);
                float env = Mathf.Sin(t * Mathf.PI);
                float jX = (HashFloat(seed + 401u + (uint)i * 23u) - 0.5f) * 6.5f * env;
                float jY = (HashFloat(seed + 613u + (uint)i * 19u) - 0.5f) * 3.5f * env;
                m_BranchCenterline[i] = p + right * jX + Vector3.up * jY;
            }

            // Build camera-facing jagged ribbon mesh in world space (bolt GameObject sits at identity origin)
            Transform boltTr = lightningBoltMeshFilter.transform;
            boltTr.position = Vector3.zero;
            boltTr.rotation = Quaternion.identity;
            boltTr.localScale = Vector3.one;

            int vOffset = 0;
            FillRibbon(m_MainCenterline, BoltMainSegments, right, boltHalfWidthMeters, 0.38f, ref vOffset);
            FillRibbon(m_BranchCenterline, BoltBranchSegments, right, boltHalfWidthMeters * 0.55f, 0.15f, ref vOffset);

            m_RuntimeBoltMesh.vertices = m_Verts;
            m_RuntimeBoltMesh.uv = m_Uvs;
            m_RuntimeBoltMesh.colors = m_Colors;
            if (!m_IndicesInitialized)
            {
                int tOffset = 0;
                FillRibbonIndices(0, BoltMainSegments, ref tOffset);
                FillRibbonIndices((BoltMainSegments + 1) * 2, BoltBranchSegments, ref tOffset);
                m_RuntimeBoltMesh.triangles = m_Indices;
                m_IndicesInitialized = true;
            }
            m_RuntimeBoltMesh.RecalculateNormals();
            m_RuntimeBoltMesh.RecalculateBounds();
        }

        private void EnsureBoltMesh()
        {
            if (m_RuntimeBoltMesh == null)
            {
                m_RuntimeBoltMesh = new Mesh { name = "StormLightningBolt_RuntimeMesh" };
                m_RuntimeBoltMesh.MarkDynamic();
                m_IndicesInitialized = false;
            }

            if (lightningBoltMeshFilter != null && lightningBoltMeshFilter.sharedMesh != m_RuntimeBoltMesh)
                lightningBoltMeshFilter.sharedMesh = m_RuntimeBoltMesh;
        }

        private void FillRibbon(
            Vector3[] centerline,
            int segments,
            Vector3 sideAxis,
            float baseHalfWidth,
            float tipWidthScale,
            ref int vOffset)
        {
            for (int i = 0; i <= segments; i++)
            {
                float t = (float)i / segments;
                float hw = baseHalfWidth * Mathf.Lerp(1.0f, tipWidthScale, t);
                Vector3 c = centerline[i];
                m_Verts[vOffset] = c - sideAxis * hw;
                m_Verts[vOffset + 1] = c + sideAxis * hw;
                m_Uvs[vOffset] = new Vector2(0.5f, 0.0f);
                m_Uvs[vOffset + 1] = new Vector2(0.5f, 1.0f);
                float alpha = Mathf.Lerp(1.0f, 0.45f, t);
                Color col = new Color(1.0f, 1.0f, 1.0f, alpha);
                m_Colors[vOffset] = col;
                m_Colors[vOffset + 1] = col;
                vOffset += 2;
            }
        }

        private void FillRibbonIndices(int baseVertex, int segments, ref int tOffset)
        {
            for (int i = 0; i < segments; i++)
            {
                int i0 = baseVertex + i * 2;
                int i1 = i0 + 1;
                int i2 = i0 + 2;
                int i3 = i0 + 3;
                m_Indices[tOffset++] = i0;
                m_Indices[tOffset++] = i2;
                m_Indices[tOffset++] = i1;
                m_Indices[tOffset++] = i1;
                m_Indices[tOffset++] = i2;
                m_Indices[tOffset++] = i3;
            }
        }

        private static Camera ResolveAnchorCamera()
        {
            Camera cam = Camera.main;
            if (cam != null && cam.isActiveAndEnabled)
                return cam;

#if UNITY_EDITOR
            var sceneView = UnityEditor.SceneView.lastActiveSceneView;
            if (sceneView != null && sceneView.camera != null)
                return sceneView.camera;
#endif
            return null;
        }

        private uint NextRandomUInt()
        {
            uint x = m_RngState;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            m_RngState = x != 0u ? x : 0x51A7F00Du;
            return m_RngState;
        }

        private float NextRandom01()
        {
            return (NextRandomUInt() & 0x00FFFFFFu) * (1.0f / 16777216.0f);
        }

        private static float HashFloat(uint x)
        {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return (x & 0x00FFFFFFu) * (1.0f / 16777216.0f);
        }
    }
}
