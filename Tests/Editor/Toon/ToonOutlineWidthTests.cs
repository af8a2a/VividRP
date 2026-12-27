using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Editor.Toon;

namespace VividRP.Editor.Tests.Toon
{
    public sealed class ToonOutlineWidthTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void ProjectedWidth_UsesActualSpanAndPreservesSplitSkinAndInkData(bool packed)
        {
            var p = new[] { Vector3.left, Vector3.zero, Vector3.up, Vector3.zero, Vector3.right, Vector3.up };
            var mesh = new Mesh { vertices = p, triangles = new[] { 0, 1, 2, 3, 4, 5 } };
            Mesh copy = null;
            try
            {
                var colors = new Color[p.Length];
                var weights = new BoneWeight[p.Length];
                for (int i = 0; i < p.Length; ++i)
                {
                    colors[i] = new Color(i == 2 ? 0f : .75f, .12345f + i * .01f, .45678f, .98765f);
                    weights[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
                }
                if (packed)
                    mesh.colors32 = System.Array.ConvertAll(colors, c => (Color32)c);
                else
                    mesh.colors = colors;
                mesh.bindposes = new[] { Matrix4x4.identity };
                mesh.boneWeights = weights;
                mesh.AddBlendShapeFrame("Bend", 100, p, null, null);
                mesh.SetUVs(4, p);
                mesh.SetUVs(5, new[] { Vector4.one, Vector4.zero, Vector4.one, Vector4.one, Vector4.zero, Vector4.one });
                mesh.SetUVs(6, p);
                mesh.SetUVs(7, p);
                mesh.bounds = new Bounds(Vector3.right * 10, Vector3.one * 40);
                Color[] original = mesh.colors;
                copy = ToonOutlineWidthBaker.BakeMesh(mesh, Vector3.right * 8f, .25f, 1.5f, true, .8f);
                var result = copy.colors;
                float tolerance = packed ? .5f / 255f : 1e-6f;
                Assert.AreEqual(original[0].r * .25f, result[0].r, tolerance);
                Assert.AreEqual(original[1].r * .875f, result[1].r, tolerance);
                Assert.AreEqual(result[1].r, result[3].r);
                Assert.AreEqual(0f, result[2].r);
                Assert.AreEqual(1f, result[4].r);
                for (int i = 0; i < p.Length; ++i)
                {
                    result[i].r = original[i].r;
                    Assert.AreEqual(original[i], result[i]);
                }
                CollectionAssert.AreEqual(original, mesh.colors);
                CollectionAssert.AreEqual(mesh.GetVertexAttributes(), copy.GetVertexAttributes());
                CollectionAssert.AreEqual(mesh.triangles, copy.triangles);
                CollectionAssert.AreEqual(mesh.boneWeights, copy.boneWeights);
                CollectionAssert.AreEqual(mesh.bindposes, copy.bindposes);
                var deltas = new Vector3[p.Length];
                copy.GetBlendShapeFrameVertices(0, 0, deltas, null, null);
                CollectionAssert.AreEqual(p, deltas);
                Assert.AreEqual(mesh.bounds, copy.bounds);
                for (int channel = 4; channel <= 7; ++channel)
                {
                    var before = new System.Collections.Generic.List<Vector4>();
                    var after = new System.Collections.Generic.List<Vector4>();
                    mesh.GetUVs(channel, before);
                    copy.GetUVs(channel, after);
                    CollectionAssert.AreEqual(before, after);
                }
            }
            finally
            {
                Object.DestroyImmediate(copy);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void RayBrush_FollowsPosedFrontLockAcrossUvSplitWithoutPaintingOverlappingLock()
        {
            // The rear triangle is first in the index buffer and well inside the brush radius.
            var p = new[] { Vector3.forward, Vector3.right + Vector3.forward, Vector3.up + Vector3.forward,
                Vector3.zero, Vector3.right, Vector3.up, Vector3.right, Vector3.right + Vector3.up, Vector3.up };
            var mesh = new Mesh { vertices = p, triangles = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 } };
            Mesh copy = null;
            try
            {
                copy = ToonOutlineWidthBaker.BakeMesh(mesh, Vector3.left, 1f, 1f);
                Assert.IsFalse(mesh.HasVertexAttribute(VertexAttribute.Color));
                var brush = new ToonOutlineWidthBrush(copy);
                var matrix = Matrix4x4.TRS(new Vector3(1, 3, 2), Quaternion.Euler(20, 45, 0), new Vector3(-2, 1, .01f));
                Vector3 centre = new(.25f, .25f, .1f);
                for (int i = 3; i < p.Length; ++i)
                    p[i].z = centre.z;
                brush.SetPose(p, matrix);
                var ray = new Ray(matrix.MultiplyPoint3x4(centre - Vector3.forward), matrix.MultiplyVector(Vector3.forward));
                int hit = brush.Pick(ray, out Vector3 point, out _);
                Assert.AreEqual(3, hit);
                Assert.Less(Vector3.Distance(matrix.MultiplyPoint3x4(centre), point), 1e-5f);
                var start = copy.colors;
                var result = copy.colors;
                CollectionAssert.AreEquivalent(new[] { 3, 4, 5, 6, 7, 8 }, brush.ConnectedVertices(hit, point, 3f));
                Assert.AreEqual(6, brush.Paint(hit, point, 3f, 0f, .6f, start, result));
                Assert.AreEqual(0, brush.Paint(hit, point, 3f, 0f, .6f, start, result));
                for (int i = 0; i < 3; ++i)
                    Assert.AreEqual(Color.white, result[i]);
                Assert.AreEqual(result[4], result[6]);
                Assert.AreEqual(result[5], result[8]);
                Assert.Less(result[3].r, result[7].r);
                Assert.Less(result[7].r, 1f);
            }
            finally
            {
                Object.DestroyImmediate(copy);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
