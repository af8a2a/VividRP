using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Editor.RenderGraph;
using VividRP.Runtime;
using VividRP.Runtime.Particle;
using VividRP.Runtime.SubSystem.Decal;
using Object = UnityEngine.Object;

namespace VividRP.Editor
{
    /// <summary>
    /// Lightweight, non-destructive Editor smoke checks invoked via Unity CLI (<c>vivid_smoke</c>)
    /// to replace brittle low-value unit tests (PassNode boilerplate, Volume/Inspector wiring,
    /// shader import checks, and simple component registration checks).
    /// </summary>
    public static class VividSmokeChecks
    {
        [Serializable]
        private sealed class Request
        {
            public string action = "all";
        }

        [Serializable]
        public sealed class CheckResult
        {
            public string name;
            public bool ok;
            public int checkedCount;
            public double durationMs;
            public List<string> failures = new List<string>();
        }

        [Serializable]
        public sealed class Report
        {
            public int schemaVersion = 1;
            public bool ok;
            public string action;
            public double durationMs;
            public int passed;
            public int failed;
            public List<CheckResult> checks = new List<CheckResult>();
        }

        private const int MaxFailuresPerCheck = 32;

        public static string Execute(string requestOrAction = "all")
        {
            string action = ParseAction(requestOrAction);
            var totalStopwatch = Stopwatch.StartNew();
            var report = new Report { action = action };

            switch (action)
            {
                case "all":
                    report.checks.Add(RunTimed("rendergraphs", CheckRenderGraphs));
                    report.checks.Add(RunTimed("editors", CheckEditorsAndDebugUI));
                    report.checks.Add(RunTimed("resources", CheckPipelineResources));
                    report.checks.Add(RunTimed("subsystems", CheckSubsystemWiring));
                    break;
                case "rendergraphs":
                    report.checks.Add(RunTimed("rendergraphs", CheckRenderGraphs));
                    break;
                case "editors":
                    report.checks.Add(RunTimed("editors", CheckEditorsAndDebugUI));
                    break;
                case "resources":
                    report.checks.Add(RunTimed("resources", CheckPipelineResources));
                    break;
                case "subsystems":
                    report.checks.Add(RunTimed("subsystems", CheckSubsystemWiring));
                    break;
                default:
                    var invalid = new CheckResult { name = "request", ok = false };
                    invalid.failures.Add(
                        $"Unknown action '{action}'. Expected one of: all, rendergraphs, editors, resources, subsystems.");
                    report.checks.Add(invalid);
                    break;
            }

            totalStopwatch.Stop();
            report.durationMs = Math.Round(totalStopwatch.Elapsed.TotalMilliseconds, 2);

            for (int i = 0; i < report.checks.Count; i++)
            {
                if (report.checks[i].ok)
                    report.passed++;
                else
                    report.failed++;
            }

            report.ok = report.failed == 0 && report.passed > 0;
            return JsonUtility.ToJson(report);
        }

        private static string ParseAction(string requestOrAction)
        {
            if (string.IsNullOrWhiteSpace(requestOrAction))
                return "all";

            string trimmed = requestOrAction.Trim();
            if (trimmed.StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    var req = JsonUtility.FromJson<Request>(trimmed);
                    if (req != null && !string.IsNullOrWhiteSpace(req.action))
                        return req.action.Trim().ToLowerInvariant();
                }
                catch
                {
                    return trimmed.ToLowerInvariant();
                }

                return "all";
            }

            return trimmed.ToLowerInvariant();
        }

        private static CheckResult RunTimed(string name, Action<CheckResult> body)
        {
            var result = new CheckResult { name = name };
            var sw = Stopwatch.StartNew();
            try
            {
                body(result);
            }
            catch (Exception ex)
            {
                AddFailure(result, $"Unhandled exception: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                sw.Stop();
                result.durationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
                result.ok = result.failures.Count == 0;
            }

            return result;
        }

        private static void AddFailure(CheckResult result, string message)
        {
            if (result.failures.Count < MaxFailuresPerCheck)
                result.failures.Add(message);
        }

        private static void CheckRenderGraphs(CheckResult result)
        {
            RenderPassNodeRegistry.Rebuild();

            Assembly runtimeAssembly = typeof(IRenderPass).Assembly;
            Type[] runtimeTypes = GetLoadableTypes(runtimeAssembly);
            for (int i = 0; i < runtimeTypes.Length; i++)
            {
                Type type = runtimeTypes[i];
                if (!IsEligibleGeneratedPassType(type))
                    continue;

                result.checkedCount++;
                Type nodeType = RenderPassNodeRegistry.GetNodeType(type);
                if (nodeType == null)
                {
                    AddFailure(result, $"Missing generated RenderPassNode for eligible pass '{type.FullName}'.");
                    continue;
                }

                Type roundTrip = RenderPassNodeRegistry.GetPassType(nodeType);
                if (roundTrip != type)
                {
                    AddFailure(
                        result,
                        $"RenderPassNodeRegistry round-trip mismatch for '{type.FullName}' -> '{nodeType.FullName}' -> '{roundTrip?.FullName ?? "<null>"}'.");
                }
            }

            string[] graphGuids = AssetDatabase.FindAssets("t:RenderGraphData");
            for (int i = 0; i < graphGuids.Length; i++)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(graphGuids[i]);
                if (string.IsNullOrEmpty(assetPath))
                    continue;

                result.checkedCount++;
                var graphData = AssetDatabase.LoadAssetAtPath<RenderGraphData>(assetPath);
                if (graphData == null)
                {
                    AddFailure(result, $"Failed to load RenderGraphData at '{assetPath}'.");
                    continue;
                }

                List<RenderGraphPassDefinition> passes = graphData.Passes;
                if (passes == null)
                    continue;

                for (int p = 0; p < passes.Count; p++)
                {
                    RenderGraphPassDefinition passDef = passes[p];
                    if (passDef == null || string.IsNullOrEmpty(passDef.PassType))
                    {
                        AddFailure(result, $"RenderGraph '{assetPath}' pass[{p}] has an empty PassType.");
                        continue;
                    }

                    Type resolved = ResolvePassType(passDef.PassType, runtimeAssembly);
                    if (resolved == null || !typeof(IRenderPass).IsAssignableFrom(resolved))
                    {
                        AddFailure(
                            result,
                            $"RenderGraph '{assetPath}' pass[{p}] failed to resolve IRenderPass '{passDef.PassType}'.");
                    }
                }
            }
        }

        private static bool IsEligibleGeneratedPassType(Type type)
        {
            if (type == null || !type.IsClass || type.IsAbstract || type.IsGenericType || type.IsGenericTypeDefinition)
                return false;

            if (type.IsNested && !type.IsNestedPublic && !type.IsNestedAssembly && !type.IsNestedFamORAssem)
                return false;

            if (type.GetCustomAttribute<ObsoleteAttribute>(inherit: false) != null)
                return false;

            if (!typeof(IRenderPass).IsAssignableFrom(type))
                return false;

            return type.GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null) != null;
        }

        private static Type ResolvePassType(string passTypeName, Assembly runtimeAssembly)
        {
            Type resolved = Type.GetType(passTypeName, throwOnError: false);
            if (resolved != null)
                return resolved;

            int commaIndex = passTypeName.IndexOf(',');
            string shortName = commaIndex >= 0 ? passTypeName.Substring(0, commaIndex).Trim() : passTypeName.Trim();
            return runtimeAssembly.GetType(shortName, throwOnError: false);
        }

        private static void CheckEditorsAndDebugUI(CheckResult result)
        {
            // 1. VividRenderPipelineAsset custom inspector
            CheckObjectEditor<VividRenderPipelineAsset>(result);

            // 2. All concrete VolumeComponents in VividRP.Runtime
            Assembly runtimeAssembly = typeof(VividRenderPipelineAsset).Assembly;
            Type[] runtimeTypes = GetLoadableTypes(runtimeAssembly);
            for (int i = 0; i < runtimeTypes.Length; i++)
            {
                Type type = runtimeTypes[i];
                if (type == null || !type.IsClass || type.IsAbstract || type.IsGenericType)
                    continue;
                if (!typeof(VolumeComponent).IsAssignableFrom(type))
                    continue;
                if (type.GetCustomAttribute<ObsoleteAttribute>(inherit: false) != null)
                    continue;

                result.checkedCount++;
                ScriptableObject instance = null;
                UnityEditor.Editor editor = null;
                try
                {
                    instance = ScriptableObject.CreateInstance(type);
                    if (instance == null)
                    {
                        AddFailure(result, $"Failed to instantiate VolumeComponent '{type.FullName}'.");
                        continue;
                    }

                    instance.hideFlags = HideFlags.HideAndDontSave;
                    editor = UnityEditor.Editor.CreateEditor(instance);
                    if (editor == null)
                        AddFailure(result, $"Editor.CreateEditor returned null for VolumeComponent '{type.FullName}'.");
                }
                catch (Exception ex)
                {
                    AddFailure(result, $"VolumeComponent editor failed for '{type.FullName}': {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    if (editor != null)
                        Object.DestroyImmediate(editor);
                    if (instance != null)
                        Object.DestroyImmediate(instance);
                }
            }

            // 3. Rendering Debugger UI registration (non-destructive)
            result.checkedCount++;
            DebugDisplaySettingsUI debugUI = null;
            try
            {
                debugUI = new DebugDisplaySettingsUI();
                debugUI.RegisterDebug(VividRenderingDebugDisplaySettings.Instance);
                MethodInfo initMethod = typeof(DebugDisplaySettingsUI).GetMethod(
                    "InitializeDebugUI",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (initMethod != null)
                {
                    initMethod.Invoke(debugUI, null);
                    if (DebugManager.instance.GetItem("Rendering -> VividRP Debug") == null)
                        AddFailure(result, "DebugManager did not expose 'Rendering -> VividRP Debug' panel.");
                }
            }
            catch (Exception ex)
            {
                AddFailure(result, $"DebugDisplaySettingsUI registration failed: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                debugUI?.UnregisterDebug();
            }
        }

        private static void CheckObjectEditor<T>(CheckResult result) where T : ScriptableObject
        {
            result.checkedCount++;
            T instance = null;
            UnityEditor.Editor editor = null;
            try
            {
                instance = ScriptableObject.CreateInstance<T>();
                instance.hideFlags = HideFlags.HideAndDontSave;
                editor = UnityEditor.Editor.CreateEditor(instance);
                if (editor == null)
                    AddFailure(result, $"Editor.CreateEditor returned null for '{typeof(T).FullName}'.");
            }
            catch (Exception ex)
            {
                AddFailure(result, $"Editor creation failed for '{typeof(T).FullName}': {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                if (editor != null)
                    Object.DestroyImmediate(editor);
                if (instance != null)
                    Object.DestroyImmediate(instance);
            }
        }

        private static void CheckPipelineResources(CheckResult result)
        {
            string[] containerGuids = AssetDatabase.FindAssets("t:PipelineResourcesContainer");
            if (containerGuids.Length == 0)
            {
                AddFailure(result, "No PipelineResourcesContainer asset found in AssetDatabase.");
                return;
            }

            for (int c = 0; c < containerGuids.Length; c++)
            {
                string path = AssetDatabase.GUIDToAssetPath(containerGuids[c]);
                var container = AssetDatabase.LoadAssetAtPath<PipelineResourcesContainer>(path);
                if (container == null)
                {
                    AddFailure(result, $"Failed to load PipelineResourcesContainer at '{path}'.");
                    continue;
                }

                List<ResourceEntry> entries = container.Entries;
                if (entries == null || entries.Count == 0)
                {
                    AddFailure(result, $"PipelineResourcesContainer '{path}' has no entries.");
                    continue;
                }

                for (int i = 0; i < entries.Count; i++)
                {
                    ResourceEntry entry = entries[i];
                    result.checkedCount++;
                    if (entry == null || entry.ResourceObject == null)
                    {
                        AddFailure(result, $"Missing resource object for entry '{entry?.ResourceName ?? $"[{i}]"}' in '{path}'.");
                        continue;
                    }

                    if (entry.ResourceObject is Shader shader)
                    {
                        ShaderMessage[] messages = ShaderUtil.GetShaderMessages(shader);
                        for (int m = 0; m < messages.Length; m++)
                        {
                            ShaderMessage msg = messages[m];
                            if (!string.Equals(msg.severity.ToString(), "Error", StringComparison.OrdinalIgnoreCase))
                                continue;
                            if (IsIgnoredD3D11UavLimitMessage(msg.message))
                                continue;

                            AddFailure(result, $"Shader error in '{shader.name}' ({msg.file}:{msg.line}): {msg.message}");
                        }
                    }
                }
            }
        }

        private static bool IsIgnoredD3D11UavLimitMessage(string message)
        {
            if (string.IsNullOrEmpty(message))
                return false;

            return message.IndexOf("UAV", StringComparison.OrdinalIgnoreCase) >= 0
                && (message.IndexOf("d3d11", StringComparison.OrdinalIgnoreCase) >= 0
                    || message.IndexOf("8", StringComparison.Ordinal) >= 0
                    || message.IndexOf("maximum", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static void CheckSubsystemWiring(CheckResult result)
        {
            GameObject tempRoot = new GameObject("VividSmokeCheck_Temp")
            {
                hideFlags = HideFlags.HideAndDontSave,
            };

            try
            {
                // Camera + VividAdditionalCameraData
                result.checkedCount++;
                var camera = tempRoot.AddComponent<Camera>();
                var cameraData = camera.GetVividAdditionalCameraData();
                if (cameraData == null)
                    AddFailure(result, "Camera.GetVividAdditionalCameraData() returned null.");

                // Light + VividAdditionalLightData
                result.checkedCount++;
                var light = tempRoot.AddComponent<Light>();
                var lightData = light.GetVividAdditionalLightData();
                if (lightData == null)
                    AddFailure(result, "Light.GetVividAdditionalLightData() returned null.");

                // ReflectionProbe + VividAdditionalReflectionData
                result.checkedCount++;
                var probe = tempRoot.AddComponent<ReflectionProbe>();
                var probeData = probe.GetVividAdditionalReflectionData();
                if (probeData == null)
                    AddFailure(result, "ReflectionProbe.GetVividAdditionalReflectionData() returned null.");

                // DecalProjector non-destructive registration (never Deinitialize a live Editor session)
                result.checkedCount++;
                var projector = tempRoot.AddComponent<DecalProjector>();
                if (projector == null || !DecalSystem.IsInitialized)
                    AddFailure(result, "Adding DecalProjector failed to ensure DecalSystem.IsInitialized.");
                else
                    DecalSystem.Unregister(projector);

                // VividParticleSystem non-destructive subsystem wiring check
                result.checkedCount++;
                var particleSystem = tempRoot.AddComponent<VividParticleSystem>();
                if (particleSystem == null || particleSystem.main == null || particleSystem.rendererModule == null)
                    AddFailure(result, "Adding VividParticleSystem failed to initialize required particle modules.");
                else if (VividParticleResources.ResolveParticleUnlitShader() == null)
                    AddFailure(result, "VividParticleResources.ResolveParticleUnlitShader() returned null.");
            }
            finally
            {
                Object.DestroyImmediate(tempRoot);
            }
        }

        private static Type[] GetLoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types ?? Array.Empty<Type>();
            }
        }
    }
}
