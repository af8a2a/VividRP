using System;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.UIElements;
using VividRP.Runtime;

namespace VividRP.Editor.TerrainTools
{
    [Overlay(
        typeof(SceneView),
        OverlayId,
        "Vivid Terrain",
        true,
        defaultDockZone = DockZone.RightColumn,
        defaultDockPosition = DockPosition.Top,
        defaultLayout = Layout.Panel,
        defaultWidth = 260.0f,
        defaultHeight = 96.0f,
        minWidth = 220.0f,
        minHeight = 84.0f,
        group = "VividRP")]
    internal sealed class VividTerrainSceneOverlay : Overlay, ITransientOverlay
    {
        internal const string OverlayId = "vividrp-terrain-outdated-overlay";
        private static bool s_IsPointerDraggingInSceneView;

        static VividTerrainSceneOverlay()
        {
            SceneView.duringSceneGui += OnDuringSceneGui;
            VividTerrain.OutdatedStateChanged += OnOutdatedStateChanged;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
        }

        internal static bool IsPointerDraggingInSceneView => s_IsPointerDraggingInSceneView;

        public bool visible => !s_IsPointerDraggingInSceneView && CountOutdatedActiveTerrains(out _, out _, out _, out _) > 0;

        public override VisualElement CreatePanelContent()
        {
            return new VividTerrainSceneOverlayContent();
        }

        internal static int CountOutdatedActiveTerrains(
            out int dirtyChunkTotal,
            out bool anyAllChunksDirty,
            out bool anySurfaceOutdated,
            out bool anyLiveAlphamapPreview)
        {
            dirtyChunkTotal = 0;
            anyAllChunksDirty = false;
            anySurfaceOutdated = false;
            anyLiveAlphamapPreview = false;

            int outdatedCount = 0;
            var activeTerrains = VividTerrain.ActiveTerrains;
            for (int i = 0; i < activeTerrains.Count; i++)
            {
                VividTerrain terrain = activeTerrains[i];
                if (terrain == null || !terrain.IsBakedDataOutdated)
                {
                    continue;
                }

                outdatedCount++;
                if (terrain.IsGeometryOutdated)
                {
                    if (terrain.AllGeometryChunksDirty)
                    {
                        anyAllChunksDirty = true;
                    }
                    else
                    {
                        dirtyChunkTotal += terrain.DirtyGeometryChunkCount;
                    }
                }

                if (terrain.IsSurfaceOutdated)
                {
                    anySurfaceOutdated = true;
                }

                if (terrain.IsUsingLiveAlphamapPreview)
                {
                    anyLiveAlphamapPreview = true;
                }
            }

            return outdatedCount;
        }

        private static void OnDuringSceneGui(SceneView sceneView)
        {
            Event evt = Event.current;
            if (evt == null)
            {
                return;
            }

            bool wasDragging = s_IsPointerDraggingInSceneView;
            if (evt.type == EventType.MouseDown && evt.button == 0)
            {
                s_IsPointerDraggingInSceneView = true;
            }
            else if (evt.type == EventType.MouseUp || evt.type == EventType.MouseLeaveWindow)
            {
                s_IsPointerDraggingInSceneView = false;
            }

            if (wasDragging != s_IsPointerDraggingInSceneView)
            {
                SceneView.RepaintAll();
            }
        }

        private static void OnOutdatedStateChanged()
        {
            SceneView.RepaintAll();
        }

        private static void OnBeforeAssemblyReload()
        {
            SceneView.duringSceneGui -= OnDuringSceneGui;
            VividTerrain.OutdatedStateChanged -= OnOutdatedStateChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
        }
    }

    internal sealed class VividTerrainSceneOverlayContent : VisualElement
    {
        private readonly Label m_SummaryLabel;
        private readonly Label m_DetailLabel;
        private readonly Button m_BuildDirtyButton;
        private readonly Button m_RebuildAllButton;

        internal VividTerrainSceneOverlayContent()
        {
            style.paddingLeft = 8.0f;
            style.paddingRight = 8.0f;
            style.paddingTop = 6.0f;
            style.paddingBottom = 6.0f;

            m_SummaryLabel = new Label
            {
                style =
                {
                    unityFontStyleAndWeight = FontStyle.Bold,
                    marginBottom = 2.0f,
                },
            };
            Add(m_SummaryLabel);

            m_DetailLabel = new Label
            {
                style =
                {
                    whiteSpace = WhiteSpace.Normal,
                    fontSize = 11.0f,
                    marginBottom = 6.0f,
                },
            };
            Add(m_DetailLabel);

            var buttonRow = new VisualElement
            {
                style =
                {
                    flexDirection = FlexDirection.Row,
                },
            };

            m_BuildDirtyButton = new Button(OnBuildDirtyClicked)
            {
                text = "Build Dirty",
                style =
                {
                    flexGrow = 1.0f,
                    marginRight = 4.0f,
                },
            };
            buttonRow.Add(m_BuildDirtyButton);

            m_RebuildAllButton = new Button(OnRebuildAllClicked)
            {
                text = "Rebuild All",
                style =
                {
                    flexGrow = 1.0f,
                },
            };
            buttonRow.Add(m_RebuildAllButton);
            Add(buttonRow);

            RegisterCallback<AttachToPanelEvent>(OnAttachToPanel);
            RegisterCallback<DetachFromPanelEvent>(OnDetachFromPanel);
            Refresh();
        }

        private void OnAttachToPanel(AttachToPanelEvent evt)
        {
            VividTerrain.OutdatedStateChanged += Refresh;
            Refresh();
        }

        private void OnDetachFromPanel(DetachFromPanelEvent evt)
        {
            VividTerrain.OutdatedStateChanged -= Refresh;
        }

        private void Refresh()
        {
            int outdatedCount = VividTerrainSceneOverlay.CountOutdatedActiveTerrains(
                out int dirtyChunkTotal,
                out bool anyAllChunksDirty,
                out bool anySurfaceOutdated,
                out bool anyLiveAlphamapPreview);

            if (outdatedCount == 0)
            {
                m_SummaryLabel.text = "VividTerrain Up to Date";
                m_DetailLabel.text = "All active terrains match their baked GPUDriven data.";
                m_BuildDirtyButton.SetEnabled(false);
                m_RebuildAllButton.SetEnabled(false);
                return;
            }

            m_SummaryLabel.text = outdatedCount == 1
                ? "1 VividTerrain Out of Date"
                : $"{outdatedCount} VividTerrains Out of Date";

            string geometrySummary = anyAllChunksDirty
                ? "Geometry (all chunks)"
                : dirtyChunkTotal > 0
                    ? dirtyChunkTotal == 1
                        ? "Geometry (1 chunk)"
                        : $"Geometry ({dirtyChunkTotal} chunks)"
                    : string.Empty;

            if (VividTerrainAsyncRebuildManager.ActiveAsyncJobCount > 0)
            {
                m_DetailLabel.text = "Rebuilding terrain geometry in background...";
            }
            else if (!string.IsNullOrEmpty(geometrySummary) && anySurfaceOutdated)
            {
                m_DetailLabel.text = $"{geometrySummary} + Surface pending rebuild.";
            }
            else if (!string.IsNullOrEmpty(geometrySummary))
            {
                m_DetailLabel.text = $"{geometrySummary} pending rebuild.";
            }
            else if (anyLiveAlphamapPreview)
            {
                m_DetailLabel.text = "Live GPUDriven alphamap preview active (surface bake pending).";
            }
            else if (anySurfaceOutdated)
            {
                m_DetailLabel.text = "Surface layers / control maps pending refresh.";
            }
            else
            {
                m_DetailLabel.text = "Built-in Terrain fallback is active until rebuilt.";
            }

            bool interactive = !EditorApplication.isCompiling;
            m_BuildDirtyButton.SetEnabled(interactive);
            m_RebuildAllButton.SetEnabled(interactive);
        }

        private void OnBuildDirtyClicked()
        {
            int rebuiltCount = VividTerrainConversionUtility.RebuildAllOutdatedTerrains(forceFullRebuild: false);
            if (rebuiltCount > 0)
            {
                Debug.Log($"[VividRP] Incrementally rebuilt {rebuiltCount} outdated VividTerrain(s).");
            }

            Refresh();
            SceneView.RepaintAll();
        }

        private void OnRebuildAllClicked()
        {
            int rebuiltCount = VividTerrainConversionUtility.RebuildAllOutdatedTerrains(forceFullRebuild: true);
            if (rebuiltCount > 0)
            {
                Debug.Log($"[VividRP] Fully rebuilt {rebuiltCount} outdated VividTerrain(s).");
            }

            Refresh();
            SceneView.RepaintAll();
        }
    }
}
