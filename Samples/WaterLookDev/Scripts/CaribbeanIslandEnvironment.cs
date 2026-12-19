using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Samples.WaterLookDev
{
    /// <summary>Island-only cloud transport, passive floats and surf mix. The launch has its own probes.</summary>
    [ExecuteAlways, DefaultExecutionOrder(80)]
    public sealed class CaribbeanIslandEnvironment : MonoBehaviour
    {
        public VividOceanWeatherController weather;
        public Renderer cloudBanks;
        public Texture2D cloudFootprints;
        public Transform redMarker, greenMarker, driftwood;
        public AudioSource breakers, reefImpact, wind;
        public Transform listener;
        public const float TileSize = 1440f;
        public const float CloudBase = 110f;

        static readonly int CloudPan = Shader.PropertyToID("_CloudPan");
        static readonly int CloudSun = Shader.PropertyToID("_CloudSun");
        static readonly int ShadowMap = Shader.PropertyToID("_OceanCloudMap");
        static readonly int ShadowParams = Shader.PropertyToID("_OceanCloudProjection");
        static readonly int Height = Shader.PropertyToID("_WaveHeightScale");
        static readonly int Chop = Shader.PropertyToID("_WaveChoppiness");
        static readonly int WindCoupling = Shader.PropertyToID("_WindCoupling");

        const int ProbeCount = 5;
        const int ImpactProbe = 4;
        int m_First = -1;
        MaterialPropertyBlock m_Properties;
        Renderer m_RedHull, m_GreenHull, m_WoodHull;
        Vector2 m_Travel;
        Vector3 m_Red, m_Green, m_Wood, m_WoodAxis;
        Quaternion m_WoodRotation;
        float m_Impact, m_LastCrest, m_Energy, m_DriftPhase;
        public float WaveEnergy => m_Energy;
        public float ImpactEnvelope => m_Impact;
        public int ProbeStart => m_First;
        public Vector2 CloudOffset => m_Travel;

        void OnEnable()
        {
            if (!weather || !cloudBanks || !cloudFootprints || !weather.globalWind || !weather.mainDirectionalLight ||
                !weather.spectrumSettings || !weather.oceanSurfaceRenderer || !redMarker || !greenMarker || !driftwood)
                return;
            m_Properties ??= new MaterialPropertyBlock();
            m_RedHull = redMarker.GetComponent<Renderer>();
            m_GreenHull = greenMarker.GetComponent<Renderer>();
            m_WoodHull = driftwood.GetComponent<Renderer>();
            VividOceanShoreFieldSystem.RegisterPassiveFloat(m_RedHull);
            VividOceanShoreFieldSystem.RegisterPassiveFloat(m_GreenHull);
            VividOceanShoreFieldSystem.RegisterPassiveFloat(m_WoodHull);
            m_Travel = Vector2.zero;
            UpdateClouds(0);
            if (!Application.IsPlaying(gameObject)) return;
            if (!breakers || !wind || !reefImpact || !listener)
            {
                Debug.LogError("The island needs a listener and all three ambience sources.", this);
                enabled = false;
                return;
            }
            m_Red = redMarker.position;
            m_Green = greenMarker.position;
            m_Wood = driftwood.position;
            m_WoodRotation = driftwood.rotation;
            m_WoodAxis = driftwood.right;
            m_Impact = m_LastCrest = m_Energy = m_DriftPhase = 0f;
            m_First = VividOceanSystem.AcquireBuoyancyProbeBlock(ProbeCount);
            if (m_First < 0)
                Debug.LogError("Island floats require five free ocean probes.", this);
            else
                QueryWaves(0);
        }

        void OnDisable()
        {
            VividOceanShoreFieldSystem.UnregisterPassiveFloat(m_RedHull);
            VividOceanShoreFieldSystem.UnregisterPassiveFloat(m_GreenHull);
            VividOceanShoreFieldSystem.UnregisterPassiveFloat(m_WoodHull);
            if (m_First >= 0)
            {
                VividOceanSystem.ReleaseBuoyancyProbeBlock(m_First, ProbeCount);
                m_First = -1;
            }
            if (weather && weather.oceanSurfaceRenderer && m_Properties != null)
            {
                var surface = weather.oceanSurfaceRenderer;
                surface.GetPropertyBlock(m_Properties);
                m_Properties.SetVector(ShadowParams, Vector4.zero);
                surface.SetPropertyBlock(m_Properties);
            }
        }

        void LateUpdate()
        {
            if (m_Properties == null || !weather || !cloudBanks || !weather.globalWind || !weather.mainDirectionalLight ||
                !weather.oceanSurfaceRenderer || !weather.spectrumSettings) return;
            bool play = Application.IsPlaying(gameObject);
            float dt = play ? Mathf.Min(Time.deltaTime, 0.1f) : 0f;
            UpdateClouds(dt);
            if (!play || dt <= 0) return;
            if (m_First >= 0) QueryWaves(dt);
            MixShore(dt);
        }

        void UpdateClouds(float dt)
        {
            var breeze = weather.globalWind;
            Vector3 velocity = breeze.WindDirectionWS * breeze.windSpeed;
            m_Travel += new Vector2(velocity.x, velocity.z) * (0.68f * dt);
            m_Travel.x = Mathf.Repeat(m_Travel.x, TileSize);
            m_Travel.y = Mathf.Repeat(m_Travel.y, TileSize);
            Vector3 sun = -weather.mainDirectionalLight.transform.forward;
            float storm = weather.spectrumSettings.secondaryBlend;
            m_Properties.Clear();
            m_Properties.SetVector(CloudPan, new Vector4(m_Travel.x, m_Travel.y, TileSize, storm));
            m_Properties.SetVector(CloudSun, new Vector4(sun.x, sun.y, sun.z, CloudBase));
            cloudBanks.SetPropertyBlock(m_Properties);

            // Project the footprint of the same repeating banks along the sun vector.
            var surface = weather.oceanSurfaceRenderer;
            surface.GetPropertyBlock(m_Properties);
            float slope = CloudBase / Mathf.Max(sun.y, 0.12f);
            m_Properties.SetTexture(ShadowMap, cloudFootprints);
            m_Properties.SetVector(ShadowParams, new Vector4((sun.x * slope - m_Travel.x) / TileSize,
                (sun.z * slope - m_Travel.y) / TileSize, 1f / TileSize, Mathf.Lerp(0.36f, 0.14f, storm)));
            surface.SetPropertyBlock(m_Properties);
        }

        void QueryWaves(float dt)
        {
            var mat = weather.oceanSurfaceRenderer.sharedMaterial;
            float speed = weather.globalWind.windSpeed;
            // UpdateClouds just read the ocean block, including this frame's weather overrides.
            float height = m_Properties.HasFloat(Height) ? m_Properties.GetFloat(Height) : mat.GetFloat(Height);
            float chop = m_Properties.HasFloat(Chop) ? m_Properties.GetFloat(Chop) : mat.GetFloat(Chop);
            height *= 1f + Mathf.Clamp01((speed - 2f) * 0.06f) * mat.GetFloat(WindCoupling);
            float level = weather.spectrumSettings.seaLevelY;
            m_DriftPhase += dt * (0.26f + speed * 0.013f);
            Vector3 center = m_Wood + new Vector3(Mathf.Sin(m_DriftPhase) * 0.84f, 0, Mathf.Sin(m_DriftPhase * 0.67f) * 0.55f);
            Vector3 axis = Quaternion.AngleAxis(9f * Mathf.Sin(m_DriftPhase * 0.84f), Vector3.up) * m_WoodAxis;
            Query(0, m_Red, height, chop);
            Query(1, m_Green, height, chop);
            Query(2, center - axis * 0.92f, height, chop);
            Query(3, center + axis * 0.92f, height, chop);
            Query(ImpactProbe, reefImpact.transform.position, height, chop);
            if (dt <= 0f) return;
            float follow = 1f - Mathf.Exp(-18f * dt);
            FloatMarker(redMarker, m_Red, 0, level, follow);
            FloatMarker(greenMarker, m_Green, 1, level, follow);
            if (Read(2, level, out Vector3 a, out _, out _) && Read(3, level, out Vector3 b, out _, out _))
            {
                center.y = (a.y + b.y) * 0.5f - 0.055f;
                axis.y = (b.y - a.y) / 1.84f;
                driftwood.position = Vector3.Lerp(driftwood.position, center, follow);
                driftwood.rotation = Quaternion.Slerp(driftwood.rotation,
                    Quaternion.FromToRotation(m_WoodAxis, axis) * m_WoodRotation, follow);
            }

            m_Impact *= Mathf.Exp(-dt * 2.6f);
            if (Read(ImpactProbe, level, out Vector3 p, out _, out float foam))
            {
                float surge = p.y - level;
                float rising = Mathf.Max(0f, surge - m_LastCrest);
                m_LastCrest = surge;
                float energy = Mathf.Clamp01(Mathf.Abs(surge) * 1.65f + foam * 0.5f);
                m_Energy = Mathf.Lerp(m_Energy, energy, 1f - Mathf.Exp(-dt * 2f));
                if (rising > 0f)
                    m_Impact = Mathf.Max(m_Impact, Mathf.Clamp01(surge * 1.7f + foam * 0.58f));
            }
        }

        void Query(int slot, Vector3 at, float height, float chop) =>
            VividOceanSystem.SetBuoyancyProbeQuery(m_First + slot, at.x, at.z, height, chop);

        bool Read(int slot, float level, out Vector3 p, out Vector3 n, out float foam) =>
            VividOceanSystem.TryGetBuoyancyProbeResult(m_First + slot, level, out p, out n, out foam, out _);

        void FloatMarker(Transform marker, Vector3 anchor, int slot, float level, float follow)
        {
            if (!Read(slot, level, out Vector3 p, out Vector3 n, out _)) return;
            Vector3 shift = Vector3.ClampMagnitude(new Vector3(p.x - anchor.x, 0, p.z - anchor.z), 0.65f);
            anchor.y = p.y;
            marker.position = Vector3.Lerp(marker.position, anchor + shift * 0.33f, follow);
            marker.rotation = Quaternion.Slerp(marker.rotation, Quaternion.FromToRotation(Vector3.up,
                Vector3.Lerp(Vector3.up, n, 0.62f)), follow * 0.5f);
        }

        void MixShore(float dt)
        {
            float gust = Mathf.InverseLerp(6f, 17f, weather.globalWind.windSpeed);
            float rim = Mathf.Clamp01(m_Impact * 1.1f);
            float submerged = Mathf.InverseLerp(0.15f, -0.65f, listener.position.y - weather.spectrumSettings.seaLevelY);
            float gain = 1f - 0.82f * submerged;
            float ease = 1f - Mathf.Exp(-dt * 8f);
            breakers.volume = Mathf.Lerp(breakers.volume, gain * (0.22f + 0.54f * m_Energy + 0.17f * gust), ease);
            reefImpact.volume = Mathf.Lerp(reefImpact.volume, gain * rim * (0.56f + 0.39f * gust), ease);
            wind.volume = Mathf.Lerp(wind.volume, gain * (0.05f + 0.63f * gust), ease);
            wind.pitch = 0.78f + 0.38f * gust;
        }
    }
}
