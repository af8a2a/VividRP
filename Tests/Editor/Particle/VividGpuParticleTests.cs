using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.Particle;
using VividRP.Runtime.Particle.GPU;

namespace VividRP.Editor.Tests
{
    public sealed class VividGpuParticleTests
    {
        private readonly List<UnityEngine.Object> m_ToDestroy = new();

        [SetUp]
        public void SetUp()
        {
            VividParticleSystemManager.ClearForTests();
        }

        [TearDown]
        public void TearDown()
        {
            VividParticleSystemManager.ClearForTests();
            for (int i = m_ToDestroy.Count - 1; i >= 0; i--)
            {
                if (m_ToDestroy[i] != null)
                    UnityEngine.Object.DestroyImmediate(m_ToDestroy[i]);
            }
            m_ToDestroy.Clear();
            VividParticleSystemManager.ClearForTests();
        }

        [Test]
        public void GpuParticleStruct_AbiLayoutMatchesHlsl()
        {
            Assert.That(typeof(VividGpuParticle).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividGpuParticle>(), Is.EqualTo(96));
            Assert.That((int)Marshal.OffsetOf<VividGpuParticle>(nameof(VividGpuParticle.PositionSize)), Is.EqualTo(0));
            Assert.That((int)Marshal.OffsetOf<VividGpuParticle>(nameof(VividGpuParticle.VelocityAge)), Is.EqualTo(16));
            Assert.That((int)Marshal.OffsetOf<VividGpuParticle>(nameof(VividGpuParticle.Color)), Is.EqualTo(32));
            Assert.That((int)Marshal.OffsetOf<VividGpuParticle>(nameof(VividGpuParticle.Params)), Is.EqualTo(48));
            Assert.That((int)Marshal.OffsetOf<VividGpuParticle>(nameof(VividGpuParticle.Orientation)), Is.EqualTo(64));
            Assert.That((int)Marshal.OffsetOf<VividGpuParticle>(nameof(VividGpuParticle.AngularState)), Is.EqualTo(80));
        }

        [Test]
        public void GpuParticle_EmitSimulateAndExpire_RunsEndToEndOnGpu()
        {
            if (!SystemInfo.supportsComputeShaders)
                Assert.Ignore("Compute shaders are not supported on the current graphics device.");

            const int capacity = 256;
            const int emitCount = 128;

            VividParticleSystem system = CreateGpuSystem(capacity);
            system.main.startLifetime = 0.5f;
            system.main.startSpeed = 0.0f;
            system.main.startSize = 0.5f;
            system.main.gravityModifier = 1.0f;
            system.emission.enabled = false;
            system.shape.enabled = false;

            system.Emit(emitCount);
            system.Simulate(0.25f, withChildren: false, restart: false);

            Assert.That(
                VividGpuParticleManager.TryGetBuffersForTests(
                    system,
                    out GraphicsBuffer particleBuffer,
                    out GraphicsBuffer aliveListBuffer,
                    out GraphicsBuffer countersBuffer,
                    out GraphicsBuffer drawArgsBuffer),
                Is.True);

            uint[] counters = new uint[VividGpuParticleConstants.CounterCount];
            uint[] drawArgs = new uint[VividGpuParticleConstants.DrawArgsCount];
            uint[] aliveIds = new uint[capacity];
            VividGpuParticle[] particles = new VividGpuParticle[capacity];

            countersBuffer.GetData(counters);
            drawArgsBuffer.GetData(drawArgs);
            aliveListBuffer.GetData(aliveIds);
            particleBuffer.GetData(particles);

            Assert.That(counters[0], Is.EqualTo((uint)emitCount));
            Assert.That(counters[2], Is.EqualTo((uint)(capacity - emitCount)));
            Assert.That(drawArgs[1], Is.EqualTo((uint)emitCount));

            VividGpuParticle sample = particles[aliveIds[0]];
            Assert.That(sample.VelocityAge.w, Is.EqualTo(0.25f).Within(0.001f));
            Assert.That(sample.VelocityAge.y, Is.EqualTo(-9.81f * 0.25f).Within(0.01f));
            Assert.That(sample.PositionSize.y, Is.LessThan(-0.5f));

            // Advance past startLifetime (0.5s) and verify full expiration and DeadList recycle.
            system.Simulate(0.4f, withChildren: false, restart: false);
            countersBuffer.GetData(counters);
            drawArgsBuffer.GetData(drawArgs);

            Assert.That(counters[0], Is.EqualTo(0u));
            Assert.That(counters[2], Is.EqualTo((uint)capacity));
            Assert.That(drawArgs[1], Is.EqualTo(0u));
        }

        [Test]
        public void GpuParticle_AnalyticalPlaneCollision_BouncesAndAppliesLifetimeLossOnGpu()
        {
            if (!SystemInfo.supportsComputeShaders)
                Assert.Ignore("Compute shaders are not supported on the current graphics device.");

            var planeObj = new GameObject("GPU Collision Plane");
            m_ToDestroy.Add(planeObj);
            planeObj.transform.position = Vector3.zero;
            planeObj.transform.rotation = Quaternion.identity; // normal = +Y

            VividParticleSystem system = CreateGpuSystem(16);
            system.transform.position = new Vector3(0.0f, 0.5f, 0.0f);
            system.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            system.main.startLifetime = 10.0f;
            system.main.startSpeed = 0.0f;
            system.main.startSize = 0.2f;
            system.main.gravityModifier = 1.0f;
            system.emission.enabled = false;
            system.shape.enabled = false;

            system.collision.enabled = true;
            system.collision.type = VividParticleCollisionType.Planes;
            system.collision.bounce = 0.8f;
            system.collision.dampen = 0.0f;
            system.collision.lifetimeLoss = 0.25f;
            system.collision.radiusScale = 1.0f;
            system.collision.AddPlane(planeObj.transform);

            system.Emit(1);
            // Step across impact at y=0 (falling from y=0.5 takes ~0.32s under 9.81 m/s^2).
            for (int step = 0; step < 4; step++)
                system.Simulate(0.1f, withChildren: false, restart: false);

            Assert.That(
                VividGpuParticleManager.TryGetBuffersForTests(
                    system,
                    out GraphicsBuffer particleBuffer,
                    out GraphicsBuffer aliveListBuffer,
                    out GraphicsBuffer countersBuffer,
                    out _),
                Is.True);

            uint[] counters = new uint[VividGpuParticleConstants.CounterCount];
            uint[] aliveIds = new uint[16];
            VividGpuParticle[] particles = new VividGpuParticle[16];
            countersBuffer.GetData(counters);
            aliveListBuffer.GetData(aliveIds);
            particleBuffer.GetData(particles);

            Assert.That(counters[0], Is.EqualTo(1u));
            VividGpuParticle p = particles[aliveIds[0]];
            Assert.That(p.PositionSize.y, Is.GreaterThanOrEqualTo(0.05f));
            Assert.That(p.VelocityAge.y, Is.GreaterThan(0.0f));
            Assert.That(p.VelocityAge.w, Is.GreaterThanOrEqualTo(2.5f)); // 0.25 * 10s lifetimeLoss
        }

        [Test]
        public void GpuParticle_GlobalSdfAndDepthFallback_RecordsZeroGcSteadyState()
        {
            if (!SystemInfo.supportsComputeShaders)
                Assert.Ignore("Compute shaders are not supported on the current graphics device.");

            VividParticleSystem system = CreateGpuSystem(64);
            system.main.startLifetime = 10.0f;
            system.main.startSpeed = 1.0f;
            system.emission.enabled = false;
            system.shape.enabled = true;
            system.shape.shapeType = VividParticleShapeType.Donut;
            system.shape.radius = 2.0f;
            system.shape.donutRadius = 0.5f;
            system.noise.enabled = true;
            system.collision.enabled = true;
            system.collision.type = VividParticleCollisionType.GlobalSdf;
            system.collision.depthCollisionThickness = 0.5f;

            system.Emit(32);
            system.Play(withChildren: false);

            CommandBuffer cmd = new CommandBuffer { name = "VividGpuParticleZeroGcTest" };
            try
            {
                // Warmup GPU buffers, shader kernels, fallback textures, and LUT uploads.
                VividGpuParticleManager.RecordSystemSimulationForTests(system, cmd, 0.016f);
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Clear();

                // Second warmup with ScreenSpaceDepth mode to ensure both collision branches are warm.
                system.collision.type = VividParticleCollisionType.ScreenSpaceDepth;
                VividGpuParticleManager.RecordSystemSimulationForTests(system, cmd, 0.016f);
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Clear();

                system.collision.type = VividParticleCollisionType.GlobalSdf;
                VividGpuParticleManager.RecordSystemSimulationForTests(system, cmd, 0.016f);
                cmd.Clear();

                for (int i = 0; i < 4; i++)
                {
                    VividGpuParticleManager.RecordSystemSimulationForTests(system, cmd, 0.016f);
                    cmd.Clear();
                }

                long[] deltas = new long[16];
                _ = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 16; i++)
                {
                    long b = GC.GetAllocatedBytesForCurrentThread();
                    VividGpuParticleManager.RecordSystemSimulationForTests(system, cmd, 0.016f);
                    cmd.Clear();
                    deltas[i] = GC.GetAllocatedBytesForCurrentThread() - b;
                }

                long total = 0;
                for (int i = 0; i < 16; i++) total += deltas[i];
                Assert.That(total, Is.EqualTo(0L), $"deltas=[{string.Join(",", deltas)}]");
            }
            finally
            {
                cmd.Release();
            }
        }

        [Test]
        public void GpuParticle_AerodynamicLeaves_SettleFlatAndLiftOffInWindGust()
        {
            if (!SystemInfo.supportsComputeShaders)
                Assert.Ignore("Compute shaders are not supported on the current graphics device.");

            var planeObj = new GameObject("Leaf Ground Plane");
            m_ToDestroy.Add(planeObj);
            planeObj.transform.position = Vector3.zero;
            planeObj.transform.rotation = Quaternion.identity;

            var windObj = new GameObject("Leaf Gust Wind");
            m_ToDestroy.Add(windObj);
            windObj.transform.rotation = Quaternion.LookRotation(Vector3.right, Vector3.up);
            var globalWind = windObj.AddComponent<VividGlobalWind>();
            globalWind.priority = 999;
            globalWind.windSpeed = 0.0f;
            globalWind.gustStrength = 0.0f;
            globalWind.turbulenceStrength = 0.0f;
            globalWind.enableGlobalSdfDeflection = false;

            VividParticleSystem system = CreateGpuSystem(64);
            system.transform.position = new Vector3(0.0f, 0.35f, 0.0f);
            system.main.simulationSpace = VividParticleSystemSimulationSpace.World;
            system.main.startLifetime = 20.0f;
            system.main.startSpeed = 0.0f;
            system.main.startSize = 0.16f;
            system.main.gravityModifier = 0.35f;
            system.emission.enabled = false;
            system.shape.enabled = true;
            system.shape.shapeType = VividParticleShapeType.Box;
            system.shape.boxSize = new Vector3(1.5f, 0.05f, 1.5f);

            system.externalForces.enabled = true;
            system.externalForces.aerodynamicLeaves = true;
            system.externalForces.liftOffWindSpeed = 3.0f;

            system.collision.enabled = true;
            system.collision.type = VividParticleCollisionType.Planes;
            system.collision.bounce = 0.05f;
            system.collision.dampen = 0.65f;
            system.collision.lifetimeLoss = 0.0f;
            system.collision.radiusScale = 0.2f;
            system.collision.AddPlane(planeObj.transform);

            system.Emit(32);

            var cmd = new CommandBuffer { name = "LeafAeroTestWind" };
            var frameData = new ContextContainer();
            try
            {
                // Phase 1: Calm air — leaves flutter down and settle flat on y=0
                VividWindSystem.PrepareFrame(frameData);
                VividWindSystem.DispatchSimulation(cmd, frameData, frameData.Get<VividWindFrameData>(), overrideDeltaTime: 1.0f / 30.0f, overrideAnchorWS: Vector3.zero);
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Clear();

                for (int step = 0; step < 60; step++)
                    system.Simulate(1.0f / 30.0f, withChildren: false, restart: false);

                Assert.That(
                    VividGpuParticleManager.TryGetBuffersForTests(
                        system,
                        out GraphicsBuffer particleBuffer,
                        out GraphicsBuffer aliveListBuffer,
                        out GraphicsBuffer countersBuffer,
                        out _),
                    Is.True);

                uint[] counters = new uint[VividGpuParticleConstants.CounterCount];
                uint[] aliveIds = new uint[64];
                VividGpuParticle[] particles = new VividGpuParticle[64];
                countersBuffer.GetData(counters);
                aliveListBuffer.GetData(aliveIds);
                particleBuffer.GetData(particles);

                int aliveCount = (int)counters[0];
                Assert.That(aliveCount, Is.EqualTo(32));

                int groundedCount = 0;
                float avgAbsNormalY = 0.0f;
                for (int i = 0; i < aliveCount; i++)
                {
                    VividGpuParticle p = particles[aliveIds[i]];
                    if (p.AngularState.w > 0.5f) groundedCount++;
                    Quaternion q = new Quaternion(p.Orientation.x, p.Orientation.y, p.Orientation.z, p.Orientation.w);
                    avgAbsNormalY += Mathf.Abs((q * Vector3.up).y);
                }
                avgAbsNormalY /= aliveCount;
                Assert.That(groundedCount, Is.GreaterThanOrEqualTo(24), "Most leaves should settle onto ground in calm air.");
                Assert.That(avgAbsNormalY, Is.GreaterThan(0.9f), "Settled leaves should lay flat aligned with ground normal.");

                // Phase 2: Strong +X gust (12 m/s) — resting leaves lift off and blow downwind (+X)
                globalWind.windSpeed = 12.0f;
                for (int step = 0; step < 12; step++)
                {
                    VividWindSystem.PrepareFrame(frameData);
                    cmd.Clear();
                    VividWindSystem.DispatchSimulation(cmd, frameData, frameData.Get<VividWindFrameData>(), overrideDeltaTime: 1.0f / 30.0f, overrideAnchorWS: Vector3.zero);
                    Graphics.ExecuteCommandBuffer(cmd);
                }

                for (int step = 0; step < 30; step++)
                    system.Simulate(1.0f / 30.0f, withChildren: false, restart: false);

                countersBuffer.GetData(counters);
                aliveListBuffer.GetData(aliveIds);
                particleBuffer.GetData(particles);

                int liftedCount = 0;
                float avgVelX = 0.0f;
                float avgHeight = 0.0f;
                for (int i = 0; i < (int)counters[0]; i++)
                {
                    VividGpuParticle p = particles[aliveIds[i]];
                    if (p.AngularState.w < 0.5f) liftedCount++;
                    avgVelX += p.VelocityAge.x;
                    avgHeight += p.PositionSize.y;
                }
                avgVelX /= counters[0];
                avgHeight /= counters[0];
                Assert.That(liftedCount, Is.GreaterThanOrEqualTo(28), "Strong gust should peel resting leaves off the ground.");
                Assert.That(avgVelX, Is.GreaterThan(2.0f), "Lifted leaves should accelerate downwind along +X.");
                Assert.That(avgHeight, Is.GreaterThan(0.15f), "Lifted leaves should rise above ground plane.");
            }
            finally
            {
                cmd.Release();
                frameData.Dispose();
            }
        }

        private VividParticleSystem CreateGpuSystem(int maxParticles)
        {
            var go = new GameObject("Vivid GPU Particle System Test");
            m_ToDestroy.Add(go);
            VividParticleSystem system = go.AddComponent<VividParticleSystem>();
            system.Stop(withChildren: false, VividParticleSystemStopBehavior.StopEmittingAndClear);
            system.main.maxParticles = maxParticles;
            system.main.useAutoRandomSeed = false;
            system.main.randomSeed = 42u;
            system.main.simulationBackend = VividParticleSimulationBackend.GpuCompute;
            return system;
        }
    }
}
