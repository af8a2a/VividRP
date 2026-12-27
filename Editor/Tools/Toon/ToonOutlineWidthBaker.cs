using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Editor.Toon
{
    /// <summary>Author a model-space width field in COLOR.r without rebuilding the source mesh.</summary>
    public static class ToonOutlineWidthBaker
    {
        public static Mesh BakeMesh(Mesh source, Vector3 direction, float opposite, float dominant,
            bool multiply = true, float transition = 1f)
        {
            Color[] colors = DirectionalColors(source, direction, opposite, dominant, multiply, transition);
            var copy = UnityEngine.Object.Instantiate(source);
            try
            {
                copy.name = source.name + "_OutlineWidth";
                WriteColors(copy, colors);
                return copy;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(copy);
                throw;
            }
        }

        internal static string Validate(Mesh mesh)
        {
            if (!mesh || mesh.vertexCount == 0)
                return "Select a non-empty mesh or a scene renderer.";
            if (!mesh.isReadable)
                return "Enable Read/Write on the source mesh before baking.";
            if (mesh.HasVertexAttribute(VertexAttribute.Color))
            {
                var format = mesh.GetVertexAttributeFormat(VertexAttribute.Color);
                if (mesh.GetVertexAttributeDimension(VertexAttribute.Color) != 4 ||
                    (format != VertexAttributeFormat.UNorm8 && format != VertexAttributeFormat.Float32))
                    return "Width painting requires RGBA32, float4 or an empty color channel.";
            }
            return null;
        }

        internal static Color[] DirectionalColors(Mesh source, Vector3 direction, float opposite,
            float dominant, bool multiply, float transition)
        {
            string error = Validate(source);
            if (error != null)
                throw new ArgumentException(error, nameof(source));
            if (!float.IsFinite(direction.sqrMagnitude) || direction.sqrMagnitude < 1e-8f)
                throw new ArgumentException("Choose a non-zero local direction.", nameof(direction));
            if (!float.IsFinite(opposite) || !float.IsFinite(dominant) || opposite < 0f || dominant < 0f ||
                !float.IsFinite(transition) || transition <= 0f || transition > 1f)
                throw new ArgumentException("Expected finite non-negative widths and a transition in (0, 1].");

            // Use the actual projected mesh span, independent of padded skin bounds and UV seams.
            var p = source.vertices;
            Vector3 axis = direction.normalized;
            float min = 0f, max = 0f;
            for (int i = 1; i < p.Length; ++i)
            {
                float d = Vector3.Dot(p[i] - p[0], axis);
                min = Mathf.Min(min, d);
                max = Mathf.Max(max, d);
            }
            var colors = source.colors;
            if (colors.Length == 0)
            {
                colors = new Color[p.Length];
                Array.Fill(colors, Color.white);
            }
            float centre = (min + max) * .5f;
            float span = (max - min) * transition;
            for (int i = 0; i < colors.Length; ++i)
            {
                float d = Vector3.Dot(p[i] - p[0], axis);
                float u = span > 0f ? .5f + (d - centre) / span : .5f;
                float width = Mathf.SmoothStep(opposite, dominant, u);
                colors[i].r = Mathf.Clamp01(multiply ? colors[i].r * width : width);
            }
            return colors;
        }

        internal static void WriteColors(Mesh mesh, Color[] colors)
        {
            // Keep float GBA at full precision. Packed inputs and uncolored meshes use four bytes.
            if (mesh.HasVertexAttribute(VertexAttribute.Color) &&
                mesh.GetVertexAttributeFormat(VertexAttribute.Color) == VertexAttributeFormat.Float32)
            {
                mesh.colors = colors;
                return;
            }
            var packed = new Color32[colors.Length];
            for (int i = 0; i < packed.Length; ++i)
                packed[i] = colors[i];
            mesh.colors32 = packed;
        }
    }
}
