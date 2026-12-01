using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Editor.Tests
{
    public class ColorGradingSettingsResolverTests
    {
        [Test]
        public void BuildHueSatCon_ConvertsHdrpStyleRangesToShaderParameters()
        {
            var result = ColorGradingSettingsResolver.BuildHueSatCon(90f, 25f, -40f);

            Assert.That(result.x, Is.EqualTo(0.25f).Within(1e-5f));
            Assert.That(result.y, Is.EqualTo(1.25f).Within(1e-5f));
            Assert.That(result.z, Is.EqualTo(0.6f).Within(1e-5f));
            Assert.That(result.w, Is.EqualTo(0f));
        }

        [Test]
        public void BuildChannelMixerVector_NormalizesPercentageInputs()
        {
            var result = ColorGradingSettingsResolver.BuildChannelMixerVector(50f, -25f, 125f);

            Assert.That(result, Is.EqualTo(new Vector4(0.5f, -0.25f, 1.25f, 0f)));
        }

        [Test]
        public void ResolvePostExposure_ConvertsStopsToLinearMultiplier()
        {
            var adjustments = new ColorAdjustments();
            adjustments.postExposure.value = 2f;

            var result = ColorGradingSettingsResolver.ResolvePostExposure(adjustments);

            Assert.That(result, Is.EqualTo(4f).Within(1e-5f));
        }

        [Test]
        public void BuildGranTurismoParams_PacksShaderInputs()
        {
            var params0 = ColorGradingSettingsResolver.BuildGranTurismoParams0(4f, 1.25f, 0.3f, 0.45f);
            var params1 = ColorGradingSettingsResolver.BuildGranTurismoParams1(1.5f, 0.1f);

            Assert.That(params0, Is.EqualTo(new Vector4(4f, 1.25f, 0.3f, 0.45f)));
            Assert.That(params1, Is.EqualTo(new Vector4(1.5f, 0.1f, 0f, 0f)));
        }

        [Test]
        public void BuildLpmParams_PacksFidelityFx709Inputs()
        {
            var result = LpmTonemapperUtility.Create709Ldr(
                true,
                16f,
                1f,
                0.25f,
                1.5f,
                new Vector3(0.1f, 0.2f, 0.3f),
                new Vector3(0.7f, 0.8f, 0.9f));

            Assert.That(result.Params0.x, Is.EqualTo(1.35f).Within(1e-5f));
            Assert.That(result.Params0.y, Is.EqualTo(1.45f).Within(1e-5f));
            Assert.That(result.Params0.z, Is.EqualTo(1.55f).Within(1e-5f));
            Assert.That(result.Params0.w, Is.EqualTo(1.25f).Within(1e-5f));
            Assert.That(result.Params1.z, Is.EqualTo(0.212639f).Within(1e-5f));
            Assert.That(result.Params1.w, Is.EqualTo(0.715169f).Within(1e-5f));
            Assert.That(result.Params2.x, Is.EqualTo(0.072192f).Within(1e-5f));
            Assert.That(result.Params2.y, Is.EqualTo(0.7f).Within(1e-5f));
            Assert.That(result.Params2.z, Is.EqualTo(0.8f).Within(1e-5f));
            Assert.That(result.Params2.w, Is.EqualTo(0.9f).Within(1e-5f));
            Assert.That(result.Flags.x, Is.EqualTo(1f));
            Assert.That(float.IsNaN(result.Params1.x) || float.IsInfinity(result.Params1.x), Is.False);
            Assert.That(float.IsNaN(result.Params1.y) || float.IsInfinity(result.Params1.y), Is.False);
        }

        [Test]
        public void BuildLpmParams_PacksRec2020Luma_WhenRec2020IsSelected()
        {
            var result = LpmTonemapperUtility.CreateForLinearOutput(
                LpmColorGamut.Rec2020,
                LpmColorGamut.Rec2020,
                false,
                1f / 1024f,
                16f,
                0f,
                0f,
                1f,
                Vector3.zero,
                Vector3.one);

            Assert.That(result.Params1.z, Is.EqualTo(0.2627f).Within(1e-4f));
            Assert.That(result.Params1.w, Is.EqualTo(0.6780f).Within(1e-4f));
            Assert.That(result.Params2.x, Is.EqualTo(0.0593f).Within(1e-4f));
            Assert.That(result.Flags.y, Is.EqualTo(0f));
            Assert.That(result.Flags.z, Is.EqualTo(0f));
        }

        [Test]
        public void BuildLpmParams_EnablesSoftConversion_WhenOutputGamutDiffers()
        {
            var result = LpmTonemapperUtility.CreateForLinearOutput(
                LpmColorGamut.Rec2020,
                LpmColorGamut.Rec709,
                false,
                0.05f,
                16f,
                0f,
                0f,
                1f,
                Vector3.zero,
                Vector3.one);

            Assert.That(result.Flags.y, Is.EqualTo(1f));
            Assert.That(result.Flags.z, Is.EqualTo(1f));
            Assert.That(result.Flags.w, Is.EqualTo(0f));
            Assert.That(result.Params7.x, Is.EqualTo(0.05f).Within(1e-5f));
            Assert.That(result.Params7.y, Is.GreaterThan(0f));
            Assert.That(result.Params7.z, Is.Not.EqualTo(0f));
            Assert.That(result.Params8.y, Is.Not.EqualTo(0f));
        }

        [Test]
        public void BuildLpmParams_PrecomputesShaderInputs_WhenOutputGamutDiffers()
        {
            var result = LpmTonemapperUtility.CreateForLinearOutput(
                LpmColorGamut.Rec2020,
                LpmColorGamut.Rec709,
                true,
                0.05f,
                16f,
                0f,
                0.25f,
                1.5f,
                Vector3.zero,
                Vector3.one);

            Assert.That(result.ToneParams.w, Is.EqualTo(1.25f).Within(1e-5f));
            Assert.That(result.ToneLuma.x, Is.EqualTo(0.2627f).Within(1e-4f));
            Assert.That(result.ToneLuma.y, Is.EqualTo(0.6780f).Within(1e-4f));
            Assert.That(result.ToneLuma.z, Is.EqualTo(0.0593f).Within(1e-4f));
            Assert.That(result.ToneLuma.w, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That(result.TargetLuma.x, Is.EqualTo(0.212639f).Within(1e-5f));
            Assert.That(result.TargetLuma.w, Is.EqualTo(1f));
            Assert.That(result.Crosstalk.w, Is.EqualTo(1f));
            Assert.That(result.ScaleBiasSoftGap.z, Is.EqualTo(0.05f).Within(1e-5f));
            Assert.That(result.ConR.x, Is.Not.EqualTo(0f));
        }

        [Test]
        public void ResolveColorGradingSpace_DefaultsToSrgb_WhenPipelineAssetIsNull()
        {
            var result = ColorGradingSpaceUtility.ResolveColorGradingSpace(null);

            Assert.That(result, Is.EqualTo(ColorGradingSpace.sRGB));
        }

        [Test]
        public void GetColorGradingSpaceKeyword_ReturnsAcesCgKeyword_WhenAcesCgIsSelected()
        {
            var result = ColorGradingSpaceUtility.GetColorGradingSpaceKeyword(ColorGradingSpace.AcesCg);

            Assert.That(result, Is.EqualTo("GRADE_IN_ACESCG"));
        }

        [Test]
        public void Tonemapping_IsInactive_WhenExternalModeHasNoLut()
        {
            var tonemapping = new Tonemapping();
            tonemapping.mode.value = TonemappingMode.External;
            tonemapping.lutTexture.value = null;

            Assert.That(tonemapping.IsActive(), Is.False);
        }

        [Test]
        public void GetHDRTonemappingMode_UsesFallback_WhenGranTurismoIsSelected()
        {
            var tonemapping = new Tonemapping();
            tonemapping.mode.value = TonemappingMode.GranTurismo;
            tonemapping.fallbackMode.value = FallbackHDRTonemap.ACES;

            Assert.That(tonemapping.GetHDRTonemappingMode(), Is.EqualTo(TonemappingMode.ACES));
        }

        [Test]
        public void GetHDRTonemappingMode_ReturnsAgX_WhenAgXIsSelected()
        {
            var tonemapping = new Tonemapping();
            tonemapping.mode.value = TonemappingMode.AgX;
            tonemapping.fallbackMode.value = FallbackHDRTonemap.ACES;

            Assert.That(tonemapping.GetHDRTonemappingMode(), Is.EqualTo(TonemappingMode.AgX));
        }

        [Test]
        public void GetHDRTonemappingMode_UsesFallback_WhenKhronosPbrIsSelected()
        {
            var tonemapping = new Tonemapping();
            tonemapping.mode.value = TonemappingMode.KhronosPBR;
            tonemapping.fallbackMode.value = FallbackHDRTonemap.Neutral;

            Assert.That(tonemapping.GetHDRTonemappingMode(), Is.EqualTo(TonemappingMode.Neutral));
        }

        [Test]
        public void GetHDRTonemappingMode_ReturnsLpm_WhenLpmIsSelected()
        {
            var tonemapping = new Tonemapping();
            tonemapping.mode.value = TonemappingMode.LPM;
            tonemapping.fallbackMode.value = FallbackHDRTonemap.ACES;

            Assert.That(tonemapping.GetHDRTonemappingMode(), Is.EqualTo(TonemappingMode.LPM));
        }

        [Test]
        public void ColorCurves_IsInactive_WithDefaultCurves()
        {
            var colorCurves = new ColorCurves();

            Assert.That(colorCurves.IsActive(), Is.False);
        }

        [Test]
        public void ShadowsMidtonesHighlights_IsInactive_WithDefaultValues()
        {
            var settings = new ShadowsMidtonesHighlights();

            Assert.That(settings.IsActive(), Is.False);
        }

        [Test]
        public void ShadowsMidtonesHighlights_IsActive_WhenColorWheelChanges()
        {
            var settings = new ShadowsMidtonesHighlights();

            settings.shadows.value = new Vector4(1.1f, 1f, 1f, 0f);

            Assert.That(settings.IsActive(), Is.True);
        }

        [Test]
        public void ShadowsMidtonesHighlights_IsActive_DoesNotAllocate_WithDefaultValues()
        {
            var settings = new ShadowsMidtonesHighlights();
            settings.IsActive();

            var isActive = false;
            var allocatedBefore = global::System.GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 128; i++)
                isActive |= settings.IsActive();
            var allocatedBytes = global::System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

            Assert.That(isActive, Is.False);
            Assert.That(allocatedBytes, Is.Zero);
        }

        [Test]
        public void Resolve_WithFrameData_CachesSettingsForLaterPasses()
        {
            using var frameData = new ContextContainer();

            var settings = ColorGradingSettingsResolver.Resolve(frameData, out var curves);

            Assert.That(
                ColorGradingSettingsResolver.TryGetResolved(frameData, out var cachedSettings, out var cachedCurves),
                Is.True);
            Assert.That(cachedSettings.postExposureLinear, Is.EqualTo(settings.postExposureLinear));
            Assert.That(cachedCurves, Is.SameAs(curves));
        }

        [Test]
        public void ClearFrameCache_InvalidatesCachedSettings()
        {
            using var frameData = new ContextContainer();

            ColorGradingSettingsResolver.Resolve(frameData, out _);
            Assert.That(ColorGradingSettingsResolver.TryGetResolved(frameData, out _, out _), Is.True);

            ColorGradingSettingsResolver.ClearFrameCache(frameData);

            Assert.That(ColorGradingSettingsResolver.TryGetResolved(frameData, out _, out _), Is.False);
        }

        [Test]
        public void ResolveHDROutput_RequiresLut_WhenCameraContextHasActiveHDROutput()
        {
            using var frameData = new ContextContainer();
            var cameraData = frameData.GetOrCreate<VividCameraData>();
            cameraData.hdrOutputActive = true;
            cameraData.hdrDisplayColorGamut = ColorGamut.sRGB;
            cameraData.hdrDisplayInformation = new HDROutputUtils.HDRDisplayInformation(1000, 1200, 1, 250f);

            var settings = ColorGradingSettingsResolver.ResolveHDROutput(frameData);

            Assert.That(settings.hdrOutputActive, Is.True);
            Assert.That(settings.RequiresLut, Is.True);
            Assert.That(settings.hdrDisplayColorGamut, Is.EqualTo(ColorGamut.sRGB));
            Assert.That(settings.hdrOutputParameters.z, Is.EqualTo(300f));
        }

        [Test]
        public void ResolveHDROutputParameters_UsesTonemappingManualHDRLimits()
        {
            var tonemapping = new Tonemapping();
            tonemapping.mode.value = TonemappingMode.Neutral;
            tonemapping.neutralHDRRangeReductionMode.value = NeutralRangeReductionMode.Reinhard;
            tonemapping.hueShiftAmount.value = 0.35f;
            tonemapping.detectPaperWhite.value = false;
            tonemapping.paperWhite.value = 220f;
            tonemapping.detectBrightnessLimits.value = false;
            tonemapping.minNits.value = 0.02f;
            tonemapping.maxNits.value = 1800f;

            ColorGradingSettingsResolver.ResolveHDROutputParameters(
                new HDROutputUtils.HDRDisplayInformation(1000, 1200, 1, 250f),
                ColorGamut.sRGB,
                tonemapping,
                out var hdrOutputParameters,
                out var hdrOutputParameters2);

            Assert.That(hdrOutputParameters.x, Is.EqualTo(0.02f));
            Assert.That(hdrOutputParameters.y, Is.EqualTo(1800f));
            Assert.That(hdrOutputParameters.z, Is.EqualTo(220f));
            Assert.That(hdrOutputParameters.w, Is.EqualTo(1f / 220f).Within(1e-6f));
            Assert.That(hdrOutputParameters2.x, Is.EqualTo((int)HDRRangeReduction.Reinhard));
            Assert.That(hdrOutputParameters2.y, Is.EqualTo(0.35f));
        }

        [Test]
        public void GetHDRTonemappingMode_ReturnsAces2_WhenAces2IsSelected()
        {
            var tonemapping = new Tonemapping();
            tonemapping.mode.value = TonemappingMode.ACES2;
            tonemapping.fallbackMode.value = FallbackHDRTonemap.Neutral;

            Assert.That(tonemapping.GetHDRTonemappingMode(), Is.EqualTo(TonemappingMode.ACES2));
        }

        [Test]
        public void BuildAces2Params_ResolvesSdrAndHdrPeakAndColorSpace()
        {
            var sdr = ColorGradingSettingsResolver.BuildAces2Params(false, 1000f, ColorGamut.Rec2020, 1.25f);
            Assert.That(sdr.x, Is.EqualTo(100f));
            Assert.That(sdr.y, Is.EqualTo(1.25f).Within(1e-5f));
            Assert.That((Aces2ColorSpaceId)Mathf.RoundToInt(sdr.z), Is.EqualTo(Aces2ColorSpaceId.SRGB));

            var hdrRec2020 = ColorGradingSettingsResolver.BuildAces2Params(true, 1000f, ColorGamut.Rec2020, 1.5f);
            Assert.That(hdrRec2020.x, Is.EqualTo(1000f));
            Assert.That(hdrRec2020.y, Is.EqualTo(1.5f).Within(1e-5f));
            Assert.That((Aces2ColorSpaceId)Mathf.RoundToInt(hdrRec2020.z), Is.EqualTo(Aces2ColorSpaceId.Rec2020));

            var hdrP3 = ColorGradingSettingsResolver.BuildAces2Params(true, 2000f, ColorGamut.DisplayP3, 1.0f);
            Assert.That(hdrP3.x, Is.EqualTo(2000f));
            Assert.That((Aces2ColorSpaceId)Mathf.RoundToInt(hdrP3.z), Is.EqualTo(Aces2ColorSpaceId.P3D65));
        }

        [Test]
        public void Aces2TransformTables_ColorSpaceMatricesMatchUnrealReference()
        {
            var srgb = Aces2TransformTables.GetColorSpace(Aces2ColorSpaceId.SRGB);
            var ap1 = Aces2TransformTables.GetColorSpace(Aces2ColorSpaceId.AcesAp1);
            var cam16 = Aces2TransformTables.GetColorSpace(Aces2ColorSpaceId.AcesCam16);

            // Column-vector rows match UE ACESCommon.ush sRGB_2_XYZ_MAT, AP1_2_XYZ_MAT, XYZ_2_CAM16_MAT
            Assert.That(srgb.RgbToXYZ.c0.x, Is.EqualTo(0.4123907993).Within(1e-5));
            Assert.That(srgb.RgbToXYZ.c1.y, Is.EqualTo(0.7151686788).Within(1e-5));
            Assert.That(srgb.RgbToXYZ.c2.z, Is.EqualTo(0.9505321522).Within(1e-5));

            Assert.That(ap1.RgbToXYZ.c0.x, Is.EqualTo(0.6624541811).Within(1e-5));
            Assert.That(ap1.RgbToXYZ.c1.y, Is.EqualTo(0.6740817658).Within(1e-5));
            Assert.That(ap1.RgbToXYZ.c2.z, Is.EqualTo(1.0103391003).Within(1e-5));

            Assert.That(cam16.XYZToRgb.c0.x, Is.EqualTo(0.3640744835).Within(1e-4));
            Assert.That(cam16.XYZToRgb.c1.y, Is.EqualTo(1.0738554823).Within(1e-4));
            Assert.That(cam16.XYZToRgb.c2.z, Is.EqualTo(0.95038755696).Within(1e-4));
        }

        [Test]
        public void Aces2TransformTables_GeneratesValidTablesAndZeroSteadyStateAllocations()
        {
            using var tables = new Aces2TransformTables();
            tables.ComputeTablesForTesting(100f, Aces2ColorSpaceId.SRGB, out var reach, out var gamut, out var gamma);

            Assert.That(reach.Length, Is.EqualTo(Aces2TransformTables.TableSize));
            Assert.That(gamut.Length, Is.EqualTo(Aces2TransformTables.TableTotalSize));
            Assert.That(gamma.Length, Is.EqualTo(Aces2TransformTables.TableTotalSize));

            for (int i = 0; i < reach.Length; i++)
            {
                Assert.That(float.IsFinite(reach[i]) && reach[i] > 0f && reach[i] <= 1300f, Is.True);
            }

            // Wrapped gamut cusp hue table must be strictly monotonic from index 0..361
            for (int i = 1; i < gamut.Length; i++)
            {
                Assert.That(gamut[i].z, Is.GreaterThan(gamut[i - 1].z));
                Assert.That(gamut[i].x, Is.GreaterThan(0f));
                Assert.That(gamut[i].y, Is.GreaterThan(0f));
            }
            Assert.That(gamut[0].z, Is.LessThan(0f));
            Assert.That(gamut[Aces2TransformTables.TableTotalSize - 1].z, Is.GreaterThan(360f));

            for (int i = 0; i < gamma.Length; i++)
            {
                Assert.That(float.IsFinite(gamma[i]) && gamma[i] > 0f && gamma[i] <= 5f, Is.True);
            }

            // Warm up GPU texture cache, then verify steady-state cached EnsureResources allocates 0 bytes
            tables.EnsureResources(100f, Aces2ColorSpaceId.SRGB);
            long allocatedBefore = global::System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++)
                tables.EnsureResources(100f, Aces2ColorSpaceId.SRGB);
            long allocatedBytes = global::System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

            Assert.That(allocatedBytes, Is.Zero);
        }
    }
}
