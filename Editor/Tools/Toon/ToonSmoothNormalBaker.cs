using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace VividRP.Editor.Toon
{
    public struct ToonSmoothNormalBakeOptions
    {
        public float PositionWeldEpsilon;
        public bool RelativeToBounds;
        public bool AreaAngleWeighted;
        public bool ValidateUv4Untouched;

        public static ToonSmoothNormalBakeOptions Default => new()
        {
            PositionWeldEpsilon = 1e-5f,
            RelativeToBounds = true,
            AreaAngleWeighted = true,
            ValidateUv4Untouched = true,
        };
    }

    /// <summary>
    /// Bakes seam-free smoothed normals into tangent space and stores them on UV7 (TEXCOORD7)
    /// for VividRP inverted-hull toon outlines (<c>VividToonOutlinePass.hlsl</c>).
    /// Never modifies UV4 (TEXCOORD4), which is reserved for SkinnedMeshRenderer previous-frame
    /// motion vector positions in VividRP.
    /// </summary>
    public static class ToonSmoothNormalBaker
    {
        public const int TargetUvChannel = 7;
        public const int ReservedMotionVectorUvChannel = 4;

        private const string AssetContextMenuPath = "Assets/VividRP/Toon/Bake UV7 Smooth Normals (Clone Asset)";

        private readonly struct QuantizedPositionKey : IEquatable<QuantizedPositionKey>
        {
            private readonly long m_X;
            private readonly long m_Y;
            private readonly long m_Z;

            public QuantizedPositionKey(Vector3 pos, double invEpsilon)
            {
                m_X = (long)Math.Round(pos.x * invEpsilon);
                m_Y = (long)Math.Round(pos.y * invEpsilon);
                m_Z = (long)Math.Round(pos.z * invEpsilon);
            }

            public bool Equals(QuantizedPositionKey other)
            {
                return m_X == other.m_X && m_Y == other.m_Y && m_Z == other.m_Z;
            }

            public override bool Equals(object obj)
            {
                return obj is QuantizedPositionKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = m_X.GetHashCode();
                    hash = (hash * 397) ^ m_Y.GetHashCode();
                    hash = (hash * 397) ^ m_Z.GetHashCode();
                    return hash;
                }
            }
        }

        public static bool BakeToUv7(
            Mesh mesh,
            in ToonSmoothNormalBakeOptions options,
            out string diagnostic)
        {
            diagnostic = string.Empty;
            if (mesh == null)
            {
                diagnostic = "Target mesh is null.";
                return false;
            }

            Vector3[] vertices = mesh.vertices;
            int vertexCount = vertices != null ? vertices.Length : 0;
            if (vertexCount == 0)
            {
                diagnostic = $"Mesh '{mesh.name}' contains no vertices.";
                return false;
            }

            List<Vector4> uv4Before = null;
            if (options.ValidateUv4Untouched)
            {
                uv4Before = new List<Vector4>();
                mesh.GetUVs(ReservedMotionVectorUvChannel, uv4Before);
            }

            Vector3[] normals = mesh.normals;
            if (normals == null || normals.Length != vertexCount)
            {
                mesh.RecalculateNormals();
                normals = mesh.normals;
            }

            Vector4[] tangents = mesh.tangents;
            if (tangents == null || tangents.Length != vertexCount)
            {
                mesh.RecalculateTangents();
                tangents = mesh.tangents;
            }

            Vector3 boundsSize = mesh.bounds.size;
            double maxBoundsExtent = Math.Max(boundsSize.x, Math.Max(boundsSize.y, boundsSize.z));
            if (maxBoundsExtent <= 1e-9)
            {
                Vector3 minP = vertices[0];
                Vector3 maxP = vertices[0];
                for (int i = 1; i < vertexCount; i++)
                {
                    minP = Vector3.Min(minP, vertices[i]);
                    maxP = Vector3.Max(maxP, vertices[i]);
                }
                Vector3 span = maxP - minP;
                maxBoundsExtent = Math.Max(span.x, Math.Max(span.y, span.z));
            }
            if (maxBoundsExtent <= 1e-9)
                maxBoundsExtent = 1.0;

            double rawEps = Math.Max(options.PositionWeldEpsilon, 1e-8);
            double effectiveEps = options.RelativeToBounds
                ? Math.Max(rawEps * maxBoundsExtent, 1e-11)
                : rawEps;
            double invEps = 1.0 / effectiveEps;
            float invExtent = (float)(1.0 / maxBoundsExtent);

            var bucketAccum = new Dictionary<QuantizedPositionKey, Vector3>(vertexCount);
            var vertexKeys = new QuantizedPositionKey[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                var key = new QuantizedPositionKey(vertices[i], invEps);
                vertexKeys[i] = key;
                if (!bucketAccum.ContainsKey(key))
                    bucketAccum.Add(key, Vector3.zero);
            }

            bool accumulatedFromTriangles = false;
            int subMeshCount = mesh.subMeshCount;
            for (int sub = 0; sub < subMeshCount; sub++)
            {
                if (mesh.GetTopology(sub) != MeshTopology.Triangles)
                    continue;

                int[] indices = mesh.GetTriangles(sub);
                for (int t = 0; t + 2 < indices.Length; t += 3)
                {
                    int i0 = indices[t];
                    int i1 = indices[t + 1];
                    int i2 = indices[t + 2];
                    if ((uint)i0 >= (uint)vertexCount || (uint)i1 >= (uint)vertexCount || (uint)i2 >= (uint)vertexCount)
                        continue;

                    Vector3 p0 = vertices[i0];
                    Vector3 p1 = vertices[i1];
                    Vector3 p2 = vertices[i2];

                    // Normalize edges into unit-bounds space so Blender 0.01x meshes (localScale = 100)
                    // never underflow cross-product length checks on valid micro-triangles.
                    Vector3 e01 = (p1 - p0) * invExtent;
                    Vector3 e02 = (p2 - p0) * invExtent;
                    Vector3 cross = Vector3.Cross(e01, e02);
                    float crossLen = cross.magnitude;
                    if (crossLen <= 1e-12f)
                        continue;

                    Vector3 faceNormal = cross / crossLen;
                    accumulatedFromTriangles = true;

                    if (options.AreaAngleWeighted)
                    {
                        Vector3 e12 = (p2 - p1) * invExtent;
                        float w0 = SafeVertexAngle(e01, e02);
                        float w1 = SafeVertexAngle(-e01, e12);
                        float w2 = SafeVertexAngle(-e02, -e12);
                        bucketAccum[vertexKeys[i0]] += faceNormal * w0;
                        bucketAccum[vertexKeys[i1]] += faceNormal * w1;
                        bucketAccum[vertexKeys[i2]] += faceNormal * w2;
                    }
                    else
                    {
                        bucketAccum[vertexKeys[i0]] += faceNormal;
                        bucketAccum[vertexKeys[i1]] += faceNormal;
                        bucketAccum[vertexKeys[i2]] += faceNormal;
                    }
                }
            }

            if (!accumulatedFromTriangles)
            {
                for (int i = 0; i < vertexCount; i++)
                    bucketAccum[vertexKeys[i]] += normals[i];
            }

            var smoothNormalsTS = new List<Vector3>(vertexCount);
            for (int i = 0; i < vertexCount; i++)
            {
                Vector3 smoothOS = bucketAccum[vertexKeys[i]];
                float smoothLenSq = smoothOS.sqrMagnitude;
                Vector3 origN = normals[i];
                float origNLenSq = origN.sqrMagnitude;
                origN = origNLenSq > 1e-10f ? origN / Mathf.Sqrt(origNLenSq) : Vector3.up;

                smoothOS = smoothLenSq > 1e-10f ? smoothOS / Mathf.Sqrt(smoothLenSq) : origN;

                Vector4 rawT = tangents != null && i < tangents.Length ? tangents[i] : new Vector4(1, 0, 0, 1);
                Vector3 tOS = new(rawT.x, rawT.y, rawT.z);
                // Gram-Schmidt orthogonalize tangent against vertex normal for accurate TBN projection.
                tOS -= origN * Vector3.Dot(tOS, origN);
                float tLenSq = tOS.sqrMagnitude;
                if (tLenSq > 1e-10f)
                {
                    tOS /= Mathf.Sqrt(tLenSq);
                }
                else
                {
                    Vector3 fallbackAxis = Mathf.Abs(origN.y) < 0.95f ? Vector3.up : Vector3.right;
                    tOS = Vector3.Normalize(Vector3.Cross(fallbackAxis, origN));
                }

                float handedness = rawT.w < 0.0f ? -1.0f : 1.0f;
                Vector3 bOS = Vector3.Cross(origN, tOS) * handedness;
                float bLenSq = bOS.sqrMagnitude;
                bOS = bLenSq > 1e-10f ? bOS / Mathf.Sqrt(bLenSq) : Vector3.forward;

                Vector3 ts = new(
                    Vector3.Dot(smoothOS, tOS),
                    Vector3.Dot(smoothOS, bOS),
                    Vector3.Dot(smoothOS, origN));
                float tsLenSq = ts.sqrMagnitude;
                smoothNormalsTS.Add(tsLenSq > 1e-10f ? ts / Mathf.Sqrt(tsLenSq) : Vector3.forward);
            }

            mesh.SetUVs(TargetUvChannel, smoothNormalsTS);

            if (options.ValidateUv4Untouched && uv4Before != null)
            {
                var uv4After = new List<Vector4>();
                mesh.GetUVs(ReservedMotionVectorUvChannel, uv4After);
                if (uv4Before.Count != uv4After.Count)
                {
                    diagnostic = $"UV4 integrity check failed on '{mesh.name}' (count changed {uv4Before.Count} -> {uv4After.Count}).";
                    return false;
                }

                for (int i = 0; i < uv4Before.Count; i++)
                {
                    if (uv4Before[i] != uv4After[i])
                    {
                        diagnostic = $"UV4 integrity check failed on '{mesh.name}' at vertex {i}.";
                        return false;
                    }
                }
            }

            diagnostic = $"Baked {vertexCount} tangent-space smooth normals into UV{TargetUvChannel} on '{mesh.name}' ({bucketAccum.Count} welded positions).";
            return true;
        }

        public static Mesh CreateBakedMeshCopy(
            Mesh sourceMesh,
            in ToonSmoothNormalBakeOptions options,
            out string diagnostic)
        {
            if (sourceMesh == null)
            {
                diagnostic = "Source mesh is null.";
                return null;
            }

            Mesh clone = UnityEngine.Object.Instantiate(sourceMesh);
            clone.name = $"{sourceMesh.name}_SmoothUV7";

            if (!BakeToUv7(clone, in options, out diagnostic))
            {
                UnityEngine.Object.DestroyImmediate(clone);
                return null;
            }

            return clone;
        }

        [MenuItem(AssetContextMenuPath, true)]
        private static bool ValidateBakeSelectedMeshes()
        {
            UnityEngine.Object[] selection = Selection.objects;
            for (int i = 0; i < selection.Length; i++)
            {
                if (selection[i] is Mesh)
                    return true;
            }

            return false;
        }

        [MenuItem(AssetContextMenuPath)]
        private static void BakeSelectedMeshesMenu()
        {
            UnityEngine.Object[] selection = Selection.objects;
            var options = ToonSmoothNormalBakeOptions.Default;
            int bakedCount = 0;

            for (int i = 0; i < selection.Length; i++)
            {
                if (selection[i] is not Mesh sourceMesh)
                    continue;

                Mesh baked = CreateBakedMeshCopy(sourceMesh, in options, out string diagnostic);
                if (baked == null)
                {
                    Debug.LogError($"[VividRP ToonSmoothNormalBaker] {diagnostic}", sourceMesh);
                    continue;
                }

                string sourcePath = AssetDatabase.GetAssetPath(sourceMesh);
                string directory = !string.IsNullOrEmpty(sourcePath) ? Path.GetDirectoryName(sourcePath) : "Assets";
                if (string.IsNullOrEmpty(directory))
                    directory = "Assets";

                string outPath = AssetDatabase.GenerateUniqueAssetPath(
                    Path.Combine(directory, $"{baked.name}.asset").Replace('\\', '/'));

                AssetDatabase.CreateAsset(baked, outPath);
                bakedCount++;
                Debug.Log($"[VividRP ToonSmoothNormalBaker] {diagnostic} -> {outPath}", baked);
            }

            if (bakedCount > 0)
            {
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }
        }

        private static float SafeVertexAngle(Vector3 a, Vector3 b)
        {
            float lenA = a.magnitude;
            float lenB = b.magnitude;
            if (lenA <= 1e-8f || lenB <= 1e-8f)
                return 0.0f;

            float cosTheta = Mathf.Clamp(Vector3.Dot(a, b) / (lenA * lenB), -1.0f, 1.0f);
            return Mathf.Acos(cosTheta);
        }
    }
}
