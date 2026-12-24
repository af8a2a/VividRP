using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor.TerrainTools
{
    [CustomEditor(typeof(VividTerrain))]
    internal sealed class VividTerrainEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var terrain = (VividTerrain) target;
            bool hasSourceTerrain = terrain.HasSourceTerrain;

            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Data"));

            SerializedProperty disableGpuDrivenProp = serializedObject.FindProperty("m_DisableGPUDrivenRendering");
            bool enableGpuDriven = EditorGUILayout.Toggle("Use GPUDriven Rendering", !disableGpuDrivenProp.boolValue);
            if (enableGpuDriven == disableGpuDrivenProp.boolValue)
            {
                disableGpuDrivenProp.boolValue = !enableGpuDriven;
            }

            if (hasSourceTerrain)
            {
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.EnumPopup("Shadow Casting Mode (From Terrain)", terrain.ShadowCastingMode);
                    EditorGUILayout.IntField("Rendering Layer Mask (From Terrain)", (int) terrain.RenderingLayerMask);
                }
            }
            else
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_ShadowCastingMode"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_RenderingLayerMask"));
            }

            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_ReceiveShadows"));

            SerializedProperty enableTessProp = serializedObject.FindProperty("m_EnableNaniteTessellation");
            EditorGUILayout.Space(4.0f);
            EditorGUILayout.PropertyField(
                enableTessProp,
                new GUIContent(
                    "Enable Nanite Tessellation",
                    "Subdivide GPUDriven terrain meshlets into micro-triangles and displace along terrain normals using MaskMap.B height."));
            if (enableTessProp.boolValue)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    EditorGUILayout.PropertyField(
                        serializedObject.FindProperty("m_DisplacementMagnitude"),
                        new GUIContent("Displacement Magnitude (m)"));
                    EditorGUILayout.PropertyField(
                        serializedObject.FindProperty("m_DisplacementMidLevel"),
                        new GUIContent("Displacement Mid-Level"));
                    EditorGUILayout.PropertyField(
                        serializedObject.FindProperty("m_DisplacementMipLevel"),
                        new GUIContent("Height Mip Bias"));
                    EditorGUILayout.PropertyField(
                        serializedObject.FindProperty("m_DisplacementFadeDistance"),
                        new GUIContent("Fade Distance (m)"));
                    EditorGUILayout.PropertyField(
                        serializedObject.FindProperty("m_TessellationDensity"),
                        new GUIContent(
                            "Subdivision Density",
                            "Multiplier on micro-triangle subdivision density relative to global TessellationPixelsPerEdge (higher = finer micro-triangles)."));
                    EditorGUILayout.PropertyField(
                        serializedObject.FindProperty("m_InvertDisplacementHeight"),
                        new GUIContent(
                            "Invert Height (1 - Mask.B)",
                            "Invert MaskMap.B when the texture stores an inverted Detail/Cavity mask (e.g. pebbles=0, flat sand=1) instead of upward height."));
                }
            }

            serializedObject.ApplyModifiedProperties();

            DrawRebuildActions(terrain);
            if (hasSourceTerrain)
            {
                DrawEditorWorkflowOptions();
            }
            DrawRenderModeStatus(terrain);

            if (terrain.Data == null)
            {
                EditorGUILayout.HelpBox(
                    hasSourceTerrain
                        ? "Click 'Bake VividTerrain Data' to generate GPUDriven terrain chunks while keeping built-in Unity Terrain editing active."
                        : "Assign a baked VividTerrainData asset, or use 'Enable VividTerrain (In-Place)' on a Unity Terrain component.",
                    MessageType.Info
                );
                return;
            }

            VividTerrainData data = terrain.Data;
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.IntField("Heightmap Resolution", data.SourceHeightmapResolution);
                EditorGUILayout.Vector3Field("Terrain Size", data.Size);
                EditorGUILayout.Vector2IntField("Chunk Grid", data.ChunkGridSize);
                EditorGUILayout.IntField("Geometry Chunks", data.GeometryChunkCount);
                EditorGUILayout.IntField("Baked LOD Limit", data.BakeSettings.MaxMeshLODLevelCount);
                Vector2Int lodRange = data.GeometryChunkLODRange;
                EditorGUILayout.TextField(
                    "Chunk LOD Range",
                    lodRange == Vector2Int.zero ? "No geometry" : $"{lodRange.x}..{lodRange.y}"
                );
                EditorGUILayout.IntField("Surface Layers", data.Layers.Count);
                EditorGUILayout.IntField("Control Maps", data.ControlMaps.Count);
                EditorGUILayout.ObjectField(
                    "Normalized Height",
                    data.NormalizedHeightTexture,
                    typeof(Texture2D),
                    allowSceneObjects: false);
                EditorGUILayout.TextField(
                    "Geometry Hash",
                    FormatShortHash(data.GeometryContentHash));
                EditorGUILayout.TextField(
                    "Surface Hash",
                    FormatShortHash(data.SurfaceContentHash));
            }

            if (!terrain.TryValidateData(out string validationReason))
            {
                EditorGUILayout.HelpBox(
                    $"This terrain cannot enter the GPUDriven scene: {validationReason}",
                    MessageType.Error
                );
                return;
            }

            if (data.Layers.Count > VividTerrainData.MaximumSurfaceLayerCount)
            {
                EditorGUILayout.HelpBox(
                    $"GPUDriven terrain supports the first {VividTerrainData.MaximumSurfaceLayerCount} surface layers. "
                    + $"This asset contains {data.Layers.Count}; additional layers are ignored.",
                    MessageType.Warning
                );
            }
            else if (!data.HasCompleteControlMapData)
            {
                EditorGUILayout.HelpBox(
                    "This baked asset does not contain all required control maps. Rebuild it to enable multi-layer blending; until then the first layer is used.",
                    MessageType.Warning
                );
            }
            else if (terrain.IsUsingGPUDrivenRendering)
            {
                EditorGUILayout.HelpBox(
                    data.SupportedSurfaceLayerCount > 1
                        ? $"GPUDriven terrain LOD rendering is active with control-map blending across {data.SupportedSurfaceLayerCount} layers."
                        : "GPUDriven terrain rendering is active. Terrain chunks use the shared meshlet LOD selection, culling, visibility buffer, shadow, and texture backend paths.",
                    MessageType.Info
                );
            }

            if (!data.TryValidateRuntimeDecalProjection(out string decalProjectionReason))
            {
                EditorGUILayout.HelpBox(
                    $"Terrain RVT decals are unavailable: {decalProjectionReason}",
                    MessageType.Warning);
            }
        }

        private static void DrawRebuildActions(VividTerrain terrain)
        {
            bool canRebuild = VividTerrainConversionUtility.CanRebuildTerrain(terrain, out string cannotRebuildReason);
            bool hasExistingData = terrain.Data != null;

            EditorGUILayout.Space(4.0f);
            using (new EditorGUI.DisabledScope(!canRebuild || EditorApplication.isCompiling))
            {
                if (!hasExistingData)
                {
                    if (GUILayout.Button("Bake VividTerrain Data"))
                    {
                        VividTerrainConversionUtility.Result result = VividTerrainConversionUtility.RebuildTerrain(terrain);
                        Debug.Log(
                            $"[VividRP] Baked VividTerrain '{result.Component.name}' ({result.Data.GeometryChunkCount}/{result.Data.Chunks.Count} chunks) at '{result.AssetPath}'.",
                            result.Component
                        );
                    }
                }
                else
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUI.DisabledScope(!terrain.IsBakedDataOutdated))
                        {
                            if (GUILayout.Button("Build Dirty Data"))
                            {
                                VividTerrainConversionUtility.IncrementalResult result =
                                    VividTerrainConversionUtility.RebuildTerrainIncremental(terrain, forceFullRebuild: false);
                                Debug.Log(
                                    $"[VividRP] Incrementally rebuilt VividTerrain '{result.Component.name}': "
                                    + $"{result.RebuiltChunkCount} chunk(s) rebuilt, {result.ReusedChunkCount} reused, "
                                    + $"surface refreshed = {result.RebuiltSurface}.",
                                    result.Component
                                );
                            }
                        }

                        if (GUILayout.Button("Rebuild All"))
                        {
                            VividTerrainConversionUtility.IncrementalResult result =
                                VividTerrainConversionUtility.RebuildTerrainIncremental(terrain, forceFullRebuild: true);
                            Debug.Log(
                                $"[VividRP] Fully rebuilt VividTerrain '{result.Component.name}' ({result.Data.GeometryChunkCount}/{result.Data.Chunks.Count} chunks) at '{result.AssetPath}'.",
                                result.Component
                            );
                        }
                    }
                }
            }

            if (!canRebuild && !string.IsNullOrEmpty(cannotRebuildReason))
            {
                EditorGUILayout.HelpBox(cannotRebuildReason, MessageType.Warning);
            }
        }

        private static void DrawEditorWorkflowOptions()
        {
            EditorGUILayout.Space(4.0f);
            bool liveAlphamapPreview = VividTerrainEditorSyncManager.LiveAlphamapPreviewEnabled;
            bool nextLiveAlphamapPreview = EditorGUILayout.Toggle(
                new GUIContent(
                    "Live Alphamap Preview",
                    "Sample TerrainData.alphamapTextures directly in GPUDriven mode while painting splatmaps, avoiding built-in Terrain fallback."),
                liveAlphamapPreview);
            if (nextLiveAlphamapPreview != liveAlphamapPreview)
            {
                VividTerrainEditorSyncManager.LiveAlphamapPreviewEnabled = nextLiveAlphamapPreview;
            }

            bool autoAsyncRebuild = VividTerrainAsyncRebuildManager.AutoAsyncRebuildEnabled;
            bool nextAutoAsyncRebuild = EditorGUILayout.Toggle(
                new GUIContent(
                    "Auto Async Geometry Rebuild",
                    "Automatically rebuild dirty terrain chunks on a background thread after sculpting pauses."),
                autoAsyncRebuild);
            if (nextAutoAsyncRebuild != autoAsyncRebuild)
            {
                VividTerrainAsyncRebuildManager.AutoAsyncRebuildEnabled = nextAutoAsyncRebuild;
            }

            if (nextAutoAsyncRebuild)
            {
                float debounce = VividTerrainAsyncRebuildManager.DebounceSeconds;
                float nextDebounce = EditorGUILayout.Slider("Async Debounce (s)", debounce, 0.05f, 2.0f);
                if (!Mathf.Approximately(nextDebounce, debounce))
                {
                    VividTerrainAsyncRebuildManager.DebounceSeconds = nextDebounce;
                }
            }
        }

        private static void DrawRenderModeStatus(VividTerrain terrain)
        {
            if (terrain.IsUsingLiveAlphamapPreview)
            {
                EditorGUILayout.HelpBox(
                    "Live GPUDriven alphamap preview is active (sampling TerrainData.alphamapTextures directly). "
                    + "Click 'Build Dirty Data' or save the scene to bake updated offline Control / Composite Virtual Textures.",
                    MessageType.Info
                );
                return;
            }

            if (VividTerrainAsyncRebuildManager.HasPendingOrInFlightWork(terrain))
            {
                EditorGUILayout.HelpBox(
                    "Background async geometry rebuild is scheduled/running. Built-in Terrain remains active until the updated chunks commit.",
                    MessageType.Info
                );
                return;
            }

            if (terrain.IsBakedDataOutdated)
            {
                string scopeSummary = FormatOutdatedScope(terrain);
                string fallbackDetail = terrain.HasSourceTerrain
                    ? "Built-in Unity Terrain rendering is active for live editing. Click 'Build Dirty Data' to incrementally refresh and return to GPUDriven rendering."
                    : "Baked data is marked outdated. Click 'Build Dirty Data' to refresh it.";
                EditorGUILayout.HelpBox(
                    $"VividTerrain data is out of date [{scopeSummary}] ({terrain.OutdatedReason}). {fallbackDetail}",
                    MessageType.Warning
                );
                return;
            }

            if (!terrain.UseGPUDrivenRendering)
            {
                EditorGUILayout.HelpBox(
                    terrain.HasSourceTerrain
                        ? "GPUDriven rendering is disabled. Built-in Unity Terrain heightmap rendering is active."
                        : "GPUDriven rendering is disabled on this standalone VividTerrain.",
                    MessageType.Info
                );
                return;
            }

            if (terrain.HasSourceTerrain && terrain.IsUsingGPUDrivenRendering)
            {
                EditorGUILayout.HelpBox(
                    "Coexisting with Unity Terrain: GPUDriven renders the heightmap while built-in Terrain tools, collider, and trees/details remain active. Sculpting or painting automatically switches back to live Unity Terrain.",
                    MessageType.Info
                );
            }
        }

        private static string FormatOutdatedScope(VividTerrain terrain)
        {
            bool geometry = terrain.IsGeometryOutdated;
            bool surface = terrain.IsSurfaceOutdated;
            string geometryPart = string.Empty;
            if (geometry)
            {
                int totalChunks = terrain.Data != null ? terrain.Data.Chunks.Count : 0;
                geometryPart = terrain.AllGeometryChunksDirty
                    ? "Geometry: all chunks"
                    : totalChunks > 0
                        ? $"Geometry: {terrain.DirtyGeometryChunkCount}/{totalChunks} chunks"
                        : $"Geometry: {terrain.DirtyGeometryChunkCount} chunks";
            }

            if (geometry && surface)
            {
                return $"{geometryPart} + Surface";
            }

            if (geometry)
            {
                return geometryPart;
            }

            if (surface)
            {
                return "Surface only";
            }

            return "Outdated";
        }

        private static string FormatShortHash(string hash)
        {
            if (string.IsNullOrEmpty(hash))
            {
                return "<legacy / none>";
            }

            return hash.Length > 12 ? hash.Substring(0, 12) : hash;
        }
    }
}
