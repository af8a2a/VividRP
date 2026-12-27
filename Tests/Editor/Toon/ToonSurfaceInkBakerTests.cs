using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Editor.Toon;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests.Toon
{
    public sealed class ToonSurfaceInkBakerTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void Bake_CurvedStrip_ReconstructsParabolaBetweenRows(bool reverse)
        {
            const int rows = 16;
            const float bend = .4f;
            var positions = new Vector3[3 * (rows + 1)];
            var uv = new Vector2[positions.Length];
            var indices = new List<int>();
            for (int row = 0; row <= rows; ++row)
            {
                float y = (float)row / rows;
                for (int column = 0; column < 3; ++column)
                {
                    int i = row * 3 + column;
                    positions[i] = new Vector3(bend * (y - .5f) * (y - .5f) + (column - 1) * .1f, y, 0);
                    uv[i] = new Vector2(column * .5f, y);
                    if (column < 2 && row < rows)
                        indices.AddRange(new[] { i, i + 1, i + 3, i + 1, i + 4, i + 3 });
                }
            }

            var source = new Mesh { vertices = positions, uv = uv, triangles = indices.ToArray() };
            var recipe = ScriptableObject.CreateInstance<ToonSurfaceInkBaker>();
            Mesh copy = null;
            try
            {
                var path = new[] { new Vector2(.5f, 0), new Vector2(.5f, 1) };
                if (reverse)
                    Array.Reverse(path);
                recipe.source = source;
                recipe.fitCurves = true;
                recipe.tipInset = 0;
                recipe.smoothingRadius = .1f;
                recipe.strokes = new[] { new ToonSurfaceInkBaker.Stroke { seedVertex = 1, path = path } };
                copy = recipe.BakeMesh();
                Assert.IsFalse(source.HasVertexAttribute(VertexAttribute.TexCoord6));
                var ink = new List<Vector4>();
                var curves = new List<Vector3>();
                copy.GetUVs(5, ink);
                copy.GetUVs(6, curves);
                // The midpoint of each straight edge deviates from the parabola by bend * h² / 4.
                for (int i = 1; i + 3 < positions.Length; i += 3)
                {
                    var field = (ink[i] + ink[i + 3]) * .5f;
                    var c = (curves[i] + curves[i + 3]) * .5f;
                    float distance = field.y + .5f * (c.z - c.x * c.y);
                    float y = (positions[i].y + positions[i + 3].y) * .5f;
                    Assert.That(field.x, Is.EqualTo(reverse ? 1 - y : y).Within(1e-6f));
                    Assert.That(distance, Is.EqualTo((reverse ? bend : -bend) / (4 * rows * rows)).Within(1e-5f));
                }

                // An authored path can overshoot the island. Taper at the actual end
                // without moving the pressure/dry profile through the whole stroke.
                Object.DestroyImmediate(copy);
                path[reverse ? 0 : 1] = new Vector2(.5f, 1.25f);
                copy = recipe.BakeMesh();
                copy.GetUVs(5, ink);
                Assert.That(ink[1].x, Is.EqualTo(reverse ? 1f : 0f).Within(1e-5f));
                Assert.That(ink[1 + 3 * rows].x, Is.EqualTo(reverse ? 0f : 1f).Within(1e-5f));
                Assert.That(ink[1 + 3 * rows / 2].x, Is.EqualTo(reverse ? .6f : .4f).Within(.001f));
                for (int i = 1; i + 3 < positions.Length; i += 3)
                    Assert.That((ink[i + 3].x - ink[i].x) * (reverse ? -1 : 1), Is.GreaterThan(0));

                recipe.curvePlaneNormal = Vector3.up;
                Assert.Throws<ArgumentException>(() => recipe.BakeMesh());
                source.SetUVs(6, positions);
                Assert.Throws<InvalidOperationException>(() => recipe.BakeMesh());
            }
            finally
            {
                Object.DestroyImmediate(copy);
                Object.DestroyImmediate(recipe);
                Object.DestroyImmediate(source);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Bake_ShortStrokeInsideOneFace_PreservesCoincidentIslandAndDeformation(bool reverse)
        {
            // The two faces have identical positions and UVs but different index identities.
            var source = new Mesh
            {
                vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, Vector3.zero, Vector3.right, Vector3.up },
                triangles = new[] { 0, 1, 2, 3, 4, 5 },
                uv = new[] { Vector2.zero, Vector2.right, Vector2.up, Vector2.zero, Vector2.right, Vector2.up },
                bindposes = new[] { Matrix4x4.identity }
            };
            var recipe = ScriptableObject.CreateInstance<ToonSurfaceInkBaker>();
            Mesh copy = null;
            try
            {
                var delta = new Vector3[source.vertexCount];
                var bones = new BoneWeight[source.vertexCount];
                for (int i = 0; i < bones.Length; ++i)
                {
                    bones[i].weight0 = 1;
                    delta[i] = new Vector3(i, 1, -i) * .01f;
                }
                source.boneWeights = bones;
                source.SetUVs(4, source.vertices);
                source.SetUVs(7, delta);
                source.AddBlendShapeFrame("Lift", 100, delta, null, null);
                var path = new[] { new Vector2(.25f, .125f), new Vector2(.25f, .375f) };
                if (reverse)
                    Array.Reverse(path);
                recipe.source = source;
                recipe.strokes = new[] { new ToonSurfaceInkBaker.Stroke { seedVertex = 2, path = path } };
                copy = recipe.BakeMesh();

                var ink = new List<Vector4>();
                copy.GetUVs(5, ink);
                // Barycentric interpolation at (1/4, 1/4) should hit the centre of the pen.
                var middle = ink[0] * .5f + (ink[1] + ink[2]) * .25f;
                Assert.That(middle, Is.EqualTo(new Vector4(.5f, 0, 1, 1)));
                Assert.That(ink[0].x, Is.EqualTo(reverse ? 1.5f : -.5f));
                Assert.That(ink[2].x, Is.EqualTo(reverse ? -2.5f : 3.5f));
                Assert.That(ink[0].y, Is.LessThan(0));
                Assert.That(ink[1].y, Is.GreaterThan(0));
                for (int i = 3; i < 6; ++i)
                    Assert.That(ink[i], Is.EqualTo(Vector4.zero));
                Assert.That(source.HasVertexAttribute(VertexAttribute.TexCoord5), Is.False);
                CollectionAssert.AreEqual(source.triangles, copy.triangles);
                CollectionAssert.AreEqual(source.uv, copy.uv);
                CollectionAssert.AreEqual(source.boneWeights, copy.boneWeights);
                CollectionAssert.AreEqual(source.bindposes, copy.bindposes);
                var values = new List<Vector3>();
                copy.GetUVs(4, values);
                CollectionAssert.AreEqual(source.vertices, values);
                copy.GetUVs(7, values);
                CollectionAssert.AreEqual(delta, values);
                var deformation = new Vector3[source.vertexCount];
                copy.GetBlendShapeFrameVertices(0, 0, deformation, null, null);
                CollectionAssert.AreEqual(delta, deformation);

                // A second pen on a connected face must fail without replacing any existing data.
                recipe.strokes = new[] { recipe.strokes[0], new ToonSurfaceInkBaker.Stroke { seedVertex = 0, path = path } };
                Assert.Throws<ArgumentException>(() => recipe.BakeMesh());
                recipe.source = copy;
                Assert.Throws<InvalidOperationException>(() => recipe.BakeMesh());
            }
            finally
            {
                Object.DestroyImmediate(copy);
                Object.DestroyImmediate(recipe);
                Object.DestroyImmediate(source);
            }
        }
    }
}
