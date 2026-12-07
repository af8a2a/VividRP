using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor
{
    [CustomEditor(typeof(VividSparseVolumeComponent))]
    internal sealed class VividSparseVolumeEditor : UnityEditor.Editor
    {
        private readonly BoxBoundsHandle m_BoxBoundsHandle = new();

        public override void OnInspectorGUI()
        {
            var comp = (VividSparseVolumeComponent)target;
            base.OnInspectorGUI();

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Sparse Volume Streaming (UE 5.7.4 SVT)", EditorStyles.boldLabel);

                if (comp.asset == null)
                {
                    EditorGUILayout.HelpBox(
                        "Assign a VividSparseVolumeAsset, or generate one via 'VividRP / Fluid Smoke / Generate Demo Sparse Volume Sequence (SVT)' or 'Import OpenVDB (.vdb) Sequence to SVT...'.",
                        MessageType.Info);
                }
                else
                {
                    var asset = comp.asset;
                    var worldSize = comp.GetWorldBoundsSizeMeters();
                    var res = asset.volumeResolution;
                    var pageRes = asset.pageTableResolution;

                    EditorGUILayout.LabelField("Source", string.IsNullOrEmpty(asset.sourceDescription) ? asset.streamAssetPath : asset.sourceDescription);
                    EditorGUILayout.LabelField("Sequence", $"{asset.frameCount} frame(s) @ {asset.frameRate:F1} fps  ({asset.totalDiskBytes / (1024.0f * 1024.0f):F2} MB on disk)");
                    EditorGUILayout.LabelField("Volume / PageTable", $"{res.x}x{res.y}x{res.z} voxels  ->  {pageRes.x}x{pageRes.y}x{pageRes.z} pages (16³ bricks)");
                    int highestMip = Mathf.Max(asset.mipLevelCount - 1, 0);
                    EditorGUILayout.LabelField("3D Mip Chain / LOD", $"{Mathf.Max(asset.mipLevelCount, 1)} mip level(s)  |  Active MipLevel: {comp.LastResolvedMipLevel:F2}  ({(comp.enableAutoLod ? "Auto CalcLOD" : "Manual Bias")})");
                    EditorGUILayout.LabelField("Demand Streaming", $"Resident Mip [{comp.LastResidentMinMip}..{highestMip}] (Req Mip {comp.LastRequestedMinMip})  |  {comp.LastResidentBrickCount} frame bricks");
                    EditorGUILayout.LabelField("Sparsity", $"Max {asset.maxActiveBricksPerFrame} bricks/frame  (Avg Occupancy: {asset.averageOccupancyRatio * 100.0f:F1}%)");
                    EditorGUILayout.LabelField("World Bounds", $"{worldSize.x:F2} x {worldSize.y:F2} x {worldSize.z:F2} m");
                    EditorGUILayout.LabelField(
                        "GPU Tile Pool",
                        $"{VividSparseVolumeStreamingManager.ResidentBrickCount} / {VividSparseVolumeStreamingManager.UsablePoolBricks} bricks  ({VividSparseVolumeStreamingManager.ResidentFrameCount} frames, Sync {VividSparseVolumeStreamingManager.TotalSyncDiskBytesRead / (1024.0f * 1024.0f):F2} / Async {VividSparseVolumeStreamingManager.TotalAsyncDiskBytesRead / (1024.0f * 1024.0f):F2} MB)");

                    if (asset.frameCount > 1)
                    {
                        EditorGUILayout.Space(4);
                        EditorGUI.BeginChangeCheck();
                        float newFrame = EditorGUILayout.Slider("Timeline Scrub", comp.currentFrame, 0.0f, asset.frameCount - 0.001f);
                        if (EditorGUI.EndChangeCheck())
                        {
                            Undo.RecordObject(comp, "Scrub Sparse Volume Frame");
                            comp.currentFrame = newFrame;
                            EditorUtility.SetDirty(comp);
                            SceneView.RepaintAll();
                        }

                        using (new EditorGUILayout.HorizontalScope())
                        {
                            if (GUILayout.Button(comp.isPlaying ? "Pause" : "Play"))
                            {
                                Undo.RecordObject(comp, "Toggle Sparse Volume Playback");
                                comp.isPlaying = !comp.isPlaying;
                                EditorUtility.SetDirty(comp);
                            }
                            if (GUILayout.Button("< Prev"))
                            {
                                Undo.RecordObject(comp, "Previous SVT Frame");
                                comp.isPlaying = false;
                                comp.currentFrame = Mathf.Floor(comp.currentFrame - 1.0f);
                                if (comp.currentFrame < 0.0f) comp.currentFrame = asset.frameCount - 1;
                                EditorUtility.SetDirty(comp);
                                SceneView.RepaintAll();
                            }
                            if (GUILayout.Button("Next >"))
                            {
                                Undo.RecordObject(comp, "Next SVT Frame");
                                comp.isPlaying = false;
                                comp.currentFrame = (Mathf.Floor(comp.currentFrame) + 1.0f) % asset.frameCount;
                                EditorUtility.SetDirty(comp);
                                SceneView.RepaintAll();
                            }
                            if (GUILayout.Button("Reload Stream"))
                            {
                                VividSparseVolumeStreamingManager.InvalidateAsset(asset);
                                SceneView.RepaintAll();
                            }
                        }
                    }
                }
            }
        }

        private void OnSceneGUI()
        {
            var comp = (VividSparseVolumeComponent)target;
            if (comp == null || comp.useAssetBounds)
                return;

            var handleColor = new Color(0.85f, 0.55f, 1.0f, 0.90f);
            m_BoxBoundsHandle.center = Vector3.zero;
            m_BoxBoundsHandle.size = comp.GetWorldBoundsSizeMeters();
            m_BoxBoundsHandle.SetColor(handleColor);

            var handleMatrix = Matrix4x4.TRS(comp.transform.position, comp.transform.rotation, Vector3.one);
            using (new Handles.DrawingScope(handleColor, handleMatrix))
            {
                EditorGUI.BeginChangeCheck();
                m_BoxBoundsHandle.DrawHandle();
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObjects(new Object[] { comp, comp.transform }, "Resize Sparse Volume Bounds");
                    var scale = comp.transform.lossyScale;
                    comp.customBoundsSize = new Vector3(
                        Mathf.Max(0.25f, m_BoxBoundsHandle.size.x / Mathf.Max(Mathf.Abs(scale.x), 1e-4f)),
                        Mathf.Max(0.25f, m_BoxBoundsHandle.size.y / Mathf.Max(Mathf.Abs(scale.y), 1e-4f)),
                        Mathf.Max(0.25f, m_BoxBoundsHandle.size.z / Mathf.Max(Mathf.Abs(scale.z), 1e-4f)));
                    if (m_BoxBoundsHandle.center.sqrMagnitude > 1e-10f)
                        comp.transform.position += comp.transform.rotation * m_BoxBoundsHandle.center;
                    EditorUtility.SetDirty(comp);
                }
            }
        }
    }
}
