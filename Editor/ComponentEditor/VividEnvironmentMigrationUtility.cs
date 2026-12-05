using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

#pragma warning disable CS0618 // Intentional read of obsolete legacy HDRP components during migration.

namespace VividRP.Editor
{
    /// <summary>
    /// One-click, Undo-safe migration tool from legacy HDRP-style Volumes
    /// (<see cref="SkySettingsVolume"/>, <see cref="PhysicallyBasedSkyVolume"/>, <see cref="HDRISkyVolume"/>,
    /// <see cref="VividVolumetricFogVolume"/>) and <see cref="VividLocalVolumetricFog"/>
    /// to UE 5.7.4 scene components (<see cref="VividSkyAtmosphere"/>, <see cref="VividSkyLight"/>,
    /// <see cref="VividExponentialHeightFog"/>, <see cref="VividLocalFogVolume"/>).
    /// Legacy components are disabled non-destructively so artists can inspect or revert via Undo.
    /// </summary>
    public static class VividEnvironmentMigrationUtility
    {
        public struct MigrationReport
        {
            public bool CreatedSkyAtmosphere;
            public bool CreatedSkyLight;
            public bool CreatedHeightFog;
            public int MigratedLocalFogVolumes;
            public int DisabledLegacyOverrides;
        }

        [MenuItem("Tools/VividRP/Environment/Migrate Legacy Sky & Fog to UE5 Components", priority = 200)]
        public static void MigrateActiveSceneMenu()
        {
            MigrateActiveScene(showDialog: true);
        }

        internal static void DrawLegacyDeprecationBanner(string legacyName, string replacementName)
        {
            EditorGUILayout.HelpBox(
                $"{legacyName} is deprecated (legacy HDRP port). Use {replacementName} instead. Active UE5 environment components take precedence over this Volume/Component.",
                MessageType.Warning);
            if (GUILayout.Button("Migrate Active Scene to UE5 Environment Components"))
            {
                MigrateActiveScene(showDialog: true);
            }
            EditorGUILayout.Space(4);
        }

        public static MigrationReport MigrateActiveScene(bool showDialog = false)
        {
            var report = new MigrationReport();
            var undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Migrate Legacy VividRP Sky & Fog to UE5");

            SkySettingsVolume bestSkySettings = null;
            PhysicallyBasedSkyVolume bestPbrSky = null;
            HDRISkyVolume bestHdriSky = null;
            VividVolumetricFogVolume bestVolFog = null;
            float bestSkyPriority = float.NegativeInfinity;
            float bestFogPriority = float.NegativeInfinity;

            var volumes = Object.FindObjectsByType<Volume>(FindObjectsInactive.Exclude);
            for (int i = 0; i < volumes.Length; i++)
            {
                var vol = volumes[i];
                if (vol == null || !vol.isActiveAndEnabled)
                    continue;
                var profile = vol.sharedProfile != null ? vol.sharedProfile : vol.profile;
                if (profile == null)
                    continue;

                if (vol.priority >= bestSkyPriority)
                {
                    bool matchedSky = false;
                    if (profile.TryGet<SkySettingsVolume>(out var ss) && ss.active) { bestSkySettings = ss; matchedSky = true; }
                    if (profile.TryGet<PhysicallyBasedSkyVolume>(out var pbr) && pbr.active) { bestPbrSky = pbr; matchedSky = true; }
                    if (profile.TryGet<HDRISkyVolume>(out var hdri) && hdri.active) { bestHdriSky = hdri; matchedSky = true; }
                    if (matchedSky)
                        bestSkyPriority = vol.priority;
                }

                if (vol.priority >= bestFogPriority
                    && profile.TryGet<VividVolumetricFogVolume>(out var vf)
                    && vf.active
                    && vf.enabled.value)
                {
                    bestVolFog = vf;
                    bestFogPriority = vol.priority;
                }
            }

            var requestedSkyType = bestSkySettings != null
                ? bestSkySettings.skyType.value
                : (bestPbrSky != null ? SkyType.PhysicallyBased : (bestHdriSky != null ? SkyType.HDRI : SkyType.None));

            // 1. Migrate PhysicallyBasedSkyVolume -> VividSkyAtmosphere
            VividSkyAtmosphere ueAtmos = VividEnvironmentSceneRegistry.ResolveSkyAtmosphere(null);
            if (requestedSkyType == SkyType.PhysicallyBased && bestPbrSky != null && ueAtmos == null)
            {
                var go = new GameObject("Vivid Sky Atmosphere (Migrated)");
                Undo.RegisterCreatedObjectUndo(go, "Create Migrated Sky Atmosphere");
                ueAtmos = go.AddComponent<VividSkyAtmosphere>();
                ueAtmos.bottomRadiusKm = Mathf.Max(100.0f, bestPbrSky.planetRadius.value * 0.001f);
                ueAtmos.atmosphereHeightKm = Mathf.Clamp(bestPbrSky.airMaximumAltitude.value * 0.001f, 10.0f, 200.0f);
                ueAtmos.mieAnisotropy = Mathf.Clamp(bestPbrSky.aerosolAnisotropy.value, 0.0f, 0.999f);
                ueAtmos.renderSunDisk = bestPbrSky.renderSunDisk.value;
                var exposureGain = Mathf.Pow(2.0f, bestPbrSky.exposure.value);
                ueAtmos.skyLuminanceFactor = new Color(exposureGain, exposureGain, exposureGain, 1.0f);
                ueAtmos.groundAlbedo = bestPbrSky.groundTint.value;
                report.CreatedSkyAtmosphere = true;
            }

            // 2. Migrate SkySettings + HDRISky / PhysicallyBasedSky -> VividSkyLight
            VividSkyLight ueSkyLight = VividEnvironmentSceneRegistry.ResolveSkyLight(null);
            if (requestedSkyType != SkyType.None && ueSkyLight == null)
            {
                var go = new GameObject("Vivid Sky Light (Migrated)");
                Undo.RegisterCreatedObjectUndo(go, "Create Migrated Sky Light");
                ueSkyLight = go.AddComponent<VividSkyLight>();
                if (bestSkySettings != null)
                {
                    ueSkyLight.cubemapResolution = SkySettingsVolume.GetSkyReflectionResolution(bestSkySettings);
                }

                if (requestedSkyType == SkyType.HDRI && bestHdriSky != null)
                {
                    ueSkyLight.sourceType = VividSkyLightSourceType.SpecifiedCubemap;
                    ueSkyLight.cubemap = bestHdriSky.GetSkyCubemapOrDefault();
                    ueSkyLight.intensity = bestHdriSky.GetIntensityFromSettings();
                    ueSkyLight.sourceCubemapAngleDeg = Mathf.Repeat(bestHdriSky.rotation.value, 360.0f);
                    ueSkyLight.renderCubemapAsSkyBackground = true;
                }
                else
                {
                    ueSkyLight.sourceType = VividSkyLightSourceType.CapturedScene;
                    ueSkyLight.realTimeCapture = true;
                    ueSkyLight.intensity = 1.0f;
                }

                if (bestVolFog != null)
                    ueSkyLight.volumetricScatteringIntensity = Mathf.Clamp(bestVolFog.globalLightProbeDimmer.value, 0.0f, 10.0f);

                report.CreatedSkyLight = true;
            }

            // 3. Migrate VividVolumetricFogVolume -> VividExponentialHeightFog
            VividExponentialHeightFog ueFog = VividEnvironmentSceneRegistry.ResolveExponentialHeightFog(null);
            if (bestVolFog != null && ueFog == null)
            {
                var go = new GameObject("Vivid Exponential Height Fog (Migrated)");
                Undo.RegisterCreatedObjectUndo(go, "Create Migrated Exponential Height Fog");
                go.transform.position = new Vector3(0.0f, bestVolFog.baseHeight.value, 0.0f);
                ueFog = go.AddComponent<VividExponentialHeightFog>();

                // Convert HDRP meanFreePath (m) -> UE artist fogDensity (Extinction = fogDensity * 0.1 * 0.5).
                var extPerMeter = 1.0f / Mathf.Max(bestVolFog.meanFreePath.value, 0.05f);
                ueFog.fogDensity = Mathf.Clamp(extPerMeter / (VividExponentialHeightFog.ArtistParameterToPerMeterScale * 0.5f), 0.0f, 10.0f);

                var scaleHeight = Mathf.Max(bestVolFog.maximumHeight.value - bestVolFog.baseHeight.value, 1.0f) * 0.5f;
                var falloffPerMeter = 1.0f / (scaleHeight * Mathf.Log(2.0f));
                ueFog.fogHeightFalloff = Mathf.Clamp(falloffPerMeter / VividExponentialHeightFog.ArtistParameterToPerMeterScale, 0.001f, 2.0f);

                ueFog.enableVolumetricFog = bestVolFog.volumetricFog.value;
                ueFog.volumetricFogAlbedo = bestVolFog.albedo.value;
                ueFog.volumetricFogScatteringDistribution = Mathf.Clamp(bestVolFog.anisotropy.value, -0.99f, 0.99f);
                ueFog.volumetricFogViewDistanceMeters = Mathf.Max(1.0f, bestVolFog.depthExtent.value);
                ueFog.endDistanceMeters = Mathf.Max(0.0f, bestVolFog.maxFogDistance.value);
                ueFog.temporalReprojection = bestVolFog.denoisingMode.value == VividVolumetricFogDenoisingMode.Reprojection
                    || bestVolFog.denoisingMode.value == VividVolumetricFogDenoisingMode.Both;

                if (bestVolFog.colorMode.value == VividFogColorMode.ConstantColor)
                {
                    ueFog.matchVolumetricFog = false;
                    ueFog.fogInscatteringLuminance = bestVolFog.tint.value;
                }

                report.CreatedHeightFog = true;
            }

            // 4. Migrate VividLocalVolumetricFog -> VividLocalFogVolume
            var legacyLocals = Object.FindObjectsByType<VividLocalVolumetricFog>(FindObjectsInactive.Exclude);
            for (int i = 0; i < legacyLocals.Length; i++)
            {
                var legacy = legacyLocals[i];
                if (legacy == null || !legacy.isActiveAndEnabled)
                    continue;

                var go = new GameObject(legacy.gameObject.name + " (UE5 LocalFogVolume)");
                Undo.RegisterCreatedObjectUndo(go, "Create Migrated Local Fog Volume");
                go.transform.SetPositionAndRotation(legacy.transform.position, legacy.transform.rotation);

                var p = legacy.parameters;
                var boxSize = p.scaleMode == VividLocalVolumetricFogScaleMode.Size ? p.size : legacy.transform.lossyScale;
                go.transform.localScale = Vector3.one;

                var lfv = go.AddComponent<VividLocalFogVolume>();
                lfv.shape = VividLocalFogVolumeShape.Box;
                lfv.boxSize = new Vector3(
                    Mathf.Max(0.05f, Mathf.Abs(boxSize.x)),
                    Mathf.Max(0.05f, Mathf.Abs(boxSize.y)),
                    Mathf.Max(0.05f, Mathf.Abs(boxSize.z)));
                lfv.boxEdgeFade = 0.15f;
                lfv.radialFogExtinction = Mathf.Max(0.0f, 1.0f / Mathf.Max(p.meanFreePath, 0.05f));
                // UE5 LFV multiplies radial and height coverages: (1 - Tr) * (1 - Th).
                // Keeping HeightFogExtinction > 0 with offset above the volume (+2) yields full uniform box fog.
                lfv.heightFogExtinction = 1.0f;
                lfv.heightFogFalloff = 100.0f;
                lfv.heightFogOffset = 2.0f;
                lfv.fogAlbedo = p.albedo;
                lfv.fogPhaseG = Mathf.Clamp(p.anisotropy, 0.0f, 0.999f);
                lfv.fogSortPriority = Mathf.Clamp(p.priority, -127, 127);

                Undo.RecordObject(legacy, "Disable Migrated Legacy Local Volumetric Fog");
                legacy.enabled = false;
                report.MigratedLocalFogVolumes++;
            }

            // 5. Non-destructively disable migrated legacy VolumeComponent overrides
            void DisableOverride(VolumeComponent comp)
            {
                if (comp == null || !comp.active)
                    return;
                Undo.RecordObject(comp, "Disable Migrated Legacy Volume Override");
                comp.active = false;
                EditorUtility.SetDirty(comp);
                report.DisabledLegacyOverrides++;
            }

            if (report.CreatedSkyAtmosphere || report.CreatedSkyLight)
            {
                DisableOverride(bestSkySettings);
                DisableOverride(bestPbrSky);
                DisableOverride(bestHdriSky);
            }
            if (report.CreatedHeightFog)
            {
                DisableOverride(bestVolFog);
            }

            Undo.CollapseUndoOperations(undoGroup);
            SkyManager.RequestUpdate();
            SceneView.RepaintAll();

            if (showDialog)
            {
                var msg = new StringBuilder();
                msg.AppendLine("VividRP UE 5.7.4 Environment Migration Complete:");
                msg.AppendLine($"- VividSkyAtmosphere created: {report.CreatedSkyAtmosphere}");
                msg.AppendLine($"- VividSkyLight created: {report.CreatedSkyLight}");
                msg.AppendLine($"- VividExponentialHeightFog created: {report.CreatedHeightFog}");
                msg.AppendLine($"- VividLocalFogVolume migrated: {report.MigratedLocalFogVolumes}");
                msg.AppendLine($"- Legacy Volume overrides disabled: {report.DisabledLegacyOverrides}");
                msg.AppendLine("\nLegacy components/overrides were preserved (disabled) and can be reverted via Undo.");
                EditorUtility.DisplayDialog("VividRP Environment Migration", msg.ToString(), "OK");
            }

            return report;
        }
    }
}

#pragma warning restore CS0618
