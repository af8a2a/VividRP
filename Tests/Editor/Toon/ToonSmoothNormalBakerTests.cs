using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using VividRP.Editor.Toon;

namespace VividRP.Editor.Tests.Toon
{
    public sealed class ToonSmoothNormalBakerTests
    {
        [Test]
        public void BakeToUv7_HardEdgedCube_WeldsAllSplitCornerVerticesAndRoundTripsThroughTbn()
        {
            Mesh cube = CreateHardEdgedCubeMesh();
            try
            {
                var options = ToonSmoothNormalBakeOptions.Default;
                bool ok = ToonSmoothNormalBaker.BakeToUv7(cube, in options, out string diagnostic);
                Assert.IsTrue(ok, diagnostic);

                Vector3[] vertices = cube.vertices;
                Vector3[] normals = cube.normals;
                Vector4[] tangents = cube.tangents;
                var smoothTS = new List<Vector3>();
                cube.GetUVs(ToonSmoothNormalBaker.TargetUvChannel, smoothTS);

                Assert.AreEqual(vertices.Length, smoothTS.Count);

                for (int i = 0; i < vertices.Length; i++)
                {
                    Vector3 reconstructedOS = ReconstructObjectSpaceNormal(normals[i], tangents[i], smoothTS[i]);
                    Vector3 expectedCornerDir = vertices[i].normalized;
                    Assert.Greater(
                        Vector3.Dot(reconstructedOS, expectedCornerDir),
                        0.999f,
                        $"Vertex {i} at {vertices[i]} failed corner normal weld: got {reconstructedOS}, expected {expectedCornerDir}.");
                }
            }
            finally
            {
                Object.DestroyImmediate(cube);
            }
        }

        [Test]
        public void BakeToUv7_NegativeHandednessMirroredUv_PreservesTangentSpaceRoundTrip()
        {
            Mesh cube = CreateHardEdgedCubeMesh();
            try
            {
                // Flip tangent handedness on half the vertices to simulate mirrored anime character UV islands.
                Vector4[] tangents = cube.tangents;
                for (int i = 0; i < tangents.Length; i++)
                {
                    if ((i & 1) == 1)
                        tangents[i].w = -tangents[i].w;
                }
                cube.tangents = tangents;

                var options = ToonSmoothNormalBakeOptions.Default;
                bool ok = ToonSmoothNormalBaker.BakeToUv7(cube, in options, out string diagnostic);
                Assert.IsTrue(ok, diagnostic);

                Vector3[] vertices = cube.vertices;
                Vector3[] normals = cube.normals;
                Vector4[] updatedTangents = cube.tangents;
                var smoothTS = new List<Vector3>();
                cube.GetUVs(ToonSmoothNormalBaker.TargetUvChannel, smoothTS);

                for (int i = 0; i < vertices.Length; i++)
                {
                    Vector3 reconstructedOS = ReconstructObjectSpaceNormal(normals[i], updatedTangents[i], smoothTS[i]);
                    Vector3 expectedCornerDir = vertices[i].normalized;
                    Assert.Greater(
                        Vector3.Dot(reconstructedOS, expectedCornerDir),
                        0.999f,
                        $"Mirrored-tangent vertex {i} failed round-trip.");
                }
            }
            finally
            {
                Object.DestroyImmediate(cube);
            }
        }

        [Test]
        public void BakeToUv7_StrictlyPreservesExistingUv4MotionVectorChannel()
        {
            Mesh cube = CreateHardEdgedCubeMesh();
            try
            {
                var sentinelUv4 = new List<Vector4>(cube.vertexCount);
                for (int i = 0; i < cube.vertexCount; i++)
                    sentinelUv4.Add(new Vector4(i * 0.1f, i * 0.2f, i * 0.3f, 1.0f));
                cube.SetUVs(ToonSmoothNormalBaker.ReservedMotionVectorUvChannel, sentinelUv4);

                var options = ToonSmoothNormalBakeOptions.Default;
                bool ok = ToonSmoothNormalBaker.BakeToUv7(cube, in options, out string diagnostic);
                Assert.IsTrue(ok, diagnostic);

                var uv4After = new List<Vector4>();
                cube.GetUVs(ToonSmoothNormalBaker.ReservedMotionVectorUvChannel, uv4After);
                Assert.AreEqual(sentinelUv4.Count, uv4After.Count);
                for (int i = 0; i < sentinelUv4.Count; i++)
                    Assert.AreEqual(sentinelUv4[i], uv4After[i], $"UV4 entry {i} was modified.");
            }
            finally
            {
                Object.DestroyImmediate(cube);
            }
        }

        [Test]
        public void BakeToUv7_CentimeterScaleBlenderMesh_PreservesCornerWeldsWithoutUnderflowOrOverWeld()
        {
            Mesh cube = CreateHardEdgedCubeMesh();
            try
            {
                // Simulate Blender FileScale=0.01 / localScale=100 FBX where mesh-local bounds are ~0.005 units.
                Vector3[] scaledVerts = cube.vertices;
                for (int i = 0; i < scaledVerts.Length; i++)
                    scaledVerts[i] *= 0.005f;
                cube.vertices = scaledVerts;
                cube.RecalculateBounds();
                cube.RecalculateTangents();

                var options = ToonSmoothNormalBakeOptions.Default;
                bool ok = ToonSmoothNormalBaker.BakeToUv7(cube, in options, out string diagnostic);
                Assert.IsTrue(ok, diagnostic);
                Assert.IsTrue(diagnostic.Contains("(8 welded positions)"), $"Expected 8 distinct corner welds, got: {diagnostic}");

                Vector3[] vertices = cube.vertices;
                Vector3[] normals = cube.normals;
                Vector4[] tangents = cube.tangents;
                var smoothTS = new List<Vector3>();
                cube.GetUVs(ToonSmoothNormalBaker.TargetUvChannel, smoothTS);

                for (int i = 0; i < vertices.Length; i++)
                {
                    Vector3 reconstructedOS = ReconstructObjectSpaceNormal(normals[i], tangents[i], smoothTS[i]);
                    Vector3 expectedCornerDir = vertices[i].normalized;
                    Assert.Greater(
                        Vector3.Dot(reconstructedOS, expectedCornerDir),
                        0.999f,
                        $"Blender-scale vertex {i} failed round-trip.");
                }
            }
            finally
            {
                Object.DestroyImmediate(cube);
            }
        }

        private static Vector3 ReconstructObjectSpaceNormal(Vector3 normalOS, Vector4 tangentOS, Vector3 smoothNormalTS)
        {
            Vector3 n = normalOS.normalized;
            Vector3 t = new Vector3(tangentOS.x, tangentOS.y, tangentOS.z);
            t = (t - n * Vector3.Dot(t, n)).normalized;
            float handedness = tangentOS.w < 0.0f ? -1.0f : 1.0f;
            Vector3 b = Vector3.Cross(n, t) * handedness;
            return (t * smoothNormalTS.x + b * smoothNormalTS.y + n * smoothNormalTS.z).normalized;
        }

        private static Mesh CreateHardEdgedCubeMesh()
        {
            GameObject primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                Mesh source = primitive.GetComponent<MeshFilter>().sharedMesh;
                Mesh copy = Object.Instantiate(source);
                copy.RecalculateTangents();
                return copy;
            }
            finally
            {
                Object.DestroyImmediate(primitive);
            }
        }
    }
}
