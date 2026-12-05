using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using VividRP.Editor.GPUDriven;
using VividRP.Editor.GPUDriven.Meshlets;
using VividRP.Editor.MeshShader;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.MeshShader;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.Tests
{
    public class VividGPUDrivenBufferSetTests
    {
        [TestCase(0, 0)]
        [TestCase(1, 1)]
        [TestCase(32, 1)]
        [TestCase(876, 28)]
        [TestCase(1024, 32)]
        public void SdfDirectLightingBudgetScalesWithTheResidentCardCount(int cards, int budget)
        {
            Assert.That(LumenIndirectDiffusePass.GetCardDirectUpdateBudget(cards), Is.EqualTo(budget));
        }

        internal static VividMeshLODNode ExpandMeshLODNode(VividMeshLODNodePacked node, IReadOnlyList<VividMeshLODGroup> groups)
        {
            bool hasParent = node.ParentGroupIndex != VividMeshLODNodePacked.InvalidGroupIndex;
            if (node.GroupIndex >= (uint)groups.Count || (hasParent && node.ParentGroupIndex >= (uint)groups.Count))
                throw new System.IO.InvalidDataException("Mesh LOD node references a group outside its shared table.");
            VividMeshLODGroup own = groups[(int)node.GroupIndex];
            VividMeshLODGroup parent = hasParent ? groups[(int)node.ParentGroupIndex] : default;
            return new VividMeshLODNode
            {
                Bounds = own.Bounds, Error = own.Error,
                ParentBounds = parent.Bounds, ParentError = hasParent ? parent.Error : -1f,
                MeshletStartIndex = node.MeshletStartIndex,
                PackedMeshletCountLevel = node.PackedMeshletCountLevel,
            };
        }

        internal static void AddMeshLODNode(VividGPUDrivenSceneData scene, VividMeshLODNode node)
        {
            var table = new VividMeshLODGroupTable(); table.Add(node);
            uint offset = (uint)scene.MeshLODGroupCount;
            var packed = table.Nodes[0];
            packed.GroupIndex += offset;
            if (packed.HasParent) packed.ParentGroupIndex += offset;
            scene.MutableMeshLODGroups.AddRange(table.Groups);
            scene.MutableMeshLODNodes.Add(packed);
            PrepareMeshLODGroups(scene);
        }

        internal static void PrepareMeshLODGroups(VividGPUDrivenSceneData scene) =>
            new VividMeshLODGroupQuantizer().Build(scene.MutableMeshLODNodes, scene.MutableMeshLODGroups,
                scene.MutablePackedMeshLODGroups, scene.MutableMeshLODGroupOverflow);

        [Test]
        public void GPUDataLayouts_HaveExpectedStrides()
        {
            Assert.That(UnsafeUtility.SizeOf<VividInstanceData>(), Is.EqualTo(192));
            Assert.That(UnsafeUtility.SizeOf<VividGPUCullingContext>(), Is.EqualTo(288));
            Assert.That(UnsafeUtility.SizeOf<VividGPULODSelectionContext>(), Is.EqualTo(128));
            Assert.That(typeof(VividMaterialData).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividMaterialData>(), Is.EqualTo(144));
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.AlbedoColor), 0);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.TextureTilingOffset), 16);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Emission), 32);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.MetallicSmoothnessRemap), 48);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.AmbientOcclusionRemap), 64);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.SurfaceBindingIndex), 80);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.NormalsStrength), 84);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Roughness), 88);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Metallic), 92);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.SpecularAAScreenSpaceVariance), 96);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.SpecularAAThreshold), 100);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.GeometryFlags), 104);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.MaterialFlags), 108);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.RendererListID), 112);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.AlphaClipThreshold), 116);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Padding0), 120);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Padding1), 124);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.SpecularIOR), 128);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.ClearCoatMask), 132);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.ClearCoatSmoothness), 136);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Padding2), 140);
            Assert.That(UnsafeUtility.SizeOf<VividDualSlabMaterialData>(), Is.EqualTo(192));
            Assert.That(UnsafeUtility.SizeOf<VividMaterialRuntimeHeader>(), Is.EqualTo(16));
            Assert.That(UnsafeUtility.SizeOf<VividMaterialProgramData>(), Is.EqualTo(32));
            Assert.That(UnsafeUtility.SizeOf<VividSurfaceBindingData>(), Is.EqualTo(32));
            Assert.That(UnsafeUtility.SizeOf<VividMaterialResourceData>(), Is.EqualTo(96));
            Assert.That(UnsafeUtility.SizeOf<VividTerrainMaterialData>(), Is.EqualTo(16));
            Assert.That(UnsafeUtility.SizeOf<VividTerrainLayerGPUData>(), Is.EqualTo(48));
            Assert.That(UnsafeUtility.SizeOf<VividMeshlet>(), Is.EqualTo(32));
            Assert.That(UnsafeUtility.SizeOf<VividMeshLODNode>(), Is.EqualTo(48)); // legacy v6/input layout
            Assert.That(UnsafeUtility.SizeOf<VividMeshLODNodePacked>(), Is.EqualTo(16));
            Assert.That(UnsafeUtility.SizeOf<VividMeshLODGroup>(), Is.EqualTo(20));
            Assert.That(UnsafeUtility.SizeOf<VividMeshLODGroupPacked>(), Is.EqualTo(16));
            Assert.That(UnsafeUtility.SizeOf<VividMeshLODGroupOverflow>(), Is.EqualTo(8));
            Assert.That(UnsafeUtility.SizeOf<VividMeshletVertex>(), Is.EqualTo(20));
            Assert.That(typeof(VividReGIRLightData).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividReGIRLightData>(), Is.EqualTo(120));
            AssertFieldOffset<VividReGIRLightData>(nameof(VividReGIRLightData.shadowStrength), 104);
            AssertFieldOffset<VividReGIRLightData>(nameof(VividReGIRLightData.rangeAttenuationScale), 108);
            AssertFieldOffset<VividReGIRLightData>(nameof(VividReGIRLightData.rangeAttenuationBias), 112);
            AssertFieldOffset<VividReGIRLightData>(nameof(VividReGIRLightData.indirectMultiplier), 116);
        }

        [Test]
        public void NativeAndCBufferLayouts_MatchExpectedAbi()
        {
            var runtimeAssembly = typeof(LightGridPass).Assembly;
            var dimensionsType = runtimeAssembly.GetType("VividRP.Runtime.ShaderVariablesLightListInt2");
            var lightListType = runtimeAssembly.GetType("VividRP.Runtime.ShaderVariablesLightList");
            Assert.That(dimensionsType, Is.Not.Null);
            Assert.That(lightListType, Is.Not.Null);
            Assert.That(Marshal.SizeOf(dimensionsType), Is.EqualTo(8));
            Assert.That(Marshal.SizeOf(lightListType), Is.EqualTo(564));

            Assert.That(Marshal.SizeOf<ReblurSharedConstants>(), Is.EqualTo(848));

            if (System.IntPtr.Size == 8)
            {
                Assert.That(VividMeshShaderCompiler.HasExpectedAbiLayout(), Is.True);
                Assert.That(Marshal.SizeOf<VividMeshShaderPlugin.NativeBytecode>(), Is.EqualTo(16));
                Assert.That(
                    Marshal.OffsetOf<VividMeshShaderPlugin.NativeBytecode>(
                        nameof(VividMeshShaderPlugin.NativeBytecode.Size)).ToInt64(),
                    Is.EqualTo(8));
                Assert.That(
                    Marshal.SizeOf<VividMeshShaderPlugin.NativeShaderObjectDxilDesc>(),
                    Is.EqualTo(112));
                Assert.That(
                    Marshal.OffsetOf<VividMeshShaderPlugin.NativeShaderObjectDxilDesc>(
                        nameof(VividMeshShaderPlugin.NativeShaderObjectDxilDesc.AmplificationShader)).ToInt64(),
                    Is.EqualTo(8));
                Assert.That(
                    Marshal.OffsetOf<VividMeshShaderPlugin.NativeShaderObjectDxilDesc>(
                        nameof(VividMeshShaderPlugin.NativeShaderObjectDxilDesc.MeshShader)).ToInt64(),
                    Is.EqualTo(24));
                Assert.That(
                    Marshal.OffsetOf<VividMeshShaderPlugin.NativeShaderObjectDxilDesc>(
                        nameof(VividMeshShaderPlugin.NativeShaderObjectDxilDesc.PixelShader)).ToInt64(),
                    Is.EqualTo(40));
                Assert.That(
                    Marshal.OffsetOf<VividMeshShaderPlugin.NativeShaderObjectDxilDesc>(
                        nameof(VividMeshShaderPlugin.NativeShaderObjectDxilDesc.RenderState)).ToInt64(),
                    Is.EqualTo(56));
            }
        }

        [Test]
        public void MeshSdfLayouts_MatchTraceShader()
        {
            Assert.That(typeof(VividMeshSdfGpuScene.Field).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividMeshSdfGpuScene.Field>(), Is.EqualTo(48));
            AssertFieldOffset<VividMeshSdfGpuScene.Field>(nameof(VividMeshSdfGpuScene.Field.OriginAndVoxelSize), 0);
            AssertFieldOffset<VividMeshSdfGpuScene.Field>(nameof(VividMeshSdfGpuScene.Field.Width), 16);
            AssertFieldOffset<VividMeshSdfGpuScene.Field>(nameof(VividMeshSdfGpuScene.Field.Height), 20);
            AssertFieldOffset<VividMeshSdfGpuScene.Field>(nameof(VividMeshSdfGpuScene.Field.Depth), 24);
            AssertFieldOffset<VividMeshSdfGpuScene.Field>(nameof(VividMeshSdfGpuScene.Field.WordOffset), 28);
            AssertFieldOffset<VividMeshSdfGpuScene.Field>(nameof(VividMeshSdfGpuScene.Field.SignMode), 32);
            AssertFieldOffset<VividMeshSdfGpuScene.Field>(nameof(VividMeshSdfGpuScene.Field.PageOffset), 36);
            AssertFieldOffset<VividMeshSdfGpuScene.Field>(nameof(VividMeshSdfGpuScene.Field.ShellThickness), 40);
            AssertFieldOffset<VividMeshSdfGpuScene.Field>(nameof(VividMeshSdfGpuScene.Field.MostlyTwoSided), 44);

            Assert.That(typeof(VividMeshSdfGpuScene.Instance).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividMeshSdfGpuScene.Instance>(), Is.EqualTo(128));
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.WorldToLocal0), 0);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.WorldToLocal1), 16);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.WorldToLocal2), 32);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.FieldIndex), 48);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.LayerMask), 52);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.EntityIdLow), 56);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.EntityIdHigh), 60);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.DistanceScale), 64);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.MotionFrame), 68);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.Padding1), 72);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.Padding2), 76);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.PreviousLocalToWorld0), 80);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.PreviousLocalToWorld1), 96);
            AssertFieldOffset<VividMeshSdfGpuScene.Instance>(nameof(VividMeshSdfGpuScene.Instance.PreviousLocalToWorld2), 112);

            Assert.That(typeof(VividMeshSdfGpuScene.TraceInstance).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividMeshSdfGpuScene.TraceInstance>(), Is.EqualTo(64));
            AssertFieldOffset<VividMeshSdfGpuScene.TraceInstance>(nameof(VividMeshSdfGpuScene.TraceInstance.WorldToLocal0), 0);
            AssertFieldOffset<VividMeshSdfGpuScene.TraceInstance>(nameof(VividMeshSdfGpuScene.TraceInstance.WorldToLocal1), 16);
            AssertFieldOffset<VividMeshSdfGpuScene.TraceInstance>(nameof(VividMeshSdfGpuScene.TraceInstance.WorldToLocal2), 32);
            AssertFieldOffset<VividMeshSdfGpuScene.TraceInstance>(nameof(VividMeshSdfGpuScene.TraceInstance.FieldIndex), 48);
            AssertFieldOffset<VividMeshSdfGpuScene.TraceInstance>(nameof(VividMeshSdfGpuScene.TraceInstance.LayerMask), 52);
            AssertFieldOffset<VividMeshSdfGpuScene.TraceInstance>(nameof(VividMeshSdfGpuScene.TraceInstance.EntityIdLow), 56);
            AssertFieldOffset<VividMeshSdfGpuScene.TraceInstance>(nameof(VividMeshSdfGpuScene.TraceInstance.EntityIdHigh), 60);

            Assert.That(typeof(VividMeshSdfGpuScene.Node).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividMeshSdfGpuScene.Node>(), Is.EqualTo(48));
            AssertFieldOffset<VividMeshSdfGpuScene.Node>(nameof(VividMeshSdfGpuScene.Node.Min), 0);
            AssertFieldOffset<VividMeshSdfGpuScene.Node>(nameof(VividMeshSdfGpuScene.Node.FirstLeaf), 12);
            AssertFieldOffset<VividMeshSdfGpuScene.Node>(nameof(VividMeshSdfGpuScene.Node.Max), 16);
            AssertFieldOffset<VividMeshSdfGpuScene.Node>(nameof(VividMeshSdfGpuScene.Node.EscapeIndex), 28);
            AssertFieldOffset<VividMeshSdfGpuScene.Node>(nameof(VividMeshSdfGpuScene.Node.LeafCount), 32);
            AssertFieldOffset<VividMeshSdfGpuScene.Node>(nameof(VividMeshSdfGpuScene.Node.LayerMask), 36);
            AssertFieldOffset<VividMeshSdfGpuScene.Node>(nameof(VividMeshSdfGpuScene.Node.Padding0), 40);
            AssertFieldOffset<VividMeshSdfGpuScene.Node>(nameof(VividMeshSdfGpuScene.Node.Padding1), 44);

            Assert.That(typeof(VividMeshSdfGpuScene.DiffuseSurface).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividMeshSdfGpuScene.DiffuseSurface>(), Is.EqualTo(64));
            AssertFieldOffset<VividMeshSdfGpuScene.DiffuseSurface>(nameof(VividMeshSdfGpuScene.DiffuseSurface.AlbedoAndValid), 0);
            AssertFieldOffset<VividMeshSdfGpuScene.DiffuseSurface>(nameof(VividMeshSdfGpuScene.DiffuseSurface.Emission), 16);
            Assert.That(Marshal.OffsetOf<VividMeshSdfGpuScene.DiffuseSurface>(nameof(VividMeshSdfGpuScene.DiffuseSurface.Emission)).ToInt32()
                + Marshal.OffsetOf<Vector4>(nameof(Vector4.w)).ToInt32(), Is.EqualTo(28), "Emission.w carries material CullMode.");
            AssertFieldOffset<VividMeshSdfGpuScene.DiffuseSurface>(nameof(VividMeshSdfGpuScene.DiffuseSurface.CardMinAndFirst), 32);
            AssertFieldOffset<VividMeshSdfGpuScene.DiffuseSurface>(nameof(VividMeshSdfGpuScene.DiffuseSurface.CardExtent), 48);
        }

        [TestCase(0, 0, 0, false, VividGlobalSdfClipmap.Resolution)]
        [TestCase(1, -2, 3, false, VividGlobalSdfClipmap.Resolution)]
        [TestCase(-127, 2, -1, false, VividGlobalSdfClipmap.Resolution)]
        [TestCase(128, 0, 0, false, VividGlobalSdfClipmap.Resolution)]
        [TestCase(0, 0, 0, true, VividGlobalSdfClipmap.Resolution)]
        [TestCase(0, 0, 0, false, VividGlobalSdfClipmap.ThinBrickResolution)]
        [TestCase(-1, 2, -3, false, VividGlobalSdfClipmap.ThinBrickResolution)]
        [TestCase(17, 0, 0, false, VividGlobalSdfClipmap.ThinBrickResolution)]
        public void GlobalSdfUpdateRegions_CoverExactlyTheNewCells(int dx, int dy, int dz, bool reset, int resolution)
        {
            var previous = new int3(-130, -12, 115);
            var next = previous + new int3(dx, dy, dz);
            var regions = new VividGlobalSdfClipmap.Region[VividGlobalSdfClipmap.RegionsPerLevel];
            int count = VividGlobalSdfClipmap.GetUpdateRegions(previous, next, reset, regions, 0, resolution);
            var overlapMin = math.max(previous, next);
            var overlapMax = math.min(previous + resolution, next + resolution);
            var overlapSize = math.max(overlapMax - overlapMin, 0);
            int volume = 0;
            for (int i = 0; i < count; i++)
            {
                var region = regions[i];
                var end = region.Min + region.Size;
                Assert.That(math.all(region.Size > 0), Is.True);
                Assert.That(math.all(region.Min >= next) && math.all(end <= next + resolution), Is.True);
                if (!reset)
                    Assert.That(math.all(math.min(end, overlapMax) > math.max(region.Min, overlapMin)), Is.False);
                for (int j = 0; j < i; j++)
                {
                    var other = regions[j];
                    Assert.That(math.all(math.min(end, other.Min + other.Size) > math.max(region.Min, other.Min)), Is.False);
                }
                volume += region.Size.x * region.Size.y * region.Size.z;
            }
            Assert.That(volume, Is.EqualTo(resolution * resolution * resolution
                - (reset ? 0 : overlapSize.x * overlapSize.y * overlapSize.z)));
        }

        [Test]
        public void GlobalSdfObjectGrid_ReusesBuffersAndRebuildsWhenThePageWindowMoves()
        {
            using var scene = new VividMeshSdfGpuScene();
            using var grid = new VividGlobalSdfObjectGrid();
            Vector3 position = new(-1f, 2f, -3f);
            grid.Prepare(position, scene, 1);
            var table = grid.Table;
            grid.Dirty = false;
            grid.Prepare(position, scene, 1);
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 32; ++i)
                grid.Prepare(position, scene, 1);
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
            Assert.That(grid.Dirty, Is.False);
            grid.Prepare(position + Vector3.left * 2f, scene, 1);
            Assert.That(grid.Dirty, Is.True);
            Assert.That(grid.Table, Is.SameAs(table));
        }

        [Test]
        public void GlobalSdfResidency_WrapsPartialBricksAndReusesScratch()
        {
            var nodes = new[]
            {
                new VividMeshSdfGpuScene.Node
                {
                    Min = new Vector3(-1f, 0f, 0f), Max = new Vector3(-1f, 0f, 0f),
                    LeafCount = 1, EscapeIndex = 1, LayerMask = 1,
                },
            };
            var required = new bool[VividGlobalSdfClipmap.PagesPerLevel];
            var origin = new int3(-1, 0, 0);
            VividGlobalSdfClipmap.MarkRequiredPages(nodes, origin, 1f, 1, required);

            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 32; i++)
                VividGlobalSdfClipmap.MarkRequiredPages(nodes, origin, 1f, 1, required);
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(allocated, Is.Zero);
            int width = VividGlobalSdfClipmap.BrickResolution;
            Assert.That(required[width - 1], Is.True);
            Assert.That(required[0], Is.True);
            Assert.That(required[1], Is.False);
            Assert.That(required[2 * width - 1], Is.True);
            Assert.That(required[width], Is.False);

            VividGlobalSdfClipmap.MarkRequiredPages(nodes, origin, 1f, 2, required);
            Assert.That(required, Has.None.True);
        }

        [Test]
        public void GlobalSdfResidency_IncludesOwnersOfOverlappingSampleFaces()
        {
            Vector3 point = new(15.5f, 0f, 0f);
            var nodes = new[]
            {
                new VividMeshSdfGpuScene.Node
                {
                    Min = point, Max = point, LeafCount = 1, EscapeIndex = 1, LayerMask = 1,
                },
            };
            var required = new bool[VividGlobalSdfClipmap.PagesPerLevel];
            VividGlobalSdfClipmap.MarkRequiredPages(nodes, int3.zero, 1f, 1u, required);

            Assert.That(required[0], Is.True, "The page owns a sample at x=8 within the eight-voxel band.");
            Assert.That(required[1], Is.True);
        }

        [Test]
        public void MeshSdfBricks_OmitsUniformRegionsAndPreservesBorderSamples()
        {
            var dimensions = new int3(41, 3, 2);
            using var storage = new NativeArray<ushort>(dimensions.x * dimensions.y * dimensions.z, Allocator.Temp);
            var source = storage;
            for (int i = 0; i < source.Length; i++)
            {
                int x = i % dimensions.x;
                source[i] = ((half)(x == 40 ? 0f : 18f - x)).value;
            }

            var pages = new List<uint>();
            int words = VividMeshSdfBricks.Plan(source, dimensions, 1f, pages, out uint pageOffset);
            Assert.That(pageOffset, Is.Zero);
            Assert.That(pages, Is.EqualTo(new[] { VividMeshSdfBricks.EmptyOutside, 0u, VividMeshSdfBricks.EmptyInside, 39u }));
            Assert.That(words, Is.EqualTo(54));
            using var packed = new NativeArray<ushort>(words * 2, Allocator.Temp);
            VividMeshSdfBricks.Write(source, dimensions, pages, pageOffset, packed, 0);
            for (int row = 0; row < 6; row++)
            {
                for (int x = 0; x < 13; x++)
                    Assert.That(packed[x + row * 13], Is.EqualTo(source[12 + x + row * dimensions.x]));
                for (int x = 0; x < 5; x++)
                    Assert.That(packed[78 + x + row * 5], Is.EqualTo(source[36 + x + row * dimensions.x]));
            }

            using var small = new NativeArray<ushort>(12, Allocator.Temp);
            Assert.That(VividMeshSdfBricks.Plan(small, new int3(3, 2, 2), 1f, pages, out pageOffset), Is.EqualTo(6));
            Assert.That(pageOffset, Is.EqualTo(VividMeshSdfBricks.Dense));
            Assert.That(pages.Count, Is.EqualTo(4));
        }

        [Test]
        public void MeshSdfTextureAtlas_CopiesSharedPlaneAndPartialBrick()
        {
            var dimensions = new int3(17, 3, 2);
            using var storage = new NativeArray<ushort>(17 * 3 * 2, Allocator.Temp);
            var source = storage;
            for (int i = 0; i < source.Length; i++)
                source[i] = ((half)(i % 17 - 12)).value;
            var pages = new List<uint>();
            int slots = 0;
            uint first = VividMeshSdfBricks.PlanAtlas(source, dimensions, 1f, pages, ref slots);
            Assert.That(first, Is.Zero);
            Assert.That(pages, Is.EqualTo(new[] { 0u, 1u }));
            Assert.That(VividMeshSdfBricks.TryGetAtlasLayout(slots, 26, out var layout), Is.True);
            Assert.That(layout, Is.EqualTo(new int3(2, 2, 1)));
            Assert.That(VividMeshSdfBricks.TryGetAtlasLayout(slots, 13, out _), Is.False);

            const int width = 2 * VividMeshSdfBricks.StoredSize;
            using var atlas = new NativeArray<ushort>(width * width * VividMeshSdfBricks.StoredSize, Allocator.Temp);
            VividMeshSdfBricks.WriteAtlas(source, dimensions, pages, first, atlas, layout.x);
            for (int z = 0; z < dimensions.z; z++)
            for (int y = 0; y < dimensions.y; y++)
            {
                int src = 17 * (y + dimensions.y * z);
                int dst = width * (y + width * z);
                Assert.That(atlas[dst + 12], Is.EqualTo(source[src + 12]));
                Assert.That(atlas[dst + 13], Is.EqualTo(source[src + 12]));
                Assert.That(atlas[dst + 17], Is.EqualTo(source[src + 16]));
            }
        }

        [Test]
        public void SceneSurfaceCaches_ResolveOwnersAndDropOnlyTheUnloadedBinding()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Surface Cache composition requires a graphics device.");

            var original = SceneManager.GetActiveScene();
            var first = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            var second = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            var mesh = new Mesh();
            var material = new Material(Shader.Find("Hidden/InternalErrorShader"));
            var caches = new VividSdfSceneCacheSet();
            var firstCache = MakeCache(2, 1f, false);
            var secondCache = MakeCache(4, 2f, true);
            try
            {
                var firstBinding = Bind(first, firstCache);
                var secondBinding = Bind(second, secondCache);
                var both = new[] { firstBinding, secondBinding };
                var merged = caches.Refresh(both);
                Assert.That(merged.AlbedoDepth.depth, Is.EqualTo(13));
                Assert.That(merged.CardSize, Is.EqualTo(new Vector2Int(4, 4)));
                Assert.That(merged.GetLocalCardCount(6), Is.EqualTo(1));
                Assert.That(caches.TryGetCards(first, mesh, material, out var a, out int slotA, out _), Is.True);
                Assert.That(caches.TryGetCards(second, mesh, material, out var b, out int slotB, out _), Is.True);
                Assert.That(slotA, Is.Zero);
                Assert.That(slotB, Is.EqualTo(6));
                Assert.That(a.size, Is.EqualTo(Vector3.one));
                Assert.That(b.size, Is.EqualTo(Vector3.one * 2));

                for (int i = 0; i < 8; i++)
                    caches.Refresh(both);
                long before = System.GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 32; i++)
                    caches.Refresh(both);
                long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
                Assert.That(caches.Cache, Is.SameAs(merged));

                EditorSceneManager.CloseScene(second, true);
                Assert.That(caches.Refresh(both), Is.SameAs(firstCache));
                Assert.That(caches.TryGetCards(second, mesh, material, out _, out _, out _), Is.False);
                Assert.That(caches.TryGetCards(first, mesh, material, out _, out slotA, out _), Is.True);
                Assert.That(slotA, Is.Zero);
            }
            finally
            {
                caches.Dispose();
                if (second.IsValid() && second.isLoaded)
                    EditorSceneManager.CloseScene(second, true);
                EditorSceneManager.CloseScene(first, true);
                if (original.IsValid() && original.isLoaded)
                    SceneManager.SetActiveScene(original);
                DestroyCache(firstCache);
                DestroyCache(secondCache);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(material);
            }

            VividSdfSurfaceCache MakeCache(int size, float extent, bool local)
            {
                var bounds = new Bounds(Vector3.zero, Vector3.one * extent);
                var entries = new[] { new VividSdfSurfaceCache.Entry { Mesh = mesh, Material = material, Bounds = bounds } };
                var cards = local ? new[] { new VividSdfSurfaceCache.LocalCard { Bounds = bounds } }
                    : System.Array.Empty<VividSdfSurfaceCache.LocalCard>();
                int slices = VividSdfSurfaceCache.CardsPerMesh + cards.Length;
                var albedo = new Texture2DArray(size, size, slices, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None);
                var normals = new Texture2DArray(size, size, slices, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None);
                albedo.Apply(false, false);
                normals.Apply(false, false);
                var cache = ScriptableObject.CreateInstance<VividSdfSurfaceCache>();
                cache.Initialize(entries, albedo, normals, cards);
                return cache;
            }

            static VividSdfSceneSurfaceCache Bind(Scene scene, VividSdfSurfaceCache cache)
            {
                var owner = new GameObject("Test Scene Surface Cache");
                SceneManager.MoveGameObjectToScene(owner, scene);
                var binding = owner.AddComponent<VividSdfSceneSurfaceCache>();
                binding.Cache = cache;
                return binding;
            }

            static void DestroyCache(VividSdfSurfaceCache cache)
            {
                Object.DestroyImmediate(cache.AlbedoDepth);
                Object.DestroyImmediate(cache.NormalCoverage);
                Object.DestroyImmediate(cache);
            }
        }

        [Test]
        public void SurfaceCacheBaker_SelectEntriesWithinLimit_PrioritizesRequiredAndLargestSurfaceArea()
        {
            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            var mat = new Material(shader);
            var meshSmall = new Mesh { name = "Small" };
            var meshMedium = new Mesh { name = "Medium" };
            var meshLarge = new Mesh { name = "Large" };
            var meshRequired = new Mesh { name = "RequiredSmall" };
            try
            {
                var entries = new List<VividSdfSurfaceCache.Entry>
                {
                    new() { Mesh = meshSmall, Material = mat, Bounds = new Bounds(Vector3.zero, Vector3.one) },
                    new() { Mesh = meshMedium, Material = mat, Bounds = new Bounds(Vector3.zero, Vector3.one * 2f) },
                    new() { Mesh = meshLarge, Material = mat, Bounds = new Bounds(Vector3.zero, Vector3.one * 4f) },
                    new() { Mesh = meshRequired, Material = mat, Bounds = new Bounds(Vector3.zero, Vector3.one * 0.5f) },
                };
                var scores = new List<double> { 6.0, 24.0, 96.0, 1.5 };
                var localCards = new[]
                {
                    new VividSdfSurfaceCacheBaker.LocalCardCapture(meshRequired, mat, new Bounds(Vector3.zero, Vector3.one * 0.5f), 0),
                };

                var selected = VividSdfSurfaceCacheBaker.SelectEntriesWithinLimit(entries, scores, localCards, maxEntries: 2);
                Assert.That(selected.Count, Is.EqualTo(2));
                Assert.That(selected[0].Mesh, Is.SameAs(meshRequired));
                Assert.That(selected[1].Mesh, Is.SameAs(meshLarge));
            }
            finally
            {
                Object.DestroyImmediate(meshSmall);
                Object.DestroyImmediate(meshMedium);
                Object.DestroyImmediate(meshLarge);
                Object.DestroyImmediate(meshRequired);
                Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void SurfaceCacheBaker_BindSceneCache_CreatesAndReusesSceneSurfaceCache()
        {
            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            var mat = new Material(shader);
            var mesh = new Mesh();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            VividSdfSurfaceCache cacheA = null, cacheB = null;
            try
            {
                VividSdfSurfaceCache MakeCache()
                {
                    var entries = new[] { new VividSdfSurfaceCache.Entry { Mesh = mesh, Material = mat, Bounds = new Bounds(Vector3.zero, Vector3.one) } };
                    var albedo = new Texture2DArray(16, 16, VividSdfSurfaceCache.CardsPerMesh, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None);
                    var normals = new Texture2DArray(16, 16, VividSdfSurfaceCache.CardsPerMesh, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None);
                    albedo.Apply(false, false);
                    normals.Apply(false, false);
                    var cache = ScriptableObject.CreateInstance<VividSdfSurfaceCache>();
                    cache.Initialize(entries, albedo, normals, System.Array.Empty<VividSdfSurfaceCache.LocalCard>());
                    return cache;
                }

                cacheA = MakeCache();
                cacheB = MakeCache();

                var binding1 = VividSdfSurfaceCacheBaker.BindSceneCache(scene, cacheA);
                Assert.That(binding1, Is.Not.Null);
                Assert.That(binding1.gameObject.scene, Is.EqualTo(scene));
                Assert.That(binding1.Cache, Is.SameAs(cacheA));

                var binding2 = VividSdfSurfaceCacheBaker.BindSceneCache(scene, cacheB);
                Assert.That(binding2, Is.SameAs(binding1));
                Assert.That(binding2.Cache, Is.SameAs(cacheB));

                var allBindings = scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<VividSdfSceneSurfaceCache>(true)).ToArray();
                Assert.That(allBindings.Length, Is.EqualTo(1));
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
                if (cacheA != null)
                {
                    Object.DestroyImmediate(cacheA.AlbedoDepth);
                    Object.DestroyImmediate(cacheA.NormalCoverage);
                    Object.DestroyImmediate(cacheA);
                }
                if (cacheB != null)
                {
                    Object.DestroyImmediate(cacheB.AlbedoDepth);
                    Object.DestroyImmediate(cacheB.NormalCoverage);
                    Object.DestroyImmediate(cacheB);
                }
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(mat);
            }
        }

        private static float SampleMeshSdfAtLocalPoint(VividMeshSdfAsset asset, Vector3 localPoint)
        {
            Texture3D field = asset.DistanceField;
            int w = field.width, h = field.height, d = field.depth;
            var data = field.GetPixelData<Unity.Mathematics.half>(0);
            Vector3 voxel = (localPoint - asset.SampleOrigin) / asset.VoxelSize;
            int x = Mathf.Clamp(Mathf.RoundToInt(voxel.x), 0, w - 1);
            int y = Mathf.Clamp(Mathf.RoundToInt(voxel.y), 0, h - 1);
            int z = Mathf.Clamp(Mathf.RoundToInt(voxel.z), 0, d - 1);
            return data[x + w * (y + h * z)];
        }

        private static Mesh CreateSingleSidedQuadMesh(float halfWidth, float halfHeight, float z)
        {
            // Unity left-handed CW winding facing +Z: cross(B - A, C - A) = (0, 0, +1).
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(-halfWidth, -halfHeight, z),
                    new Vector3( halfWidth, -halfHeight, z),
                    new Vector3( halfWidth,  halfHeight, z),
                    new Vector3(-halfWidth,  halfHeight, z),
                },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
            };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        [Test]
        public void MeshSdfBaker_OpenSingleSidedWall_BakesZeroThicknessSolidSignedField()
        {
            var mesh = CreateSingleSidedQuadMesh(2f, 2f, 0f);
            var sdf = ScriptableObject.CreateInstance<VividMeshSdfAsset>();
            try
            {
                VividMeshSdfBaker.Bake(sdf, mesh, mesh, 0.2f, 64, VividMeshSdfSignMode.Auto, 0f);
                Assert.That(sdf.SignMode, Is.EqualTo(VividMeshSdfSignMode.Solid));
                Assert.That(sdf.ShellThickness, Is.EqualTo(0f));
                Assert.That(sdf.MostlyTwoSided, Is.False);

                // In front of the open wall (+Z): positive distance with zero outward shell bloat.
                float front = SampleMeshSdfAtLocalPoint(sdf, new Vector3(0f, 0f, 0.4f));
                Assert.That(front, Is.EqualTo(0.4f).Within(sdf.VoxelSize * 0.75f));
                Assert.That(front, Is.GreaterThan(0.2f));

                // Immediately behind the open wall (-Z): negative interior via UE5 98-ray backface sign test.
                float back = SampleMeshSdfAtLocalPoint(sdf, new Vector3(0f, 0f, -0.4f));
                Assert.That(back, Is.LessThan(-0.15f));
            }
            finally
            {
                if (sdf.DistanceField != null) Object.DestroyImmediate(sdf.DistanceField);
                Object.DestroyImmediate(sdf);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void MeshSdfBaker_GenerateAsIfTwoSided_SetsMostlyTwoSidedAndNonNegativeField()
        {
            var mesh = CreateSingleSidedQuadMesh(2f, 2f, 0f);
            var sdf = ScriptableObject.CreateInstance<VividMeshSdfAsset>();
            try
            {
                VividMeshSdfBaker.Bake(sdf, mesh, mesh, 0.2f, 64, VividMeshSdfSignMode.Auto, 0f,
                    submeshTwoSided: null, generateAsIfTwoSided: true);
                Assert.That(sdf.SignMode, Is.EqualTo(VividMeshSdfSignMode.Solid));
                Assert.That(sdf.ShellThickness, Is.EqualTo(0f));
                Assert.That(sdf.MostlyTwoSided, Is.True);

                float front = SampleMeshSdfAtLocalPoint(sdf, new Vector3(0f, 0f, 0.4f));
                float back = SampleMeshSdfAtLocalPoint(sdf, new Vector3(0f, 0f, -0.4f));
                Assert.That(front, Is.GreaterThan(0.2f));
                Assert.That(back, Is.GreaterThan(0.2f));
            }
            finally
            {
                if (sdf.DistanceField != null) Object.DestroyImmediate(sdf.DistanceField);
                Object.DestroyImmediate(sdf);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void MeshSdfBaker_ClosedCube_RetainsNegativeDeepInterior()
        {
            var temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var mesh = Object.Instantiate(temp.GetComponent<MeshFilter>().sharedMesh);
            Object.DestroyImmediate(temp);
            // Scale cube to 4m so center is > 4 voxels deep inside.
            var verts = mesh.vertices;
            for (int i = 0; i < verts.Length; i++) verts[i] *= 4f;
            mesh.vertices = verts;
            mesh.RecalculateBounds();

            var sdf = ScriptableObject.CreateInstance<VividMeshSdfAsset>();
            try
            {
                VividMeshSdfBaker.Bake(sdf, mesh, mesh, 0.25f, 64, VividMeshSdfSignMode.Auto, 0f);
                Assert.That(sdf.SignMode, Is.EqualTo(VividMeshSdfSignMode.Solid));
                Assert.That(sdf.ShellThickness, Is.EqualTo(0f));

                float center = SampleMeshSdfAtLocalPoint(sdf, Vector3.zero);
                float outside = SampleMeshSdfAtLocalPoint(sdf, new Vector3(0f, 0f, 2.5f));
                Assert.That(center, Is.LessThan(-1.5f));
                Assert.That(outside, Is.GreaterThan(0.25f));
            }
            finally
            {
                if (sdf.DistanceField != null) Object.DestroyImmediate(sdf.DistanceField);
                Object.DestroyImmediate(sdf);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void MeshCardBuilder_RecessedParallelWall_GeneratesInnerLocalCard()
        {
            // Two parallel +Z walls at z = +2 (front occluder) and z = 0 (recessed inner facade), both 4m x 4m.
            var mesh = new Mesh
            {
                vertices = new[]
                {
                    // Front wall at z = +2
                    new Vector3(-2f, -2f, 2f), new Vector3(2f, -2f, 2f), new Vector3(2f, 2f, 2f), new Vector3(-2f, 2f, 2f),
                    // Inner recessed wall at z = 0
                    new Vector3(-2f, -2f, 0f), new Vector3(2f, -2f, 0f), new Vector3(2f, 2f, 0f), new Vector3(-2f, 2f, 0f),
                },
                triangles = new[]
                {
                    0, 1, 2, 0, 2, 3,
                    4, 5, 6, 4, 6, 7,
                },
            };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            try
            {
                var cards = VividMeshCardBuilder.BuildInnerLocalCards(
                    mesh, mesh.bounds, worldScale: 1f, submeshTwoSided: null, generateAsIfTwoSided: false, maxLumenMeshCards: 12);
                Assert.That(cards.Count, Is.GreaterThanOrEqualTo(1), "Expected at least one inner LocalCard for the occluded z=0 wall.");

                bool foundInnerPlusZ = false;
                for (int i = 0; i < cards.Count; i++)
                {
                    if (cards[i].Face == 5 && cards[i].Bounds.min.z <= 0.1f && cards[i].Bounds.max.z >= -0.1f && cards[i].Bounds.max.z < 1.9f)
                        foundInnerPlusZ = true;
                }
                Assert.That(foundInnerPlusZ, Is.True, "Inner LocalCard on +Z face should enclose the recessed z=0 wall behind z=+2.");

                var twoSidedCards = VividMeshCardBuilder.BuildInnerLocalCards(
                    mesh, mesh.bounds, worldScale: 1f, submeshTwoSided: null, generateAsIfTwoSided: true, maxLumenMeshCards: 12);
                Assert.That(twoSidedCards.Count, Is.EqualTo(0), "Mostly two-sided meshes should revert to box projection.");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void StaticMeshImporter_CreatesUnifiedAssetAndProvidesZeroAllocBindings()
        {
            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            string tempFolder = "Assets/VividRP_TempStaticMeshTest_" + System.Guid.NewGuid().ToString("N");
            string meshPath = tempFolder + "/DoubleWall.asset";
            string matPath = tempFolder + "/TempMat.mat";
            GameObject go = null;
            try
            {
                AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(tempFolder));

                var mesh = new Mesh
                {
                    name = "DoubleWall",
                    vertices = new[]
                    {
                        // Front wall at z = +2
                        new Vector3(-2f, -2f, 2f), new Vector3(2f, -2f, 2f), new Vector3(2f, 2f, 2f), new Vector3(-2f, 2f, 2f),
                        // Inner recessed wall at z = 0
                        new Vector3(-2f, -2f, 0f), new Vector3(2f, -2f, 0f), new Vector3(2f, 2f, 0f), new Vector3(-2f, 2f, 0f),
                    },
                    uv = new[]
                    {
                        new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
                        new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f),
                    },
                    triangles = new[]
                    {
                        0, 1, 2, 0, 2, 3,
                        4, 5, 6, 4, 6, 7,
                    },
                };
                mesh.RecalculateNormals();
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh, meshPath);

                var material = new Material(shader);
                material.SetFloat("_Surface", 0f);
                material.SetFloat("_AlphaClip", 0f);
                AssetDatabase.CreateAsset(material, matPath);
                AssetDatabase.SaveAssets();

                VividStaticMesh staticMesh = VividStaticMeshImporter.CreateOrLoadForMesh(mesh, referenceWorldScale: 1f);
                Assert.That(staticMesh, Is.Not.Null);
                Assert.That(staticMesh.SourceMesh, Is.SameAs(mesh));
                Assert.That(staticMesh.SubMeshCount, Is.EqualTo(1));
                Assert.That(staticMesh.MeshletCollections.Count, Is.EqualTo(1));
                Assert.That(staticMesh.GetMeshletCollection(0), Is.Not.Null);
                Assert.That(staticMesh.GetMeshletCollection(0).Meshlets.Length, Is.GreaterThan(0));
                Assert.That(staticMesh.MeshSdf, Is.Not.Null);
                Assert.That(staticMesh.MeshSdf.SignMode, Is.EqualTo(VividMeshSdfSignMode.Solid));
                Assert.That(staticMesh.MeshSdf.DistanceField, Is.Not.Null);
                Assert.That(staticMesh.LocalCards.Count, Is.GreaterThanOrEqualTo(1));

                go = new GameObject("StaticMeshRendererTarget");
                var renderer = go.AddComponent<MeshletRenderer>();
                Assert.That(renderer.SetStaticMesh(staticMesh, clearLegacyReferences: true), Is.True);
                Assert.That(renderer.SetSourceMaterials(new[] { material }), Is.True);
                Assert.That(renderer.staticMesh, Is.SameAs(staticMesh));
                Assert.That(renderer.sourceMesh, Is.SameAs(mesh));
                Assert.That(renderer.meshletCollections.Count, Is.EqualTo(1));
                Assert.That(renderer.GetMeshletCollection(0), Is.SameAs(staticMesh.GetMeshletCollection(0)));
                Assert.That(renderer.meshSdf, Is.SameAs(staticMesh.MeshSdf));
                Assert.That(renderer.HasValidGeometryBindings(), Is.True);

                // Verify steady-state unified getters allocate 0 B managed memory.
                int touch = 0;
                for (int i = 0; i < 16; i++)
                {
                    touch += renderer.sourceMesh != null ? 1 : 0;
                    touch += renderer.meshletCollections.Count;
                    touch += renderer.GetMeshletCollection(0) != null ? 1 : 0;
                    touch += renderer.meshSdf != null ? 1 : 0;
                    touch += renderer.subMeshCount;
                    touch += renderer.localBounds.extents.x > 0f ? 1 : 0;
                }
                long before = System.GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 256; i++)
                {
                    touch += renderer.sourceMesh != null ? 1 : 0;
                    touch += renderer.meshletCollections.Count;
                    touch += renderer.GetMeshletCollection(0) != null ? 1 : 0;
                    touch += renderer.meshSdf != null ? 1 : 0;
                    touch += renderer.subMeshCount;
                    touch += renderer.localBounds.extents.x > 0f ? 1 : 0;
                }
                long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
                Assert.That(touch, Is.GreaterThan(0));

                // Verify SurfaceCacheBaker reuses pre-baked LocalCards from VividStaticMesh.
                var autoCards = VividSdfSurfaceCacheBaker.BuildAutomaticLocalCards(new[] { renderer });
                Assert.That(autoCards.Count, Is.EqualTo(staticMesh.LocalCards.Count));
                Assert.That(autoCards[0].Face, Is.EqualTo(staticMesh.LocalCards[0].Face));
                Assert.That(autoCards[0].Bounds.center, Is.EqualTo(staticMesh.LocalCards[0].Bounds.center));
                Assert.That(autoCards[0].Bounds.size, Is.EqualTo(staticMesh.LocalCards[0].Bounds.size));
            }
            finally
            {
                if (go != null)
                    Object.DestroyImmediate(go);
                if (AssetDatabase.IsValidFolder(tempFolder))
                    AssetDatabase.DeleteAsset(tempFolder);
            }
        }

        [Test]
        public void ResolveProxyAssetPath_StandaloneMaterialSharedAcrossMeshes_ReturnsSingleMaterialFolderPath()
        {
            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            string tempFolder = "Assets/VividRP_TempSharedProxyTest_" + System.Guid.NewGuid().ToString("N");
            try
            {
                AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(tempFolder));
                AssetDatabase.CreateFolder(tempFolder, "Materials");
                AssetDatabase.CreateFolder(tempFolder, "MeshesA");
                AssetDatabase.CreateFolder(tempFolder, "MeshesB");

                var mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, $"{tempFolder}/Materials/SharedBrick.mat");

                var meshA = new Mesh { name = "WallA" };
                var meshB = new Mesh { name = "WallB" };
                AssetDatabase.CreateAsset(meshA, $"{tempFolder}/MeshesA/WallA.asset");
                AssetDatabase.CreateAsset(meshB, $"{tempFolder}/MeshesB/WallB.asset");
                AssetDatabase.SaveAssets();

                string pathA = GPUDrivenMaterialProxyEditorUtility.ResolveProxyAssetPath(mat, meshA, 0);
                string pathB = GPUDrivenMaterialProxyEditorUtility.ResolveProxyAssetPath(mat, meshB, 0);

                Assert.That(pathA, Is.Not.Empty);
                Assert.That(pathB, Is.EqualTo(pathA));
                Assert.That(pathA, Does.StartWith($"{tempFolder}/Materials/GPUDrivenGenerated/MaterialProxy/"));
            }
            finally
            {
                if (AssetDatabase.IsValidFolder(tempFolder))
                    AssetDatabase.DeleteAsset(tempFolder);
            }
        }

        [Test]
        public void TakeOverAndRemoveSourceMeshRenderer_DefaultsToUnifiedVividStaticMesh()
        {
            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            string tempFolder = "Assets/VividRP_TempTakeOverStaticMeshTest_" + System.Guid.NewGuid().ToString("N");
            GameObject go = null;
            try
            {
                AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(tempFolder));
                var primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var mesh = Object.Instantiate(primitive.GetComponent<MeshFilter>().sharedMesh);
                Object.DestroyImmediate(primitive);
                mesh.name = "TakeOverCube";
                AssetDatabase.CreateAsset(mesh, $"{tempFolder}/TakeOverCube.asset");

                var mat = new Material(shader);
                mat.SetFloat("_Surface", 0f);
                AssetDatabase.CreateAsset(mat, $"{tempFolder}/TakeOverMat.mat");
                AssetDatabase.SaveAssets();

                go = new GameObject("TakeOverTarget");
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
                var meshletRenderer = go.AddComponent<MeshletRenderer>();

                MeshletRendererSourceRendererDetachResult result =
                    MeshletRendererEditorUtility.TakeOverAndRemoveSourceMeshRenderer(meshletRenderer);

                Assert.That(result.Success, Is.True, result.ErrorMessage);
                Assert.That(go.GetComponent<MeshRenderer>(), Is.Null);
                Assert.That(meshletRenderer.staticMesh, Is.Not.Null);
                Assert.That(meshletRenderer.meshSdf, Is.Not.Null);
                Assert.That(meshletRenderer.HasValidGeometryBindings(), Is.True);
                Assert.That(
                    System.IO.Directory.GetFiles(tempFolder, "*.vmeshletcollection", System.IO.SearchOption.AllDirectories),
                    Is.Empty);
                Assert.That(
                    System.IO.Directory.GetFiles(tempFolder, "*.vstaticmesh", System.IO.SearchOption.AllDirectories).Length,
                    Is.EqualTo(1));
                Assert.That(
                    System.IO.Directory.GetFiles(tempFolder, "*.vgmat", System.IO.SearchOption.AllDirectories).Length,
                    Is.EqualTo(1));
            }
            finally
            {
                if (go != null)
                    Object.DestroyImmediate(go);
                if (AssetDatabase.IsValidFolder(tempFolder))
                    AssetDatabase.DeleteAsset(tempFolder);
            }
        }

        [Test]
        public void DeclarativeVgmatImporter_DependsOnSourceMaterial_AutoResyncsScalarParametersOnMaterialReimport()
        {
            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            string tempFolder = "Assets/VividRP_TempVgmatDependsTest_" + System.Guid.NewGuid().ToString("N");
            try
            {
                AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(tempFolder));
                string matPath = $"{tempFolder}/Brick.mat";
                var mat = new Material(shader);
                mat.SetColor("_BaseColor", Color.red);
                mat.SetFloat("_Smoothness", 0.75f);
                AssetDatabase.CreateAsset(mat, matPath);
                AssetDatabase.SaveAssets();

                string vgmatPath = GPUDrivenMaterialProxyEditorUtility.ResolveProxyAssetPath(mat, null, 0);
                Assert.That(vgmatPath, Does.EndWith(".vgmat"));

                GPUDrivenMaterialProxy proxy = VividGPUDrivenMaterialImporter.CreateOrLoadForMaterial(
                    vgmatPath,
                    mat,
                    GPUDrivenMaterialProxyTextureMode.Bindless,
                    ensureSingleLayerVts: false,
                    skipVtRebuildIfUpToDate: true,
                    out bool wasCreated,
                    out _,
                    out string errorMessage);

                Assert.That(wasCreated, Is.True);
                Assert.That(errorMessage, Is.Empty);
                Assert.That(proxy, Is.Not.Null);
                Assert.That(proxy.SourceMaterial, Is.EqualTo(mat));
                Assert.That(proxy.BaseColor.r, Is.EqualTo(1.0f).Within(1e-3f));
                Assert.That(proxy.Roughness, Is.EqualTo(0.25f).Within(1e-3f));

                // Mutate scalar/color properties on the source .mat and reimport without touching AutoSyncService.
                mat.SetColor("_BaseColor", Color.blue);
                mat.SetFloat("_Smoothness", 0.15f);
                EditorUtility.SetDirty(mat);
                AssetDatabase.SaveAssets();
                AssetDatabase.ImportAsset(matPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);

                GPUDrivenMaterialProxy reloaded = AssetDatabase.LoadAssetAtPath<GPUDrivenMaterialProxy>(vgmatPath);
                Assert.That(reloaded, Is.Not.Null);
                Assert.That(reloaded.BaseColor.b, Is.EqualTo(1.0f).Within(1e-3f));
                Assert.That(reloaded.BaseColor.r, Is.EqualTo(0.0f).Within(1e-3f));
                Assert.That(reloaded.Roughness, Is.EqualTo(0.85f).Within(1e-3f));
            }
            finally
            {
                if (AssetDatabase.IsValidFolder(tempFolder))
                    AssetDatabase.DeleteAsset(tempFolder);
            }
        }

        [Test]
        public void DeclarativeVgmatTexturePostprocessor_SourceMaterialTextureSwap_UpdatesSingleLayerVtGuids()
        {
            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            string tempFolder = "Assets/VividRP_TempVgmatTexSwapTest_" + System.Guid.NewGuid().ToString("N");
            try
            {
                AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(tempFolder));
                string texAPath = $"{tempFolder}/AlbedoA.png";
                string texBPath = $"{tempFolder}/AlbedoB.png";
                WriteSolidTestPng(texAPath, new Color32(200, 40, 40, 255));
                WriteSolidTestPng(texBPath, new Color32(40, 40, 200, 255));
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

                var texA = AssetDatabase.LoadAssetAtPath<Texture2D>(texAPath);
                var texB = AssetDatabase.LoadAssetAtPath<Texture2D>(texBPath);
                Assert.That(texA, Is.Not.Null);
                Assert.That(texB, Is.Not.Null);

                string matPath = $"{tempFolder}/SwapMat.mat";
                var mat = new Material(shader);
                mat.SetTexture("_BaseMap", texA);
                AssetDatabase.CreateAsset(mat, matPath);
                AssetDatabase.SaveAssets();

                string vgmatPath = GPUDrivenMaterialProxyEditorUtility.ResolveProxyAssetPath(mat, null, 0);
                GPUDrivenMaterialProxy proxy = VividGPUDrivenMaterialImporter.CreateOrLoadForMaterial(
                    vgmatPath,
                    mat,
                    GPUDrivenMaterialProxyTextureMode.VirtualTexture,
                    ensureSingleLayerVts: true,
                    skipVtRebuildIfUpToDate: false,
                    out _,
                    out _,
                    out string errorMessage);

                Assert.That(errorMessage, Is.Empty);
                Assert.That(proxy, Is.Not.Null);
                Assert.That(proxy.BaseVirtualTexture, Is.Not.Null);
                VividVirtualTextureAsset initialBaseVt = proxy.BaseVirtualTexture;

                // Swap _BaseMap on source .mat from texA to texB and run lightweight texture-sync postprocessor.
                mat.SetTexture("_BaseMap", texB);
                EditorUtility.SetDirty(mat);
                AssetDatabase.SaveAssets();
                VividGPUDrivenMaterialTextureSyncPostprocessor.ResetCacheForTests();
                int updatedCount = VividGPUDrivenMaterialTextureSyncPostprocessor
                    .SyncReferencedDeclarativeProxiesForMaterialPathNow(matPath);

                Assert.That(updatedCount, Is.EqualTo(1));
                GPUDrivenMaterialProxy refreshed = AssetDatabase.LoadAssetAtPath<GPUDrivenMaterialProxy>(vgmatPath);
                Assert.That(refreshed, Is.Not.Null);
                Assert.That(refreshed.BaseVirtualTexture, Is.Not.Null);
                Assert.That(refreshed.BaseVirtualTexture, Is.Not.EqualTo(initialBaseVt));
                Assert.That(
                    AssetDatabase.GetAssetPath(refreshed.BaseVirtualTexture),
                    Does.Contain("AlbedoB"));
            }
            finally
            {
                VividGPUDrivenMaterialTextureSyncPostprocessor.ResetCacheForTests();
                if (AssetDatabase.IsValidFolder(tempFolder))
                    AssetDatabase.DeleteAsset(tempFolder);
            }
        }

        [Test]
        public void LegacyMaterialProxyMigration_ConvertsToVgmat_RebindsPrefabAndDeduplicatesSharedMaterial()
        {
            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            string tempFolder = "Assets/VividRP_TempProxyMigrationTest_" + System.Guid.NewGuid().ToString("N");
            GameObject tempGo = null;
            try
            {
                AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(tempFolder));
                AssetDatabase.CreateFolder(tempFolder, "FolderA");
                AssetDatabase.CreateFolder(tempFolder, "FolderB");

                var primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var mesh = Object.Instantiate(primitive.GetComponent<MeshFilter>().sharedMesh);
                Object.DestroyImmediate(primitive);
                mesh.name = "MigrationCube";
                AssetDatabase.CreateAsset(mesh, $"{tempFolder}/MigrationCube.asset");

                var mat = new Material(shader);
                mat.SetColor("_BaseColor", Color.green);
                AssetDatabase.CreateAsset(mat, $"{tempFolder}/SharedGreen.mat");

                var legacyA = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                legacyA.SourceMaterial = mat;
                legacyA.TextureMode = GPUDrivenMaterialProxyTextureMode.Bindless;
                legacyA.LayerWeight = 0.75f;
                AssetDatabase.CreateAsset(legacyA, $"{tempFolder}/FolderA/SharedGreen_A_GPUDriven.asset");

                var legacyB = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                legacyB.SourceMaterial = mat;
                legacyB.TextureMode = GPUDrivenMaterialProxyTextureMode.Bindless;
                AssetDatabase.CreateAsset(legacyB, $"{tempFolder}/FolderB/SharedGreen_B_GPUDriven.asset");
                AssetDatabase.SaveAssets();

                tempGo = new GameObject("MigratedPrefabRoot");
                var renderer = tempGo.AddComponent<MeshletRenderer>();
                VividStaticMesh staticMesh = VividStaticMeshImporter.CreateOrLoadForMesh(mesh, 1.0f);
                Assert.That(staticMesh, Is.Not.Null);
                renderer.SetStaticMesh(staticMesh, clearLegacyReferences: true);
                renderer.SetMaterialProxies(new[] { legacyA });
                string prefabPath = $"{tempFolder}/MigratedRenderer.prefab";
                PrefabUtility.SaveAsPrefabAsset(tempGo, prefabPath);
                Object.DestroyImmediate(tempGo);
                tempGo = null;

                GPUDrivenMaterialProxyMigrationReport report =
                    GPUDrivenMaterialProxyMigrationUtility.MigrateLegacyProxies(
                        searchRootFolder: tempFolder,
                        rebindOpenScenes: false,
                        rebindPrefabs: true,
                        rebindSavedScenes: false,
                        deleteMigratedLegacyAssets: true,
                        slimMeshletRendererLegacyFields: true);

                Assert.That(report.LegacyProxyCount, Is.EqualTo(2));
                Assert.That(report.MigratedProxyCount, Is.EqualTo(2));
                Assert.That(report.MigratedVgmatPaths.Count, Is.EqualTo(1));
                Assert.That(report.ReboundPrefabCount, Is.EqualTo(1));
                Assert.That(report.DeletedLegacyAssetCount, Is.EqualTo(2));

                GameObject loadedPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                Assert.That(loadedPrefab, Is.Not.Null);
                MeshletRenderer prefabRenderer = loadedPrefab.GetComponent<MeshletRenderer>();
                Assert.That(prefabRenderer, Is.Not.Null);
                GPUDrivenMaterialProxy reboundProxy = prefabRenderer.GetMaterialProxy(0);
                Assert.That(reboundProxy, Is.Not.Null);
                Assert.That(
                    VividGPUDrivenMaterialImporter.IsDeclarativeProxy(reboundProxy, out string reboundPath),
                    Is.True);
                Assert.That(reboundPath, Is.EqualTo(report.MigratedVgmatPaths[0]));
                Assert.That(reboundProxy.SourceMaterial, Is.EqualTo(mat));
                Assert.That(prefabRenderer.HasLegacyReferences, Is.False);
                Assert.That(prefabRenderer.GetSourceMaterial(0), Is.EqualTo(mat));
            }
            finally
            {
                if (tempGo != null)
                    Object.DestroyImmediate(tempGo);
                if (AssetDatabase.IsValidFolder(tempFolder))
                    AssetDatabase.DeleteAsset(tempFolder);
            }
        }

        [Test]
        public void MeshletRenderer_ClearLegacyReferences_ResolvesSourceMaterialFromMaterialProxyWithZeroAlloc()
        {
            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            string tempFolder = "Assets/VividRP_TempSlimRendererTest_" + System.Guid.NewGuid().ToString("N");
            GameObject go = null;
            try
            {
                AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(tempFolder));
                var primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var mesh = Object.Instantiate(primitive.GetComponent<MeshFilter>().sharedMesh);
                Object.DestroyImmediate(primitive);
                mesh.name = "SlimCube";
                AssetDatabase.CreateAsset(mesh, $"{tempFolder}/SlimCube.asset");

                var mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, $"{tempFolder}/SlimMat.mat");
                AssetDatabase.SaveAssets();

                VividStaticMesh staticMesh = VividStaticMeshImporter.CreateOrLoadForMesh(mesh, 1.0f);
                string vgmatPath = GPUDrivenMaterialProxyEditorUtility.ResolveProxyAssetPath(mat, mesh, 0);
                GPUDrivenMaterialProxy proxy = VividGPUDrivenMaterialImporter.CreateOrLoadForMaterial(
                    vgmatPath,
                    mat,
                    GPUDrivenMaterialProxyTextureMode.Bindless,
                    ensureSingleLayerVts: false,
                    skipVtRebuildIfUpToDate: true,
                    out _,
                    out _,
                    out _);
                Assert.That(staticMesh, Is.Not.Null);
                Assert.That(proxy, Is.Not.Null);

                go = new GameObject("SlimRenderer");
                var renderer = go.AddComponent<MeshletRenderer>();
                renderer.SetStaticMesh(staticMesh, clearLegacyReferences: false);
                renderer.SetSourceMaterials(new[] { mat });
                renderer.SetMaterialProxies(new[] { proxy });
                Assert.That(renderer.HasLegacyReferences, Is.True);

                bool cleared = renderer.ClearLegacyReferences();
                Assert.That(cleared, Is.True);
                Assert.That(renderer.HasLegacyReferences, Is.False);
                Assert.That(renderer.TryValidate(out string validationError), Is.True, validationError);
                Assert.That(renderer.GetSourceMaterial(0), Is.EqualTo(mat));
                Assert.That(renderer.sourceMaterials.Count, Is.EqualTo(1));
                Assert.That(renderer.sourceMaterials[0], Is.EqualTo(mat));

                // Warmup once (including interface dispatch), then verify 0 B steady-state managed allocation.
                Material resolved = null;
                int resolvedCount = 0;
                for (int i = 0; i < 4; i++)
                {
                    IReadOnlyList<Material> warmupMats = renderer.sourceMaterials;
                    resolvedCount = warmupMats.Count;
                    resolved = renderer.GetSourceMaterial(0);
                }

                long b0 = System.GC.GetAllocatedBytesForCurrentThread();
                long b1 = System.GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 64; i++)
                {
                    IReadOnlyList<Material> mats = renderer.sourceMaterials;
                    resolvedCount = mats.Count;
                    resolved = renderer.GetSourceMaterial(0);
                }
                long b2 = System.GC.GetAllocatedBytesForCurrentThread();
                long emptyBytes = b1 - b0;
                long allocatedBytes = b2 - b1;
                Assert.That(resolvedCount, Is.EqualTo(1));
                Assert.That(resolved, Is.EqualTo(mat));
                Assert.That(allocatedBytes, Is.Zero, $"empty={emptyBytes}, loop64={allocatedBytes}");
            }
            finally
            {
                if (go != null)
                    Object.DestroyImmediate(go);
                if (AssetDatabase.IsValidFolder(tempFolder))
                    AssetDatabase.DeleteAsset(tempFolder);
            }
        }

        private static void WriteSolidTestPng(string assetPath, Color32 color)
        {
            var tex = new Texture2D(32, 32, TextureFormat.RGBA32, mipChain: false);
            var pixels = new Color32[32 * 32];
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = color;
            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            byte[] pngBytes = tex.EncodeToPNG();
            Object.DestroyImmediate(tex);
            System.IO.File.WriteAllBytes(assetPath, pngBytes);
        }

        [Test]
        public void CreateOrBindMaterialProxies_TwoMeshesInDifferentFoldersSharingMaterialAndTexture_CreatesSingleVgmatAndSingleSvtWithNoAssetStreams()
        {
            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            string tempFolder = "Assets/VividRP_TempM4DedupGuardTest_" + System.Guid.NewGuid().ToString("N");
            GameObject goA = null;
            GameObject goB = null;
            try
            {
                AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(tempFolder));
                AssetDatabase.CreateFolder(tempFolder, "Materials");
                AssetDatabase.CreateFolder(tempFolder, "MeshesA");
                AssetDatabase.CreateFolder(tempFolder, "MeshesB");

                string texPath = $"{tempFolder}/Materials/SharedAlbedo.png";
                WriteSolidTestPng(texPath, new Color32(180, 120, 90, 255));
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
                Assert.That(tex, Is.Not.Null);

                var mat = new Material(shader);
                mat.SetTexture("_BaseMap", tex);
                AssetDatabase.CreateAsset(mat, $"{tempFolder}/Materials/SharedBrick.mat");

                var primA = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var meshA = Object.Instantiate(primA.GetComponent<MeshFilter>().sharedMesh);
                Object.DestroyImmediate(primA);
                meshA.name = "WallA";
                AssetDatabase.CreateAsset(meshA, $"{tempFolder}/MeshesA/WallA.asset");

                var primB = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var meshB = Object.Instantiate(primB.GetComponent<MeshFilter>().sharedMesh);
                Object.DestroyImmediate(primB);
                meshB.name = "WallB";
                AssetDatabase.CreateAsset(meshB, $"{tempFolder}/MeshesB/WallB.asset");
                AssetDatabase.SaveAssets();

                VividStaticMesh staticA = VividStaticMeshImporter.CreateOrLoadForMesh(meshA, 1.0f);
                VividStaticMesh staticB = VividStaticMeshImporter.CreateOrLoadForMesh(meshB, 1.0f);
                Assert.That(staticA, Is.Not.Null);
                Assert.That(staticB, Is.Not.Null);

                goA = new GameObject("WallA_GO");
                var rendererA = goA.AddComponent<MeshletRenderer>();
                rendererA.SetStaticMesh(staticA, clearLegacyReferences: true);
                rendererA.SetSourceMaterials(new[] { mat });

                goB = new GameObject("WallB_GO");
                var rendererB = goB.AddComponent<MeshletRenderer>();
                rendererB.SetStaticMesh(staticB, clearLegacyReferences: true);
                rendererB.SetSourceMaterials(new[] { mat });

                GPUDrivenMaterialProxyBindingResult bindA = GPUDrivenMaterialProxyEditorUtility.CreateOrBindMaterialProxies(rendererA);
                GPUDrivenMaterialProxyBindingResult bindB = GPUDrivenMaterialProxyEditorUtility.CreateOrBindMaterialProxies(rendererB);
                Assert.That(bindA.Success, Is.True, bindA.ErrorMessage);
                Assert.That(bindB.Success, Is.True, bindB.ErrorMessage);

                GPUDrivenMaterialProxy proxyA = rendererA.GetMaterialProxy(0);
                GPUDrivenMaterialProxy proxyB = rendererB.GetMaterialProxy(0);
                Assert.That(proxyA, Is.Not.Null);
                Assert.That(proxyB, Is.EqualTo(proxyA));
                Assert.That(VividGPUDrivenMaterialImporter.IsDeclarativeProxy(proxyA, out string vgmatPath), Is.True);
                Assert.That(vgmatPath, Does.StartWith($"{tempFolder}/Materials/GPUDrivenGenerated/MaterialProxy/"));

                bool builtVt = GPUDrivenMaterialProxyEditorUtility.BuildOrRefreshStreamedVirtualTexture(
                    proxyA,
                    out _,
                    out _,
                    out string vtError,
                    skipIfUpToDate: true);
                Assert.That(builtVt, Is.True, vtError);

                string[] vgmatFiles = System.IO.Directory.GetFiles(tempFolder, "*.vgmat", System.IO.SearchOption.AllDirectories);
                string[] legacyProxyFiles = System.IO.Directory.GetFiles(tempFolder, "*_GPUDriven.asset", System.IO.SearchOption.AllDirectories);
                string[] svtFiles = System.IO.Directory.GetFiles(tempFolder, "*.vividvt", System.IO.SearchOption.AllDirectories);
                string[] streamFiles = System.IO.Directory.GetFiles(tempFolder, "*.vividvt.stream", System.IO.SearchOption.AllDirectories);

                Assert.That(vgmatFiles.Length, Is.EqualTo(1));
                Assert.That(legacyProxyFiles, Is.Empty);
                Assert.That(svtFiles.Length, Is.EqualTo(1));
                Assert.That(streamFiles, Is.Empty, "VT streams must live in Library/ DDC, never under Assets/.");
            }
            finally
            {
                if (goA != null)
                    Object.DestroyImmediate(goA);
                if (goB != null)
                    Object.DestroyImmediate(goB);
                if (AssetDatabase.IsValidFolder(tempFolder))
                    AssetDatabase.DeleteAsset(tempFolder);
            }
        }

        [Test]
        public void MeshSdfImporter_BakeScene_AutomaticallyCreatesSceneSurfaceCache()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Surface cache card capture requires a graphics device.");

            var shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);
            string tempFolder = "Assets/VividRP_TempSdfSceneBakeTest_" + System.Guid.NewGuid().ToString("N");
            string scenePath = tempFolder + "/TempSdfBakeScene.unity";
            string meshPath = tempFolder + "/TempCube.asset";
            string matPath = tempFolder + "/TempMat.mat";
            Scene scene = default;
            try
            {
                AssetDatabase.CreateFolder("Assets", System.IO.Path.GetFileName(tempFolder));
                var primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
                var cubeMesh = Object.Instantiate(primitive.GetComponent<MeshFilter>().sharedMesh);
                Object.DestroyImmediate(primitive);
                cubeMesh.name = "TempSdfCube";
                AssetDatabase.CreateAsset(cubeMesh, meshPath);

                var material = new Material(shader);
                material.SetFloat("_Surface", 0f);
                material.SetFloat("_AlphaClip", 0f);
                AssetDatabase.CreateAsset(material, matPath);
                AssetDatabase.SaveAssets();

                scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                var go = new GameObject("BakeTarget");
                SceneManager.MoveGameObjectToScene(go, scene);
                var renderer = go.AddComponent<MeshletRenderer>();
                var so = new SerializedObject(renderer);
                so.FindProperty("m_SourceMesh").objectReferenceValue = cubeMesh;
                var matsProp = so.FindProperty("m_SourceMaterials");
                matsProp.arraySize = 1;
                matsProp.GetArrayElementAtIndex(0).objectReferenceValue = material;
                so.ApplyModifiedPropertiesWithoutUndo();

                Assert.That(EditorSceneManager.SaveScene(scene, scenePath), Is.True);

                var result = VividMeshSdfImporter.BakeScene(scene, bakeSurfaceCache: true, showProgress: false);
                Assert.That(result.Cancelled, Is.False);
                Assert.That(result.FailedMeshCount, Is.EqualTo(0));
                Assert.That(result.AssignedRendererCount, Is.EqualTo(1));
                Assert.That(renderer.meshSdf, Is.Not.Null);
                Assert.That(renderer.meshSdf.DistanceField, Is.Not.Null);
                Assert.That(result.SurfaceCache, Is.Not.Null);
                Assert.That(result.SurfaceCache.IsUsable, Is.True);
                Assert.That(result.SceneSurfaceCache, Is.Not.Null);
                Assert.That(result.SceneSurfaceCache.gameObject.scene, Is.EqualTo(scene));
                Assert.That(result.SceneSurfaceCache.Cache, Is.SameAs(result.SurfaceCache));
            }
            finally
            {
                if (scene.IsValid() && scene.isLoaded)
                    EditorSceneManager.CloseScene(scene, true);
                if (AssetDatabase.IsValidFolder(tempFolder))
                    AssetDatabase.DeleteAsset(tempFolder);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MeshSdfScene_RefitsMovingInstancesWithoutManagedAllocations(bool useDiffuseSurfaces)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Mesh SDF scene uploads require a graphics device.");

            var shader = useDiffuseSurfaces ? Shader.Find("VividRP/Material/StandardLitSlab") : null;
            if (useDiffuseSurfaces)
                Assert.That(shader, Is.Not.Null);
            var material = useDiffuseSurfaces ? new Material(shader) : null;
            using var scene = useDiffuseSurfaces ? new VividMeshSdfGpuScene(shader) : new VividMeshSdfGpuScene();
            var database = new VividMeshletRendererDatabase();
            var mesh = new Mesh { subMeshCount = 1 };
            var texture = new Texture3D(2, 2, 2, GraphicsFormat.R16_SFloat, TextureCreationFlags.None);
            var field = ScriptableObject.CreateInstance<VividMeshSdfAsset>();
            var objects = new GameObject[5];
            try
            {
                texture.SetPixelData(new ushort[8], 0);
                texture.Apply(false, false);
                field.Initialize(mesh, texture, new Bounds(Vector3.zero, Vector3.one), Vector3.zero, 1f,
                    VividMeshSdfSignMode.Solid, 0f);
                MeshletRenderer moving = null;
                for (int i = 0; i < objects.Length; i++)
                {
                    var obj = new GameObject("MeshSdfInstance");
                    objects[i] = obj;
                    var renderer = Register(obj);
                    if (i == 0)
                        moving = renderer;
                }
                var movingTransform = moving.transform;

                for (int i = 0; i < 8; i++)
                    Move(i);
                var voxelBuffer = scene.Voxels;
                var surfaceBuffer = scene.DiffuseSurfaces;
                if (useDiffuseSurfaces)
                {
                    Assert.That(surfaceBuffer.count, Is.EqualTo(objects.Length));
                    var surfaceData = new VividMeshSdfGpuScene.DiffuseSurface[objects.Length];
                    surfaceBuffer.GetData(surfaceData);
                    Assert.That(surfaceData.All(surface => surface.AlbedoAndValid.w == 1f), Is.True);
                }
                Assert.That(scene.Fields.count, Is.EqualTo(1));
                Assert.That(scene.NodeCount, Is.EqualTo(3));

                long before = System.GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 64; i++)
                    Move(i);
                long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;

                Assert.That(allocated, Is.Zero);
                Assert.That(scene.Voxels, Is.SameAs(voxelBuffer));
                Assert.That(scene.DiffuseSurfaces, Is.SameAs(surfaceBuffer));
                Assert.That(scene.NodeCount, Is.EqualTo(3));

                MeshletRenderer Register(GameObject obj)
                {
                    obj.AddComponent<MeshFilter>().sharedMesh = mesh;
                    obj.AddComponent<MeshRenderer>().sharedMaterial = material;
                    var renderer = obj.AddComponent<MeshletRenderer>();
                    renderer.CaptureSourceFromGameObject();
                    using var serialized = new UnityEditor.SerializedObject(renderer);
                    serialized.FindProperty("m_MeshSdf").objectReferenceValue = field;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                    database.RegisterRenderer(renderer);
                    return renderer;
                }

                void Move(int step)
                {
                    movingTransform.position = new Vector3(step + 1f, 0f, 0f);
                    database.UpdateRendererTransformData(moving);
                    scene.Update(database);
                }
            }
            finally
            {
                foreach (var obj in objects)
                    Object.DestroyImmediate(obj);
                Object.DestroyImmediate(field);
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void MeshSdfScene_AcceptsStandardLitSlabDiffuseSurface()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Mesh SDF scene uploads require a graphics device.");

            var standardLitShader = Shader.Find("VividRP/Material/Archived/StandardLit (Archived)");
            var standardLitSlabShader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(standardLitShader, Is.Not.Null);
            Assert.That(standardLitSlabShader, Is.Not.Null);

            var material = new Material(standardLitSlabShader);
            using var scene = new VividMeshSdfGpuScene(standardLitShader, standardLitSlabShader);
            var database = new VividMeshletRendererDatabase();
            var mesh = new Mesh { subMeshCount = 1 };
            var texture = new Texture3D(2, 2, 2, GraphicsFormat.R16_SFloat, TextureCreationFlags.None);
            var field = ScriptableObject.CreateInstance<VividMeshSdfAsset>();
            var obj = new GameObject("MeshSdfSlabInstance");
            try
            {
                texture.SetPixelData(new ushort[8], 0);
                texture.Apply(false, false);
                field.Initialize(mesh, texture, new Bounds(Vector3.zero, Vector3.one), Vector3.zero, 1f,
                    VividMeshSdfSignMode.Solid, 0f);
                obj.AddComponent<MeshFilter>().sharedMesh = mesh;
                obj.AddComponent<MeshRenderer>().sharedMaterial = material;
                var renderer = obj.AddComponent<MeshletRenderer>();
                renderer.CaptureSourceFromGameObject();
                using (var serialized = new UnityEditor.SerializedObject(renderer))
                {
                    serialized.FindProperty("m_MeshSdf").objectReferenceValue = field;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }

                database.RegisterRenderer(renderer);
                scene.Update(database);

                Assert.That(scene.DiffuseSurfaces, Is.Not.Null);
                Assert.That(scene.DiffuseSurfaces.count, Is.EqualTo(1));
                var surfaceData = new VividMeshSdfGpuScene.DiffuseSurface[1];
                scene.DiffuseSurfaces.GetData(surfaceData);
                Assert.That(surfaceData[0].AlbedoAndValid.w, Is.EqualTo(1f));
            }
            finally
            {
                Object.DestroyImmediate(obj);
                Object.DestroyImmediate(field);
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void MeshSdfScene_SteadyUpdateSkipsWithoutAllocatingAndInvalidatesOnMutations()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Mesh SDF scene uploads require a graphics device.");

            var standardLitShader = Shader.Find("VividRP/Material/Archived/StandardLit (Archived)");
            var standardLitSlabShader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(standardLitShader, Is.Not.Null);
            Assert.That(standardLitSlabShader, Is.Not.Null);

            var material = new Material(standardLitSlabShader);
            material.SetColor("_BaseColor", Color.white);
            using var globalScene = new VividMeshSdfGpuScene(new VividSparseMeshSdfAtlas());
            using var lumenScene = new VividMeshSdfGpuScene(standardLitShader, standardLitSlabShader);
            var database = new VividMeshletRendererDatabase();
            var mesh = new Mesh { subMeshCount = 1 };
            var texture = new Texture3D(2, 2, 2, GraphicsFormat.R16_SFloat, TextureCreationFlags.None);
            var field = ScriptableObject.CreateInstance<VividMeshSdfAsset>();
            var obj = new GameObject("MeshSdfSteadySkipInstance");
            try
            {
                texture.SetPixelData(new ushort[8], 0);
                texture.Apply(false, false);
                field.Initialize(mesh, texture, new Bounds(Vector3.zero, Vector3.one), Vector3.zero, 1f,
                    VividMeshSdfSignMode.Solid, 0f);
                obj.AddComponent<MeshFilter>().sharedMesh = mesh;
                obj.AddComponent<MeshRenderer>().sharedMaterial = material;
                var renderer = obj.AddComponent<MeshletRenderer>();
                renderer.CaptureSourceFromGameObject();
                using (var serialized = new UnityEditor.SerializedObject(renderer))
                {
                    serialized.FindProperty("m_MeshSdf").objectReferenceValue = field;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }

                database.RegisterRenderer(renderer);
                globalScene.Update(database, 1);
                lumenScene.Update(database, 1);
                globalScene.Update(database, 2);
                lumenScene.Update(database, 2);

                uint globalRev = globalScene.Revision;
                uint lumenRev = lumenScene.Revision;
                long before = System.GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 64; i++)
                {
                    globalScene.Update(database, i + 3);
                    lumenScene.Update(database, i + 3);
                }
                long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
                Assert.That(globalScene.Revision, Is.EqualTo(globalRev));
                Assert.That(lumenScene.Revision, Is.EqualTo(lumenRev));

                // Material edit must immediately invalidate diffuse surface scene without rebuilding geometry-only scene.
                material.SetColor("_BaseColor", new Color(0.25f, 0.5f, 0.75f, 1f));
                globalScene.Update(database, 100);
                lumenScene.Update(database, 100);
                Assert.That(globalScene.Revision, Is.EqualTo(globalRev));
                Assert.That(lumenScene.Revision, Is.Not.EqualTo(lumenRev));
                lumenRev = lumenScene.Revision;

                // Texture3D content update must immediately invalidate both scenes.
                texture.Apply(false, false);
                globalScene.Update(database, 101);
                lumenScene.Update(database, 101);
                Assert.That(globalScene.Revision, Is.Not.EqualTo(globalRev));
                Assert.That(lumenScene.Revision, Is.Not.EqualTo(lumenRev));
                globalRev = globalScene.Revision;
                lumenRev = lumenScene.Revision;

                // Transform update must immediately invalidate both scenes.
                obj.transform.position = new Vector3(2f, 0f, 0f);
                database.UpdateRendererTransformData(renderer);
                globalScene.Update(database, 102);
                lumenScene.Update(database, 102);
                Assert.That(globalScene.Revision, Is.Not.EqualTo(globalRev));
                Assert.That(lumenScene.Revision, Is.Not.EqualTo(lumenRev));

                // Destroying the SDF asset must synchronously release both scenes on the next update.
                Object.DestroyImmediate(field);
                field = null;
                globalScene.Update(database, 103);
                lumenScene.Update(database, 103);
                Assert.That(globalScene.NodeCount, Is.Zero);
                Assert.That(lumenScene.NodeCount, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(obj);
                if (field != null)
                    Object.DestroyImmediate(field);
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void MeshLODNodeLayout_PreservesVersion6CPUFieldOffsets()
        {
            Assert.That(typeof(VividMeshLODNode).IsLayoutSequential, Is.True);
            AssertFieldOffset<VividMeshLODNode>(nameof(VividMeshLODNode.Bounds), 0);
            AssertFieldOffset<VividMeshLODNode>(nameof(VividMeshLODNode.ParentBounds), 16);
            AssertFieldOffset<VividMeshLODNode>(nameof(VividMeshLODNode.Error), 32);
            AssertFieldOffset<VividMeshLODNode>(nameof(VividMeshLODNode.ParentError), 36);
            AssertFieldOffset<VividMeshLODNode>(nameof(VividMeshLODNode.MeshletStartIndex), 40);
            AssertFieldOffset<VividMeshLODNode>(nameof(VividMeshLODNode.PackedMeshletCountLevel), 44);
        }

        [Test]
        public void MeshLODSharedLayout_HasHlslFieldOffsets()
        {
            Assert.That(typeof(Runtime.VirtualShadowMap.VirtualShadowMapLODHierarchy.Node).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<Runtime.VirtualShadowMap.VirtualShadowMapLODHierarchy.Node>(), Is.EqualTo(80));
            AssertFieldOffset<Runtime.VirtualShadowMap.VirtualShadowMapLODHierarchy.Node>("Min", 0);
            AssertFieldOffset<Runtime.VirtualShadowMap.VirtualShadowMapLODHierarchy.Node>("Max", 16);
            AssertFieldOffset<Runtime.VirtualShadowMap.VirtualShadowMapLODHierarchy.Node>("Range", 32);
            AssertFieldOffset<Runtime.VirtualShadowMap.VirtualShadowMapLODHierarchy.Node>("ErrorBounds", 48);
            AssertFieldOffset<Runtime.VirtualShadowMap.VirtualShadowMapLODHierarchy.Node>("ErrorMagnitude", 64);
            Assert.That(typeof(VividMeshLODNodePacked).IsLayoutSequential, Is.True);
            Assert.That(typeof(VividMeshLODGroup).IsLayoutSequential, Is.True);
            AssertFieldOffset<VividMeshLODNodePacked>(nameof(VividMeshLODNodePacked.GroupIndex), 0);
            AssertFieldOffset<VividMeshLODNodePacked>(nameof(VividMeshLODNodePacked.ParentGroupIndex), 4);
            AssertFieldOffset<VividMeshLODNodePacked>(nameof(VividMeshLODNodePacked.MeshletStartIndex), 8);
            AssertFieldOffset<VividMeshLODNodePacked>(nameof(VividMeshLODNodePacked.PackedMeshletCountLevel), 12);
            AssertFieldOffset<VividMeshLODGroup>(nameof(VividMeshLODGroup.Bounds), 0);
            AssertFieldOffset<VividMeshLODGroup>(nameof(VividMeshLODGroup.Error), 16);
            Assert.That(typeof(VividMeshLODGroupPacked).IsLayoutSequential, Is.True);
            Assert.That(typeof(VividMeshLODGroupOverflow).IsLayoutSequential, Is.True);
            AssertFieldOffset<VividMeshLODGroupPacked>(nameof(VividMeshLODGroupPacked.CenterX), 0);
            AssertFieldOffset<VividMeshLODGroupPacked>(nameof(VividMeshLODGroupPacked.CenterY), 4);
            AssertFieldOffset<VividMeshLODGroupPacked>(nameof(VividMeshLODGroupPacked.CenterZ), 8);
            AssertFieldOffset<VividMeshLODGroupPacked>(nameof(VividMeshLODGroupPacked.RadiusError), 12);
            AssertFieldOffset<VividMeshLODGroupOverflow>(nameof(VividMeshLODGroupOverflow.RadiusError), 0);
        }

        [Test]
        public void MeshLODSharedTable_InternsExactTransitionsAndRebuildsWithoutStaleIndices()
        {
            var group = new float4(123.456f, -234.567f, 345.678f, 31.464842f);
            const float error = 0.0036991127f;
            var source = new List<VividMeshLODNode> {
                VividMeshletMetadataPacking.PackMeshLODNode(group, default, -1f, error, 7, 1, 0),
                VividMeshletMetadataPacking.PackMeshLODNode(new float4(1, 2, 3, 4), group, error, 0, 8, 1, 1),
                VividMeshletMetadataPacking.PackMeshLODNode(new float4(2, 3, 4, 5), group, error, 0, 9, 1, 1),
                // Another scene asset/instance may have identical local data but
                // different meshlet offsets. Sharing must not alias its geometry.
                VividMeshletMetadataPacking.PackMeshLODNode(group, default, -1f, error, 300, 2, 0),
            };
            var table = new VividMeshLODGroupTable();
            table.Build(source);
            Assert.That(table.Groups.Count, Is.EqualTo(3));
            Assert.That(table.Nodes[0].ParentGroupIndex, Is.EqualTo(uint.MaxValue));
            Assert.That(table.Nodes[1].ParentGroupIndex, Is.EqualTo(table.Nodes[0].GroupIndex));
            Assert.That(table.Nodes[2].ParentGroupIndex, Is.EqualTo(table.Nodes[0].GroupIndex));
            Assert.That(table.Nodes[3].GroupIndex, Is.EqualTo(table.Nodes[0].GroupIndex));
            Assert.That(table.Nodes[3].MeshletStartIndex, Is.EqualTo(300));
            for (int i = 0; i < source.Count; i++)
                Assert.That(VividGPUDrivenBufferSetTests.ExpandMeshLODNode(table.Nodes[i], table.Groups), Is.EqualTo(source[i]));
            Assert.That(16 * table.Nodes.Count + 20 * table.Groups.Count, Is.LessThan(48 * source.Count));
            table.Build(source);
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++) table.Build(source);
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
            source.RemoveRange(0, 3);
            var changed = source[0]; changed.Bounds.x += 1f; source[0] = changed;
            table.Build(source);
            Assert.That(table.Nodes.Count, Is.EqualTo(1));
            Assert.That(table.Groups.Count, Is.EqualTo(1));
            Assert.That(table.Nodes[0].GroupIndex, Is.Zero);
            Assert.That(VividGPUDrivenBufferSetTests.ExpandMeshLODNode(table.Nodes[0], table.Groups), Is.EqualTo(changed));
            source.Clear(); table.Build(source);
            Assert.That(table.Groups, Is.Empty);
            Assert.That(table.Nodes, Is.Empty);
        }

        [Test]
        public void MeshLODSharedTable_DoesNotMergeDistinctFloatBits()
        {
            var bounds = new float4(1, 2, 3, 4);
            float error = 0.0012345f;
            var source = new[] {
                VividMeshletMetadataPacking.PackMeshLODNode(bounds, default, -1, error, 0, 1, 0),
                VividMeshletMetadataPacking.PackMeshLODNode(bounds, default, -1, math.asfloat(math.asuint(error) + 1), 1, 1, 0),
                VividMeshletMetadataPacking.PackMeshLODNode(bounds, default, -1, 0f, 2, 1, 0),
                VividMeshletMetadataPacking.PackMeshLODNode(bounds, default, -1, math.asfloat(0x80000000u), 3, 1, 0),
            };
            var table = new VividMeshLODGroupTable(); table.Build(source);
            Assert.That(table.Groups.Count, Is.EqualTo(4));
            for (int i = 0; i < source.Length; i++)
                Assert.That(math.asuint(VividGPUDrivenBufferSetTests.ExpandMeshLODNode(table.Nodes[i], table.Groups).Error), Is.EqualTo(math.asuint(source[i].Error)));
        }

        [Test]
        public void MeshLODSharedQuantization_RoundsAllHalfBoundariesUpward()
        {
            for (uint bits = 0; bits <= 0x7bff; bits++)
            {
                float exact = math.f16tof32(bits);
                Assert.That(VividMeshLODGroupQuantizer.RoundUpHalf(exact), Is.EqualTo(exact));
                if (bits > 0)
                {
                    float below = math.asfloat(math.asuint(exact) - 1);
                    Assert.That(VividMeshLODGroupQuantizer.RoundUpHalf(below), Is.EqualTo(exact));
                }
                float above = math.asfloat(math.asuint(exact) + 1);
                Assert.That(VividMeshLODGroupQuantizer.RoundUpHalf(above), Is.GreaterThanOrEqualTo(above));
                if (bits < 0x7bff)
                    Assert.That(VividMeshLODGroupQuantizer.RoundUpHalf(above), Is.EqualTo(math.f16tof32(bits + 1)));
            }
            Assert.That(VividMeshLODGroupQuantizer.RoundUpHalf(float.MaxValue), Is.EqualTo(float.MaxValue));
        }

        [Test]
        public void MeshLODSharedQuantization_ClosesHierarchyAndInternsFinalValues()
        {
            float childRadius = 1.0003999471664429f;
            var source = new[] {
                new VividMeshLODGroup { Bounds = new float4(0, 0, 0, 2), Error = .10001f },
                new VividMeshLODGroup { Bounds = new float4(2 - childRadius, 0, 0, childRadius), Error = .05f },
                new VividMeshLODGroup { Bounds = new float4(0, 0, 0, 3), Error = .2f },
                new VividMeshLODGroup { Bounds = new float4(0, 0, 0, 2), Error = .10001f },
            };
            var nodes = new List<VividMeshLODNodePacked> {
                new() { GroupIndex = 0, ParentGroupIndex = 2, MeshletStartIndex = 9 },
                new() { GroupIndex = 1, ParentGroupIndex = 0 },
                new() { GroupIndex = 2, ParentGroupIndex = uint.MaxValue },
                new() { GroupIndex = 3, ParentGroupIndex = uint.MaxValue, MeshletStartIndex = 80 },
                new() { GroupIndex = 1, ParentGroupIndex = 3 },
            };
            var groups = new List<VividMeshLODGroup>(source);
            var packed = new List<VividMeshLODGroupPacked>();
            var overflow = new List<VividMeshLODGroupOverflow>();
            var quantizer = new VividMeshLODGroupQuantizer();
            quantizer.Build(nodes, groups, packed, overflow);
            Assert.That(groups.Count, Is.EqualTo(3));
            Assert.That(groups[0].Bounds.w, Is.GreaterThan(2f), "Individually rounded spheres would break containment.");
            Assert.That(nodes[0].GroupIndex, Is.EqualTo(nodes[3].GroupIndex));
            Assert.That(nodes[1].ParentGroupIndex, Is.EqualTo(nodes[0].GroupIndex));
            Assert.That(nodes[2].ParentGroupIndex, Is.EqualTo(uint.MaxValue));
            Assert.That(nodes[3].MeshletStartIndex, Is.EqualTo(80));
            for (int i = 0; i < groups.Count; i++) Assert.That(packed[i].Decode(overflow), Is.EqualTo(groups[i]));
            foreach (var node in nodes)
            {
                if (!node.HasParent) continue;
                var child = groups[(int)node.GroupIndex]; var parent = groups[(int)node.ParentGroupIndex];
                double distance = math.length((double3)child.Bounds.xyz - (double3)parent.Bounds.xyz);
                Assert.That((double)parent.Bounds.w, Is.GreaterThanOrEqualTo(distance + child.Bounds.w));
                Assert.That(parent.Error, Is.GreaterThanOrEqualTo(child.Error));
            }
            var saved = groups.ToArray();
            for (int i = 0; i < 4; i++) quantizer.Build(nodes, groups, packed, overflow);
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++) quantizer.Build(nodes, groups, packed, overflow);
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
            CollectionAssert.AreEqual(saved, groups, "Re-encoding stable decoded data must not accumulate inflation.");
            Assert.That(source[0].Bounds.w, Is.EqualTo(2f));
            nodes.Clear(); groups.Clear(); quantizer.Build(nodes, groups, packed, overflow);
            Assert.That(packed, Is.Empty); Assert.That(overflow, Is.Empty);
        }

        [Test]
        public void MeshLODSharedQuantization_OverflowAndInvalidBoundsRemainConservative()
        {
            var nodes = new List<VividMeshLODNodePacked>();
            var groups = new List<VividMeshLODGroup> {
                new() { Bounds = new float4(1e20f, -1e20f, 1, 70000), Error = .123456f },
                new() { Bounds = new float4(1, 2, 3, 1), Error = 70000 },
                new() { Bounds = new float4(1, 2, 3, 1), Error = math.asfloat(1u) },
                new() { Bounds = new float4(float.NaN, 0, 0, 1), Error = 0 },
                new() { Bounds = new float4(1, 2, 3, 1), Error = -1 },
            };
            for (int i = 0; i < groups.Count; i++) nodes.Add(new() { GroupIndex = (uint)i, ParentGroupIndex = uint.MaxValue });
            var packed = new List<VividMeshLODGroupPacked>(); var overflow = new List<VividMeshLODGroupOverflow>();
            new VividMeshLODGroupQuantizer().Build(nodes, groups, packed, overflow);
            Assert.That(overflow.Count, Is.EqualTo(4));
            Assert.That(groups[0].Bounds.xyz, Is.EqualTo(new float3(1e20f, -1e20f, 1)));
            Assert.That(groups[0].Bounds.w, Is.EqualTo(70000));
            Assert.That(groups[1].Error, Is.EqualTo(70000));
            Assert.That(packed[2].HasOverflow, Is.False);
            Assert.That(groups[2].Error, Is.EqualTo(math.f16tof32(1u)));
            Assert.That(groups[3].Bounds.w, Is.EqualTo(float.PositiveInfinity));
            Assert.That(groups[3].Error, Is.EqualTo(float.MaxValue));
            for (int i = 0; i < groups.Count; i++) Assert.That(packed[i].Decode(overflow), Is.EqualTo(groups[i]));
        }

        [Test]
        public void MeshLODSharedQuantization_UnboundedRepairRemainsStable()
        {
            var nodes = new List<VividMeshLODNodePacked> {
                new() { GroupIndex = 0, ParentGroupIndex = uint.MaxValue },
                new() { GroupIndex = 1, ParentGroupIndex = 0 },
            };
            var groups = new List<VividMeshLODGroup> {
                new() { Bounds = new float4(-3e38f, 0, 0, 1), Error = .01f },
                new() { Bounds = new float4(3e38f, 0, 0, 1), Error = .02f },
            };
            var packed = new List<VividMeshLODGroupPacked>(); var overflow = new List<VividMeshLODGroupOverflow>();
            var quantizer = new VividMeshLODGroupQuantizer();
            quantizer.Build(nodes, groups, packed, overflow);
            Assert.That(groups[0].Bounds.x, Is.EqualTo(-3e38f));
            Assert.That(groups[0].Bounds.w, Is.EqualTo(float.PositiveInfinity));
            Assert.That(groups[0].Error, Is.EqualTo(groups[1].Error));
            Assert.That(packed[0].HasOverflow, Is.True);
            var saved = groups.ToArray();
            quantizer.Build(nodes, groups, packed, overflow);
            CollectionAssert.AreEqual(saved, groups);
        }

        [Test]
        public void MeshLODSharedQuantization_ClosureGuardsSmallCenterDisplacements()
        {
            var nodes = new List<VividMeshLODNodePacked> {
                new() { GroupIndex = 0, ParentGroupIndex = uint.MaxValue },
                new() { GroupIndex = 1, ParentGroupIndex = 0 },
            };
            var groups = new List<VividMeshLODGroup> {
                new() { Bounds = new float4(0, 0, 0, 1e30f), Error = 0 },
                new() { Bounds = new float4(1, 0, 0, 1e30f), Error = 0 },
            };
            new VividMeshLODGroupQuantizer().Build(nodes, groups, new(), new());
            // Even FP64 rounds (1e30f + 1) back to 1e30f. Exact containment
            // still requires the parent radius to exceed the child's radius.
            Assert.That(groups[0].Bounds.w, Is.GreaterThan(groups[1].Bounds.w));
        }

        // The standalone runner calls this outside Unity to feed the production
        // C# encoder's bytes to D3D12. This is not a Unity Test Framework test.
        public static void ExportQuantizedLODProbe(string directory)
        {
            var nodes = new List<VividMeshLODNodePacked>(); var groups = new List<VividMeshLODGroup>();
            using (var reader = new System.IO.BinaryReader(System.IO.File.OpenRead(System.IO.Path.Combine(directory, "lod-source-nodes.bin"))))
                while (reader.BaseStream.Position < reader.BaseStream.Length)
                    nodes.Add(new() { GroupIndex = reader.ReadUInt32(), ParentGroupIndex = reader.ReadUInt32(),
                        MeshletStartIndex = reader.ReadUInt32(), PackedMeshletCountLevel = reader.ReadUInt32() });
            using (var reader = new System.IO.BinaryReader(System.IO.File.OpenRead(System.IO.Path.Combine(directory, "lod-source-groups.bin"))))
                while (reader.BaseStream.Position < reader.BaseStream.Length)
                    groups.Add(new() { Bounds = new float4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()), Error = reader.ReadSingle() });
            // Include the grandparent dependency for hierarchy closure, then expose
            // the middle as a root for the probe's independent two-level test.
            for (int i = 0; i < nodes.Count; i += 3) { var n = nodes[i]; n.ParentGroupIndex = nodes[i + 2].GroupIndex; nodes[i] = n; }
            var packed = new List<VividMeshLODGroupPacked>(); var overflow = new List<VividMeshLODGroupOverflow>();
            new VividMeshLODGroupQuantizer().Build(nodes, groups, packed, overflow);
            using (var writer = new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(directory, "lod-nodes.bin"))))
                for (int i = 0; i < nodes.Count; i++) {
                    var n = nodes[i]; if (i % 3 == 0) n.ParentGroupIndex = uint.MaxValue;
                    writer.Write(n.GroupIndex); writer.Write(n.ParentGroupIndex); writer.Write(n.MeshletStartIndex); writer.Write(n.PackedMeshletCountLevel);
                }
            using (var writer = new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(directory, "lod-groups.bin"))))
                foreach (var g in packed) { writer.Write(g.Center.x); writer.Write(g.Center.y); writer.Write(g.Center.z); writer.Write(g.RadiusError); }
            using (var writer = new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(directory, "lod-overflow.bin")))) {
                foreach (var g in overflow) { writer.Write(g.RadiusError.x); writer.Write(g.RadiusError.y); }
                if (overflow.Count == 0) { writer.Write(0f); writer.Write(0f); }
            }
            using (var writer = new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(directory, "lod-decoded.bin"))))
                foreach (var g in groups) { writer.Write(g.Bounds.x); writer.Write(g.Bounds.y); writer.Write(g.Bounds.z); writer.Write(g.Bounds.w); writer.Write(g.Error); }
            System.Console.WriteLine($"Encoded {nodes.Count} LOD nodes, {groups.Count} shared groups, {overflow.Count} overflow records with production C#.");
        }

        [Test]
        public void InstanceDataLayout_HasHlslFieldOffsets()
        {
            Assert.That(typeof(VividInstanceData).IsLayoutSequential, Is.True);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.ObjectToWorldMatrix), 0);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.WorldToObjectMatrix), 64);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.AABBMin), 128);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.AABBMax), 144);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.TopMeshLODStartIndex), 160);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.TotalMeshLODCount), 164);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.MaterialIndex), 168);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.MeshLODLevelCount), 172);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.LODErrorScale), 176);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.PassMask), 180);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.Flags), 184);
            AssertFieldOffset<VividInstanceData>(nameof(VividInstanceData.ShaderUserValue), 188);
        }

        [Test]
        public void MeshletVertexLayout_HasHlslFieldOffsets()
        {
            Assert.That(typeof(VividMeshletVertex).IsLayoutSequential, Is.True);
            AssertFieldOffset<VividMeshletVertex>(nameof(VividMeshletVertex.PositionXY), 0);
            AssertFieldOffset<VividMeshletVertex>(nameof(VividMeshletVertex.PositionYZ), 4);
            AssertFieldOffset<VividMeshletVertex>(nameof(VividMeshletVertex.PositionZUV), 8);
            AssertFieldOffset<VividMeshletVertex>(nameof(VividMeshletVertex.UVAndFlags), 12);
            AssertFieldOffset<VividMeshletVertex>(nameof(VividMeshletVertex.TangentFrame), 16);
        }

        [Test]
        public void MeshletVertexQuantization_HasBoundedRelativeErrorAndPreservesSpecialValues()
        {
            var random = new System.Random(1234);
            for (int i = 0; i < 10000; i++)
            {
                uint bits = (uint) random.Next() | ((i & 1) != 0 ? 0x80000000u : 0u);
                float value = math.asfloat(bits);
                float decoded = VividMeshletVertexPacking.DecodeFloat(VividMeshletVertexPacking.EncodeFloat(value));
                if (float.IsNaN(value)) Assert.That(float.IsNaN(decoded), Is.True);
                else if (math.abs(value) < math.asfloat(0x00800000u)) Assert.That(decoded, Is.Zero);
                else if (math.isfinite(value))
                {
                    Assert.That(math.isfinite(decoded), Is.True);
                    Assert.That(math.abs((decoded - value) / value), Is.LessThanOrEqualTo(1f / 65536f));
                    Assert.That(VividMeshletVertexPacking.EncodeFloat(decoded), Is.EqualTo(VividMeshletVertexPacking.EncodeFloat(value)));
                }
            }
            foreach (float value in new[] { float.NaN, math.asfloat(0x7F800001u), float.PositiveInfinity, float.NegativeInfinity, float.MaxValue, float.MinValue })
            {
                float decoded = VividMeshletVertexPacking.DecodeFloat(VividMeshletVertexPacking.EncodeFloat(value));
                if (float.IsNaN(value)) Assert.That(float.IsNaN(decoded), Is.True);
                else if (float.IsInfinity(value)) Assert.That(decoded, Is.EqualTo(value));
                else Assert.That(math.isfinite(decoded), Is.True);
            }
        }

        [Test]
        public void MeshletVertexQuantization_SettersPreserveOtherBitFields()
        {
            var vertex = VividMeshletVertexPacking.Pack(new float3(12.123f, -34.321f, 56.987f),
                new float3(0, 0, 1), new float4(1, 0, 0, -1), new float2(-9.876f, 1234.567f));
            uint frame = vertex.TangentFrame;
            uint flags = vertex.UVAndFlags & 0xE0000000u;
            float2 uv = vertex.UV;
            vertex.Position = new float3(-654.123f, 0.00321f, 76.987f);
            Assert.That(vertex.UV, Is.EqualTo(uv));
            float3 position = vertex.Position;
            vertex.UV = new float2(0.12345f, -0.67891f);
            Assert.That(vertex.Position, Is.EqualTo(position));
            Assert.That(vertex.TangentFrame, Is.EqualTo(frame));
            Assert.That(vertex.UVAndFlags & 0xE0000000u, Is.EqualTo(flags));
        }

        [Test]
        public void MeshletVertexQuantization_ExpandsRendererBoundsConservatively()
        {
            var random = new System.Random(4312);
            for (int sample = 0; sample < 2500; sample++)
            {
                float scale = math.exp2(sample % 41 - 20);
                var source = new Bounds(new Vector3((float) random.NextDouble() - 0.5f,
                        (float) random.NextDouble() - 0.5f, (float) random.NextDouble() - 0.5f) * scale,
                    new Vector3((float) random.NextDouble(), (float) random.NextDouble(),
                        (float) random.NextDouble()) * scale);
                Bounds expanded = VividMeshletVertexPacking.ExpandBoundsForQuantization(source);
                for (int i = 0; i < 8; i++)
                {
                    var p = new float3((i & 1) == 0 ? source.min.x : source.max.x,
                        (i & 2) == 0 ? source.min.y : source.max.y,
                        (i & 4) == 0 ? source.min.z : source.max.z);
                    float3 q = VividMeshletVertexPacking.QuantizePosition(p);
                    Assert.That(math.all(q >= (float3) expanded.min) && math.all(q <= (float3) expanded.max), Is.True);
                    Assert.That(math.all(p >= (float3) expanded.min) && math.all(p <= (float3) expanded.max), Is.True);
                }
            }
        }

        [Test]
        public void MeshletVertexQuantization_StableCallsAllocateNothing()
        {
            var position = new float3(1.234f, 5.678f, -9.1011f);
            var normal = new float3(0, 0, -1);
            var tangent = new float4(1, 0, 0, -1);
            var uv = new float2(0.123f, -6.789f);
            var bounds = new Bounds(Vector3.one, Vector3.one * 3f);
            float sum = 0;
            for (int i = 0; i < 32; i++)
            {
                sum += VividMeshletVertexPacking.UnpackTangent(VividMeshletVertexPacking.Pack(position, normal, tangent, uv)).x;
                sum += VividMeshletVertexPacking.ExpandBoundsForQuantization(bounds).extents.x;
            }
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1024; i++)
            {
                sum += VividMeshletVertexPacking.UnpackTangent(VividMeshletVertexPacking.Pack(position, normal, tangent, uv)).x;
                sum += VividMeshletVertexPacking.ExpandBoundsForQuantization(bounds).extents.x;
            }
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
            Assert.That(math.isfinite(sum), Is.True);
        }

        [Test]
        public void CullingContexts_HaveHlslFieldOffsets()
        {
            Assert.That(typeof(VividGPUCullingContext).IsLayoutSequential, Is.True);
            Assert.That(typeof(VividGPULODSelectionContext).IsLayoutSequential, Is.True);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.ViewProjectionMatrix), 0);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.ViewMatrix), 64);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.CameraPosition), 128);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.FrustumPlanes), 144);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.CullingSphereLS), 240);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.PassMask), 256);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.CameraIsPerspective), 260);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.BaseStartInstance), 264);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.MeshletListBuildJobsOffset), 268);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.MeshletRenderRequestsOffset), 272);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.Padding0), 276);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.Padding1), 280);
            AssertFieldOffset<VividGPUCullingContext>(nameof(VividGPUCullingContext.Padding2), 284);
            AssertFieldOffset<VividGPULODSelectionContext>(nameof(VividGPULODSelectionContext.ViewProjectionMatrix), 0);
            AssertFieldOffset<VividGPULODSelectionContext>(nameof(VividGPULODSelectionContext.CameraPosition), 64);
            AssertFieldOffset<VividGPULODSelectionContext>(nameof(VividGPULODSelectionContext.CameraUp), 80);
            AssertFieldOffset<VividGPULODSelectionContext>(nameof(VividGPULODSelectionContext.CameraRight), 96);
            AssertFieldOffset<VividGPULODSelectionContext>(nameof(VividGPULODSelectionContext.ScreenSizePixels), 112);
            AssertFieldOffset<VividGPULODSelectionContext>(nameof(VividGPULODSelectionContext.Padding0), 120);
            AssertFieldOffset<VividGPULODSelectionContext>(nameof(VividGPULODSelectionContext.Padding1), 124);
        }

        [Test]
        public void MaterialProgramGpuData_HasFrozenFieldOffsets()
        {
            AssertFieldOffset<VividMaterialRuntimeHeader>(
                nameof(VividMaterialRuntimeHeader.ProgramID),
                0);
            AssertFieldOffset<VividMaterialRuntimeHeader>(
                nameof(VividMaterialRuntimeHeader.ParameterAddress),
                4);
            AssertFieldOffset<VividMaterialRuntimeHeader>(
                nameof(VividMaterialRuntimeHeader.ResourceBindingAddress),
                8);
            AssertFieldOffset<VividMaterialRuntimeHeader>(
                nameof(VividMaterialRuntimeHeader.Flags),
                12);

            AssertFieldOffset<VividMaterialProgramData>(
                nameof(VividMaterialProgramData.Version),
                0);
            AssertFieldOffset<VividMaterialProgramData>(
                nameof(VividMaterialProgramData.CoverageProgramID),
                4);
            AssertFieldOffset<VividMaterialProgramData>(
                nameof(VividMaterialProgramData.SurfaceProgramID),
                8);
            AssertFieldOffset<VividMaterialProgramData>(
                nameof(VividMaterialProgramData.TransportProgramID),
                12);
            AssertFieldOffset<VividMaterialProgramData>(
                nameof(VividMaterialProgramData.ParameterLayoutID),
                16);
            AssertFieldOffset<VividMaterialProgramData>(
                nameof(VividMaterialProgramData.ResourceLayoutID),
                20);
            AssertFieldOffset<VividMaterialProgramData>(
                nameof(VividMaterialProgramData.CapabilityFlags),
                24);
            AssertFieldOffset<VividMaterialProgramData>(
                nameof(VividMaterialProgramData.ExecutionClass),
                28);

            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.AlbedoColor), 0);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.TextureTilingOffset), 16);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Emission), 32);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.MetallicSmoothnessRemap), 48);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.AmbientOcclusionRemap), 64);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.SurfaceBindingIndex), 80);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.NormalsStrength), 84);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Roughness), 88);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Metallic), 92);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.SpecularAAScreenSpaceVariance), 96);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.SpecularAAThreshold), 100);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.GeometryFlags), 104);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.MaterialFlags), 108);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.RendererListID), 112);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.AlphaClipThreshold), 116);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Padding0), 120);
            AssertFieldOffset<VividMaterialData>(nameof(VividMaterialData.Padding1), 124);

            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.BaseAlbedoColor),
                0);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.BaseTextureTilingOffset),
                16);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.BaseMetallicSmoothnessRemap),
                32);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.BaseAmbientOcclusionRemap),
                48);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.BaseNormalsStrength),
                64);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.BaseRoughness),
                68);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.BaseMetallic),
                72);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.BaseMaskMode),
                76);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.TopAlbedoColor),
                80);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.TopTextureTilingOffset),
                96);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.TopMetallicSmoothnessRemap),
                112);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.TopAmbientOcclusionRemap),
                128);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.TopNormalsStrength),
                144);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.TopRoughness),
                148);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.TopMetallic),
                152);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.TopMaskMode),
                156);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.Emission),
                160);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.LayerOperator),
                176);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.LayerWeight),
                180);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.AlphaClipThreshold),
                184);
            AssertFieldOffset<VividDualSlabMaterialData>(
                nameof(VividDualSlabMaterialData.Padding0),
                188);

            AssertFieldOffset<VividSurfaceBindingData>(
                nameof(VividSurfaceBindingData.BaseColorResource),
                0);
            AssertFieldOffset<VividSurfaceBindingData>(
                nameof(VividSurfaceBindingData.NormalResource),
                4);
            AssertFieldOffset<VividSurfaceBindingData>(
                nameof(VividSurfaceBindingData.MaskResource),
                8);
            AssertFieldOffset<VividSurfaceBindingData>(
                nameof(VividSurfaceBindingData.Flags),
                12);
            AssertFieldOffset<VividSurfaceBindingData>(
                nameof(VividSurfaceBindingData.UVScaleBias),
                16);

            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.BaseColorResource),
                0);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.NormalResource),
                4);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.MaskResource),
                8);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.SurfaceBindingFlags),
                12);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.UVScaleBias),
                16);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.TextureTilingOffset),
                32);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.MetallicSmoothnessRemap),
                48);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.AmbientOcclusionRemap),
                64);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.NormalsStrength),
                80);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.MaskMode),
                84);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.Padding0),
                88);
            AssertFieldOffset<VividMaterialResourceData>(
                nameof(VividMaterialResourceData.Padding1),
                92);
        }

        [Test]
        public void MeshletMetadataPacking_PreservesOffsetsCountsAndConservativeCone()
        {
            var random = new System.Random(28471);
            for (int index = 0; index < 4096; index++)
            {
                float3 sourceAxis = NextUnitVector(random);
                float sourceCutoff = (float) (random.NextDouble() * 1.8 - 0.9);
                VividMeshlet meshlet = VividMeshletMetadataPacking.PackMeshlet(
                    123456789u,
                    987654321u,
                    128u,
                    127u,
                    new float4(1000.25f, -2000.5f, 3.75f, 42.0f),
                    sourceAxis,
                    sourceCutoff);

                Assert.That(meshlet.VertexOffset, Is.EqualTo(123456789u));
                Assert.That(meshlet.TriangleOffset, Is.EqualTo(987654321u));
                Assert.That(meshlet.VertexCount, Is.EqualTo(128u));
                Assert.That(meshlet.TriangleCount, Is.EqualTo(127u));
                Assert.That(VividMeshletMetadataPacking.IsConeValid(meshlet.PackedCone), Is.True);
                Assert.That(math.all(math.isfinite(meshlet.ConeAxis)), Is.True);

                float3 decodedAxis = meshlet.ConeAxis.xyz;
                float decodedCutoff = meshlet.ConeApexCutoff.w;
                for (int sampleIndex = 0; sampleIndex < 16; sampleIndex++)
                {
                    float3 viewDirection = NextUnitVector(random);
                    if (math.dot(viewDirection, decodedAxis) >= decodedCutoff)
                    {
                        Assert.That(
                            math.dot(viewDirection, sourceAxis),
                            Is.GreaterThanOrEqualTo(sourceCutoff - 1e-5f));
                    }
                }
            }
        }

        [Test]
        public void MeshletMetadataPacking_RejectsInvalidConeAndPreservesSharedLODTransition()
        {
            VividMeshlet meshlet = VividMeshletMetadataPacking.PackMeshlet(
                1u,
                2u,
                3u,
                4u,
                new float4(0.0f, 0.0f, 0.0f, 1.0f),
                new float3(float.NaN, 0.0f, 1.0f),
                0.25f);
            Assert.That(VividMeshletMetadataPacking.IsConeValid(meshlet.PackedCone), Is.False);
            Assert.That(meshlet.ConeAxis, Is.EqualTo(float4.zero));

            float3 sourceAxis = math.normalize(new float3(1.0f, 2.0f, 3.0f));
            var propertyPackedMeshlet = new VividMeshlet
            {
                ConeAxis = new float4(sourceAxis, 0.0f),
                ConeApexCutoff = new float4(0.0f, 0.0f, 0.0f, 0.4f),
            };
            Assert.That(VividMeshletMetadataPacking.IsConeValid(propertyPackedMeshlet.PackedCone), Is.True);
            Assert.That(propertyPackedMeshlet.ConeApexCutoff.w, Is.GreaterThan(0.4f));

            var bounds = new float4(10.0f, -4.0f, 3.0f, 2.0f);
            var parentBounds = new float4(14.0f, -1.0f, 3.0f, 8.0f);
            VividMeshLODNode node = VividMeshletMetadataPacking.PackMeshLODNode(
                bounds,
                parentBounds,
                0.03125f,
                0.0078125f,
                uint.MaxValue - 7u,
                17u,
                9u);

            Assert.That(node.Bounds, Is.EqualTo(bounds));
            Assert.That(node.ParentBounds, Is.EqualTo(parentBounds));
            Assert.That(node.ParentError, Is.EqualTo(0.03125f));
            Assert.That(node.Error, Is.EqualTo(0.0078125f));
            Assert.That(node.MeshletStartIndex, Is.EqualTo(uint.MaxValue - 7u));
            Assert.That(node.MeshletCount, Is.EqualTo(17u));
            Assert.That(node.LevelIndex, Is.EqualTo(9u));

            var largeBounds = new float4(1.0e10f, -2.0e10f, 3.0e10f, 1.0e8f);
            var largeParentBounds = new float4(1.1e10f, -1.8e10f, 3.3e10f, 4.0e8f);
            VividMeshLODNode largeNode = VividMeshletMetadataPacking.PackMeshLODNode(
                largeBounds,
                largeParentBounds,
                0.0012345f,
                0.0005f,
                0u,
                1u,
                0u);
            Assert.That(math.isfinite(largeNode.ParentBounds.w), Is.True);
            Assert.That(largeNode.ParentBounds, Is.EqualTo(largeParentBounds));
            Assert.That(largeNode.ParentError, Is.EqualTo(0.0012345f));
        }

        [Test]
        public void MeshletVertexPacking_QuantizesFieldsAndPreservesDirectionPrecision()
        {
            var random = new System.Random(918273);
            var position = new float3(-1234.125f, 0.0009765625f, 87654.5f);
            var uv = new float2(-17.25f, 8192.125f);

            for (int index = 0; index < 4096; index++)
            {
                float3 normal = NextUnitVector(random);
                float3 tangentDirection = math.normalizesafe(math.cross(normal, NextUnitVector(random)));
                float handedness = (index & 1) == 0 ? 1.0f : -1.0f;
                VividMeshletVertex packed = VividMeshletVertexPacking.Pack(
                    position,
                    normal,
                    new float4(tangentDirection, handedness),
                    uv
                );

                Assert.That(math.all(math.asuint(packed.Position) == math.asuint(VividMeshletVertexPacking.QuantizePosition(position))), Is.True);
                Assert.That(math.all(math.asuint(packed.UV) == math.asuint(new float2(
                    VividMeshletVertexPacking.DecodeFloat(VividMeshletVertexPacking.EncodeFloat(uv.x)),
                    VividMeshletVertexPacking.DecodeFloat(VividMeshletVertexPacking.EncodeFloat(uv.y))))), Is.True);
                Assert.That(packed.Reserved, Is.Zero);

                float3 decodedNormal = VividMeshletVertexPacking.UnpackNormal(packed);
                float4 decodedTangent = VividMeshletVertexPacking.UnpackTangent(packed);
                Assert.That(DirectionErrorDegrees(normal, decodedNormal), Is.LessThanOrEqualTo(0.1f));
                Assert.That(
                    DirectionErrorDegrees(tangentDirection, decodedTangent.xyz),
                    Is.LessThanOrEqualTo(0.5f)
                );
                Assert.That(decodedTangent.w, Is.EqualTo(handedness));
            }
        }

        [Test]
        public void MeshletVertexPacking_RejectsInvalidDirectionsWithoutProducingNaN()
        {
            VividMeshletVertex packed = VividMeshletVertexPacking.Pack(
                new float3(1.0f, 2.0f, 3.0f),
                new float3(float.NaN, 0.0f, 1.0f),
                new float4(float.PositiveInfinity, 0.0f, 0.0f, -1.0f),
                new float2(4.0f, 5.0f)
            );

            Assert.That(packed.PackedNormal, Is.Zero);
            Assert.That(packed.PackedTangent, Is.Zero);
            Assert.That(VividMeshletVertexPacking.UnpackNormal(packed), Is.EqualTo(float3.zero));
            Assert.That(VividMeshletVertexPacking.UnpackTangent(packed), Is.EqualTo(float4.zero));
        }

        [Test]
        public void Upload_CreatesExpectedBufferCounts_WhenSceneDataContainsData()
        {
            var sceneData = new VividGPUDrivenSceneData();
            sceneData.MutableInstances.Add(new VividInstanceData
            {
                ObjectToWorldMatrix = float4x4.identity,
                WorldToObjectMatrix = float4x4.identity,
            });
            sceneData.AddLegacyMaterial(new VividMaterialData
            {
                AlbedoColor = new float4(1.0f, 1.0f, 1.0f, 1.0f),
            });
            sceneData.MutableSurfaceBindings.Add(new VividSurfaceBindingData
            {
                BaseColorResource = 4u,
                UVScaleBias = new float4(1.0f, 1.0f, 0.0f, 0.0f),
            });
            VividGPUDrivenBufferSetTests.AddMeshLODNode(sceneData, new VividMeshLODNode
            {
                MeshletStartIndex = 0,
                MeshletCount = 1,
            });
            sceneData.MutableMeshlets.Add(new VividMeshlet
            {
                VertexCount = 3,
                TriangleCount = 1,
            });
            sceneData.MutableVertices.Add(new VividMeshletVertex
            {
                Position = new float3(0.0f, 0.0f, 0.0f),
            });
            sceneData.MutableIndices.Add(0);
            sceneData.MutableIndices.Add(1);
            sceneData.MutableIndices.Add(2);

            using var bufferSet = new VividGPUDrivenBufferSet();
            bufferSet.Upload(sceneData);

            Assert.That(bufferSet.InstanceCount, Is.EqualTo(1));
            Assert.That(bufferSet.MaterialCount, Is.EqualTo(1));
            Assert.That(bufferSet.MaterialRuntimeHeaderCount, Is.EqualTo(1));
            Assert.That(
                bufferSet.MaterialProgramCount,
                Is.EqualTo(
                    MaterialProgramContract.ProductionCatalogProgramCount));
            Assert.That(bufferSet.DualSlabMaterialCount, Is.Zero);
            Assert.That(bufferSet.SurfaceBindingCount, Is.EqualTo(1));
            Assert.That(bufferSet.MeshLODNodeCount, Is.EqualTo(1));
            Assert.That(bufferSet.MeshletCount, Is.EqualTo(1));
            Assert.That(bufferSet.SharedVertexCount, Is.EqualTo(1));
            Assert.That(bufferSet.SharedIndexCount, Is.EqualTo(3));
            Assert.That(bufferSet.InstanceDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.MaterialDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.DualSlabMaterialDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.MaterialParameterDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.MaterialResourceDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.MaterialRuntimeHeaderBuffer, Is.Not.Null);
            Assert.That(bufferSet.MaterialProgramBuffer, Is.Not.Null);
            Assert.That(bufferSet.SurfaceBindingDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.MeshLODNodesBuffer, Is.Not.Null);
            Assert.That(bufferSet.MeshLODGroupsBuffer, Is.Not.Null);
            Assert.That(bufferSet.MeshLODNodesBuffer.stride, Is.EqualTo(16));
            Assert.That(bufferSet.MeshLODGroupsBuffer.stride, Is.EqualTo(16));
            Assert.That(bufferSet.MeshLODGroupOverflowBuffer.stride, Is.EqualTo(8));
            Assert.That(bufferSet.MeshletsBuffer, Is.Not.Null);
            Assert.That(bufferSet.SharedVertexBuffer, Is.Not.Null);
            Assert.That(bufferSet.SharedIndexBuffer, Is.Not.Null);
            Assert.That(bufferSet.InstanceDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MaterialDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MaterialRuntimeHeaderBuffer.count, Is.EqualTo(1));
            Assert.That(
                bufferSet.MaterialProgramBuffer.count,
                Is.EqualTo(MaterialProgramContract.ProductionCatalogProgramCount));
            Assert.That(bufferSet.DualSlabMaterialDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MaterialParameterDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MaterialResourceDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.SurfaceBindingDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MeshLODNodesBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MeshletsBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.SharedVertexBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.SharedVertexBuffer.stride, Is.EqualTo(20));
            Assert.That(bufferSet.SharedIndexBuffer.count, Is.EqualTo(1));
            // Exercise the upload itself, not the unchanged-data skip path.
            bufferSet.Upload(sceneData);
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 32; iteration++)
                bufferSet.Upload(sceneData);
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
            var uploadedVertices = new VividMeshletVertex[1];
            bufferSet.SharedVertexBuffer.GetData(uploadedVertices);
            Assert.That(uploadedVertices[0].Position, Is.EqualTo(sceneData.Vertices[0].Position));
        }

        [Test]
        public void Upload_ResizesBuffers_WhenSceneDataCountChanges()
        {
            var sceneData = new VividGPUDrivenSceneData();
            using var bufferSet = new VividGPUDrivenBufferSet();

            sceneData.MutableInstances.Add(default);
            sceneData.AddLegacyMaterial(default);
            sceneData.MutableSurfaceBindings.Add(default);
            bufferSet.Upload(sceneData);

            Assert.That(bufferSet.InstanceDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MaterialDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MaterialRuntimeHeaderBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.SurfaceBindingDataBuffer.count, Is.EqualTo(1));

            sceneData.MutableInstances.Add(default);
            sceneData.AddLegacyMaterial(default);
            sceneData.AddLegacyMaterial(default);
            sceneData.MutableSurfaceBindings.Add(default);
            sceneData.MutableSurfaceBindings.Add(default);
            bufferSet.Upload(sceneData);

            Assert.That(bufferSet.InstanceCount, Is.EqualTo(2));
            Assert.That(bufferSet.MaterialCount, Is.EqualTo(3));
            Assert.That(bufferSet.SurfaceBindingCount, Is.EqualTo(3));
            Assert.That(bufferSet.InstanceDataBuffer.count, Is.EqualTo(2));
            Assert.That(bufferSet.MaterialDataBuffer.count, Is.EqualTo(3));
            Assert.That(bufferSet.MaterialRuntimeHeaderBuffer.count, Is.EqualTo(3));
            Assert.That(bufferSet.SurfaceBindingDataBuffer.count, Is.EqualTo(3));
        }

        [Test]
        public void Upload_PreservesMaterialRuntimeAndProgramTableContents()
        {
            var sceneData = new VividGPUDrivenSceneData();
            var materialData = new VividMaterialData
            {
                AlbedoColor = new float4(0.25f, 0.5f, 0.75f, 1.0f),
                TextureTilingOffset = new float4(1.0f, 1.0f, 0.0f, 0.0f),
                MetallicSmoothnessRemap = new float4(0.0f, 1.0f, 0.0f, 1.0f),
                AmbientOcclusionRemap = new float4(0.0f, 1.0f, 0.0f, 0.0f),
                SurfaceBindingIndex = 5u,
                NormalsStrength = 1.0f,
                Roughness = 0.4f,
                Metallic = 0.6f,
                AlphaClipThreshold = 0.5f,
            };
            GPUDrivenCompiledMaterialInstance compiled =
                GPUDrivenMaterialCompiler.CompileStandardSingleSlab(
                    materialData,
                    parameterAddress: 0u,
                    resourceBindingAddress: 0u,
                    legacySurfaceBindingIndex: 5u);
            VividMaterialRuntimeHeader runtimeHeader = compiled.RuntimeHeader;
            for (int bindingIndex = 0; bindingIndex < 6; bindingIndex++)
                sceneData.MutableSurfaceBindings.Add(default);
            sceneData.MutableMaterialParameterLanes.AddRange(compiled.ParameterLanes);
            sceneData.MutableMaterialResources.Add(new VividMaterialResourceData
            {
                SurfaceBinding = sceneData.MutableSurfaceBindings[5],
                TextureTilingOffset = materialData.TextureTilingOffset,
                MetallicSmoothnessRemap = materialData.MetallicSmoothnessRemap,
                AmbientOcclusionRemap = materialData.AmbientOcclusionRemap,
                NormalsStrength = materialData.NormalsStrength,
            });
            sceneData.AddMaterial(
                materialData,
                runtimeHeader);
            sceneData.MutableDualSlabMaterials.Add(new VividDualSlabMaterialData
            {
                LayerOperator = VividDualSlabOperator.VerticalLayer,
                LayerWeight = 0.75f,
            });

            using var bufferSet = new VividGPUDrivenBufferSet();
            bufferSet.Upload(sceneData);

            var uploadedHeaders = new VividMaterialRuntimeHeader[1];
            bufferSet.MaterialRuntimeHeaderBuffer.GetData(uploadedHeaders);
            var uploadedPrograms = new VividMaterialProgramData[
                MaterialProgramContract.ProductionCatalogProgramCount];
            bufferSet.MaterialProgramBuffer.GetData(uploadedPrograms);
            var uploadedParameterLanes = new uint4[compiled.ParameterLanes.Count];
            bufferSet.MaterialParameterDataBuffer.GetData(uploadedParameterLanes);
            var uploadedResources = new VividMaterialResourceData[1];
            bufferSet.MaterialResourceDataBuffer.GetData(uploadedResources);
            var uploadedDualSlabs = new VividDualSlabMaterialData[1];
            bufferSet.DualSlabMaterialDataBuffer.GetData(uploadedDualSlabs);

            Assert.That(uploadedHeaders[0].ProgramID, Is.EqualTo(runtimeHeader.ProgramID));
            Assert.That(uploadedHeaders[0].ParameterAddress, Is.EqualTo(runtimeHeader.ParameterAddress));
            Assert.That(
                uploadedHeaders[0].ResourceBindingAddress,
                Is.EqualTo(runtimeHeader.ResourceBindingAddress));
            Assert.That(uploadedHeaders[0].Flags, Is.EqualTo(runtimeHeader.Flags));
            Assert.That(uploadedPrograms[0].Version, Is.EqualTo(GPUDrivenMaterialCompiler.ProgramVersion));
            Assert.That(
                uploadedPrograms[0].SurfaceProgramID,
                Is.EqualTo(VividMaterialSurfaceProgramID.StandardSingleSlab));
            Assert.That(
                uploadedPrograms[0].ParameterLayoutID,
                Is.EqualTo(VividMaterialParameterLayoutID.GenericParameterLanes));
            Assert.That(
                uploadedPrograms[0].ResourceLayoutID,
                Is.EqualTo(VividMaterialResourceLayoutID.GenericResourceRecords));
            Assert.That(
                uploadedPrograms[1].SurfaceProgramID,
                Is.EqualTo(VividMaterialSurfaceProgramID.DualSlab));
            Assert.That(
                uploadedPrograms[2].SurfaceProgramID,
                Is.EqualTo(VividMaterialSurfaceProgramID.DualSlab));
            Assert.That(uploadedParameterLanes, Is.EqualTo(compiled.ParameterLanes));
            Assert.That(
                uploadedResources[0].TextureTilingOffset,
                Is.EqualTo(materialData.TextureTilingOffset));
            Assert.That(
                uploadedDualSlabs[0].LayerOperator,
                Is.EqualTo(VividDualSlabOperator.VerticalLayer));
            Assert.That(uploadedDualSlabs[0].LayerWeight, Is.EqualTo(0.75f));
        }

        [Test]
        public void BindGlobals_DoesNotThrow_WhenBuffersWereUploaded()
        {
            var sceneData = new VividGPUDrivenSceneData();
            sceneData.MutableInstances.Add(default);

            using var bufferSet = new VividGPUDrivenBufferSet();
            bufferSet.Upload(sceneData);

            Assert.That(bufferSet.SurfaceBindingCount, Is.Zero);
            Assert.That(bufferSet.SurfaceBindingDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.SurfaceBindingDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MaterialParameterLaneCount, Is.Zero);
            Assert.That(bufferSet.MaterialResourceCount, Is.Zero);
            Assert.That(bufferSet.MaterialParameterDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MaterialResourceDataBuffer.count, Is.EqualTo(1));

            CommandBuffer cmd = CommandBufferPool.Get("VividGPUDrivenBufferSetTests");

            try
            {
                Assert.DoesNotThrow(() => bufferSet.BindGlobals(cmd));
            }
            finally
            {
                cmd.Clear();
                CommandBufferPool.Release(cmd);
            }
        }

        [Test]
        public void Upload_KeepsStaticVertexBufferContents_WhenStaticUploadIsSkipped()
        {
            var sceneData = new VividGPUDrivenSceneData();
            sceneData.MutableInstances.Add(default);
            sceneData.AddLegacyMaterial(default);
            VividGPUDrivenBufferSetTests.AddMeshLODNode(sceneData, new VividMeshLODNode
            {
                MeshletStartIndex = 0,
                MeshletCount = 1,
            });
            sceneData.MutableMeshlets.Add(new VividMeshlet
            {
                VertexCount = 1,
                TriangleCount = 1,
            });
            sceneData.MutableVertices.Add(new VividMeshletVertex
            {
                Position = new float3(1.0f, 2.0f, 3.0f),
            });
            sceneData.MutableIndices.Add(0);
            sceneData.MutableIndices.Add(0);
            sceneData.MutableIndices.Add(0);

            using var bufferSet = new VividGPUDrivenBufferSet();
            bufferSet.Upload(sceneData);

            sceneData.MutableInstances.Add(default);
            sceneData.MutableVertices[0] = new VividMeshletVertex
            {
                Position = new float3(9.0f, 9.0f, 9.0f),
            };

            bufferSet.Upload(sceneData, uploadMaterialData: false, uploadStaticData: false);

            var vertices = new VividMeshletVertex[1];
            bufferSet.SharedVertexBuffer.GetData(vertices);

            Assert.That(vertices[0].Position.x, Is.EqualTo(1.0f).Within(0.0001f));
            Assert.That(vertices[0].Position.y, Is.EqualTo(2.0f).Within(0.0001f));
            Assert.That(vertices[0].Position.z, Is.EqualTo(3.0f).Within(0.0001f));
            Assert.That(bufferSet.InstanceCount, Is.EqualTo(2));
            Assert.That(bufferSet.MaterialCount, Is.EqualTo(1));
        }

        [Test]
        public void Upload_KeepsMaterialBufferContents_WhenMaterialUploadIsSkipped()
        {
            var sceneData = new VividGPUDrivenSceneData();
            sceneData.MutableInstances.Add(default);
            sceneData.AddLegacyMaterial(new VividMaterialData
            {
                AlbedoColor = new float4(1.0f, 0.0f, 0.0f, 1.0f),
            });
            sceneData.MutableSurfaceBindings.Add(new VividSurfaceBindingData
            {
                BaseColorResource = 7u,
            });

            using var bufferSet = new VividGPUDrivenBufferSet();
            bufferSet.Upload(sceneData);

            sceneData.MutableInstances.Add(default);
            sceneData.MutableMaterials[0] = new VividMaterialData
            {
                AlbedoColor = new float4(0.0f, 1.0f, 0.0f, 1.0f),
            };
            sceneData.MutableSurfaceBindings[0] = new VividSurfaceBindingData
            {
                BaseColorResource = 11u,
            };

            bufferSet.Upload(sceneData, uploadMaterialData: false, uploadStaticData: false);

            var materials = new VividMaterialData[1];
            bufferSet.MaterialDataBuffer.GetData(materials);
            var surfaceBindings = new VividSurfaceBindingData[1];
            bufferSet.SurfaceBindingDataBuffer.GetData(surfaceBindings);

            Assert.That(materials[0].AlbedoColor.x, Is.EqualTo(1.0f).Within(0.0001f));
            Assert.That(materials[0].AlbedoColor.y, Is.EqualTo(0.0f).Within(0.0001f));
            Assert.That(surfaceBindings[0].BaseColorResource, Is.EqualTo(7u));
            Assert.That(bufferSet.InstanceCount, Is.EqualTo(2));
            Assert.That(bufferSet.MaterialCount, Is.EqualTo(1));
        }

        [Test]
        public void Dispose_ReleasesMaterialSidecarAndSurfaceBindingBuffers()
        {
            var sceneData = new VividGPUDrivenSceneData();
            sceneData.AddLegacyMaterial(default);
            sceneData.MutableSurfaceBindings.Add(default);
            var bufferSet = new VividGPUDrivenBufferSet();
            bufferSet.Upload(sceneData);

            Assert.That(bufferSet.MaterialRuntimeHeaderBuffer, Is.Not.Null);
            Assert.That(bufferSet.MaterialProgramBuffer, Is.Not.Null);
            Assert.That(bufferSet.MaterialParameterDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.MaterialResourceDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.SurfaceBindingDataBuffer, Is.Not.Null);

            bufferSet.Dispose();

            Assert.That(bufferSet.MaterialRuntimeHeaderBuffer, Is.Null);
            Assert.That(bufferSet.MaterialProgramBuffer, Is.Null);
            Assert.That(bufferSet.MaterialParameterDataBuffer, Is.Null);
            Assert.That(bufferSet.MaterialResourceDataBuffer, Is.Null);
            Assert.That(bufferSet.SurfaceBindingDataBuffer, Is.Null);
        }

        [Test]
        public void Upload_CreatesAndDisposesTerrainMaterialBuffers()
        {
            var sceneData = new VividGPUDrivenSceneData();
            sceneData.MutableTerrainMaterials.Add(new VividTerrainMaterialData
            {
                LayerStartIndex = 0u,
                LayerCount = 2u,
            });
            sceneData.MutableTerrainLayers.Add(new VividTerrainLayerGPUData
            {
                TextureTilingOffset = new float4(2.0f, 2.0f, 0.0f, 0.0f),
                SurfaceBindingIndex = 0u,
            });
            sceneData.MutableTerrainLayers.Add(new VividTerrainLayerGPUData
            {
                TextureTilingOffset = new float4(4.0f, 4.0f, 0.0f, 0.0f),
                SurfaceBindingIndex = 1u,
            });

            var bufferSet = new VividGPUDrivenBufferSet();
            bufferSet.Upload(sceneData);

            Assert.That(bufferSet.TerrainMaterialCount, Is.EqualTo(1));
            Assert.That(bufferSet.TerrainLayerCount, Is.EqualTo(2));
            Assert.That(bufferSet.TerrainMaterialDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.TerrainLayerDataBuffer, Is.Not.Null);
            Assert.That(bufferSet.TerrainMaterialDataBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.TerrainLayerDataBuffer.count, Is.EqualTo(2));

            var terrainMaterials = new VividTerrainMaterialData[1];
            bufferSet.TerrainMaterialDataBuffer.GetData(terrainMaterials);
            Assert.That(terrainMaterials[0].LayerCount, Is.EqualTo(2u));

            bufferSet.Dispose();

            Assert.That(bufferSet.TerrainMaterialDataBuffer, Is.Null);
            Assert.That(bufferSet.TerrainLayerDataBuffer, Is.Null);
        }

        [Test]
        public void Upload_KeepsInstanceBufferContents_WhenInstanceUploadIsSkipped()
        {
            var sceneData = new VividGPUDrivenSceneData();
            sceneData.MutableInstances.Add(new VividInstanceData
            {
                ObjectToWorldMatrix = float4x4.identity,
                WorldToObjectMatrix = float4x4.identity,
            });

            using var bufferSet = new VividGPUDrivenBufferSet();
            bufferSet.Upload(sceneData);

            sceneData.MutableInstances[0] = new VividInstanceData
            {
                ObjectToWorldMatrix = new float4x4(
                    new float4(2.0f, 0.0f, 0.0f, 0.0f),
                    new float4(0.0f, 2.0f, 0.0f, 0.0f),
                    new float4(0.0f, 0.0f, 2.0f, 0.0f),
                    new float4(5.0f, 6.0f, 7.0f, 1.0f)),
                WorldToObjectMatrix = float4x4.identity,
            };

            bufferSet.Upload(
                sceneData,
                uploadInstanceData: false,
                uploadMaterialData: false,
                uploadStaticData: false);

            var instances = new VividInstanceData[1];
            bufferSet.InstanceDataBuffer.GetData(instances);

            Assert.That(instances[0].ObjectToWorldMatrix.c0.x, Is.EqualTo(1.0f).Within(0.0001f));
            Assert.That(instances[0].ObjectToWorldMatrix.c3.x, Is.EqualTo(0.0f).Within(0.0001f));
            Assert.That(instances[0].ObjectToWorldMatrix.c3.y, Is.EqualTo(0.0f).Within(0.0001f));
            Assert.That(instances[0].ObjectToWorldMatrix.c3.z, Is.EqualTo(0.0f).Within(0.0001f));
            Assert.That(bufferSet.InstanceCount, Is.EqualTo(1));
        }

        private static void AssertFieldOffset<T>(string fieldName, int expectedOffset)
        {
            Assert.That(
                Marshal.OffsetOf(typeof(T), fieldName).ToInt32(),
                Is.EqualTo(expectedOffset));
        }

        private static float3 NextUnitVector(System.Random random)
        {
            float3 value;
            do
            {
                value = new float3(
                    (float) random.NextDouble() * 2.0f - 1.0f,
                    (float) random.NextDouble() * 2.0f - 1.0f,
                    (float) random.NextDouble() * 2.0f - 1.0f
                );
            }
            while (math.lengthsq(value) <= 1e-6f);

            return math.normalize(value);
        }

        private static float DirectionErrorDegrees(float3 expected, float3 actual)
        {
            float chordLength = math.length(math.normalize(expected) - math.normalize(actual));
            return math.degrees(2.0f * math.asin(math.saturate(chordLength * 0.5f)));
        }
    }
}
