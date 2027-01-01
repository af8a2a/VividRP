using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Editor.GPUDriven
{
    internal sealed class VividSlabShaderDirectives
    {
        internal string BaseTemplatePath { get; set; } = string.Empty;

        internal string LinkedGraphPath { get; set; } = string.Empty;

        internal string ComputeSurfaceMode { get; set; } = string.Empty;

        internal string ShaderName { get; set; } = string.Empty;

        internal float WorldPositionOffsetPadding { get; set; }

        internal string[] WorldPositionOffsetPaddingProperties { get; set; } = Array.Empty<string>();

        internal int ShellLayerCount { get; set; } = 1;

        internal int ShadowShellLayerCount { get; set; }
    }

    internal sealed class VividSlabShaderAssemblyResult
    {
        internal bool Succeeded { get; set; }

        internal string ShaderName { get; set; } = string.Empty;

        internal string BaseTemplatePath { get; set; } = string.Empty;

        internal string LinkedGraphPath { get; set; } = string.Empty;

        internal string RasterShaderSource { get; set; } = string.Empty;

        internal string ComputeResolveSource { get; set; } = string.Empty;

        internal string ComputeTessRasterSource { get; set; } = string.Empty;

        internal string ResolveKernelName { get; set; } =
            VividSlabProgramDescriptor.DefaultResolveKernelName;

        internal int EstimatedSubstrateBytesPerPixel { get; set; } =
            VividSubstrateContract.OpenPBROpaqueSingleTotalSlices * VividSubstrateContract.BytesPerSlice;

        internal int ParameterStrideInWords { get; set; }

        internal VividSlabParameterSlot[] ParameterSlots { get; set; } = Array.Empty<VividSlabParameterSlot>();

        internal VividSlabResourceSlot[] ResourceSlots { get; set; } = Array.Empty<VividSlabResourceSlot>();

        internal bool HasLinkedGraphSurface { get; set; }

        internal bool HasCustomSurfaceHook { get; set; }

        internal bool IsMultiClosure { get; set; }

        internal int ClosureCount { get; set; } = 1;

        internal bool HasCustomCoverage { get; set; }

        internal bool HasVertexOffset { get; set; }

        internal bool HasDisplacement { get; set; }

        internal float WorldPositionOffsetPadding { get; set; }

        internal string[] WorldPositionOffsetPaddingProperties { get; set; } = Array.Empty<string>();

        internal int ShellLayerCount { get; set; } = 1;

        internal int ShadowShellLayerCount { get; set; } = 1;

        internal uint SourceContentHash { get; set; }

        internal string[] Diagnostics { get; set; } = Array.Empty<string>();
    }

    /// <summary>
    /// Dual-target (Raster Shader + standalone GPUDriven ComputeShader) preprocessor and
    /// assembler for <c>*.slab.shader</c> source files (Phase S1 + S2).
    /// </summary>
    internal static class VividSlabShaderAssembler
    {
        internal const string GraphPropertiesToken = "VIVID_SLAB_GRAPH_PROPERTIES";
        internal const string GraphCBufferToken = "VIVID_SLAB_GRAPH_CBUFFER";
        internal const string GraphTexturesToken = "VIVID_SLAB_GRAPH_TEXTURES";
        internal const string GraphEvaluateToken = "VIVID_SLAB_GRAPH_EVALUATE";
        internal const string UserCBufferToken = "VIVID_SLAB_USER_CBUFFER";
        internal const string UserInstancingToken = "VIVID_SLAB_USER_INSTANCING";
        internal const string UserTexturesToken = "VIVID_SLAB_USER_TEXTURES";
        internal const string UserSurfaceHookToken = "VIVID_SLAB_USER_SURFACE_HOOK";
        internal const string UserVertexHookToken = "VIVID_SLAB_USER_VERTEX_HOOK";
        internal const string UserCoverageHookToken = "VIVID_SLAB_USER_COVERAGE_HOOK";
        internal const string EarlyDepthAttrToken = "VIVID_SLAB_EARLY_DEPTH_ATTR";
        internal const string MotionZWriteToken = "VIVID_SLAB_MOTION_ZWRITE";
        internal const string MotionZTestToken = "VIVID_SLAB_MOTION_ZTEST";
        internal const string ReflectedAccessorsToken = "VIVID_SLAB_REFLECTED_ACCESSORS";
        internal const string VisibilityReflectedAccessorsToken = "VIVID_SLAB_VISIBILITY_REFLECTED_ACCESSORS";
        internal const string UseBaseSubShaderToken = "VIVID_SLAB_USE_BASE_SUBSHADER";
        internal const string GraphPropertiesDirective = "// @vivid-graph-properties";
        internal const string UseBaseSubShaderDirective = "// @vivid-use-base-subshader";

        private static readonly Regex s_CBufferFieldRegex = new(
            @"^\s*(float|float2|float3|float4|half|half2|half3|half4)\s+([A-Za-z_][A-Za-z0-9_]*)\s*;",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_Texture2DDeclRegex = new(
            @"\bTEXTURE2D\s*\(\s*([A-Za-z_][A-Za-z0-9_]*)\s*\)",
            RegexOptions.Compiled);

        private static readonly Regex s_PropertyLineRegex = new(
            @"([A-Za-z_][A-Za-z0-9_]*)\s*\(\s*""[^""]*""\s*,\s*(Color|Vector|Float|Int|Integer|2D|Range\s*\([^)]*\))\s*\)\s*=\s*(.+)$",
            RegexOptions.Compiled);

        private static readonly Regex s_BlockCommentRegex = new(
            @"/\*[\s\S]*?\*/",
            RegexOptions.Compiled);

        private static readonly Regex s_LineCommentRegex = new(
            @"//[^\n]*",
            RegexOptions.Compiled);

        private static readonly Regex s_VectorLiteralRegex = new(
            @"\(\s*([^,]+)\s*,\s*([^,]+)\s*,\s*([^,\)]+)(?:\s*,\s*([^\)]+))?\s*\)",
            RegexOptions.Compiled);

        private readonly struct ParsedPropertyMeta
        {
            public readonly bool IsColor;
            public readonly bool IsHdr;
            public readonly bool IsGamma;
            public readonly bool IsNormal;
            public readonly bool HasNumericDefault;
            public readonly Vector4 DefaultValue;
            public readonly VividSlabDefaultTextureKind DefaultTexture;

            public ParsedPropertyMeta(
                bool isColor,
                bool isHdr,
                bool isGamma,
                bool isNormal,
                bool hasNumericDefault,
                Vector4 defaultValue,
                VividSlabDefaultTextureKind defaultTexture)
            {
                IsColor = isColor;
                IsHdr = isHdr;
                IsGamma = isGamma;
                IsNormal = isNormal;
                HasNumericDefault = hasNumericDefault;
                DefaultValue = defaultValue;
                DefaultTexture = defaultTexture;
            }
        }

        private static readonly Regex s_BaseDirectiveRegex = new(
            @"^\s*//\s*@vivid-base\s+""([^""]+)""\s*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_GraphDirectiveRegex = new(
            @"^\s*//\s*@vivid-graph\s+""([^""]+)""\s*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_ComputeSurfaceDirectiveRegex = new(
            @"^\s*//\s*@vivid-compute-surface\s+""([^""]+)""\s*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_WpoPaddingDirectiveRegex = new(
            @"^\s*//\s*@vivid-wpo-padding\s+([^\r\n]+)$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_ShellLayersDirectiveRegex = new(
            @"^\s*//\s*@vivid-shell-layers\s+(\d+)\s*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_ShadowShellLayersDirectiveRegex = new(
            @"^\s*//\s*@vivid-shadow-shell-layers\s+(\d+)\s*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_ShaderNameRegex = new(
            @"Shader\s+""([^""]+)""",
            RegexOptions.Compiled);

        private static readonly Regex s_SubShaderBlockRegex = new(
            @"SubShader\s*\{[\s\S]*\}",
            RegexOptions.Compiled);

        private static readonly Regex s_SurfaceHookRegex = new(
            @"^[ \t]*//[ \t]*@vivid-surface-begin[ \t]*\n([\s\S]*?)^[ \t]*//[ \t]*@vivid-surface-end[ \t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_VertexHookRegex = new(
            @"^[ \t]*//[ \t]*@vivid-vertex-begin[ \t]*\n([\s\S]*?)^[ \t]*//[ \t]*@vivid-vertex-end[ \t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_DisplacementHookRegex = new(
            @"^[ \t]*//[ \t]*@vivid-displacement-begin[ \t]*\n([\s\S]*?)^[ \t]*//[ \t]*@vivid-displacement-end[ \t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_CoverageHookRegex = new(
            @"^[ \t]*//[ \t]*@vivid-coverage-begin[ \t]*\n([\s\S]*?)^[ \t]*//[ \t]*@vivid-coverage-end[ \t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_UserCBufferRegex = new(
            @"^[ \t]*//[ \t]*@vivid-cbuffer-begin[ \t]*\n([\s\S]*?)^[ \t]*//[ \t]*@vivid-cbuffer-end[ \t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_UserInstancingRegex = new(
            @"^[ \t]*//[ \t]*@vivid-instancing-begin[ \t]*\n([\s\S]*?)^[ \t]*//[ \t]*@vivid-instancing-end[ \t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_UserTexturesRegex = new(
            @"^[ \t]*//[ \t]*@vivid-textures-begin[ \t]*\n([\s\S]*?)^[ \t]*//[ \t]*@vivid-textures-end[ \t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_GraphPropertiesDirectiveRegex = new(
            @"^[ \t]*//[ \t]*@vivid-graph-properties[ \t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static readonly Regex s_UseBaseSubShaderDirectiveRegex = new(
            @"^[ \t]*//[ \t]*@vivid-use-base-subshader[ \t]*$",
            RegexOptions.Multiline | RegexOptions.Compiled);

        internal static VividSlabShaderDirectives ParseDirectives(string sourceText)
        {
            var directives = new VividSlabShaderDirectives();
            if (string.IsNullOrEmpty(sourceText))
                return directives;

            Match baseMatch = s_BaseDirectiveRegex.Match(sourceText);
            if (baseMatch.Success)
                directives.BaseTemplatePath = baseMatch.Groups[1].Value.Trim();

            Match graphMatch = s_GraphDirectiveRegex.Match(sourceText);
            if (graphMatch.Success)
                directives.LinkedGraphPath = graphMatch.Groups[1].Value.Trim();

            Match computeSurfaceMatch = s_ComputeSurfaceDirectiveRegex.Match(sourceText);
            if (computeSurfaceMatch.Success)
                directives.ComputeSurfaceMode = computeSurfaceMatch.Groups[1].Value.Trim();

            Match shaderNameMatch = s_ShaderNameRegex.Match(sourceText);
            if (shaderNameMatch.Success)
                directives.ShaderName = shaderNameMatch.Groups[1].Value.Trim();

            Match wpoPaddingMatch = s_WpoPaddingDirectiveRegex.Match(sourceText);
            if (wpoPaddingMatch.Success)
            {
                ParseWpoPaddingExpression(
                    wpoPaddingMatch.Groups[1].Value,
                    out float constantPad,
                    out string[] propNames);
                directives.WorldPositionOffsetPadding = constantPad;
                directives.WorldPositionOffsetPaddingProperties = propNames;
            }

            Match shellLayersMatch = s_ShellLayersDirectiveRegex.Match(sourceText);
            if (shellLayersMatch.Success
                && int.TryParse(
                    shellLayersMatch.Groups[1].Value,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int parsedShellLayers))
            {
                directives.ShellLayerCount = Mathf.Clamp(
                    parsedShellLayers,
                    1,
                    VividSlabProgramDescriptor.MaxSupportedShellLayerCount);
            }

            Match shadowShellLayersMatch = s_ShadowShellLayersDirectiveRegex.Match(sourceText);
            if (shadowShellLayersMatch.Success
                && int.TryParse(
                    shadowShellLayersMatch.Groups[1].Value,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out int parsedShadowShellLayers))
            {
                directives.ShadowShellLayerCount = Mathf.Clamp(
                    parsedShadowShellLayers,
                    1,
                    VividSlabProgramDescriptor.MaxSupportedShellLayerCount);
            }

            return directives;
        }

        private static void ParseWpoPaddingExpression(
            string expression,
            out float constantPad,
            out string[] propertyNames)
        {
            constantPad = 0.0f;
            if (string.IsNullOrWhiteSpace(expression))
            {
                propertyNames = Array.Empty<string>();
                return;
            }

            string trimmed = expression.Trim().Trim('"');
            string[] terms = trimmed.Split('+');
            var props = new List<string>(terms.Length);
            for (int i = 0; i < terms.Length; i++)
            {
                string term = terms[i].Trim();
                if (string.IsNullOrEmpty(term))
                    continue;

                if (float.TryParse(term, NumberStyles.Float, CultureInfo.InvariantCulture, out float literal))
                {
                    if (float.IsFinite(literal))
                        constantPad += Mathf.Max(0.0f, literal);
                }
                else if (IsValidHlslIdentifier(term) && !props.Contains(term))
                {
                    props.Add(term);
                }
            }

            propertyNames = props.Count > 0 ? props.ToArray() : Array.Empty<string>();
        }

        private static bool IsValidHlslIdentifier(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;
            char first = text[0];
            if (!(char.IsLetter(first) || first == '_'))
                return false;
            for (int i = 1; i < text.Length; i++)
            {
                char c = text[i];
                if (!(char.IsLetterOrDigit(c) || c == '_'))
                    return false;
            }
            return true;
        }

        internal static VividSlabShaderAssemblyResult Assemble(
            string sourceAssetPath,
            string sourceText,
            string resolvedBaseTemplatePath,
            string baseTemplateText,
            string resolvedLinkedGraphPath,
            CompiledMaterialProgram compiledGraphProgram,
            IReadOnlyList<string> externalDiagnostics = null)
        {
            var diagnostics = new List<string>();
            if (externalDiagnostics != null)
            {
                for (int i = 0; i < externalDiagnostics.Count; i++)
                {
                    if (!string.IsNullOrEmpty(externalDiagnostics[i]))
                        diagnostics.Add(externalDiagnostics[i]);
                }
            }

            VividSlabShaderDirectives directives = ParseDirectives(sourceText);
            string normalizedSourcePath = (sourceAssetPath ?? "Unnamed.slab.shader").Replace('\\', '/');
            string shaderName = !string.IsNullOrEmpty(directives.ShaderName)
                ? directives.ShaderName
                : $"VividRP/Slab/{System.IO.Path.GetFileNameWithoutExtension(normalizedSourcePath)}";

            if (string.IsNullOrWhiteSpace(sourceText))
            {
                diagnostics.Add("SLAB-E001: Source .slab.shader file is empty.");
                return CreateFailureResult(
                    shaderName,
                    resolvedBaseTemplatePath,
                    resolvedLinkedGraphPath,
                    diagnostics);
            }

            MaterialSlabHlslPayload graphPayload = null;
            if (compiledGraphProgram != null)
            {
                try
                {
                    graphPayload = MaterialSlabHlslBackend.Compile(compiledGraphProgram);
                }
                catch (Exception ex)
                {
                    diagnostics.Add(
                        $"SLAB-E009: Dual-target StageLIR lowering failed: {ex.GetType().Name}: {ex.Message}");
                }
            }

            string normalizedSource = NormalizeLineEndings(sourceText);

            // Extract optional user HLSL hook blocks (and remove them from ShaderLab outer scope
            // so the same hook code can be injected into BOTH Raster HLSLPROGRAM and GPUDriven Compute).
            string userSurfaceHook = ExtractAndStripBlock(
                ref normalizedSource,
                s_SurfaceHookRegex,
                normalizedSourcePath,
                out bool hasCustomSurfaceHook);
            string userVertexHook = ExtractAndStripBlock(
                ref normalizedSource,
                s_VertexHookRegex,
                normalizedSourcePath,
                out bool hasVertexOffset);
            string userDisplacementHook = ExtractAndStripBlock(
                ref normalizedSource,
                s_DisplacementHookRegex,
                normalizedSourcePath,
                out bool hasDisplacementBlock);
            bool hasDisplacement = hasDisplacementBlock
                && userDisplacementHook.IndexOf("VIVID_SLAB_HAS_DISPLACEMENT", StringComparison.Ordinal) >= 0;
            string userCoverageHook = ExtractAndStripBlock(
                ref normalizedSource,
                s_CoverageHookRegex,
                normalizedSourcePath,
                out bool hasCustomCoverage);
            string userCBuffer = ExtractAndStripBlock(
                ref normalizedSource,
                s_UserCBufferRegex,
                normalizedSourcePath,
                out _);
            string userInstancing = ExtractAndStripBlock(
                ref normalizedSource,
                s_UserInstancingRegex,
                normalizedSourcePath,
                out _);
            string userTextures = ExtractAndStripBlock(
                ref normalizedSource,
                s_UserTexturesRegex,
                normalizedSourcePath,
                out _);

            bool usesBaseSubShader = TryFindBaseSubShaderReplacementSpan(
                normalizedSource,
                out _,
                out _);

            string propertiesBlock = graphPayload != null
                ? graphPayload.PropertiesBlock
                : "// [VividSlab] No linked MaterialGraph properties.";
            if (usesBaseSubShader
                && normalizedSource.IndexOf("_Cull", StringComparison.Ordinal) < 0
                && propertiesBlock.IndexOf("_Cull", StringComparison.Ordinal) < 0)
            {
                propertiesBlock += "\n        [HideInInspector] _Cull(\"Cull\", Float) = 2";
            }
            string rasterCBufferBlock = graphPayload != null
                ? graphPayload.RasterCBufferBlock
                : "// [VividSlab] No linked MaterialGraph CBUFFER fields.";
            string rasterTexturesBlock = graphPayload != null
                ? graphPayload.RasterTexturesBlock
                : "// [VividSlab] No linked MaterialGraph texture declarations.";
            string computeSurfaceMode = directives.ComputeSurfaceMode;
            if (string.IsNullOrEmpty(computeSurfaceMode) && !string.IsNullOrEmpty(baseTemplateText))
            {
                Match templateComputeSurface = s_ComputeSurfaceDirectiveRegex.Match(baseTemplateText);
                if (templateComputeSurface.Success)
                    computeSurfaceMode = templateComputeSurface.Groups[1].Value.Trim();
            }
            bool useStandardLitComputeSurface = graphPayload == null
                && string.Equals(computeSurfaceMode, "StandardLit", StringComparison.OrdinalIgnoreCase);

            string rasterEvaluateBlock = graphPayload != null
                ? graphPayload.RasterEvaluateFunction
                : BuildDefaultRasterEvaluateFunction();
            string computeEvaluateBlock = graphPayload != null
                ? graphPayload.ComputeEvaluateFunction
                : useStandardLitComputeSurface
                    ? BuildStandardLitComputeEvaluateFunction()
                    : BuildDefaultComputeEvaluateFunction();
            bool usePreDepthEarlyZInMotion = hasCustomCoverage
                && userCoverageHook.IndexOf("VIVID_SLAB_GBUFFER_PREDEPTH_EARLY_Z", StringComparison.Ordinal) >= 0;
            // VividGBuffer and VividGBufferGPUDrivenDecal always run with ZWrite Off + ZTest Equal
            // against VividPreDepth (which already clipped discarded custom-coverage fragments) and
            // write to the _OutSubstrateClosureBuffer UAV. [earlydepthstencil] must remain enabled so
            // occluded background geometry cannot execute Late-Z UAV writes over foreground pixels.
            const string earlyDepthAttr = "[earlydepthstencil]";
            string motionZWrite = usePreDepthEarlyZInMotion ? "Off" : "On";
            string motionZTest = usePreDepthEarlyZInMotion ? "Equal" : "LEqual";

            string rasterText = normalizedSource;

            if (TryFindBaseSubShaderReplacementSpan(rasterText, out int baseSubShaderStart, out int baseSubShaderLength))
            {
                if (string.IsNullOrEmpty(baseTemplateText))
                {
                    diagnostics.Add(
                        $"SLAB-E002: '{UseBaseSubShaderDirective}' / '{UseBaseSubShaderToken}' was used, but no readable @vivid-base template was provided.");
                }
                else
                {
                    string baseSubShader = ExtractSubShaderBlock(baseTemplateText);
                    if (string.IsNullOrEmpty(baseSubShader))
                    {
                        diagnostics.Add(
                            $"SLAB-E003: Base template '{resolvedBaseTemplatePath}' does not contain a SubShader block.");
                    }
                    else
                    {
                        // ShaderLab blocks do not accept HLSL #line directives.
                        // When @vivid-use-base-subshader sits inside an IDE-friendly wrapper SubShader
                        // (e.g. SubShader { // @vivid-use-base-subshader HLSLINCLUDE ... ENDHLSL }),
                        // replace the entire wrapper SubShader with the base template SubShader.
                        rasterText = rasterText
                            .Remove(baseSubShaderStart, baseSubShaderLength)
                            .Insert(baseSubShaderStart, baseSubShader);
                    }
                }
            }

            // Reflect handwritten @vivid-cbuffer and @vivid-textures into GPUDriven parameter/resource slots
            // (merging seamlessly after any linked MaterialGraph slots without duplicating symbols).
            Dictionary<string, ParsedPropertyMeta> parsedProperties = ParseShaderLabProperties(normalizedSource);
            BuildMergedParameterAndResourceSlots(
                graphPayload,
                userCBuffer,
                userTextures,
                parsedProperties,
                out VividSlabParameterSlot[] mergedParameterSlots,
                out int mergedParameterStrideInWords,
                out VividSlabResourceSlot[] mergedResourceSlots);

            bool hasReceiveDecalsParam = HasParameterSlot(mergedParameterSlots, "_ReceiveDecals");
            string rasterReflectedAccessors = BuildRasterReflectedAccessors(hasReceiveDecalsParam);
            string visibilityReflectedAccessors = BuildGpuDrivenReflectedAccessors(
                mergedParameterSlots,
                mergedResourceSlots,
                isCompute: false,
                hasReceiveDecalsParam: hasReceiveDecalsParam);
            string computeReflectedAccessors = BuildGpuDrivenReflectedAccessors(
                mergedParameterSlots,
                mergedResourceSlots,
                isCompute: true,
                hasReceiveDecalsParam: hasReceiveDecalsParam);

            // ShaderLab Properties block does not accept HLSL #line directives.
            if (s_GraphPropertiesDirectiveRegex.IsMatch(rasterText))
            {
                rasterText = s_GraphPropertiesDirectiveRegex.Replace(rasterText, _ => propertiesBlock);
            }
            rasterText = rasterText.Replace(GraphPropertiesToken, propertiesBlock);
            if (usesBaseSubShader)
            {
                rasterText = EnsureHiddenSystemProperties(rasterText);
            }
            rasterText = ReplaceTokenWithLineAnchor(rasterText, GraphCBufferToken, rasterCBufferBlock, normalizedSourcePath);
            rasterText = ReplaceTokenWithLineAnchor(rasterText, UserCBufferToken, userCBuffer, normalizedSourcePath);
            rasterText = ReplaceTokenWithLineAnchor(rasterText, UserInstancingToken, userInstancing, normalizedSourcePath);
            rasterText = ReplaceTokenWithLineAnchor(rasterText, GraphTexturesToken, rasterTexturesBlock, normalizedSourcePath);
            rasterText = ReplaceTokenWithLineAnchor(rasterText, UserTexturesToken, userTextures, normalizedSourcePath);
            rasterText = rasterText.Replace(ReflectedAccessorsToken, rasterReflectedAccessors);
            rasterText = rasterText.Replace(VisibilityReflectedAccessorsToken, visibilityReflectedAccessors);
            string rasterVertexAndDisplacementHook = hasDisplacementBlock
                ? (userDisplacementHook + "\n" + userVertexHook)
                : userVertexHook;
            rasterText = ReplaceTokenWithLineAnchor(rasterText, GraphEvaluateToken, rasterEvaluateBlock, normalizedSourcePath);
            rasterText = ReplaceTokenWithLineAnchor(rasterText, UserSurfaceHookToken, userSurfaceHook, normalizedSourcePath);
            rasterText = ReplaceTokenWithLineAnchor(rasterText, UserVertexHookToken, rasterVertexAndDisplacementHook, normalizedSourcePath);
            rasterText = ReplaceTokenWithLineAnchor(rasterText, UserCoverageHookToken, userCoverageHook, normalizedSourcePath);
            rasterText = rasterText.Replace(EarlyDepthAttrToken, earlyDepthAttr);
            rasterText = rasterText.Replace(MotionZWriteToken, motionZWrite);
            rasterText = rasterText.Replace(MotionZTestToken, motionZTest);

            bool isMultiClosure = graphPayload != null && graphPayload.IsMultiClosure;
            int closureCount = graphPayload != null ? graphPayload.ClosureCount : 1;

            int shellLayerCount = Mathf.Clamp(
                directives.ShellLayerCount,
                1,
                VividSlabProgramDescriptor.MaxSupportedShellLayerCount);
            int shadowShellLayerCount = directives.ShadowShellLayerCount > 0
                ? Mathf.Clamp(directives.ShadowShellLayerCount, 1, shellLayerCount)
                : shellLayerCount;

            bool hasErrors = HasErrorDiagnostics(diagnostics);
            string computeSource = BuildStandaloneGPUDrivenComputeSource(
                normalizedSourcePath,
                shaderName,
                resolvedLinkedGraphPath,
                compiledGraphProgram,
                computeReflectedAccessors,
                computeEvaluateBlock,
                userSurfaceHook,
                userDisplacementHook,
                userVertexHook,
                VividSlabProgramDescriptor.DefaultResolveKernelName,
                shellLayerCount,
                hasDisplacement);

            string computeTessRasterSource = hasDisplacement
                ? BuildStandaloneGPUDrivenTessRasterComputeSource(
                    normalizedSourcePath,
                    shaderName,
                    visibilityReflectedAccessors,
                    userDisplacementHook,
                    userVertexHook)
                : string.Empty;

            uint contentHash = ComputeFnv1a32(rasterText, computeSource, computeTessRasterSource);

            int estimatedBytes = graphPayload != null
                ? graphPayload.EstimatedSubstrateBytesPerPixel
                : useStandardLitComputeSurface
                    ? VividSubstrateContract.ComputeSingleClosureTotalSlices(
                        VividSubstrateFeatureMask.OpenPBROpaque | VividSubstrateFeatureMask.Coat)
                      * VividSubstrateContract.BytesPerSlice
                    : VividSubstrateContract.OpenPBROpaqueSingleTotalSlices * VividSubstrateContract.BytesPerSlice;
            if (!isMultiClosure && hasCustomSurfaceHook)
            {
                VividSubstrateFeatureMask hookFeatures = VividSubstrateFeatureMask.OpenPBROpaque;
                if (userSurfaceHook.IndexOf("coatWeight", StringComparison.Ordinal) >= 0)
                {
                    hookFeatures |= VividSubstrateFeatureMask.Coat;
                    if (userSurfaceHook.IndexOf("hasIndependentCoatNormal", StringComparison.Ordinal) >= 0)
                        hookFeatures |= VividSubstrateFeatureMask.DualNormal;
                }
                if (userSurfaceHook.IndexOf("fuzzWeight", StringComparison.Ordinal) >= 0
                    || userSurfaceHook.IndexOf("VividFurParamsToOpenPBRV2Inputs", StringComparison.Ordinal) >= 0
                    || userSurfaceHook.IndexOf("VividStockingParamsToOpenPBRV2Inputs", StringComparison.Ordinal) >= 0)
                {
                    hookFeatures |= VividSubstrateFeatureMask.Fuzz;
                }
                if (userSurfaceHook.IndexOf("specularAnisotropy", StringComparison.Ordinal) >= 0
                    || userSurfaceHook.IndexOf("VividFabricParamsToOpenPBRV2Inputs", StringComparison.Ordinal) >= 0
                    || userSurfaceHook.IndexOf("VividStockingParamsToOpenPBRV2Inputs", StringComparison.Ordinal) >= 0
                    || userSurfaceHook.IndexOf("VividFurParamsToOpenPBRV2Inputs", StringComparison.Ordinal) >= 0)
                {
                    hookFeatures |= VividSubstrateFeatureMask.Anisotropy;
                }
                if (userSurfaceHook.IndexOf("subsurfaceWeight", StringComparison.Ordinal) >= 0
                    || userSurfaceHook.IndexOf("VividStockingParamsToOpenPBRV2Inputs", StringComparison.Ordinal) >= 0)
                {
                    hookFeatures |= VividSubstrateFeatureMask.Subsurface;
                }

                estimatedBytes = Math.Max(
                    estimatedBytes,
                    VividSubstrateContract.ComputeSingleClosureTotalSlices(hookFeatures)
                    * VividSubstrateContract.BytesPerSlice);
            }

            return new VividSlabShaderAssemblyResult
            {
                Succeeded = !hasErrors,
                ShaderName = shaderName,
                BaseTemplatePath = resolvedBaseTemplatePath ?? string.Empty,
                LinkedGraphPath = resolvedLinkedGraphPath ?? string.Empty,
                RasterShaderSource = rasterText,
                ComputeResolveSource = computeSource,
                ComputeTessRasterSource = computeTessRasterSource,
                ResolveKernelName = VividSlabProgramDescriptor.DefaultResolveKernelName,
                EstimatedSubstrateBytesPerPixel = estimatedBytes,
                ParameterStrideInWords = mergedParameterStrideInWords,
                ParameterSlots = mergedParameterSlots,
                ResourceSlots = mergedResourceSlots,
                HasLinkedGraphSurface = graphPayload != null,
                HasCustomSurfaceHook = hasCustomSurfaceHook,
                IsMultiClosure = isMultiClosure,
                ClosureCount = closureCount,
                HasCustomCoverage = hasCustomCoverage,
                HasVertexOffset = hasVertexOffset,
                HasDisplacement = hasDisplacement,
                WorldPositionOffsetPadding = directives.WorldPositionOffsetPadding,
                WorldPositionOffsetPaddingProperties = directives.WorldPositionOffsetPaddingProperties,
                ShellLayerCount = shellLayerCount,
                ShadowShellLayerCount = shadowShellLayerCount,
                SourceContentHash = contentHash,
                Diagnostics = diagnostics.ToArray(),
            };
        }

        internal static string BuildErrorShaderSource(string shaderName)
        {
            string safeName = string.IsNullOrEmpty(shaderName)
                ? "Hidden/VividRP/SlabShaderError"
                : shaderName;
            return
                $"Shader \"{safeName}\"\n"
                + "{\n"
                + "    SubShader\n"
                + "    {\n"
                + "        Pass\n"
                + "        {\n"
                + "            CGPROGRAM\n"
                + "            #pragma vertex vert\n"
                + "            #pragma fragment frag\n"
                + "            float4 vert(float4 pos : POSITION) : SV_POSITION { return UnityObjectToClipPos(pos); }\n"
                + "            fixed4 frag() : SV_Target { return fixed4(1, 0, 1, 1); }\n"
                + "            ENDCG\n"
                + "        }\n"
                + "    }\n"
                + "}\n";
        }

        private static string ExtractAndStripBlock(
            ref string text,
            Regex blockRegex,
            string sourcePath,
            out bool found)
        {
            Match match = blockRegex.Match(text);
            if (!match.Success)
            {
                found = false;
                return "// [VividSlab] No custom block.";
            }

            found = true;
            int bodyStartLine = CountLines(text, 0, match.Groups[1].Index) + 1;
            string body = match.Groups[1].Value.TrimEnd();
            text = text.Remove(match.Index, match.Length);
            return $"#line {bodyStartLine.ToString(CultureInfo.InvariantCulture)} \"{sourcePath}\"\n{body}";
        }

        private static string BuildDefaultRasterEvaluateFunction()
        {
            return
                "void VividSlabEvaluateGraphSurface(\n"
                + "    const VividSlabEvalContext ctx,\n"
                + "    out VividOpenPBRV2Inputs v2Inputs,\n"
                + "    out float ambientOcclusion)\n"
                + "{\n"
                + "    VividStandardLitSurfaceParams p = VividCreateDefaultStandardLitSurfaceParams();\n"
                + "    p.normalWS = ctx.geometryNormalWS;\n"
                + "    p.coatNormalWS = ctx.geometryNormalWS;\n"
                + "    p.tangentWS = dot(ctx.geometryTangentWS.xyz, ctx.geometryTangentWS.xyz) > 1e-8f ? normalize(ctx.geometryTangentWS.xyz) : float3(1.0f, 0.0f, 0.0f);\n"
                + "    p.tangentHandedness = ctx.geometryTangentWS.w < 0.0f ? -1.0f : 1.0f;\n"
                + "    v2Inputs = VividStandardLitToOpenPBRV2Inputs(p);\n"
                + "    ambientOcclusion = 1.0f;\n"
                + "}";
        }

        private static string BuildDefaultComputeEvaluateFunction()
        {
            return
                "void VividSlabEvaluateGraphSurface(\n"
                + "    const VividSlabEvalContext ctx,\n"
                + "    out VividOpenPBRV2Inputs v2Inputs,\n"
                + "    out float ambientOcclusion)\n"
                + "{\n"
                + "    VividStandardLitSurfaceParams p = VividCreateDefaultStandardLitSurfaceParams();\n"
                + "    p.normalWS = ctx.geometryNormalWS;\n"
                + "    p.coatNormalWS = ctx.geometryNormalWS;\n"
                + "    p.tangentWS = dot(ctx.geometryTangentWS.xyz, ctx.geometryTangentWS.xyz) > 1e-8f ? normalize(ctx.geometryTangentWS.xyz) : float3(1.0f, 0.0f, 0.0f);\n"
                + "    p.tangentHandedness = ctx.geometryTangentWS.w < 0.0f ? -1.0f : 1.0f;\n"
                + "    v2Inputs = VividStandardLitToOpenPBRV2Inputs(p);\n"
                + "    ambientOcclusion = 1.0f;\n"
                + "}";
        }

        private static string BuildStandardLitComputeEvaluateFunction()
        {
            return
                "void VividSlabEvaluateGraphSurface(\n"
                + "    const VividSlabEvalContext ctx,\n"
                + "    out VividOpenPBRV2Inputs v2Inputs,\n"
                + "    out float ambientOcclusion)\n"
                + "{\n"
                + "    VividSlabEvaluateStandardLitFromMaterialData(ctx, v2Inputs, ambientOcclusion);\n"
                + "}";
        }

        private static VividSlabShaderAssemblyResult CreateFailureResult(
            string shaderName,
            string baseTemplatePath,
            string linkedGraphPath,
            List<string> diagnostics)
        {
            return new VividSlabShaderAssemblyResult
            {
                Succeeded = false,
                ShaderName = shaderName,
                BaseTemplatePath = baseTemplatePath ?? string.Empty,
                LinkedGraphPath = linkedGraphPath ?? string.Empty,
                RasterShaderSource = BuildErrorShaderSource(shaderName),
                ComputeResolveSource = string.Empty,
                ResolveKernelName = VividSlabProgramDescriptor.DefaultResolveKernelName,
                EstimatedSubstrateBytesPerPixel =
                    VividSubstrateContract.OpenPBROpaqueSingleTotalSlices * VividSubstrateContract.BytesPerSlice,
                SourceContentHash = 0u,
                Diagnostics = diagnostics.ToArray(),
            };
        }

        private static Dictionary<string, ParsedPropertyMeta> ParseShaderLabProperties(string source)
        {
            var result = new Dictionary<string, ParsedPropertyMeta>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(source))
                return result;

            int propsKeyword = source.IndexOf("Properties", StringComparison.Ordinal);
            if (propsKeyword < 0)
                return result;

            int openBrace = source.IndexOf('{', propsKeyword);
            if (openBrace < 0)
                return result;

            int depth = 0;
            int closeBrace = -1;
            for (int i = openBrace; i < source.Length; i++)
            {
                char ch = source[i];
                if (ch == '{') depth++;
                else if (ch == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        closeBrace = i;
                        break;
                    }
                }
            }

            if (closeBrace <= openBrace)
                return result;

            string body = source.Substring(openBrace + 1, closeBrace - openBrace - 1);
            body = s_BlockCommentRegex.Replace(body, string.Empty);
            string[] lines = body.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = s_LineCommentRegex.Replace(lines[i], string.Empty).Trim();
                if (string.IsNullOrEmpty(line))
                    continue;

                Match m = s_PropertyLineRegex.Match(line);
                if (!m.Success)
                    continue;

                string prefix = line.Substring(0, m.Index);
                string propName = m.Groups[1].Value;
                string shaderType = m.Groups[2].Value.Trim();
                string defaultExpr = m.Groups[3].Value.Trim();

                bool isHdr = prefix.IndexOf("[HDR]", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isGamma = prefix.IndexOf("[Gamma]", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isNormal = prefix.IndexOf("[Normal]", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isColor = string.Equals(shaderType, "Color", StringComparison.OrdinalIgnoreCase);

                bool hasNumericDefault = false;
                Vector4 defaultVal = Vector4.zero;
                VividSlabDefaultTextureKind defaultTex = VividSlabDefaultTextureKind.White;

                if (string.Equals(shaderType, "2D", StringComparison.OrdinalIgnoreCase))
                {
                    if (defaultExpr.IndexOf("\"black\"", StringComparison.OrdinalIgnoreCase) >= 0)
                        defaultTex = VividSlabDefaultTextureKind.Black;
                    else if (defaultExpr.IndexOf("\"bump\"", StringComparison.OrdinalIgnoreCase) >= 0)
                        defaultTex = VividSlabDefaultTextureKind.Bump;
                    else if (defaultExpr.IndexOf("\"gray\"", StringComparison.OrdinalIgnoreCase) >= 0
                        || defaultExpr.IndexOf("\"grey\"", StringComparison.OrdinalIgnoreCase) >= 0)
                        defaultTex = VividSlabDefaultTextureKind.Gray;
                    else
                        defaultTex = VividSlabDefaultTextureKind.White;
                }
                else if (isColor || string.Equals(shaderType, "Vector", StringComparison.OrdinalIgnoreCase))
                {
                    Match vm = s_VectorLiteralRegex.Match(defaultExpr);
                    if (vm.Success
                        && TryParseInvariantFloat(vm.Groups[1].Value, out float x)
                        && TryParseInvariantFloat(vm.Groups[2].Value, out float y)
                        && TryParseInvariantFloat(vm.Groups[3].Value, out float z))
                    {
                        float w = 1.0f;
                        if (vm.Groups[4].Success)
                            TryParseInvariantFloat(vm.Groups[4].Value, out w);
                        defaultVal = new Vector4(x, y, z, w);
                        hasNumericDefault = true;
                    }
                }
                else
                {
                    if (TryParseInvariantFloat(defaultExpr, out float scalar))
                    {
                        defaultVal = new Vector4(scalar, 0.0f, 0.0f, 0.0f);
                        hasNumericDefault = true;
                    }
                }

                result[propName] = new ParsedPropertyMeta(
                    isColor,
                    isHdr,
                    isGamma,
                    isNormal,
                    hasNumericDefault,
                    defaultVal,
                    defaultTex);
            }

            return result;
        }

        private static bool TryParseInvariantFloat(string raw, out float value)
        {
            string trimmed = (raw ?? string.Empty).Trim().TrimEnd('f', 'F');
            return float.TryParse(
                trimmed,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value);
        }

        private static string StripHlslCommentsAndLineDirectives(string hlsl)
        {
            if (string.IsNullOrEmpty(hlsl))
                return string.Empty;

            string noBlock = s_BlockCommentRegex.Replace(hlsl, string.Empty);
            string[] lines = noBlock.Split('\n');
            var sb = new StringBuilder(noBlock.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("#line", StringComparison.Ordinal))
                    continue;
                sb.AppendLine(s_LineCommentRegex.Replace(lines[i], string.Empty));
            }
            return sb.ToString();
        }

        private static void BuildMergedParameterAndResourceSlots(
            MaterialSlabHlslPayload graphPayload,
            string userCBuffer,
            string userTextures,
            Dictionary<string, ParsedPropertyMeta> parsedProperties,
            out VividSlabParameterSlot[] mergedParameterSlots,
            out int mergedParameterStrideInWords,
            out VividSlabResourceSlot[] mergedResourceSlots)
        {
            var paramList = new List<VividSlabParameterSlot>();
            var existingParamProps = new HashSet<string>(StringComparer.Ordinal);
            int nextWordOffset = 0;

            if (graphPayload != null && graphPayload.ParameterSlots != null)
            {
                for (int i = 0; i < graphPayload.ParameterSlots.Length; i++)
                {
                    VividSlabParameterSlot slot = graphPayload.ParameterSlots[i];
                    if (parsedProperties.TryGetValue(slot.PropertyName, out ParsedPropertyMeta meta))
                    {
                        slot.IsColor = meta.IsColor && !meta.IsHdr && !meta.IsGamma;
                        if (meta.HasNumericDefault)
                            slot.DefaultValue = meta.DefaultValue;
                    }
                    paramList.Add(slot);
                    if (!string.IsNullOrEmpty(slot.PropertyName))
                        existingParamProps.Add(slot.PropertyName);
                    nextWordOffset = Math.Max(nextWordOffset, slot.WordOffset + slot.WordCount);
                }
                nextWordOffset = Math.Max(nextWordOffset, graphPayload.ParameterStrideInWords);
            }

            string cleanCBuffer = StripHlslCommentsAndLineDirectives(userCBuffer);
            MatchCollection fieldMatches = s_CBufferFieldRegex.Matches(cleanCBuffer);
            for (int i = 0; i < fieldMatches.Count; i++)
            {
                string hlslType = fieldMatches[i].Groups[1].Value;
                string propName = fieldMatches[i].Groups[2].Value;
                if (existingParamProps.Contains(propName))
                    continue;

                VividSlabParameterKind kind;
                int wordCount;
                switch (hlslType)
                {
                    case "float":
                    case "half":
                        kind = VividSlabParameterKind.Float;
                        wordCount = 1;
                        break;
                    case "float2":
                    case "half2":
                        kind = VividSlabParameterKind.Float2;
                        wordCount = 2;
                        break;
                    case "float3":
                    case "half3":
                        kind = VividSlabParameterKind.Float3;
                        wordCount = 3;
                        break;
                    default:
                        kind = VividSlabParameterKind.Float4;
                        wordCount = 4;
                        break;
                }

                bool isColor = false;
                Vector4 defaultValue = kind == VividSlabParameterKind.Float
                    ? Vector4.zero
                    : new Vector4(1.0f, 1.0f, 0.0f, 0.0f);
                if (parsedProperties.TryGetValue(propName, out ParsedPropertyMeta meta))
                {
                    isColor = meta.IsColor && !meta.IsHdr && !meta.IsGamma;
                    if (meta.HasNumericDefault)
                        defaultValue = meta.DefaultValue;
                }

                string symbol = propName.StartsWith("_", StringComparison.Ordinal)
                    ? propName.Substring(1)
                    : propName;

                paramList.Add(new VividSlabParameterSlot
                {
                    Symbol = symbol,
                    PropertyName = propName,
                    Kind = kind,
                    WordOffset = nextWordOffset,
                    WordCount = wordCount,
                    DefaultValue = defaultValue,
                    IsColor = isColor,
                });
                existingParamProps.Add(propName);
                nextWordOffset += wordCount;
            }

            mergedParameterSlots = paramList.ToArray();
            mergedParameterStrideInWords = ((nextWordOffset + 3) / 4) * 4;

            var resourceList = new List<VividSlabResourceSlot>();
            var existingResourceProps = new HashSet<string>(StringComparer.Ordinal);
            int nextSlotIndex = 0;

            if (graphPayload != null && graphPayload.ResourceSlots != null)
            {
                for (int i = 0; i < graphPayload.ResourceSlots.Length; i++)
                {
                    VividSlabResourceSlot r = graphPayload.ResourceSlots[i];
                    resourceList.Add(r);
                    if (!string.IsNullOrEmpty(r.PropertyName))
                        existingResourceProps.Add(r.PropertyName);
                    nextSlotIndex = Math.Max(nextSlotIndex, r.SlotIndex + 1);
                }
            }

            string cleanTextures = StripHlslCommentsAndLineDirectives(userTextures);
            MatchCollection texMatches = s_Texture2DDeclRegex.Matches(cleanTextures);
            for (int i = 0; i < texMatches.Count; i++)
            {
                string propName = texMatches[i].Groups[1].Value;
                if (existingResourceProps.Contains(propName))
                    continue;

                VividSlabDefaultTextureKind defaultTex = VividSlabDefaultTextureKind.White;
                bool isNormalAttr = false;
                if (parsedProperties.TryGetValue(propName, out ParsedPropertyMeta meta))
                {
                    defaultTex = meta.DefaultTexture;
                    isNormalAttr = meta.IsNormal;
                }

                VividSlabTextureSampleKind sampleKind;
                if (isNormalAttr)
                {
                    sampleKind = VividSlabTextureSampleKind.Normal;
                }
                else if (propName.IndexOf("Mask", StringComparison.OrdinalIgnoreCase) >= 0
                    || propName.IndexOf("Height", StringComparison.OrdinalIgnoreCase) >= 0
                    || propName.IndexOf("Disp", StringComparison.OrdinalIgnoreCase) >= 0
                    || propName.IndexOf("Flow", StringComparison.OrdinalIgnoreCase) >= 0
                    || propName.IndexOf("Pattern", StringComparison.OrdinalIgnoreCase) >= 0
                    || propName.IndexOf("Thread", StringComparison.OrdinalIgnoreCase) >= 0
                    || propName.IndexOf("Fuzz", StringComparison.OrdinalIgnoreCase) >= 0
                    || propName.IndexOf("Rough", StringComparison.OrdinalIgnoreCase) >= 0
                    || propName.IndexOf("Metal", StringComparison.OrdinalIgnoreCase) >= 0
                    || propName.IndexOf("Occlusion", StringComparison.OrdinalIgnoreCase) >= 0
                    || propName.IndexOf("AO", StringComparison.Ordinal) >= 0)
                {
                    sampleKind = VividSlabTextureSampleKind.Mask;
                }
                else if (defaultTex == VividSlabDefaultTextureKind.Bump)
                {
                    sampleKind = VividSlabTextureSampleKind.Normal;
                }
                else
                {
                    sampleKind = VividSlabTextureSampleKind.Color;
                }

                string symbol = propName.StartsWith("_", StringComparison.Ordinal)
                    ? propName.Substring(1)
                    : propName;

                resourceList.Add(new VividSlabResourceSlot
                {
                    Symbol = symbol,
                    PropertyName = propName,
                    SampleKind = sampleKind,
                    SlotIndex = nextSlotIndex,
                    DefaultTexture = defaultTex,
                });
                existingResourceProps.Add(propName);
                nextSlotIndex++;
            }

            mergedResourceSlots = resourceList.ToArray();
        }

        private static bool HasParameterSlot(VividSlabParameterSlot[] paramSlots, string propertyName)
        {
            if (paramSlots == null || string.IsNullOrEmpty(propertyName))
                return false;

            for (int i = 0; i < paramSlots.Length; i++)
            {
                if (string.Equals(paramSlots[i].PropertyName, propertyName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static string BuildRasterReflectedAccessors(bool hasReceiveDecalsParam)
        {
            string receiveDecalsMacro = hasReceiveDecalsParam
                ? "#define VIVID_SLAB_EVALUATE_RECEIVE_DECALS(ctx) (_ReceiveDecals > 0.5f)\n"
                : "#define VIVID_SLAB_EVALUATE_RECEIVE_DECALS(ctx) (true)\n";
            return
                "// [VividSlab] Unified parameter & texture accessors (Raster CBuffer/Texture2D path)\n"
                + "#ifndef VIVID_SLAB_PARAM\n"
                + "#define VIVID_SLAB_PARAM(ctx, propName) (propName)\n"
                + "#endif\n"
                + "#ifndef VIVID_SLAB_SAMPLE_TEX2D\n"
                + "#define VIVID_SLAB_SAMPLE_TEX2D(ctx, texName, uv) SAMPLE_TEXTURE2D(texName, sampler##texName, (uv))\n"
                + "#endif\n"
                + "#ifndef VIVID_SLAB_SAMPLE_TEX2D_GRAD\n"
                + "#define VIVID_SLAB_SAMPLE_TEX2D_GRAD(ctx, texName, uv, ddxUv, ddyUv) SAMPLE_TEXTURE2D_GRAD(texName, sampler##texName, (uv), (ddxUv), (ddyUv))\n"
                + "#endif\n"
                + "#ifndef VIVID_SLAB_SAMPLE_TEX2D_LOD\n"
                + "#define VIVID_SLAB_SAMPLE_TEX2D_LOD(ctx, texName, uv, lod) SAMPLE_TEXTURE2D_LOD(texName, sampler##texName, (uv), (lod))\n"
                + "#endif\n"
                + "#ifndef VIVID_SLAB_TEX_CACHE_DECL\n"
                + "#define VIVID_SLAB_TEX_CACHE_DECL(cacheName) uint cacheName = 0u\n"
                + "#endif\n"
                + "#ifndef VIVID_SLAB_SAMPLE_TEX2D_CACHED\n"
                + "#define VIVID_SLAB_SAMPLE_TEX2D_CACHED(ctx, cacheName, texName, uv) VIVID_SLAB_SAMPLE_TEX2D(ctx, texName, uv)\n"
                + "#endif\n"
                + "#ifndef VIVID_SLAB_SAMPLE_TEX2D_TRIPLET\n"
                + "#define VIVID_SLAB_SAMPLE_TEX2D_TRIPLET(ctx, tex0, uv0, out0, tex1, uv1, out1, tex2, uv2, out2) do { out0 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex0, uv0); out1 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex1, uv1); out2 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex2, uv2); } while (0)\n"
                + "#endif\n"
                + "#ifndef VIVID_SLAB_EVALUATE_RECEIVE_DECALS\n"
                + receiveDecalsMacro
                + "#endif";
        }

        private static string BuildGpuDrivenReflectedAccessors(
            VividSlabParameterSlot[] paramSlots,
            VividSlabResourceSlot[] resSlots,
            bool isCompute,
            bool hasReceiveDecalsParam)
        {
            var sb = new StringBuilder(1024);
            sb.AppendLine("// [VividSlab] Auto-reflected GPUDriven parameter & texture accessors");
            if (paramSlots != null)
            {
                for (int i = 0; i < paramSlots.Length; i++)
                {
                    VividSlabParameterSlot slot = paramSlots[i];
                    if (string.IsNullOrEmpty(slot.PropertyName))
                        continue;

                    string retType;
                    string loadFn;
                    switch (slot.Kind)
                    {
                        case VividSlabParameterKind.Bool:
                        case VividSlabParameterKind.Float:
                            retType = "float";
                            loadFn = "VividLoadMaterialFloat";
                            break;
                        case VividSlabParameterKind.Float2:
                            retType = "float2";
                            loadFn = "VividLoadMaterialFloat2";
                            break;
                        case VividSlabParameterKind.Float3:
                            retType = "float3";
                            loadFn = "VividLoadMaterialFloat3";
                            break;
                        default:
                            retType = "float4";
                            loadFn = "VividLoadMaterialFloat4";
                            break;
                    }

                    sb.Append(retType)
                        .Append(" VividLoadSlabParam_")
                        .Append(slot.PropertyName)
                        .Append("(const uint parameterAddress) { return ")
                        .Append(loadFn)
                        .Append("(parameterAddress, ")
                        .Append(slot.WordOffset.ToString(CultureInfo.InvariantCulture))
                        .AppendLine("u); }");
                }
            }

            if (resSlots != null)
            {
                if (isCompute)
                {
                    sb.AppendLine("#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)");
                    sb.AppendLine("struct VividSlabTexSampleCache");
                    sb.AppendLine("{");
                    sb.AppendLine("    bool valid;");
                    sb.AppendLine("    uint maxMip;");
                    sb.AppendLine("    float4 uvScaleBias;");
                    sb.AppendLine("    float2 uv;");
                    sb.AppendLine("    VividSurfaceSampleContext sampleCtx;");
                    sb.AppendLine("};");
                    sb.AppendLine("void VividSampleSlabTripletVT(");
                    sb.AppendLine("    const VividSlabEvalContext ctx,");
                    sb.AppendLine("    const uint slot0, const uint kind0, const float4 def0, const float2 uv0,");
                    sb.AppendLine("    const uint slot1, const uint kind1, const float4 def1, const float2 uv1,");
                    sb.AppendLine("    const uint slot2, const uint kind2, const float4 def2, const float2 uv2,");
                    sb.AppendLine("    out float4 out0, out float4 out1, out float4 out2)");
                    sb.AppendLine("{");
                    sb.AppendLine("    out0 = def0; out1 = def1; out2 = def2;");
                    sb.AppendLine("    VividSlabTexSampleCache cache = (VividSlabTexSampleCache)0;");
                    sb.AppendLine("    [loop]");
                    sb.AppendLine("    for (uint s = 0u; s < 3u; ++s)");
                    sb.AppendLine("    {");
                    sb.AppendLine("        uint slot = s == 0u ? slot0 : (s == 1u ? slot1 : slot2);");
                    sb.AppendLine("        uint kind = s == 0u ? kind0 : (s == 1u ? kind1 : kind2);");
                    sb.AppendLine("        float2 uv = s == 0u ? uv0 : (s == 1u ? uv1 : uv2);");
                    sb.AppendLine("        const VividMaterialResourceData res = PullMaterialResourceData(ctx.resourceAddress + slot);");
                    sb.AppendLine("        VividSurfaceBindingData binding;");
                    sb.AppendLine("        binding.BaseColorResource = res.BaseColorResource;");
                    sb.AppendLine("        binding.NormalResource = res.NormalResource;");
                    sb.AppendLine("        binding.MaskResource = res.MaskResource;");
                    sb.AppendLine("        binding.Flags = res.SurfaceBindingFlags;");
                    sb.AppendLine("        binding.UVScaleBias = res.UVScaleBias;");
                    sb.AppendLine("        bool hasTex = kind == 1u ? VividSurfaceHasNormal(binding) : (kind == 2u ? VividSurfaceHasMask(binding) : VividSurfaceHasBaseColor(binding));");
                    sb.AppendLine("        if (!hasTex) continue;");
                    sb.AppendLine("        const uint maxMip = VividGetSurfaceVirtualTextureMaxMip(binding);");
                    sb.AppendLine("        VividSurfaceSampleContext sampleCtx;");
                    sb.AppendLine("        if (cache.valid && cache.maxMip == maxMip && all(binding.UVScaleBias == cache.uvScaleBias) && all(uv == cache.uv))");
                    sb.AppendLine("        {");
                    sb.AppendLine("            sampleCtx = cache.sampleCtx;");
                    sb.AppendLine("        }");
                    sb.AppendLine("        else");
                    sb.AppendLine("        {");
                    sb.AppendLine("            sampleCtx = VividCreateSurfaceSampleContextGrad(binding, uv, ctx.uv0Ddx, ctx.uv0Ddy, ctx.positionCS);");
                    sb.AppendLine("            cache.valid = true;");
                    sb.AppendLine("            cache.maxMip = maxMip;");
                    sb.AppendLine("            cache.uvScaleBias = binding.UVScaleBias;");
                    sb.AppendLine("            cache.uv = uv;");
                    sb.AppendLine("            cache.sampleCtx = sampleCtx;");
                    sb.AppendLine("        }");
                    sb.AppendLine("        uint resource = kind == 1u ? binding.NormalResource : (kind == 2u ? binding.MaskResource : binding.BaseColorResource);");
                    sb.AppendLine("        float4 sampled = VividSampleVirtualTextureLayerRaw(resource, sampleCtx, float4(1.0f, 1.0f, 1.0f, 1.0f));");
                    sb.AppendLine("        if (kind == 0u)");
                    sb.AppendLine("            sampled.rgb = VTApplyLayerColorSpace(sampled.rgb, VividGetVirtualTextureResourceLayer(resource));");
                    sb.AppendLine("        else if (kind == 1u)");
                    sb.AppendLine("            sampled = float4(1.0f, sampled.g, 1.0f, sampled.r);");
                    sb.AppendLine("        if (s == 0u) out0 = sampled;");
                    sb.AppendLine("        else if (s == 1u) out1 = sampled;");
                    sb.AppendLine("        else out2 = sampled;");
                    sb.AppendLine("    }");
                    sb.AppendLine("}");
                    sb.AppendLine("#endif");
                }

                for (int i = 0; i < resSlots.Length; i++)
                {
                    VividSlabResourceSlot slot = resSlots[i];
                    if (string.IsNullOrEmpty(slot.PropertyName))
                        continue;

                    string hasFn;
                    string sampleFn;
                    switch (slot.SampleKind)
                    {
                        case VividSlabTextureSampleKind.Normal:
                            hasFn = "VividSurfaceHasNormal";
                            sampleFn = "VividSampleNormalGrad";
                            break;
                        case VividSlabTextureSampleKind.Mask:
                            hasFn = "VividSurfaceHasMask";
                            sampleFn = "VividSampleMaskGrad";
                            break;
                        case VividSlabTextureSampleKind.Raw:
                            hasFn = "VividSurfaceHasMask";
                            sampleFn = "VividSampleRawGrad";
                            break;
                        default:
                            hasFn = "VividSurfaceHasBaseColor";
                            sampleFn = "VividSampleBaseColorGrad";
                            break;
                    }

                    string defaultLiteral = slot.DefaultTexture switch
                    {
                        VividSlabDefaultTextureKind.Black => "float4(0.0f, 0.0f, 0.0f, 1.0f)",
                        // Matches Unity's built-in "bump" texture and VirtualTextureSurfaceSampling.VividSampleNormalGrad:
                        // UnpackNormalmapRGorAG computes x = a * r * 2 - 1, y = g * 2 - 1 -> (1.0, 0.5, 1.0, 0.5) unpacks to (0, 0, 1).
                        VividSlabDefaultTextureKind.Bump => "float4(1.0f, 0.5f, 1.0f, 0.5f)",
                        VividSlabDefaultTextureKind.Gray => "float4(0.5f, 0.5f, 0.5f, 1.0f)",
                        _ => "float4(1.0f, 1.0f, 1.0f, 1.0f)",
                    };

                    int sampleKindCode = slot.SampleKind == VividSlabTextureSampleKind.Normal
                        ? 1
                        : (slot.SampleKind == VividSlabTextureSampleKind.Mask || slot.SampleKind == VividSlabTextureSampleKind.Raw ? 2 : 0);
                    sb.Append("#define VIVID_SLAB_TEX_SLOT_").Append(slot.PropertyName).Append(' ')
                        .Append(slot.SlotIndex.ToString(CultureInfo.InvariantCulture)).AppendLine("u");
                    sb.Append("#define VIVID_SLAB_TEX_KIND_").Append(slot.PropertyName).Append(' ')
                        .Append(sampleKindCode.ToString(CultureInfo.InvariantCulture)).AppendLine("u");
                    sb.Append("#define VIVID_SLAB_TEX_DEF_").Append(slot.PropertyName).Append(' ')
                        .AppendLine(defaultLiteral);

                    sb.Append("float4 VividSampleSlabTex_")
                        .Append(slot.PropertyName)
                        .AppendLine("(const VividSlabEvalContext ctx, const float2 uv, const float2 uvDdx, const float2 uvDdy)");
                    sb.AppendLine("{");
                    sb.Append("    const VividMaterialResourceData res = PullMaterialResourceData(ctx.resourceAddress + ")
                        .Append(slot.SlotIndex.ToString(CultureInfo.InvariantCulture))
                        .AppendLine("u);");
                    sb.AppendLine("    VividSurfaceBindingData binding;");
                    sb.AppendLine("    binding.BaseColorResource = res.BaseColorResource;");
                    sb.AppendLine("    binding.NormalResource = res.NormalResource;");
                    sb.AppendLine("    binding.MaskResource = res.MaskResource;");
                    sb.AppendLine("    binding.Flags = res.SurfaceBindingFlags;");
                    sb.AppendLine("    binding.UVScaleBias = res.UVScaleBias;");
                    sb.Append("    if (!").Append(hasFn).AppendLine("(binding))");
                    sb.Append("        return ").Append(defaultLiteral).AppendLine(";");
                    if (isCompute)
                        sb.AppendLine("    const VividSurfaceSampleContext sampleCtx = VividCreateSurfaceSampleContextGrad(binding, uv, uvDdx, uvDdy, ctx.positionCS);");
                    else
                        sb.AppendLine("    const VividSurfaceSampleContext sampleCtx = VividCreateSurfaceSampleContextGrad(binding, uv, uvDdx, uvDdy);");
                    sb.Append("    return ").Append(sampleFn).AppendLine("(binding, sampleCtx);");
                    sb.AppendLine("}");

                    if (isCompute)
                    {
                        sb.AppendLine("#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)");
                        sb.Append("float4 VividSampleSlabTexCached_")
                            .Append(slot.PropertyName)
                            .AppendLine("(const VividSlabEvalContext ctx, inout VividSlabTexSampleCache cache, const float2 uv, const float2 uvDdx, const float2 uvDdy)");
                        sb.AppendLine("{");
                        sb.Append("    const VividMaterialResourceData res = PullMaterialResourceData(ctx.resourceAddress + ")
                            .Append(slot.SlotIndex.ToString(CultureInfo.InvariantCulture))
                            .AppendLine("u);");
                        sb.AppendLine("    VividSurfaceBindingData binding;");
                        sb.AppendLine("    binding.BaseColorResource = res.BaseColorResource;");
                        sb.AppendLine("    binding.NormalResource = res.NormalResource;");
                        sb.AppendLine("    binding.MaskResource = res.MaskResource;");
                        sb.AppendLine("    binding.Flags = res.SurfaceBindingFlags;");
                        sb.AppendLine("    binding.UVScaleBias = res.UVScaleBias;");
                        sb.Append("    if (!").Append(hasFn).AppendLine("(binding))");
                        sb.Append("        return ").Append(defaultLiteral).AppendLine(";");
                        sb.AppendLine("    const uint maxMip = VividGetSurfaceVirtualTextureMaxMip(binding);");
                        sb.AppendLine("    VividSurfaceSampleContext sampleCtx;");
                        sb.AppendLine("    UNITY_BRANCH");
                        sb.AppendLine("    if (cache.valid && cache.maxMip == maxMip && all(binding.UVScaleBias == cache.uvScaleBias) && all(uv == cache.uv))");
                        sb.AppendLine("    {");
                        sb.AppendLine("        sampleCtx = cache.sampleCtx;");
                        sb.AppendLine("    }");
                        sb.AppendLine("    else");
                        sb.AppendLine("    {");
                        sb.AppendLine("        sampleCtx = VividCreateSurfaceSampleContextGrad(binding, uv, uvDdx, uvDdy, ctx.positionCS);");
                        sb.AppendLine("        cache.valid = true;");
                        sb.AppendLine("        cache.maxMip = maxMip;");
                        sb.AppendLine("        cache.uvScaleBias = binding.UVScaleBias;");
                        sb.AppendLine("        cache.uv = uv;");
                        sb.AppendLine("        cache.sampleCtx = sampleCtx;");
                        sb.AppendLine("    }");
                        sb.Append("    return ").Append(sampleFn).AppendLine("(binding, sampleCtx);");
                        sb.AppendLine("}");
                        sb.AppendLine("#endif");
                    }

                    sb.Append("float4 VividSampleSlabTexLod_")
                        .Append(slot.PropertyName)
                        .AppendLine("(const uint resourceAddress, const float2 uv, const float lod)");
                    sb.AppendLine("{");
                    sb.Append("    const VividMaterialResourceData res = PullMaterialResourceData(resourceAddress + ")
                        .Append(slot.SlotIndex.ToString(CultureInfo.InvariantCulture))
                        .AppendLine("u);");
                    sb.AppendLine("    VividSurfaceBindingData binding;");
                    sb.AppendLine("    binding.BaseColorResource = res.BaseColorResource;");
                    sb.AppendLine("    binding.NormalResource = res.NormalResource;");
                    sb.AppendLine("    binding.MaskResource = res.MaskResource;");
                    sb.AppendLine("    binding.Flags = res.SurfaceBindingFlags;");
                    sb.AppendLine("    binding.UVScaleBias = res.UVScaleBias;");
                    sb.Append("    if (!").Append(hasFn).AppendLine("(binding))");
                    sb.Append("        return ").Append(defaultLiteral).AppendLine(";");
                    sb.AppendLine("    const float gradScale = lod > 0.0f ? exp2(clamp(lod, 0.0f, 12.0f)) * (1.0f / 2048.0f) : 0.0f;");
                    sb.AppendLine("    const VividSurfaceSampleContext sampleCtx = VividCreateSurfaceSampleContextGrad(binding, uv, float2(gradScale, 0.0f), float2(0.0f, gradScale));");
                    sb.Append("    return ").Append(sampleFn).AppendLine("(binding, sampleCtx);");
                    sb.AppendLine("}");
                }
            }

            sb.AppendLine("#ifndef VIVID_SLAB_PARAM");
            sb.AppendLine("#define VIVID_SLAB_PARAM(ctx, propName) VividLoadSlabParam_##propName((ctx).parameterAddress)");
            sb.AppendLine("#endif");
            sb.AppendLine("#ifndef VIVID_SLAB_SAMPLE_TEX2D");
            sb.AppendLine("#define VIVID_SLAB_SAMPLE_TEX2D(ctx, texName, uv) VividSampleSlabTex_##texName((ctx), (uv), (ctx).uv0Ddx, (ctx).uv0Ddy)");
            sb.AppendLine("#endif");
            sb.AppendLine("#ifndef VIVID_SLAB_SAMPLE_TEX2D_GRAD");
            sb.AppendLine("#define VIVID_SLAB_SAMPLE_TEX2D_GRAD(ctx, texName, uv, ddxUv, ddyUv) VividSampleSlabTex_##texName((ctx), (uv), (ddxUv), (ddyUv))");
            sb.AppendLine("#endif");
            sb.AppendLine("#ifndef VIVID_SLAB_SAMPLE_TEX2D_LOD");
            sb.AppendLine("#define VIVID_SLAB_SAMPLE_TEX2D_LOD(ctx, texName, uv, lod) VividSampleSlabTexLod_##texName((ctx).resourceAddress, (uv), (lod))");
            sb.AppendLine("#endif");
            if (isCompute)
            {
                sb.AppendLine("#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)");
                sb.AppendLine("#ifndef VIVID_SLAB_TEX_CACHE_DECL");
                sb.AppendLine("#define VIVID_SLAB_TEX_CACHE_DECL(cacheName) VividSlabTexSampleCache cacheName = (VividSlabTexSampleCache)0");
                sb.AppendLine("#endif");
                sb.AppendLine("#ifndef VIVID_SLAB_SAMPLE_TEX2D_CACHED");
                sb.AppendLine("#define VIVID_SLAB_SAMPLE_TEX2D_CACHED(ctx, cacheName, texName, uv) VividSampleSlabTexCached_##texName((ctx), (cacheName), (uv), (ctx).uv0Ddx, (ctx).uv0Ddy)");
                sb.AppendLine("#endif");
                sb.AppendLine("#ifndef VIVID_SLAB_SAMPLE_TEX2D_TRIPLET");
                sb.AppendLine("#define VIVID_SLAB_SAMPLE_TEX2D_TRIPLET(ctx, tex0, uv0, out0, tex1, uv1, out1, tex2, uv2, out2) VividSampleSlabTripletVT((ctx), VIVID_SLAB_TEX_SLOT_##tex0, VIVID_SLAB_TEX_KIND_##tex0, VIVID_SLAB_TEX_DEF_##tex0, (uv0), VIVID_SLAB_TEX_SLOT_##tex1, VIVID_SLAB_TEX_KIND_##tex1, VIVID_SLAB_TEX_DEF_##tex1, (uv1), VIVID_SLAB_TEX_SLOT_##tex2, VIVID_SLAB_TEX_KIND_##tex2, VIVID_SLAB_TEX_DEF_##tex2, (uv2), (out0), (out1), (out2))");
                sb.AppendLine("#endif");
                sb.AppendLine("#else");
                sb.AppendLine("#ifndef VIVID_SLAB_TEX_CACHE_DECL");
                sb.AppendLine("#define VIVID_SLAB_TEX_CACHE_DECL(cacheName) uint cacheName = 0u");
                sb.AppendLine("#endif");
                sb.AppendLine("#ifndef VIVID_SLAB_SAMPLE_TEX2D_CACHED");
                sb.AppendLine("#define VIVID_SLAB_SAMPLE_TEX2D_CACHED(ctx, cacheName, texName, uv) VIVID_SLAB_SAMPLE_TEX2D(ctx, texName, uv)");
                sb.AppendLine("#endif");
                sb.AppendLine("#ifndef VIVID_SLAB_SAMPLE_TEX2D_TRIPLET");
                sb.AppendLine("#define VIVID_SLAB_SAMPLE_TEX2D_TRIPLET(ctx, tex0, uv0, out0, tex1, uv1, out1, tex2, uv2, out2) do { out0 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex0, uv0); out1 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex1, uv1); out2 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex2, uv2); } while (0)");
                sb.AppendLine("#endif");
                sb.AppendLine("#endif");
            }
            else
            {
                sb.AppendLine("#ifndef VIVID_SLAB_TEX_CACHE_DECL");
                sb.AppendLine("#define VIVID_SLAB_TEX_CACHE_DECL(cacheName) uint cacheName = 0u");
                sb.AppendLine("#endif");
                sb.AppendLine("#ifndef VIVID_SLAB_SAMPLE_TEX2D_CACHED");
                sb.AppendLine("#define VIVID_SLAB_SAMPLE_TEX2D_CACHED(ctx, cacheName, texName, uv) VIVID_SLAB_SAMPLE_TEX2D(ctx, texName, uv)");
                sb.AppendLine("#endif");
                sb.AppendLine("#ifndef VIVID_SLAB_SAMPLE_TEX2D_TRIPLET");
                sb.AppendLine("#define VIVID_SLAB_SAMPLE_TEX2D_TRIPLET(ctx, tex0, uv0, out0, tex1, uv1, out1, tex2, uv2, out2) do { out0 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex0, uv0); out1 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex1, uv1); out2 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex2, uv2); } while (0)");
                sb.AppendLine("#endif");
            }
            sb.AppendLine("#ifndef VIVID_SLAB_EVALUATE_RECEIVE_DECALS");
            if (hasReceiveDecalsParam)
                sb.AppendLine("#define VIVID_SLAB_EVALUATE_RECEIVE_DECALS(ctx) (VIVID_SLAB_PARAM(ctx, _ReceiveDecals) > 0.5f)");
            else
                sb.AppendLine("#define VIVID_SLAB_EVALUATE_RECEIVE_DECALS(ctx) (true)");
            sb.AppendLine("#endif");
            return sb.ToString().TrimEnd();
        }

        private static string EnsureHiddenSystemProperties(string shaderSource)
        {
            if (string.IsNullOrEmpty(shaderSource))
                return shaderSource;

            int propsKeyword = shaderSource.IndexOf("Properties", StringComparison.Ordinal);
            if (propsKeyword < 0)
                return shaderSource;

            int openBrace = shaderSource.IndexOf('{', propsKeyword);
            if (openBrace < 0)
                return shaderSource;

            int depth = 0;
            int closeBrace = -1;
            for (int i = openBrace; i < shaderSource.Length; i++)
            {
                char ch = shaderSource[i];
                if (ch == '{') depth++;
                else if (ch == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        closeBrace = i;
                        break;
                    }
                }
            }

            if (closeBrace <= openBrace)
                return shaderSource;

            string body = shaderSource.Substring(openBrace + 1, closeBrace - openBrace - 1);
            var inject = new StringBuilder(192);
            if (body.IndexOf("_Cull", StringComparison.Ordinal) < 0)
                inject.AppendLine("        [HideInInspector] _Cull(\"Cull\", Float) = 2");
            if (body.IndexOf("_ZWrite", StringComparison.Ordinal) < 0)
                inject.AppendLine("        [HideInInspector] _ZWrite(\"ZWrite\", Float) = 1");
            if (body.IndexOf("_ZTest", StringComparison.Ordinal) < 0)
                inject.AppendLine("        [HideInInspector] _ZTest(\"ZTest\", Float) = 4");
            if (body.IndexOf("_VSMRasterWindowPages", StringComparison.Ordinal) < 0)
                inject.AppendLine("        [HideInInspector] _VSMRasterWindowPages(\"Raster Window Pages\", Integer) = 1");

            if (inject.Length == 0)
                return shaderSource;

            return shaderSource.Insert(closeBrace, "\n" + inject.ToString() + "    ");
        }

        private static string ExtractSubShaderBlock(string templateText)
        {
            Match match = s_SubShaderBlockRegex.Match(templateText);
            return match.Success ? NormalizeLineEndings(match.Value) : string.Empty;
        }

        private static bool TryFindBaseSubShaderReplacementSpan(
            string text,
            out int startIndex,
            out int length)
        {
            startIndex = -1;
            length = 0;
            if (string.IsNullOrEmpty(text))
                return false;

            int markerStart = -1;
            int markerLength = 0;
            Match directiveMatch = s_UseBaseSubShaderDirectiveRegex.Match(text);
            if (directiveMatch.Success)
            {
                markerStart = directiveMatch.Index;
                markerLength = directiveMatch.Length;
            }
            else
            {
                int tokenIndex = text.IndexOf(UseBaseSubShaderToken, StringComparison.Ordinal);
                if (tokenIndex >= 0)
                {
                    markerStart = tokenIndex;
                    markerLength = UseBaseSubShaderToken.Length;
                }
            }

            if (markerStart < 0)
                return false;

            if (TryFindEnclosingSubShaderBlock(text, markerStart, out int blockStart, out int blockLength))
            {
                startIndex = blockStart;
                length = blockLength;
                return true;
            }

            startIndex = markerStart;
            length = markerLength;
            return true;
        }

        private static bool TryFindEnclosingSubShaderBlock(
            string text,
            int innerIndex,
            out int blockStart,
            out int blockLength)
        {
            blockStart = -1;
            blockLength = 0;

            const string keyword = "SubShader";
            int len = text.Length;
            int i = 0;
            while (i < len)
            {
                if (TrySkipCommentOrString(text, ref i))
                    continue;

                if (i + keyword.Length <= len
                    && string.CompareOrdinal(text, i, keyword, 0, keyword.Length) == 0
                    && (i == 0 || !IsIdentifierChar(text[i - 1]))
                    && (i + keyword.Length == len || !IsIdentifierChar(text[i + keyword.Length])))
                {
                    int candidateStart = i;
                    int j = i + keyword.Length;
                    while (j < len)
                    {
                        if (char.IsWhiteSpace(text[j]))
                        {
                            j++;
                            continue;
                        }

                        if (TrySkipCommentOrString(text, ref j))
                            continue;

                        break;
                    }

                    if (j < len && text[j] == '{')
                    {
                        int openBrace = j;
                        int depth = 1;
                        j++;
                        while (j < len && depth > 0)
                        {
                            if (TrySkipCommentOrString(text, ref j))
                                continue;

                            char ch = text[j];
                            if (ch == '{')
                                depth++;
                            else if (ch == '}')
                                depth--;
                            j++;
                        }

                        if (depth == 0)
                        {
                            int closeBrace = j - 1;
                            if (innerIndex > openBrace && innerIndex < closeBrace)
                            {
                                blockStart = candidateStart;
                                blockLength = closeBrace - candidateStart + 1;
                                return true;
                            }

                            i = j;
                            continue;
                        }
                    }
                }

                i++;
            }

            return false;
        }

        private static bool TrySkipCommentOrString(string text, ref int index)
        {
            int len = text.Length;
            char ch = text[index];
            if (ch == '/' && index + 1 < len)
            {
                char next = text[index + 1];
                if (next == '/')
                {
                    index += 2;
                    while (index < len && text[index] != '\n')
                        index++;
                    return true;
                }

                if (next == '*')
                {
                    index += 2;
                    while (index + 1 < len && !(text[index] == '*' && text[index + 1] == '/'))
                        index++;
                    index = Math.Min(len, index + 2);
                    return true;
                }
            }
            else if (ch == '"')
            {
                index++;
                while (index < len)
                {
                    if (text[index] == '\\' && index + 1 < len)
                    {
                        index += 2;
                        continue;
                    }

                    if (text[index] == '"')
                    {
                        index++;
                        break;
                    }

                    index++;
                }

                return true;
            }

            return false;
        }

        private static bool IsIdentifierChar(char ch)
        {
            return char.IsLetterOrDigit(ch) || ch == '_';
        }

        /// <summary>
        /// Generates a standalone, per-material GPUDriven VisibilityBuffer Binned Resolve ComputeShader
        /// with zero switch(ProgramID) divergence, VT-first texture backend (+ experimental Bindless),
        /// optional WPO vertex replay for exact barycentrics, StageLIR Single/Multi-Closure evaluation
        /// + custom post-hook, and direct Substrate Closure Buffer output (Tier 1/2/3).
        /// </summary>
        private static string BuildStandaloneGPUDrivenComputeSource(
            string sourceAssetPath,
            string shaderName,
            string linkedGraphPath,
            CompiledMaterialProgram compiledProgram,
            string reflectedAccessorsBlock,
            string computeEvaluateFunction,
            string userSurfaceHook,
            string userDisplacementHook,
            string userVertexHook,
            string kernelName,
            int shellLayerCount = 1,
            bool hasDisplacement = false)
        {
            string graphSummary = compiledProgram != null
                ? $"// Linked Graph: {linkedGraphPath} (Hash: {compiledProgram.CompiledHash})"
                : "// Linked Graph: <none> (standalone Slab compute)";

            var sb = new StringBuilder(8192);
            sb.AppendLine("// <auto-generated by VividSlabShaderImporter (Phase S2)>");
            sb.Append("// Source: ").AppendLine(sourceAssetPath);
            sb.Append("// Shader: ").AppendLine(shaderName);
            sb.AppendLine(graphSummary);
            sb.AppendLine("// Standalone per-material GPUDriven VisibilityBuffer Binned Resolve ComputeShader (zero switch divergence).");
            sb.AppendLine("#pragma use_dxc");
            sb.AppendLine("#pragma require wavebasic waveballot wavemath");
            sb.Append("#pragma kernel ").AppendLine(kernelName);
            sb.AppendLine("#pragma multi_compile_local _ VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE");
            if (hasDisplacement)
                sb.AppendLine("#pragma multi_compile_local _ VIVID_RESOLVE_DISPLACED_BARYCENTRICS");
            sb.AppendLine();
            sb.AppendLine("#define VIVID_SLAB_TARGET_GPUDRIVEN_COMPUTE 1");
            if (hasDisplacement)
                sb.AppendLine("#define VIVID_SLAB_USES_DISPLACED_BARYCENTRICS 1");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/SurfaceSummaryGBuffer.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividOpenPBROpaqueGBuffer.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSubstrateBuffer.hlsl\"");
            sb.AppendLine("#define VIVIDRP_STANDARD_LIT_TO_OPENPBR_SUBSTRATE_ONLY 1");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividStandardLitToOpenPBR.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividGPUDrivenCommon.hlsl\"");
            sb.AppendLine("#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)");
            sb.AppendLine("    #define VIVID_VT_ENABLE_FEEDBACK_RW_COMPUTE 1");
            sb.AppendLine("    #define VIVID_VT_ENABLE_FEEDBACK_WAVE_OPS 1");
            sb.AppendLine("#else");
            sb.AppendLine("    #define VIVID_GPU_DRIVEN_TEXTURE_BACKEND_BINDLESS 1");
            sb.AppendLine("#endif");
            sb.AppendLine("#include_with_pragmas \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividSurfaceSampling.hlsl\"");
            sb.AppendLine("#define VIVID_SLAB_NO_AOT_SURFACE_DISPATCH 1");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividMaterialSurface.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSlabSurfaceContract.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividVisibilityBuffer.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividBarycentric.hlsl\"");
            sb.AppendLine();
            int clampedShellLayerCount = Mathf.Clamp(
                shellLayerCount,
                1,
                VividSlabProgramDescriptor.MaxSupportedShellLayerCount);
            sb.AppendLine("#define VIVID_SLAB_RESOLVE_GROUP_SIZE 8u");
            sb.Append("#define VIVID_SLAB_MAX_SHELL_LAYERS ")
                .Append(clampedShellLayerCount.ToString(CultureInfo.InvariantCulture))
                .AppendLine("u");
            sb.AppendLine();
            sb.AppendLine("uint _MaterialBinTileStride;");
            sb.AppendLine("uint _TargetMaterialBin;");
            sb.AppendLine("StructuredBuffer<uint> _MaterialBinTileListSRV;");
            sb.AppendLine();
            sb.AppendLine("TYPED_TEXTURE2D(float2, _VisibilityBuffer);");
            if (hasDisplacement)
            {
                sb.AppendLine("TEXTURE2D(_VisibilityDepthTexture);");
                sb.AppendLine("float4x4 _VividResolveInvViewProjMatrix;");
                sb.AppendLine("uint _VividResolveUseDisplacedBarycentrics;");
            }
            sb.AppendLine("StructuredBuffer<VividMeshletVertex> _SharedVertexBuffer;");
            sb.AppendLine("ByteAddressBuffer _SharedIndexBuffer;");
            sb.AppendLine();
            sb.AppendLine("float4 _VisibilityBufferScaleBias;");
            sb.AppendLine("float4 _ResolveOutputSize;");
            sb.AppendLine("uint _WriteSubstrateClosureBuffer;");
            sb.AppendLine();
            // Keep total compute UAV count <= 8 (GBuffer0..3 + SubstrateClosureBuffer + 3 VT feedback UAVs).
            // Standalone Slab resolve emits hasDiffuseIrradiance = false in the TopLayer header, so
            // _OutGBuffer4 (DiffuseIrradiance) is never read for these pixels and is omitted here.
            sb.AppendLine("RWTexture2D<float4> _OutGBuffer0;");
            sb.AppendLine("RWTexture2D<float4> _OutGBuffer1;");
            sb.AppendLine("RWTexture2D<float4> _OutGBuffer2;");
            sb.AppendLine("RWTexture2D<float4> _OutGBuffer3;");
            sb.AppendLine("RWTexture2DArray<uint> _OutSubstrateClosureBuffer;");
            sb.AppendLine();
            sb.AppendLine(reflectedAccessorsBlock);
            sb.AppendLine();
            if (!string.IsNullOrEmpty(userDisplacementHook))
            {
                sb.AppendLine(userDisplacementHook);
                sb.AppendLine();
            }
            sb.AppendLine(userVertexHook);
            sb.AppendLine();
            sb.AppendLine(computeEvaluateFunction);
            sb.AppendLine();
            sb.AppendLine(userSurfaceHook);
            sb.AppendLine();
            sb.AppendLine("uint3 VividSlabPullIndex3(const VividDecodedMeshlet meshlet, const uint indexID)");
            sb.AppendLine("{");
            sb.AppendLine("    const uint baseByte = meshlet.TriangleOffset + indexID;");
            sb.AppendLine("    const uint alignedAddr = baseByte & ~3u;");
            sb.AppendLine("    const uint byteOffset = baseByte & 3u;");
            sb.AppendLine("    const uint word0 = _SharedIndexBuffer.Load(alignedAddr);");
            sb.AppendLine("    if (byteOffset <= 1u)");
            sb.AppendLine("    {");
            sb.AppendLine("        const uint shifted = word0 >> (byteOffset * 8u);");
            sb.AppendLine("        return uint3(shifted & 0xFFu, (shifted >> 8u) & 0xFFu, (shifted >> 16u) & 0xFFu);");
            sb.AppendLine("    }");
            sb.AppendLine("    const uint word1 = _SharedIndexBuffer.Load(alignedAddr + 4u);");
            sb.AppendLine("    const uint shift0 = byteOffset * 8u;");
            sb.AppendLine("    const uint combined = (word0 >> shift0) | (word1 << (32u - shift0));");
            sb.AppendLine("    return uint3(combined & 0xFFu, (combined >> 8u) & 0xFFu, (combined >> 16u) & 0xFFu);");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("[numthreads(VIVID_SLAB_RESOLVE_GROUP_SIZE, VIVID_SLAB_RESOLVE_GROUP_SIZE, 1)]");
            sb.Append("void ").Append(kernelName).AppendLine("(");
            sb.AppendLine("    uint3 groupId : SV_GroupID,");
            sb.AppendLine("    uint3 groupThreadId : SV_GroupThreadID)");
            sb.AppendLine("{");
            sb.AppendLine("    uint packedTile = _MaterialBinTileListSRV[_TargetMaterialBin * _MaterialBinTileStride + groupId.x];");
            sb.AppendLine("    uint2 tileCoord = uint2(packedTile & 0xFFFFu, packedTile >> 16u);");
            sb.AppendLine("    uint2 pixelCoord = tileCoord * VIVID_SLAB_RESOLVE_GROUP_SIZE + groupThreadId.xy;");
            sb.AppendLine("    if (pixelCoord.x >= (uint)_ResolveOutputSize.x || pixelCoord.y >= (uint)_ResolveOutputSize.y)");
            sb.AppendLine("        return;");
            sb.AppendLine();
            sb.AppendLine("    float2 screenUV = (float2(pixelCoord) + 0.5f) * _ResolveOutputSize.zw;");
            sb.AppendLine("    float2 visibilityUv = screenUV * _VisibilityBufferScaleBias.xy + _VisibilityBufferScaleBias.zw;");
            sb.AppendLine("    uint2 packedVis = asuint(SAMPLE_TEXTURE2D_LOD(_VisibilityBuffer, sampler_PointClamp, visibilityUv, 0).xy);");
            sb.AppendLine("    if (!IsPackedVisibilityBufferValueValid(packedVis))");
            sb.AppendLine("        return;");
            sb.AppendLine();
            sb.AppendLine("    VividVisibilityBufferValue vis = UnpackVisibilityBufferValue(packedVis);");
            sb.AppendLine("    const uint materialIndex = PullInstanceMaterialIndex(vis.InstanceID);");
            sb.AppendLine("    VividMaterialRuntimeHeader runtimeHeader;");
            sb.AppendLine("    if (!VividTryPullMaterialRuntimeHeader(materialIndex, runtimeHeader) || runtimeHeader.ProgramID != _TargetMaterialBin)");
            sb.AppendLine("        return;");
            sb.AppendLine();
            sb.AppendLine("    VividInstanceResolveData instanceData;");
            sb.AppendLine("    if (!TryPullInstanceResolveData(vis.InstanceID, instanceData))");
            sb.AppendLine("        return;");
            sb.AppendLine();
            sb.AppendLine("    float3 instancePosWS = float3(instanceData.ObjectToWorldMatrix[0][3], instanceData.ObjectToWorldMatrix[1][3], instanceData.ObjectToWorldMatrix[2][3]);");
            sb.AppendLine("    uint shellIndex = UnpackVisibilityBufferShellIndex(packedVis);");
            sb.AppendLine("    uint maxShellCount = VIVID_SLAB_MAX_SHELL_LAYERS;");
            sb.AppendLine("    float shellHeight = VividComputeSlabShellHeight(shellIndex, maxShellCount, 1.0f);");
            sb.AppendLine("    float shellStep = VividComputeSlabShellStep(maxShellCount);");
            sb.AppendLine("    #if defined(VIVID_SLAB_HAS_SHELL_PARAMS_HOOK)");
            sb.AppendLine("    {");
            sb.AppendLine("        VividSlabVertexContext shellCtx = (VividSlabVertexContext)0;");
            sb.AppendLine("        shellCtx.parameterAddress = runtimeHeader.ParameterAddress;");
            sb.AppendLine("        shellCtx.resourceAddress = runtimeHeader.ResourceBindingAddress;");
            sb.AppendLine("        shellCtx.materialIndex = materialIndex;");
            sb.AppendLine("        shellCtx.instancePositionWS = instancePosWS;");
            sb.AppendLine("        shellCtx.shellHeight = shellHeight;");
            sb.AppendLine("        shellCtx.shellStep = shellStep;");
            sb.AppendLine("        shellCtx.shellIndex = shellIndex;");
            sb.AppendLine("        shellCtx.shellCount = maxShellCount;");
            sb.AppendLine("        VividSlabResolveShellLayer(shellCtx, shellHeight, shellStep);");
            sb.AppendLine("    }");
            sb.AppendLine("    #endif");
            sb.AppendLine();
            sb.AppendLine("    VividDecodedMeshlet meshlet = PullMeshletData(vis.MeshletID);");
            sb.AppendLine("    uint3 triIdx = VividSlabPullIndex3(meshlet, vis.IndexID);");
            sb.AppendLine("    uint sv0 = meshlet.VertexOffset + triIdx.x;");
            sb.AppendLine("    uint sv1 = meshlet.VertexOffset + triIdx.y;");
            sb.AppendLine("    uint sv2 = meshlet.VertexOffset + triIdx.z;");
            if (hasDisplacement)
            {
                sb.AppendLine("    VividMeshletVertex v0 = _SharedVertexBuffer[sv0];");
                sb.AppendLine("    VividMeshletVertex v1 = _SharedVertexBuffer[sv1];");
                sb.AppendLine("    VividMeshletVertex v2 = _SharedVertexBuffer[sv2];");
                sb.AppendLine("    float3 posOS0 = DecodeVividMeshletPosition(v0);");
                sb.AppendLine("    float3 posOS1 = DecodeVividMeshletPosition(v1);");
                sb.AppendLine("    float3 posOS2 = DecodeVividMeshletPosition(v2);");
                sb.AppendLine("    float3 posWS0 = TransformPosition(instanceData.ObjectToWorldMatrix, posOS0);");
                sb.AppendLine("    float3 posWS1 = TransformPosition(instanceData.ObjectToWorldMatrix, posOS1);");
                sb.AppendLine("    float3 posWS2 = TransformPosition(instanceData.ObjectToWorldMatrix, posOS2);");
                sb.AppendLine("    float3 nOS0 = DecodeVividMeshletNormal(v0);");
                sb.AppendLine("    float3 nOS1 = DecodeVividMeshletNormal(v1);");
                sb.AppendLine("    float3 nOS2 = DecodeVividMeshletNormal(v2);");
                sb.AppendLine("    float3 n0 = SafeNormalize(mul(nOS0, (float3x3)instanceData.WorldToObjectMatrix));");
                sb.AppendLine("    float3 n1 = SafeNormalize(mul(nOS1, (float3x3)instanceData.WorldToObjectMatrix));");
                sb.AppendLine("    float3 n2 = SafeNormalize(mul(nOS2, (float3x3)instanceData.WorldToObjectMatrix));");
                sb.AppendLine("    #if defined(VIVID_SLAB_HAS_VERTEX_OFFSET) && !defined(VIVID_RESOLVE_DISPLACED_BARYCENTRICS)");
                sb.AppendLine("    if (_VividResolveUseDisplacedBarycentrics == 0u)");
                sb.AppendLine("    {");
                sb.AppendLine("        float4 vColor0; float2 vUV1_0; PullMeshletVertexAux(sv0, vColor0, vUV1_0);");
                sb.AppendLine("        float4 vColor1; float2 vUV1_1; PullMeshletVertexAux(sv1, vColor1, vUV1_1);");
                sb.AppendLine("        float4 vColor2; float2 vUV1_2; PullMeshletVertexAux(sv2, vColor2, vUV1_2);");
                sb.AppendLine("        VividSlabVertexContext vctx0 = { posOS0, posWS0, nOS0, n0, DecodeVividMeshletUV(v0), vUV1_0, vColor0, runtimeHeader.ParameterAddress, runtimeHeader.ResourceBindingAddress, materialIndex, instancePosWS, shellHeight, shellStep, shellIndex, maxShellCount };");
                sb.AppendLine("        VividSlabVertexContext vctx1 = { posOS1, posWS1, nOS1, n1, DecodeVividMeshletUV(v1), vUV1_1, vColor1, runtimeHeader.ParameterAddress, runtimeHeader.ResourceBindingAddress, materialIndex, instancePosWS, shellHeight, shellStep, shellIndex, maxShellCount };");
                sb.AppendLine("        VividSlabVertexContext vctx2 = { posOS2, posWS2, nOS2, n2, DecodeVividMeshletUV(v2), vUV1_2, vColor2, runtimeHeader.ParameterAddress, runtimeHeader.ResourceBindingAddress, materialIndex, instancePosWS, shellHeight, shellStep, shellIndex, maxShellCount };");
                sb.AppendLine("        posWS0 += VividSlabEvaluateVertexOffset(vctx0);");
                sb.AppendLine("        posWS1 += VividSlabEvaluateVertexOffset(vctx1);");
                sb.AppendLine("        posWS2 += VividSlabEvaluateVertexOffset(vctx2);");
                sb.AppendLine("    }");
                sb.AppendLine("    #endif");
            }
            else
            {
                sb.AppendLine("    float3 posWS0, posWS1, posWS2;");
                sb.AppendLine("    float3 n0, n1, n2;");
                sb.AppendLine("    float2 uv0_0, uv0_1, uv0_2;");
                sb.AppendLine("    float4 tWS0, tWS1, tWS2;");
                sb.AppendLine("    float flipWindingSign = (instanceData.InstanceFlags & VIVIDINSTANCEFLAGS_FLIP_WINDING_ORDER) != 0u ? -1.0f : 1.0f;");
                sb.AppendLine("    {");
                sb.AppendLine("        VividMeshletVertex v0 = _SharedVertexBuffer[sv0];");
                sb.AppendLine("        float3 posOS0 = DecodeVividMeshletPosition(v0);");
                sb.AppendLine("        posWS0 = TransformPosition(instanceData.ObjectToWorldMatrix, posOS0);");
                sb.AppendLine("        float3 nOS0 = DecodeVividMeshletNormal(v0);");
                sb.AppendLine("        n0 = SafeNormalize(mul(nOS0, (float3x3)instanceData.WorldToObjectMatrix));");
                sb.AppendLine("        uv0_0 = DecodeVividMeshletUV(v0);");
                sb.AppendLine("        float4 tOS0 = DecodeVividMeshletTangentWithNormal(v0, nOS0);");
                sb.AppendLine("        tWS0 = float4(mul((float3x3)instanceData.ObjectToWorldMatrix, tOS0.xyz), tOS0.w * flipWindingSign);");
                sb.AppendLine("        #if defined(VIVID_SLAB_HAS_VERTEX_OFFSET)");
                sb.AppendLine("        {");
                sb.AppendLine("            float4 vColor0; float2 vUV1_0; PullMeshletVertexAux(sv0, vColor0, vUV1_0);");
                sb.AppendLine("            VividSlabVertexContext vctx0 = { posOS0, posWS0, nOS0, n0, uv0_0, vUV1_0, vColor0, runtimeHeader.ParameterAddress, runtimeHeader.ResourceBindingAddress, materialIndex, instancePosWS, shellHeight, shellStep, shellIndex, maxShellCount };");
                sb.AppendLine("            posWS0 += VividSlabEvaluateVertexOffset(vctx0);");
                sb.AppendLine("        }");
                sb.AppendLine("        #endif");
                sb.AppendLine("    }");
                sb.AppendLine("    {");
                sb.AppendLine("        VividMeshletVertex v1 = _SharedVertexBuffer[sv1];");
                sb.AppendLine("        float3 posOS1 = DecodeVividMeshletPosition(v1);");
                sb.AppendLine("        posWS1 = TransformPosition(instanceData.ObjectToWorldMatrix, posOS1);");
                sb.AppendLine("        float3 nOS1 = DecodeVividMeshletNormal(v1);");
                sb.AppendLine("        n1 = SafeNormalize(mul(nOS1, (float3x3)instanceData.WorldToObjectMatrix));");
                sb.AppendLine("        uv0_1 = DecodeVividMeshletUV(v1);");
                sb.AppendLine("        float4 tOS1 = DecodeVividMeshletTangentWithNormal(v1, nOS1);");
                sb.AppendLine("        tWS1 = float4(mul((float3x3)instanceData.ObjectToWorldMatrix, tOS1.xyz), tOS1.w * flipWindingSign);");
                sb.AppendLine("        #if defined(VIVID_SLAB_HAS_VERTEX_OFFSET)");
                sb.AppendLine("        {");
                sb.AppendLine("            float4 vColor1; float2 vUV1_1; PullMeshletVertexAux(sv1, vColor1, vUV1_1);");
                sb.AppendLine("            VividSlabVertexContext vctx1 = { posOS1, posWS1, nOS1, n1, uv0_1, vUV1_1, vColor1, runtimeHeader.ParameterAddress, runtimeHeader.ResourceBindingAddress, materialIndex, instancePosWS, shellHeight, shellStep, shellIndex, maxShellCount };");
                sb.AppendLine("            posWS1 += VividSlabEvaluateVertexOffset(vctx1);");
                sb.AppendLine("        }");
                sb.AppendLine("        #endif");
                sb.AppendLine("    }");
                sb.AppendLine("    {");
                sb.AppendLine("        VividMeshletVertex v2 = _SharedVertexBuffer[sv2];");
                sb.AppendLine("        float3 posOS2 = DecodeVividMeshletPosition(v2);");
                sb.AppendLine("        posWS2 = TransformPosition(instanceData.ObjectToWorldMatrix, posOS2);");
                sb.AppendLine("        float3 nOS2 = DecodeVividMeshletNormal(v2);");
                sb.AppendLine("        n2 = SafeNormalize(mul(nOS2, (float3x3)instanceData.WorldToObjectMatrix));");
                sb.AppendLine("        uv0_2 = DecodeVividMeshletUV(v2);");
                sb.AppendLine("        float4 tOS2 = DecodeVividMeshletTangentWithNormal(v2, nOS2);");
                sb.AppendLine("        tWS2 = float4(mul((float3x3)instanceData.ObjectToWorldMatrix, tOS2.xyz), tOS2.w * flipWindingSign);");
                sb.AppendLine("        #if defined(VIVID_SLAB_HAS_VERTEX_OFFSET)");
                sb.AppendLine("        {");
                sb.AppendLine("            float4 vColor2; float2 vUV1_2; PullMeshletVertexAux(sv2, vColor2, vUV1_2);");
                sb.AppendLine("            VividSlabVertexContext vctx2 = { posOS2, posWS2, nOS2, n2, uv0_2, vUV1_2, vColor2, runtimeHeader.ParameterAddress, runtimeHeader.ResourceBindingAddress, materialIndex, instancePosWS, shellHeight, shellStep, shellIndex, maxShellCount };");
                sb.AppendLine("            posWS2 += VividSlabEvaluateVertexOffset(vctx2);");
                sb.AppendLine("        }");
                sb.AppendLine("        #endif");
                sb.AppendLine("    }");
            }
            sb.AppendLine("    float normalFlipSign = 1.0f;");
            sb.AppendLine("    {");
            sb.AppendLine("        if ((ResolveRendererListID(instanceData.BaseRendererListID, instanceData.InstanceFlags, VIVIDINSTANCEPASSMASK_MAIN) & VIVIDRENDERERLISTID_CULL_OFF) != 0u)");
            sb.AppendLine("        {");
            sb.AppendLine("            float3 autoNormalWS = cross(posWS0 - posWS1, posWS2 - posWS0);");
            sb.AppendLine("            float3 viewDirWS = GetViewForwardDir(UNITY_MATRIX_V);");
            sb.AppendLine("            if (unity_OrthoParams.w == 0.0f)");
            sb.AppendLine("            {");
            sb.AppendLine("                float3 triCenterWS = (posWS0 + posWS1 + posWS2) / 3.0f;");
            sb.AppendLine("                float3 camToTri = triCenterWS - _WorldSpaceCameraPos;");
            sb.AppendLine("                if (dot(camToTri, camToTri) > 1e-8f) viewDirWS = camToTri;");
            sb.AppendLine("            }");
            sb.AppendLine("            normalFlipSign = dot(autoNormalWS, viewDirWS) < 0.0f ? -1.0f : 1.0f;");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("    float4 posCS = float4(float2(pixelCoord) + 0.5f, 0.0f, 1.0f);");
            sb.AppendLine("    float2 pixelNdc = posCS.xy * _ResolveOutputSize.zw * 2.0f - 1.0f;");
            sb.AppendLine("    #ifdef UNITY_UV_STARTS_AT_TOP");
            sb.AppendLine("    pixelNdc.y *= -1.0f;");
            sb.AppendLine("    #endif");
            if (hasDisplacement)
            {
                sb.AppendLine("    VividBarycentricDerivatives bary;");
                sb.AppendLine("    #if defined(VIVID_RESOLVE_DISPLACED_BARYCENTRICS)");
                sb.AppendLine("    const float rawPixelDepth = SAMPLE_TEXTURE2D_LOD(_VisibilityDepthTexture, sampler_PointClamp, visibilityUv, 0).r;");
                sb.AppendLine("    const float pixelDepth = clamp(rawPixelDepth, 1e-6f, 1.0f - 1e-6f);");
                sb.AppendLine("    const float ndcDxStep = _ResolveOutputSize.z * 2.0f;");
                sb.AppendLine("    #ifdef UNITY_UV_STARTS_AT_TOP");
                sb.AppendLine("    const float ndcDyStep = -_ResolveOutputSize.w * 2.0f;");
                sb.AppendLine("    #else");
                sb.AppendLine("    const float ndcDyStep = _ResolveOutputSize.w * 2.0f;");
                sb.AppendLine("    #endif");
                sb.AppendLine("    const float4 h0 = mul(_VividResolveInvViewProjMatrix, float4(pixelNdc, pixelDepth, 1.0f));");
                sb.AppendLine("    const float4 col0 = float4(_VividResolveInvViewProjMatrix[0][0], _VividResolveInvViewProjMatrix[1][0], _VividResolveInvViewProjMatrix[2][0], _VividResolveInvViewProjMatrix[3][0]);");
                sb.AppendLine("    const float4 col1 = float4(_VividResolveInvViewProjMatrix[0][1], _VividResolveInvViewProjMatrix[1][1], _VividResolveInvViewProjMatrix[2][1], _VividResolveInvViewProjMatrix[3][1]);");
                sb.AppendLine("    const float4 hx = h0 + col0 * ndcDxStep;");
                sb.AppendLine("    const float4 hy = h0 + col1 * ndcDyStep;");
                sb.AppendLine("    const float3 displacedPixelWS = h0.xyz * (rcp(max(abs(h0.w), 1e-6f)) * (h0.w < 0.0f ? -1.0f : 1.0f));");
                sb.AppendLine("    const float3 pixelWS_dx = hx.xyz * (rcp(max(abs(hx.w), 1e-6f)) * (hx.w < 0.0f ? -1.0f : 1.0f));");
                sb.AppendLine("    const float3 pixelWS_dy = hy.xyz * (rcp(max(abs(hy.w), 1e-6f)) * (hy.w < 0.0f ? -1.0f : 1.0f));");
                sb.AppendLine("    bary = VividCalculateDisplacedTriangleBarycentrics(");
                sb.AppendLine("        _WorldSpaceCameraPos,");
                sb.AppendLine("        displacedPixelWS,");
                sb.AppendLine("        pixelWS_dx,");
                sb.AppendLine("        pixelWS_dy,");
                sb.AppendLine("        posWS0,");
                sb.AppendLine("        posWS1,");
                sb.AppendLine("        posWS2,");
                sb.AppendLine("        n0,");
                sb.AppendLine("        n1,");
                sb.AppendLine("        n2);");
                sb.AppendLine("    const float3 displacedPixelWSDdx = pixelWS_dx - displacedPixelWS;");
                sb.AppendLine("    const float3 displacedPixelWSDdy = pixelWS_dy - displacedPixelWS;");
                sb.AppendLine("    #else");
                sb.AppendLine("    bary = CalculateFullBarycentric(");
                sb.AppendLine("        TransformWorldToHClip(posWS0),");
                sb.AppendLine("        TransformWorldToHClip(posWS1),");
                sb.AppendLine("        TransformWorldToHClip(posWS2),");
                sb.AppendLine("        pixelNdc,");
                sb.AppendLine("        _ResolveOutputSize.zw);");
                sb.AppendLine("    #endif");
            }
            else
            {
                sb.AppendLine("    VividBarycentricDerivatives bary = CalculateFullBarycentric(");
                sb.AppendLine("        TransformWorldToHClip(posWS0),");
                sb.AppendLine("        TransformWorldToHClip(posWS1),");
                sb.AppendLine("        TransformWorldToHClip(posWS2),");
                sb.AppendLine("        pixelNdc,");
                sb.AppendLine("        _ResolveOutputSize.zw);");
            }
            sb.AppendLine();
            if (hasDisplacement)
            {
                sb.AppendLine("    float3 uInterp = InterpolateWithBarycentric(bary, DecodeVividMeshletUV(v0).x, DecodeVividMeshletUV(v1).x, DecodeVividMeshletUV(v2).x);");
                sb.AppendLine("    float3 vInterp = InterpolateWithBarycentric(bary, DecodeVividMeshletUV(v0).y, DecodeVividMeshletUV(v1).y, DecodeVividMeshletUV(v2).y);");
                sb.AppendLine("    float3 geometryNormalWS = SafeNormalize(InterpolateWithBarycentricNoDerivatives(bary, n0, n1, n2) * normalFlipSign);");
                sb.AppendLine("    float4 tangentOS = InterpolateWithBarycentricNoDerivatives(bary, DecodeVividMeshletTangentWithNormal(v0, nOS0), DecodeVividMeshletTangentWithNormal(v1, nOS1), DecodeVividMeshletTangentWithNormal(v2, nOS2));");
                sb.AppendLine("    float3 tangentWS = mul((float3x3)instanceData.ObjectToWorldMatrix, tangentOS.xyz);");
                sb.AppendLine("    float tangentSign = ((instanceData.InstanceFlags & VIVIDINSTANCEFLAGS_FLIP_WINDING_ORDER) != 0u ? -tangentOS.w : tangentOS.w) * normalFlipSign;");
                sb.AppendLine("    float4 geometryTangentWS = dot(tangentWS, tangentWS) > 1e-8f ? float4(normalize(tangentWS), tangentSign) : float4(1.0f, 0.0f, 0.0f, 1.0f);");
            }
            else
            {
                sb.AppendLine("    float3 uInterp = InterpolateWithBarycentric(bary, uv0_0.x, uv0_1.x, uv0_2.x);");
                sb.AppendLine("    float3 vInterp = InterpolateWithBarycentric(bary, uv0_0.y, uv0_1.y, uv0_2.y);");
                sb.AppendLine("    float3 geometryNormalWS = SafeNormalize(InterpolateWithBarycentricNoDerivatives(bary, n0, n1, n2) * normalFlipSign);");
                sb.AppendLine("    float4 tangentWSInterp = InterpolateWithBarycentricNoDerivatives(bary, tWS0, tWS1, tWS2);");
                sb.AppendLine("    float tangentLenSq = dot(tangentWSInterp.xyz, tangentWSInterp.xyz);");
                sb.AppendLine("    float4 geometryTangentWS = tangentLenSq > 1e-8f ? float4(tangentWSInterp.xyz * rsqrt(tangentLenSq), tangentWSInterp.w * normalFlipSign) : float4(1.0f, 0.0f, 0.0f, 1.0f);");
            }
            sb.AppendLine("    float4 vColor0; float2 vUV1_0; PullMeshletVertexAux(sv0, vColor0, vUV1_0);");
            sb.AppendLine("    float4 vColor1; float2 vUV1_1; PullMeshletVertexAux(sv1, vColor1, vUV1_1);");
            sb.AppendLine("    float4 vColor2; float2 vUV1_2; PullMeshletVertexAux(sv2, vColor2, vUV1_2);");
            sb.AppendLine();
            if (hasDisplacement)
            {
                sb.AppendLine("    VividSlabEvalContext evalCtx;");
                sb.AppendLine("    evalCtx.uv0 = float2(uInterp.x, vInterp.x);");
                sb.AppendLine("    evalCtx.uv0Ddx = float2(uInterp.y, vInterp.y);");
                sb.AppendLine("    evalCtx.uv0Ddy = float2(uInterp.z, vInterp.z);");
                sb.AppendLine("    evalCtx.uv1 = InterpolateWithBarycentricNoDerivatives(bary, vUV1_0, vUV1_1, vUV1_2);");
                sb.AppendLine("    evalCtx.vertexColor = InterpolateWithBarycentricNoDerivatives(bary, vColor0, vColor1, vColor2);");
                sb.AppendLine("    evalCtx.geometryNormalWS = geometryNormalWS;");
                sb.AppendLine("    evalCtx.geometryTangentWS = geometryTangentWS;");
                sb.AppendLine("    #if defined(VIVID_RESOLVE_DISPLACED_BARYCENTRICS)");
                sb.AppendLine("    evalCtx.positionWS = displacedPixelWS;");
                sb.AppendLine("    evalCtx.positionWSDdx = displacedPixelWSDdx;");
                sb.AppendLine("    evalCtx.positionWSDdy = displacedPixelWSDdy;");
                sb.AppendLine("    #else");
                sb.AppendLine("    VividBarycentricDerivatives posWSInterp = InterpolateWithBarycentric(bary, posWS0, posWS1, posWS2);");
                sb.AppendLine("    evalCtx.positionWS = posWSInterp.lambda;");
                sb.AppendLine("    evalCtx.positionWSDdx = posWSInterp.ddx;");
                sb.AppendLine("    evalCtx.positionWSDdy = posWSInterp.ddy;");
                sb.AppendLine("    #endif");
            }
            else
            {
                sb.AppendLine("    VividBarycentricDerivatives posWSInterp = InterpolateWithBarycentric(bary, posWS0, posWS1, posWS2);");
                sb.AppendLine("    VividSlabEvalContext evalCtx;");
                sb.AppendLine("    evalCtx.uv0 = float2(uInterp.x, vInterp.x);");
                sb.AppendLine("    evalCtx.uv0Ddx = float2(uInterp.y, vInterp.y);");
                sb.AppendLine("    evalCtx.uv0Ddy = float2(uInterp.z, vInterp.z);");
                sb.AppendLine("    evalCtx.uv1 = InterpolateWithBarycentricNoDerivatives(bary, vUV1_0, vUV1_1, vUV1_2);");
                sb.AppendLine("    evalCtx.vertexColor = InterpolateWithBarycentricNoDerivatives(bary, vColor0, vColor1, vColor2);");
                sb.AppendLine("    evalCtx.geometryNormalWS = geometryNormalWS;");
                sb.AppendLine("    evalCtx.geometryTangentWS = geometryTangentWS;");
                sb.AppendLine("    evalCtx.positionWS = posWSInterp.lambda;");
                sb.AppendLine("    evalCtx.positionWSDdx = posWSInterp.ddx;");
                sb.AppendLine("    evalCtx.positionWSDdy = posWSInterp.ddy;");
            }
            sb.AppendLine("    evalCtx.positionCS = posCS;");
            sb.AppendLine("    evalCtx.parameterAddress = runtimeHeader.ParameterAddress;");
            sb.AppendLine("    evalCtx.resourceAddress = runtimeHeader.ResourceBindingAddress;");
            sb.AppendLine("    evalCtx.materialIndex = materialIndex;");
            sb.AppendLine("    evalCtx.shellHeight = shellHeight;");
            sb.AppendLine("    evalCtx.shellStep = shellStep;");
            sb.AppendLine("    evalCtx.shellIndex = shellIndex;");
            sb.AppendLine("    evalCtx.shellCount = maxShellCount;");
            sb.AppendLine();
            sb.AppendLine("    #if defined(VIVID_SLAB_MULTI_CLOSURE_OUTPUT)");
            sb.AppendLine("    {");
            sb.AppendLine("        VividSlabMultiClosureOutput mcOutput;");
            sb.AppendLine("        VividSlabEvaluateMultiClosureGraphSurface(evalCtx, mcOutput);");
            sb.AppendLine("        #if defined(VIVID_SLAB_HAS_CUSTOM_POST_MULTI_CLOSURE)");
            sb.AppendLine("            VividSlabPostEvaluateMultiClosure(evalCtx, mcOutput);");
            sb.AppendLine("        #elif defined(VIVID_SLAB_HAS_CUSTOM_POST_SURFACE)");
            sb.AppendLine("            VividSlabPostEvaluateSurface(evalCtx, mcOutput.closures[0], mcOutput.ambientOcclusion);");
            sb.AppendLine("        #endif");
            sb.AppendLine();
            sb.AppendLine("        bool receiveDecals = VIVID_SLAB_EVALUATE_RECEIVE_DECALS(evalCtx);");
            sb.AppendLine("        VividSurfaceSummaryData summary = VividBuildMultiClosureTopLayerSummary(mcOutput, true, receiveDecals);");
            sb.AppendLine("        VividSurfaceSummaryGBufferOutput packedSummary = VividPackSurfaceSummaryGBuffer(summary);");
            sb.AppendLine("        _OutGBuffer0[pixelCoord] = packedSummary.rt0;");
            sb.AppendLine("        _OutGBuffer1[pixelCoord] = packedSummary.rt1;");
            sb.AppendLine("        _OutGBuffer2[pixelCoord] = packedSummary.rt2;");
            sb.AppendLine("        _OutGBuffer3[pixelCoord] = packedSummary.rt3;");
            sb.AppendLine();
            sb.AppendLine("        if (_WriteSubstrateClosureBuffer != 0u)");
            sb.AppendLine("        {");
            sb.AppendLine("            uint headerFlags = receiveDecals ? VIVID_SUBSTRATE_FLAG_RECEIVE_DECALS : 0u;");
            sb.AppendLine("            [unroll]");
            sb.AppendLine("            for (uint ci = 0u; ci < VIVID_SUBSTRATE_MAX_CLOSURES_PER_PIXEL; ++ci)");
            sb.AppendLine("            {");
            sb.AppendLine("                if (ci < mcOutput.closureCount");
            sb.AppendLine("                    && any(mcOutput.closures[ci].core.emissionLuminance * mcOutput.closures[ci].core.emissionColor > 0.0f))");
            sb.AppendLine("                {");
            sb.AppendLine("                    headerFlags |= VIVID_SUBSTRATE_FLAG_HAS_EMISSION;");
            sb.AppendLine("                }");
            sb.AppendLine("            }");
            sb.AppendLine("            VividWriteSubstrateMultiClosure(");
            sb.AppendLine("                _OutSubstrateClosureBuffer,");
            sb.AppendLine("                pixelCoord,");
            sb.AppendLine("                mcOutput.closureCount,");
            sb.AppendLine("                mcOutput.closures,");
            sb.AppendLine("                mcOutput.operators,");
            sb.AppendLine("                headerFlags,");
            sb.AppendLine("                VIVID_SUBSTRATE_MAX_SLICE_COUNT);");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("    #else");
            sb.AppendLine("    {");
            sb.AppendLine("        #if defined(VIVID_SLAB_HAS_CUSTOM_SINGLE_CLOSURE)");
            sb.AppendLine("        if (VividSlabUseCustomClosure(evalCtx))");
            sb.AppendLine("        {");
            sb.AppendLine("            VividSurfaceSummaryData customSummary = VividSlabWriteCustomClosure(");
            sb.AppendLine("                evalCtx, pixelCoord, _OutSubstrateClosureBuffer, _WriteSubstrateClosureBuffer != 0u);");
            sb.AppendLine("            VividSurfaceSummaryGBufferOutput customPacked = VividPackSurfaceSummaryGBuffer(customSummary);");
            sb.AppendLine("            _OutGBuffer0[pixelCoord] = customPacked.rt0;");
            sb.AppendLine("            _OutGBuffer1[pixelCoord] = customPacked.rt1;");
            sb.AppendLine("            _OutGBuffer2[pixelCoord] = customPacked.rt2;");
            sb.AppendLine("            _OutGBuffer3[pixelCoord] = customPacked.rt3;");
            sb.AppendLine("            return;");
            sb.AppendLine("        }");
            sb.AppendLine("        #endif");
            sb.AppendLine();
            sb.AppendLine("        #if defined(VIVID_SLAB_SUPPORTS_HAIR_CLOSURE)");
            sb.AppendLine("        {");
            sb.AppendLine("            VividSubstrateHairInputs hairInputs = VividCreateDefaultSubstrateHairInputs();");
            sb.AppendLine("            float3 hairSummaryNormalWS = evalCtx.geometryNormalWS;");
            sb.AppendLine("            if (VividSlabTryEvaluateHairClosure(evalCtx, hairInputs, hairSummaryNormalWS))");
            sb.AppendLine("            {");
            sb.AppendLine("                bool hairReceiveDecals = VIVID_SLAB_EVALUATE_RECEIVE_DECALS(evalCtx);");
            sb.AppendLine("                VividSurfaceSummaryData hairSummary = VividBuildHairSubstrateTopLayerSummary(hairInputs, hairSummaryNormalWS, true, hairReceiveDecals);");
            sb.AppendLine("                VividSurfaceSummaryGBufferOutput hairPacked = VividPackSurfaceSummaryGBuffer(hairSummary);");
            sb.AppendLine("                _OutGBuffer0[pixelCoord] = hairPacked.rt0;");
            sb.AppendLine("                _OutGBuffer1[pixelCoord] = hairPacked.rt1;");
            sb.AppendLine("                _OutGBuffer2[pixelCoord] = hairPacked.rt2;");
            sb.AppendLine("                _OutGBuffer3[pixelCoord] = hairPacked.rt3;");
            sb.AppendLine("                if (_WriteSubstrateClosureBuffer != 0u)");
            sb.AppendLine("                {");
            sb.AppendLine("                    VividWriteSubstrateHair(_OutSubstrateClosureBuffer, pixelCoord, hairInputs, hairReceiveDecals ? VIVID_SUBSTRATE_FLAG_RECEIVE_DECALS : 0u);");
            sb.AppendLine("                }");
            sb.AppendLine("                return;");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine("        #endif");
            sb.AppendLine();
            sb.AppendLine("        VividOpenPBRV2Inputs v2Inputs;");
            sb.AppendLine("        float ambientOcclusion = 1.0f;");
            sb.AppendLine("        VividSlabEvaluateGraphSurface(evalCtx, v2Inputs, ambientOcclusion);");
            sb.AppendLine("        #if defined(VIVID_SLAB_HAS_CUSTOM_POST_SURFACE)");
            sb.AppendLine("            VividSlabPostEvaluateSurface(evalCtx, v2Inputs, ambientOcclusion);");
            sb.AppendLine("        #endif");
            sb.AppendLine();
            sb.AppendLine("        bool receiveDecals = VIVID_SLAB_EVALUATE_RECEIVE_DECALS(evalCtx);");
            sb.AppendLine("        VividSurfaceSummaryData summary = VividBuildStandardLitSubstrateTopLayerSummary(v2Inputs, ambientOcclusion, true, receiveDecals);");
            sb.AppendLine("        VividSurfaceSummaryGBufferOutput packedSummary = VividPackSurfaceSummaryGBuffer(summary);");
            sb.AppendLine("        _OutGBuffer0[pixelCoord] = packedSummary.rt0;");
            sb.AppendLine("        _OutGBuffer1[pixelCoord] = packedSummary.rt1;");
            sb.AppendLine("        _OutGBuffer2[pixelCoord] = packedSummary.rt2;");
            sb.AppendLine("        _OutGBuffer3[pixelCoord] = packedSummary.rt3;");
            sb.AppendLine();
            sb.AppendLine("        if (_WriteSubstrateClosureBuffer != 0u)");
            sb.AppendLine("        {");
            sb.AppendLine("            uint headerFlags = receiveDecals ? VIVID_SUBSTRATE_FLAG_RECEIVE_DECALS : 0u;");
            sb.AppendLine("            if (any(v2Inputs.core.emissionLuminance * v2Inputs.core.emissionColor > 0.0f))");
            sb.AppendLine("                headerFlags |= VIVID_SUBSTRATE_FLAG_HAS_EMISSION;");
            sb.AppendLine("            #if defined(VIVID_SLAB_THIN_WALLED_TRANSMISSION)");
            sb.AppendLine("                headerFlags |= VIVID_SUBSTRATE_FLAG_THIN_WALLED;");
            sb.AppendLine("            #endif");
            sb.AppendLine("            float3 preSrgbBase = (v2Inputs.core.baseMetalness <= 0.0f && v2Inputs.core.baseWeight >= 1.0f)");
            sb.AppendLine("                ? packedSummary.rt0.rgb");
            sb.AppendLine("                : LinearToSRGB(saturate(v2Inputs.core.baseColor));");
            sb.AppendLine("            float2 preOctNormal = (v2Inputs.hasIndependentCoatNormal != 0u && v2Inputs.coatWeight >= 0.5f)");
            sb.AppendLine("                ? VividEncodeSurfaceSummaryNormal(v2Inputs.core.normalWS)");
            sb.AppendLine("                : packedSummary.rt1.xy;");
            sb.AppendLine("            VividWriteSubstrateOpenPBRV2Single(_OutSubstrateClosureBuffer, pixelCoord, v2Inputs, headerFlags, preSrgbBase, preOctNormal);");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("    #endif");
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>
        /// Generates a standalone, per-material Nanite Tessellation Patch Software Rasterizer
        /// ComputeShader (verbatim UE 5.7.4 <c>NaniteRasterizer.usf</c> PATCHES mode using a
        /// single-pass 64-bit atomic <c>CSTessRaster64</c> kernel).
        /// </summary>
        private static string BuildStandaloneGPUDrivenTessRasterComputeSource(
            string sourceAssetPath,
            string shaderName,
            string reflectedAccessorsBlock,
            string userDisplacementHook,
            string userVertexHook)
        {
            var sb = new StringBuilder(8192);
            sb.AppendLine("// <auto-generated by VividSlabShaderImporter (Nanite Tessellation Patch Rasterizer)>");
            sb.Append("// Source: ").AppendLine(sourceAssetPath);
            sb.Append("// Shader: ").AppendLine(shaderName);
            sb.AppendLine("// Verbatim UE 5.7.4 NaniteRasterizer.usf PATCHES mode using single-pass 64-bit atomic SW raster.");
            sb.AppendLine("#pragma use_dxc");
            sb.AppendLine("#pragma require int64bufferatomics");
            sb.Append("#pragma kernel ").AppendLine(VividSlabProgramDescriptor.DefaultTessRasterKernelName);
            sb.AppendLine("#pragma multi_compile_local _ VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE");
            sb.AppendLine("#pragma multi_compile_local _ VIVID_TESS_DEBUG_MICRO_TRI");
            sb.AppendLine();
            sb.AppendLine("#define VIVID_SLAB_TARGET_VISIBILITY_RASTER 1");
            sb.AppendLine("#define VIVID_SLAB_TARGET_TESS_RASTER 1");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/SurfaceSummaryGBuffer.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividOpenPBROpaqueGBuffer.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSubstrateBuffer.hlsl\"");
            sb.AppendLine("#define VIVIDRP_STANDARD_LIT_TO_OPENPBR_SUBSTRATE_ONLY 1");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividStandardLitToOpenPBR.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividGPUDrivenCommon.hlsl\"");
            sb.AppendLine("#if !defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)");
            sb.AppendLine("    #define VIVID_GPU_DRIVEN_TEXTURE_BACKEND_BINDLESS 1");
            sb.AppendLine("#endif");
            sb.AppendLine("#include_with_pragmas \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividSurfaceSampling.hlsl\"");
            sb.AppendLine("#define VIVID_SLAB_NO_AOT_SURFACE_DISPATCH 1");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividMaterialSurface.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSlabSurfaceContract.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividNaniteTessellation.hlsl\"");
            sb.AppendLine("#include \"Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividSoftwareRaster.hlsl\"");
            sb.AppendLine();
            sb.AppendLine("#define VIVID_TESS_RASTER_GROUP_SIZE 64u");
            sb.AppendLine("#define VIVID_TESS_RASTER_MAX_PATCH_VERTS 192u");
            sb.AppendLine();
            sb.AppendLine("StructuredBuffer<VividMeshletVertex> _SharedVertexBuffer;");
            sb.AppendLine("ByteAddressBuffer _SharedIndexBuffer;");
            sb.AppendLine("StructuredBuffer<VividMeshletRenderRequestPacked> _TessSourceMeshletRequests;");
            sb.AppendLine("StructuredBuffer<VividVisiblePatch> _VisiblePatches;");
            sb.AppendLine("StructuredBuffer<uint> _VisiblePatchesArgs;");
            sb.AppendLine();
            sb.AppendLine("RWStructuredBuffer<uint64_t> _SwVisDepth64Buffer;");
            sb.AppendLine("#if defined(VIVID_TESS_DEBUG_MICRO_TRI)");
            sb.AppendLine("RWStructuredBuffer<uint64_t> _TessDebugMicroTri64Buffer;");
            sb.AppendLine("#endif");
            sb.AppendLine();
            sb.AppendLine("float4 _SwRasterViewportSize;");
            sb.AppendLine("float4x4 _SwRasterViewProjectionMatrix;");
            sb.AppendLine("float _SwProjectionFlipSign;");
            sb.AppendLine("uint _TessMaxVisiblePatches;");
            sb.AppendLine();
            sb.AppendLine(reflectedAccessorsBlock);
            sb.AppendLine();
            sb.AppendLine(userDisplacementHook);
            sb.AppendLine();
            if (!string.IsNullOrEmpty(userVertexHook))
            {
                sb.AppendLine(userVertexHook);
                sb.AppendLine();
            }
            sb.AppendLine("groupshared float3 gs_TessVertScreen[VIVID_TESS_RASTER_MAX_PATCH_VERTS];");
            sb.AppendLine("groupshared uint gs_TessVertValid[VIVID_TESS_RASTER_MAX_PATCH_VERTS];");
            sb.AppendLine();
            sb.AppendLine("uint VividTessPullIndex(const VividDecodedMeshlet meshlet, const uint indexID)");
            sb.AppendLine("{");
            sb.AppendLine("    const uint absoluteIndexID = meshlet.TriangleOffset + indexID;");
            sb.AppendLine("    const uint packedIndices = _SharedIndexBuffer.Load((absoluteIndexID / 4u) * 4u);");
            sb.AppendLine("    const uint shiftAmount = (absoluteIndexID % 4u) * 8u;");
            sb.AppendLine("    return (packedIndices >> shiftAmount) & 0xFFu;");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("[numthreads(VIVID_TESS_RASTER_GROUP_SIZE, 1, 1)]");
            sb.Append("void ").Append(VividSlabProgramDescriptor.DefaultTessRasterKernelName)
                .AppendLine("(uint3 groupId : SV_GroupID, uint groupThreadId : SV_GroupIndex)");
            sb.AppendLine("{");
            sb.AppendLine("    const uint patchIndex = groupId.x;");
            sb.AppendLine("    const uint visiblePatchCount = min(_VisiblePatchesArgs[0], _TessMaxVisiblePatches);");
            sb.AppendLine("    if (patchIndex >= visiblePatchCount)");
            sb.AppendLine("        return;");
            sb.AppendLine();
            sb.AppendLine("    const VividVisiblePatch visiblePatch = _VisiblePatches[patchIndex];");
            sb.AppendLine("    VividSplitPatch splitPatch;");
            sb.AppendLine("    splitPatch.Decode(visiblePatch.Encoded);");
            sb.AppendLine();
            sb.AppendLine("    VividTessellatedPatch tessPatch;");
            sb.AppendLine("    tessPatch.Init(visiblePatch.Pattern, false);");
            sb.AppendLine("    const uint numVerts = min(tessPatch.GetNumVerts(), VIVID_TESS_RASTER_MAX_PATCH_VERTS);");
            sb.AppendLine("    const uint numTris = tessPatch.GetNumTris();");
            sb.AppendLine("    if (numVerts < 3u || numTris == 0u)");
            sb.AppendLine("        return;");
            sb.AppendLine();
            sb.AppendLine("    const VividMeshletRenderRequestPacked renderRequest = _TessSourceMeshletRequests[splitPatch.VisibleRequestIndex];");
            sb.AppendLine("    VividInstanceResolveData instanceData;");
            sb.AppendLine("    if (!TryPullInstanceResolveData(renderRequest.InstanceID_LOD, instanceData))");
            sb.AppendLine("        return;");
            sb.AppendLine();
            sb.AppendLine("    const uint materialIndex = PullInstanceMaterialIndex(renderRequest.InstanceID_LOD);");
            sb.AppendLine("    VividMaterialRuntimeHeader runtimeHeader;");
            sb.AppendLine("    VividMaterialProgramData programData;");
            sb.AppendLine("    if (VividGetMaterialProgramStatus(materialIndex, runtimeHeader, programData) != VIVID_MATERIAL_PROGRAM_KNOWN)");
            sb.AppendLine("        return;");
            sb.AppendLine();
            sb.AppendLine("    const VividDecodedMeshlet meshlet = PullMeshletData(renderRequest.MeshletID);");
            sb.AppendLine("    if (splitPatch.TriIndex >= meshlet.TriangleCount)");
            sb.AppendLine("        return;");
            sb.AppendLine();
            sb.AppendLine("    const uint baseIndex = splitPatch.TriIndex * 3u;");
            sb.AppendLine("    const uint sv0 = meshlet.VertexOffset + VividTessPullIndex(meshlet, baseIndex + 0u);");
            sb.AppendLine("    const uint sv1 = meshlet.VertexOffset + VividTessPullIndex(meshlet, baseIndex + 1u);");
            sb.AppendLine("    const uint sv2 = meshlet.VertexOffset + VividTessPullIndex(meshlet, baseIndex + 2u);");
            sb.AppendLine("    const VividMeshletVertex v0 = _SharedVertexBuffer[sv0];");
            sb.AppendLine("    const VividMeshletVertex v1 = _SharedVertexBuffer[sv1];");
            sb.AppendLine("    const VividMeshletVertex v2 = _SharedVertexBuffer[sv2];");
            sb.AppendLine("    float4 vColor0; float2 vUV1_0; PullMeshletVertexAux(sv0, vColor0, vUV1_0);");
            sb.AppendLine("    float4 vColor1; float2 vUV1_1; PullMeshletVertexAux(sv1, vColor1, vUV1_1);");
            sb.AppendLine("    float4 vColor2; float2 vUV1_2; PullMeshletVertexAux(sv2, vColor2, vUV1_2);");
            sb.AppendLine();
            sb.AppendLine("    const float3 instancePosWS = float3(instanceData.ObjectToWorldMatrix[0][3], instanceData.ObjectToWorldMatrix[1][3], instanceData.ObjectToWorldMatrix[2][3]);");
            sb.AppendLine("    const float3 posOS0 = DecodeVividMeshletPosition(v0);");
            sb.AppendLine("    const float3 posOS1 = DecodeVividMeshletPosition(v1);");
            sb.AppendLine("    const float3 posOS2 = DecodeVividMeshletPosition(v2);");
            sb.AppendLine("    float3 posWS0 = TransformPosition(instanceData.ObjectToWorldMatrix, posOS0);");
            sb.AppendLine("    float3 posWS1 = TransformPosition(instanceData.ObjectToWorldMatrix, posOS1);");
            sb.AppendLine("    float3 posWS2 = TransformPosition(instanceData.ObjectToWorldMatrix, posOS2);");
            sb.AppendLine("    const float3 nOS0 = SafeNormalize(DecodeVividMeshletNormal(v0));");
            sb.AppendLine("    const float3 nOS1 = SafeNormalize(DecodeVividMeshletNormal(v1));");
            sb.AppendLine("    const float3 nOS2 = SafeNormalize(DecodeVividMeshletNormal(v2));");
            sb.AppendLine("    const float3 nWS0 = SafeNormalize(mul(nOS0, (float3x3)instanceData.WorldToObjectMatrix));");
            sb.AppendLine("    const float3 nWS1 = SafeNormalize(mul(nOS1, (float3x3)instanceData.WorldToObjectMatrix));");
            sb.AppendLine("    const float3 nWS2 = SafeNormalize(mul(nOS2, (float3x3)instanceData.WorldToObjectMatrix));");
            sb.AppendLine("    const float2 uv0_0 = DecodeVividMeshletUV(v0);");
            sb.AppendLine("    const float2 uv0_1 = DecodeVividMeshletUV(v1);");
            sb.AppendLine("    const float2 uv0_2 = DecodeVividMeshletUV(v2);");
            sb.AppendLine();
            sb.AppendLine("    #if defined(VIVID_SLAB_HAS_VERTEX_OFFSET)");
            sb.AppendLine("    {");
            sb.AppendLine("        VividSlabVertexContext bctx0 = { posOS0, posWS0, nOS0, nWS0, uv0_0, vUV1_0, vColor0, runtimeHeader.ParameterAddress, runtimeHeader.ResourceBindingAddress, materialIndex, instancePosWS, 0.0f, 1.0f, 0u, 1u };");
            sb.AppendLine("        VividSlabVertexContext bctx1 = { posOS1, posWS1, nOS1, nWS1, uv0_1, vUV1_1, vColor1, runtimeHeader.ParameterAddress, runtimeHeader.ResourceBindingAddress, materialIndex, instancePosWS, 0.0f, 1.0f, 0u, 1u };");
            sb.AppendLine("        VividSlabVertexContext bctx2 = { posOS2, posWS2, nOS2, nWS2, uv0_2, vUV1_2, vColor2, runtimeHeader.ParameterAddress, runtimeHeader.ResourceBindingAddress, materialIndex, instancePosWS, 0.0f, 1.0f, 0u, 1u };");
            sb.AppendLine("        posWS0 += VividSlabEvaluateVertexOffset(bctx0);");
            sb.AppendLine("        posWS1 += VividSlabEvaluateVertexOffset(bctx1);");
            sb.AppendLine("        posWS2 += VividSlabEvaluateVertexOffset(bctx2);");
            sb.AppendLine("    }");
            sb.AppendLine("    #endif");
            sb.AppendLine();
            sb.AppendLine("    // Parallel micro-vertex evaluation (UE 5.7.4 NaniteRasterizer.usf:953-975)");
            sb.AppendLine("    for (uint vertIndex = groupThreadId; vertIndex < numVerts; vertIndex += VIVID_TESS_RASTER_GROUP_SIZE)");
            sb.AppendLine("    {");
            sb.AppendLine("        const float3 localBary = tessPatch.GetVert(vertIndex);");
            sb.AppendLine("        const float3 bary = splitPatch.TransformBarycentrics(localBary);");
            sb.AppendLine();
            sb.AppendLine("        const float3 posOS = posOS0 * bary.x + posOS1 * bary.y + posOS2 * bary.z;");
            sb.AppendLine("        float3 posWS = posWS0 * bary.x + posWS1 * bary.y + posWS2 * bary.z;");
            sb.AppendLine("        const float3 nOS = SafeNormalize(nOS0 * bary.x + nOS1 * bary.y + nOS2 * bary.z);");
            sb.AppendLine("        const float3 nWS = SafeNormalize(nWS0 * bary.x + nWS1 * bary.y + nWS2 * bary.z);");
            sb.AppendLine("        const float2 uv0 = uv0_0 * bary.x + uv0_1 * bary.y + uv0_2 * bary.z;");
            sb.AppendLine("        const float2 uv1 = vUV1_0 * bary.x + vUV1_1 * bary.y + vUV1_2 * bary.z;");
            sb.AppendLine("        const float4 vColor = vColor0 * bary.x + vColor1 * bary.y + vColor2 * bary.z;");
            sb.AppendLine();
            sb.AppendLine("        VividSlabVertexContext vctx = { posOS, posWS, nOS, nWS, uv0, uv1, vColor, runtimeHeader.ParameterAddress, runtimeHeader.ResourceBindingAddress, materialIndex, instancePosWS, 0.0f, 1.0f, 0u, 1u };");
            sb.AppendLine("        const float disp = VividSlabEvaluateDisplacement(vctx);");
            sb.AppendLine("        posWS += nWS * disp;");
            sb.AppendLine();
            sb.AppendLine("        const float4 clip = mul(_SwRasterViewProjectionMatrix, float4(posWS, 1.0f));");
            sb.AppendLine("        const bool valid = clip.w > 1e-5f && clip.z > 0.0f && clip.z < clip.w;");
            sb.AppendLine("        const float invW = valid ? rcp(clip.w) : 0.0f;");
            sb.AppendLine("        float3 ndc = clip.xyz * invW;");
            sb.AppendLine("        #if UNITY_UV_STARTS_AT_TOP");
            sb.AppendLine("        ndc.y = -ndc.y;");
            sb.AppendLine("        #endif");
            sb.AppendLine("        const float2 screenPos = (ndc.xy * 0.5f + 0.5f) * _SwRasterViewportSize.xy;");
            sb.AppendLine("        gs_TessVertScreen[vertIndex] = float3(screenPos, saturate(ndc.z));");
            sb.AppendLine("        gs_TessVertValid[vertIndex] = valid ? 1u : 0u;");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    GroupMemoryBarrierWithGroupSync();");
            sb.AppendLine();
            sb.AppendLine("    const uint resolvedRendererListID = ResolveRendererListID(");
            sb.AppendLine("        instanceData.BaseRendererListID,");
            sb.AppendLine("        instanceData.InstanceFlags,");
            sb.AppendLine("        VIVIDINSTANCEPASSMASK_MAIN);");
            sb.AppendLine("    const uint cullMode = (resolvedRendererListID & VIVIDRENDERERLISTID_CULL_OFF) != 0u");
            sb.AppendLine("        ? 2u");
            sb.AppendLine("        : ((resolvedRendererListID & VIVIDRENDERERLISTID_CULL_FRONT) != 0u ? 1u : 0u);");
            sb.AppendLine("    const int2 viewportSize = int2(_SwRasterViewportSize.xy);");
            sb.AppendLine("    const uint viewportWidth = (uint)viewportSize.x;");
            sb.AppendLine("    const uint packedVis = VividPackSwVisibility32(splitPatch.VisibleRequestIndex, splitPatch.TriIndex);");
            sb.AppendLine();
            sb.AppendLine("    // Parallel micro-triangle rasterization (UE 5.7.4 NaniteRasterizer.usf:978-990)");
            sb.AppendLine("    for (uint triIndex = groupThreadId; triIndex < numTris; triIndex += VIVID_TESS_RASTER_GROUP_SIZE)");
            sb.AppendLine("    {");
            sb.AppendLine("        const uint3 idx = tessPatch.GetIndexes(triIndex);");
            sb.AppendLine("        if (idx.x >= numVerts || idx.y >= numVerts || idx.z >= numVerts)");
            sb.AppendLine("            continue;");
            sb.AppendLine("        if (gs_TessVertValid[idx.x] == 0u || gs_TessVertValid[idx.y] == 0u || gs_TessVertValid[idx.z] == 0u)");
            sb.AppendLine("            continue;");
            sb.AppendLine();
            sb.AppendLine("        float3 tv0, tv1, tv2;");
            sb.AppendLine("        float invDet;");
            sb.AppendLine("        int2 minPx, maxPx;");
            sb.AppendLine("        if (!VividSwSetupTriangle(");
            sb.AppendLine("                gs_TessVertScreen[idx.x],");
            sb.AppendLine("                gs_TessVertScreen[idx.y],");
            sb.AppendLine("                gs_TessVertScreen[idx.z],");
            sb.AppendLine("                cullMode,");
            sb.AppendLine("                _SwProjectionFlipSign,");
            sb.AppendLine("                viewportSize,");
            sb.AppendLine("                tv0,");
            sb.AppendLine("                tv1,");
            sb.AppendLine("                tv2,");
            sb.AppendLine("                invDet,");
            sb.AppendLine("                minPx,");
            sb.AppendLine("                maxPx))");
            sb.AppendLine("        {");
            sb.AppendLine("            continue;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        const bool topLeft12 = VividSwIsTopLeftEdge(tv1.xy, tv2.xy);");
            sb.AppendLine("        const bool topLeft20 = VividSwIsTopLeftEdge(tv2.xy, tv0.xy);");
            sb.AppendLine("        const bool topLeft01 = VividSwIsTopLeftEdge(tv0.xy, tv1.xy);");
            sb.AppendLine("        const float2 e12 = tv2.xy - tv1.xy;");
            sb.AppendLine("        const float2 e20 = tv0.xy - tv2.xy;");
            sb.AppendLine("        const float2 e01 = tv1.xy - tv0.xy;");
            sb.AppendLine();
            sb.AppendLine("        #if defined(VIVID_TESS_DEBUG_MICRO_TRI)");
            sb.AppendLine("        uint debugSeed = renderRequest.MeshletID * 747796405u");
            sb.AppendLine("            + splitPatch.TriIndex * 2891336453u");
            sb.AppendLine("            + 277803737u;");
            sb.AppendLine("        debugSeed ^= visiblePatch.Encoded.y * 0x9E3779B9u;");
            sb.AppendLine("        debugSeed ^= (visiblePatch.Encoded.z * 0x85EBCA6Bu) ^ (visiblePatch.Encoded.w * 0xC2B2AE35u);");
            sb.AppendLine("        debugSeed ^= debugSeed >> 16u;");
            sb.AppendLine("        debugSeed *= 0x85EBCA6Bu;");
            sb.AppendLine("        const uint debugPatchHash = (debugSeed >> 9u) & 0x7FFFFFu;");
            sb.AppendLine("        const uint packedDebugMicroTri = (debugPatchHash << 9u) | ((triIndex & 0xFFu) << 1u) | 1u;");
            sb.AppendLine("        #endif");
            sb.AppendLine();
            sb.AppendLine("        [loop]");
            sb.AppendLine("        for (int py = minPx.y; py <= maxPx.y; ++py)");
            sb.AppendLine("        {");
            sb.AppendLine("            const float cy = (float)py + 0.5f;");
            sb.AppendLine("            [loop]");
            sb.AppendLine("            for (int px = minPx.x; px <= maxPx.x; ++px)");
            sb.AppendLine("            {");
            sb.AppendLine("                const float2 p = float2((float)px + 0.5f, cy);");
            sb.AppendLine("                const float w0 = e12.x * (p.y - tv1.y) - e12.y * (p.x - tv1.x);");
            sb.AppendLine("                const float w1 = e20.x * (p.y - tv2.y) - e20.y * (p.x - tv2.x);");
            sb.AppendLine("                const float w2 = e01.x * (p.y - tv0.y) - e01.y * (p.x - tv0.x);");
            sb.AppendLine("                const bool inside =");
            sb.AppendLine("                    (w0 > 0.0f || (w0 == 0.0f && topLeft12))");
            sb.AppendLine("                    && (w1 > 0.0f || (w1 == 0.0f && topLeft20))");
            sb.AppendLine("                    && (w2 > 0.0f || (w2 == 0.0f && topLeft01));");
            sb.AppendLine("                if (!inside)");
            sb.AppendLine("                    continue;");
            sb.AppendLine();
            sb.AppendLine("                const float z = saturate((w0 * tv0.z + w1 * tv1.z + w2 * tv2.z) * invDet);");
            sb.AppendLine("                const uint depthBits = asuint(z);");
            sb.AppendLine("                const uint pixelIndex = (uint)py * viewportWidth + (uint)px;");
            sb.AppendLine("                const uint64_t packed64 = (uint64_t(depthBits) << 32) | uint64_t(packedVis);");
            sb.AppendLine("                if (packed64 > _SwVisDepth64Buffer[pixelIndex])");
            sb.AppendLine("                    InterlockedMax(_SwVisDepth64Buffer[pixelIndex], packed64);");
            sb.AppendLine("                #if defined(VIVID_TESS_DEBUG_MICRO_TRI)");
            sb.AppendLine("                const uint64_t debug64 = (uint64_t(depthBits) << 32) | uint64_t(packedDebugMicroTri);");
            sb.AppendLine("                if (debug64 > _TessDebugMicroTri64Buffer[pixelIndex])");
            sb.AppendLine("                    InterlockedMax(_TessDebugMicroTri64Buffer[pixelIndex], debug64);");
            sb.AppendLine("                #endif");
            sb.AppendLine("            }");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        private static string ReplaceTokenWithLineAnchor(
            string text,
            string token,
            string replacement,
            string sourcePath)
        {
            int index = text.IndexOf(token, StringComparison.Ordinal);
            if (index < 0)
                return text;

            var sb = new StringBuilder(text.Length + replacement.Length + 64);
            int searchStart = 0;
            while (index >= 0)
            {
                sb.Append(text, searchStart, index - searchStart);
                int lineAfterToken = CountLines(text, 0, index + token.Length) + 1;
                sb.AppendLine(replacement);
                sb.Append("#line ")
                    .Append(lineAfterToken.ToString(CultureInfo.InvariantCulture))
                    .Append(" \"")
                    .Append(sourcePath)
                    .AppendLine("\"");
                searchStart = index + token.Length;
                index = text.IndexOf(token, searchStart, StringComparison.Ordinal);
            }

            sb.Append(text, searchStart, text.Length - searchStart);
            return sb.ToString();
        }

        private static int CountLines(string text, int start, int length)
        {
            int count = 0;
            int end = Math.Min(text.Length, start + length);
            for (int i = start; i < end; i++)
            {
                if (text[i] == '\n')
                    count++;
            }
            return count;
        }

        private static bool HasErrorDiagnostics(List<string> diagnostics)
        {
            for (int i = 0; i < diagnostics.Count; i++)
            {
                if (diagnostics[i].StartsWith("SLAB-E", StringComparison.Ordinal)
                    || diagnostics[i].StartsWith("MAT-", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static string NormalizeLineEndings(string value)
        {
            return string.IsNullOrEmpty(value)
                ? string.Empty
                : value.Replace("\r\n", "\n").Replace("\r", "\n");
        }

        private static uint ComputeFnv1a32(string a, string b, string c = null)
        {
            unchecked
            {
                uint hash = 2166136261u;
                HashString(ref hash, a);
                hash ^= 0xFFu;
                hash *= 16777619u;
                HashString(ref hash, b);
                if (!string.IsNullOrEmpty(c))
                {
                    hash ^= 0xFEu;
                    hash *= 16777619u;
                    HashString(ref hash, c);
                }
                return hash == 0u ? 1u : hash;
            }
        }

        private static void HashString(ref uint hash, string text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            unchecked
            {
                for (int i = 0; i < text.Length; i++)
                {
                    hash ^= text[i];
                    hash *= 16777619u;
                }
            }
        }
    }
}
