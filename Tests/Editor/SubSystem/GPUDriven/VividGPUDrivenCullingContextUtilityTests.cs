using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Bindless;

namespace VividRP.Editor.Tests
{
    public class VividGPUDrivenCullingContextUtilityTests
    {
        [Test]
        public void Build_PopulatesCameraDerivedData_WhenCameraIsPerspective()
        {
            GameObject cameraObject = null;

            try
            {
                cameraObject = new GameObject("GPUDrivenPerspectiveCamera");
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.nearClipPlane = 0.3f;
                camera.farClipPlane = 500.0f;
                camera.fieldOfView = 50.0f;
                camera.orthographic = false;
                camera.aspect = 16.0f / 9.0f;
                cameraObject.transform.SetPositionAndRotation(
                    new Vector3(1.0f, 2.0f, 3.0f),
                    Quaternion.Euler(10.0f, 20.0f, 0.0f)
                );

                camera.Build(
                    VividInstancePassMask.Main | VividInstancePassMask.Shadows,
                    out VividGPUCullingContext cullingContext,
                    out VividGPULODSelectionContext lodSelectionContext
                );

                Assert.That(cullingContext.PassMask, Is.EqualTo((int) (VividInstancePassMask.Main | VividInstancePassMask.Shadows)));
                Assert.That(cullingContext.CameraIsPerspective, Is.EqualTo(1));
                Assert.That(cullingContext.CameraPosition.x, Is.EqualTo(1.0f).Within(0.0001f));
                Assert.That(cullingContext.CameraPosition.y, Is.EqualTo(2.0f).Within(0.0001f));
                Assert.That(cullingContext.CameraPosition.z, Is.EqualTo(3.0f).Within(0.0001f));
                Assert.That(lodSelectionContext.CameraPosition.x, Is.EqualTo(1.0f).Within(0.0001f));
                Assert.That(lodSelectionContext.CameraUp.y, Is.Not.EqualTo(0.0f));
                Assert.That(lodSelectionContext.CameraRight.x, Is.Not.EqualTo(0.0f));
                Assert.That(lodSelectionContext.ScreenSizePixels.x, Is.GreaterThan(0.0f));
                Assert.That(lodSelectionContext.ScreenSizePixels.y, Is.GreaterThan(0.0f));

                Vector4 firstPlane = cullingContext.GetFrustumPlane(0);
                Assert.That(firstPlane.sqrMagnitude, Is.GreaterThan(0.0f));
                Vector4 nearPlane = cullingContext.GetFrustumPlane(4);
                Assert.That(nearPlane.sqrMagnitude, Is.GreaterThan(0.0f));
            }
            finally
            {
                if (cameraObject != null)
                {
                    Object.DestroyImmediate(cameraObject);
                }
            }
        }

        [Test]
        public void BuildLODSelectionContext_UsesCameraProjectionAndPixelSize()
        {
            GameObject cameraObject = null;

            try
            {
                cameraObject = new GameObject("GPUDrivenLODCamera");
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.nearClipPlane = 0.3f;
                camera.farClipPlane = 250.0f;
                camera.fieldOfView = 45.0f;
                camera.aspect = 16.0f / 9.0f;
                cameraObject.transform.SetPositionAndRotation(
                    new Vector3(4.0f, 5.0f, 6.0f),
                    Quaternion.Euler(15.0f, 35.0f, 5.0f)
                );

                camera.BuildLODSelectionContext(
                    out VividGPULODSelectionContext lodSelectionContext
                );

                Matrix4x4 expectedViewProjection =
                    GL.GetGPUProjectionMatrix(camera.projectionMatrix, true) * camera.worldToCameraMatrix;

                AssertFloat4x4Approximately(lodSelectionContext.ViewProjectionMatrix, expectedViewProjection);
                Assert.That(lodSelectionContext.CameraPosition.x, Is.EqualTo(4.0f).Within(0.0001f));
                Assert.That(lodSelectionContext.CameraPosition.y, Is.EqualTo(5.0f).Within(0.0001f));
                Assert.That(lodSelectionContext.CameraPosition.z, Is.EqualTo(6.0f).Within(0.0001f));
                Assert.That(lodSelectionContext.CameraUp.y, Is.Not.EqualTo(0.0f));
                Assert.That(lodSelectionContext.CameraRight.x, Is.Not.EqualTo(0.0f));
                Assert.That(lodSelectionContext.ScreenSizePixels.x, Is.GreaterThan(0.0f));
                Assert.That(lodSelectionContext.ScreenSizePixels.y, Is.GreaterThan(0.0f));
            }
            finally
            {
                if (cameraObject != null)
                {
                    Object.DestroyImmediate(cameraObject);
                }
            }
        }

        [Test]
        public void ResolveCullingCameraForDebug_UsesRenderingCamera_WhenMainCameraLockIsDisabled()
        {
            GameObject renderingCameraObject = null;

            try
            {
                VividRenderingDebugDisplaySettings.Data.Reset();
                renderingCameraObject = new GameObject("Rendering Camera");
                Camera renderingCamera = renderingCameraObject.AddComponent<Camera>();

                Camera resolvedCamera = VividGPUDrivenSystem.ResolveCullingCameraForDebug(renderingCamera);

                Assert.That(resolvedCamera, Is.SameAs(renderingCamera));
            }
            finally
            {
                VividRenderingDebugDisplaySettings.Data.Reset();

                if (renderingCameraObject != null)
                {
                    Object.DestroyImmediate(renderingCameraObject);
                }
            }
        }

        [Test]
        public void ResolveCullingCameraForDebug_UsesMainCamera_WhenMainCameraLockIsEnabled()
        {
            GameObject renderingCameraObject = null;
            GameObject mainCameraObject = null;

            try
            {
                VividRenderingDebugDisplaySettings.Data.Reset();
                VividRenderingDebugDisplaySettings.Data.forceMeshletCullingFromMainCamera = true;

                renderingCameraObject = new GameObject("Scene View Camera");
                Camera renderingCamera = renderingCameraObject.AddComponent<Camera>();
                mainCameraObject = new GameObject("GPUDriven Main Camera")
                {
                    tag = "MainCamera"
                };
                mainCameraObject.AddComponent<Camera>();

                Camera resolvedCamera = VividGPUDrivenSystem.ResolveCullingCameraForDebug(renderingCamera);

                Assert.That(Camera.main, Is.Not.Null);
                Assert.That(resolvedCamera, Is.SameAs(Camera.main));
            }
            finally
            {
                VividRenderingDebugDisplaySettings.Data.Reset();

                if (renderingCameraObject != null)
                {
                    Object.DestroyImmediate(renderingCameraObject);
                }

                if (mainCameraObject != null)
                {
                    Object.DestroyImmediate(mainCameraObject);
                }
            }
        }

        [Test]
        public void Build_TransformsCullingSphereWithViewRotationOnly_WhenProvided()
        {
            var viewMatrix = Matrix4x4.TRS(
                new Vector3(2.0f, 3.0f, 4.0f),
                Quaternion.Euler(0.0f, 90.0f, 0.0f),
                Vector3.one
            ).inverse;
            var projectionMatrix = Matrix4x4.Ortho(-10.0f, 10.0f, -10.0f, 10.0f, 0.1f, 50.0f);
            var cullingSphereWS = new Vector4(5.0f, 7.0f, 11.0f, 13.0f);

            VividGPUDrivenCullingContextUtility.Build(
                viewMatrix,
                projectionMatrix,
                cameraPositionWS: Vector3.zero,
                cameraRightWS: Vector3.right,
                cameraUpWS: Vector3.up,
                pixelSize: new Vector2(512.0f, 512.0f),
                isPerspective: false,
                passMask: VividInstancePassMask.Shadows,
                cullingSphereWS,
                cullAgainstNearPlane: true,
                out VividGPUCullingContext cullingContext,
                out _);

            Vector3 expectedCenterLS = viewMatrix.MultiplyVector(cullingSphereWS);
            Assert.That(cullingContext.CullingSphereLS.x, Is.EqualTo(expectedCenterLS.x).Within(0.0001f));
            Assert.That(cullingContext.CullingSphereLS.y, Is.EqualTo(expectedCenterLS.y).Within(0.0001f));
            Assert.That(cullingContext.CullingSphereLS.z, Is.EqualTo(expectedCenterLS.z).Within(0.0001f));
            Assert.That(cullingContext.CullingSphereLS.w, Is.EqualTo(cullingSphereWS.w).Within(0.0001f));
        }

        [Test]
        public void Build_DisablesOnlyRasterNearPlane_WhenNearPlaneCullingIsDisabled()
        {
            var viewMatrix = Matrix4x4.TRS(
                new Vector3(2.0f, 3.0f, 4.0f),
                Quaternion.Euler(15.0f, 30.0f, 0.0f),
                Vector3.one
            ).inverse;
            var projectionMatrix = Matrix4x4.Ortho(-10.0f, 10.0f, -10.0f, 10.0f, 0.1f, 50.0f);

            VividGPUDrivenCullingContextUtility.Build(
                viewMatrix,
                projectionMatrix,
                cameraPositionWS: Vector3.zero,
                cameraRightWS: Vector3.right,
                cameraUpWS: Vector3.up,
                pixelSize: new Vector2(512.0f, 512.0f),
                isPerspective: false,
                passMask: VividInstancePassMask.Shadows,
                cullingSphereWS: Vector4.zero,
                cullAgainstNearPlane: false,
                out VividGPUCullingContext cullingContext,
                out _);

            for (int planeIndex = 0; planeIndex < 6; planeIndex++)
            {
                Vector4 plane = cullingContext.GetFrustumPlane(planeIndex);
                if (planeIndex == 4)
                {
                    Assert.That(plane, Is.EqualTo(Vector4.zero));
                }
                else
                {
                    Assert.That(plane.sqrMagnitude, Is.GreaterThan(0.0f));
                }
            }
        }

        [Test]
        public void Cull_CreatesZeroedTransientBuffers_WhenShadersAreUnavailable()
        {
            GameObject cameraObject = null;
            CommandBuffer cmd = null;

            try
            {
                cameraObject = new GameObject("GPUDrivenCullCamera");
                Camera camera = cameraObject.AddComponent<Camera>();
                using var system = new VividGPUDrivenSystem(new FakeBindlessTextureDescriptorAllocator(8));
                system.PrepareFrame();

                cmd = CommandBufferPool.Get("VividGPUDrivenCullTest");

                Assert.DoesNotThrow(() => system.Cull(camera, cmd, null, null, null));
                Assert.That(system.CullingBufferSet.CandidateMeshletRenderRequestsBuffer, Is.Not.Null);
                Assert.That(system.CullingBufferSet.GPUMeshletCullingIndirectDispatchArgsBuffer, Is.Not.Null);
                Assert.That(system.CullingBufferSet.VisibleMeshletRenderRequestsBuffer, Is.Not.Null);
                Assert.That(system.CullingBufferSet.VisibleMeshletRenderRequestCounterBuffer, Is.Not.Null);
                Assert.That(system.CullingBufferSet.VisibleMeshletIndirectDrawArgsBuffer, Is.Not.Null);
                Assert.That(system.CullingBufferSet.MeshletListBuildJobsBuffer, Is.Not.Null);
                Assert.That(system.VisibleMeshletIndirectDrawArgsBuffer, Is.Not.Null);
                Assert.DoesNotThrow(() => system.BindGlobals(cmd));

                Assert.DoesNotThrow(() => system.CullMainView(
                    camera,
                    cmd,
                    null,
                    null,
                    null,
                    null,
                    default));
                Assert.That(system.CurrentMainViewDrawSet, Is.Not.Null);
                Assert.That(system.CurrentMainViewDrawSet.IsBuilt, Is.True);
                Assert.That(system.CurrentMainViewDrawSet.DrawCount, Is.Zero);
                Assert.That(system.CurrentMainViewDrawSet.LegacyInstanceIndexBuffer, Is.Not.Null);
            }
            finally
            {
                if (cmd != null)
                {
                    cmd.Clear();
                    CommandBufferPool.Release(cmd);
                }

                if (cameraObject != null)
                {
                    Object.DestroyImmediate(cameraObject);
                }
            }
        }

        [Test]
        public void Build_UsesNonJitteredProjectionForLODSelection_AcrossTemporalJitterPhases()
        {
            GameObject cameraObject = null;

            try
            {
                cameraObject = new GameObject("GPUDrivenJitteredCamera");
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.nearClipPlane = 0.3f;
                camera.farClipPlane = 500.0f;
                camera.fieldOfView = 60.0f;
                camera.aspect = 16.0f / 9.0f;
                cameraObject.transform.SetPositionAndRotation(
                    new Vector3(6.0f, 18.0f, -10.0f),
                    Quaternion.Euler(43.0f, 304.0f, 1.5f));

                Matrix4x4 nonJittered = Matrix4x4.Perspective(60.0f, 16.0f / 9.0f, 0.3f, 500.0f);
                Matrix4x4 jitteredPhaseA = nonJittered;
                jitteredPhaseA.m02 += 0.0012f;
                jitteredPhaseA.m12 -= 0.0009f;
                Matrix4x4 jitteredPhaseB = nonJittered;
                jitteredPhaseB.m02 -= 0.0015f;
                jitteredPhaseB.m12 += 0.0011f;

                camera.SetProjectionMatrices(jitteredPhaseA, nonJittered);
                camera.Build(
                    VividInstancePassMask.Main,
                    out VividGPUCullingContext cullingA,
                    out VividGPULODSelectionContext lodA);

                camera.SetProjectionMatrices(jitteredPhaseB, nonJittered);
                camera.Build(
                    VividInstancePassMask.Main,
                    out VividGPUCullingContext cullingB,
                    out VividGPULODSelectionContext lodB);
                camera.BuildLODSelectionContext(out VividGPULODSelectionContext standaloneLod);

                Matrix4x4 expectedLodVp = GL.GetGPUProjectionMatrix(nonJittered, true) * camera.worldToCameraMatrix;
                Matrix4x4 expectedCullVpA = GL.GetGPUProjectionMatrix(jitteredPhaseA, true) * camera.worldToCameraMatrix;
                Matrix4x4 expectedCullVpB = GL.GetGPUProjectionMatrix(jitteredPhaseB, true) * camera.worldToCameraMatrix;

                AssertFloat4x4Approximately(cullingA.ViewProjectionMatrix, expectedCullVpA);
                AssertFloat4x4Approximately(cullingB.ViewProjectionMatrix, expectedCullVpB);
                AssertFloat4x4Approximately(lodA.ViewProjectionMatrix, expectedLodVp);
                Assert.That(lodA.ViewProjectionMatrix, Is.EqualTo(lodB.ViewProjectionMatrix));
                Assert.That(standaloneLod.ViewProjectionMatrix, Is.EqualTo(lodA.ViewProjectionMatrix));
            }
            finally
            {
                if (cameraObject != null)
                {
                    Object.DestroyImmediate(cameraObject);
                }
            }
        }

        private static void AssertFloat4x4Approximately(float4x4 actual, Matrix4x4 expected)
        {
            Assert.That(actual.c0.x, Is.EqualTo(expected.m00).Within(0.0001f));
            Assert.That(actual.c0.y, Is.EqualTo(expected.m10).Within(0.0001f));
            Assert.That(actual.c0.z, Is.EqualTo(expected.m20).Within(0.0001f));
            Assert.That(actual.c0.w, Is.EqualTo(expected.m30).Within(0.0001f));
            Assert.That(actual.c1.x, Is.EqualTo(expected.m01).Within(0.0001f));
            Assert.That(actual.c1.y, Is.EqualTo(expected.m11).Within(0.0001f));
            Assert.That(actual.c1.z, Is.EqualTo(expected.m21).Within(0.0001f));
            Assert.That(actual.c1.w, Is.EqualTo(expected.m31).Within(0.0001f));
            Assert.That(actual.c2.x, Is.EqualTo(expected.m02).Within(0.0001f));
            Assert.That(actual.c2.y, Is.EqualTo(expected.m12).Within(0.0001f));
            Assert.That(actual.c2.z, Is.EqualTo(expected.m22).Within(0.0001f));
            Assert.That(actual.c2.w, Is.EqualTo(expected.m32).Within(0.0001f));
            Assert.That(actual.c3.x, Is.EqualTo(expected.m03).Within(0.0001f));
            Assert.That(actual.c3.y, Is.EqualTo(expected.m13).Within(0.0001f));
            Assert.That(actual.c3.z, Is.EqualTo(expected.m23).Within(0.0001f));
            Assert.That(actual.c3.w, Is.EqualTo(expected.m33).Within(0.0001f));
        }

        private sealed class FakeBindlessTextureDescriptorAllocator : IBindlessTextureDescriptorAllocator
        {
            public FakeBindlessTextureDescriptorAllocator(uint descriptorHeapCount)
            {
                DescriptorHeapCount = descriptorHeapCount;
                DescriptorCapacity = descriptorHeapCount;
            }

            public bool IsAvailable => true;

            public uint DescriptorHeapCount { get; }
            public uint DescriptorStartIndex { get; }
            public uint DescriptorCapacity { get; }

            public ulong CompletedFrameFenceValue => 0ul;

            public ulong PendingFrameFenceValue => 1ul;

            public string UnavailableReason => string.Empty;

            public uint CreateSRVDescriptorCallCountThisFrame { get; private set; }

            public void ResetPerFrameStats()
            {
                CreateSRVDescriptorCallCountThisFrame = 0;
            }

            public bool TryCreateTextureDescriptor(Texture texture, uint index)
            {
                CreateSRVDescriptorCallCountThisFrame++;
                return true;
            }
        }
    }
}
