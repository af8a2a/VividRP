using System;
using System.Collections.Generic;
using UnityEngine;

namespace VividRP.Editor.Toon
{
    // Fit once in the rest pose. The shader only interpolates the scalar field and
    // its quadratic correction, so animation requires no access to rest positions.
    internal static class ToonInkCurveFit
    {
        private readonly struct Segment
        {
            public readonly float start, end;
            public readonly Vector3 a, b;

            public Segment(float lo, float hi, Vector3 p, Vector3 q)
            {
                start = Mathf.Max(0, lo);
                end = Mathf.Min(1, hi);
                a = start == lo ? p : Vector3.LerpUnclamped(p, q, (start - lo) / (hi - lo));
                b = end == hi ? q : Vector3.LerpUnclamped(p, q, (end - lo) / (hi - lo));
            }
        }

        public static void Fit(Vector3[] vertices, int[] triangles, int[] islands, int seed, Vector3 plane,
            float radius, float inset, Vector4[] ink, Vector3[] curves)
        {
            if (!float.IsFinite(plane.sqrMagnitude) || plane.sqrMagnitude < 1e-8f ||
                !float.IsFinite(radius) || radius < .025f || radius > .15f ||
                !float.IsFinite(inset) || inset < 0 || inset > .1f)
                throw new ArgumentException("Invalid ink curve plane, radius or tip inset.");

            int island = islands[seed];
            var segments = new List<Segment>();
            for (int i = 0; i < triangles.Length; i += 3)
            {
                if (islands[triangles[i]] != island)
                    continue;
                float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
                Vector3 p = default, q = default;
                for (int j = 0; j < 3; ++j)
                {
                    int a = triangles[i + j], b = triangles[i + (j + 1) % 3];
                    if (a > b)
                        (a, b) = (b, a);
                    float da = ink[a].y, db = ink[b].y;
                    if (da == db || da * db > 0)
                        continue;
                    float t = da / (da - db);
                    // Use the exact vertex on all incident edges if the strip passes through it.
                    float s = db == 0 ? ink[b].x : Mathf.LerpUnclamped(ink[a].x, ink[b].x, t);
                    Vector3 pos = db == 0 ? vertices[b] : Vector3.LerpUnclamped(vertices[a], vertices[b], t);
                    if (s < lo) { lo = s; p = pos; }
                    if (s > hi) { hi = s; q = pos; }
                }
                if (Mathf.Max(0, lo) < Mathf.Min(1, hi))
                    segments.Add(new Segment(lo, hi, p, q));
            }

            if (segments.Count == 0)
                throw new ArgumentException($"No centreline at vertex {seed}.");
            segments.Sort((a, b) => a.start.CompareTo(b.start));
            var first = segments[0];
            var last = segments[^1];
            Vector3 chord = Vector3.ProjectOnPlane(last.b - first.a, plane);
            if (chord.sqrMagnitude < 1e-12f)
                throw new ArgumentException($"Ink strip {seed} collapses on its fitting plane.");
            Vector3 axis = chord / chord.sqrMagnitude;
            Vector3 across = Vector3.Cross(plane.normalized, axis);
            Vector2 Project(Vector3 p) => new(Vector3.Dot(p - first.a, axis), Vector3.Dot(p - first.a, across));

            var points = new List<Vector2> { Vector2.zero };
            Segment previous = first;
            for (int i = 0; i < segments.Count; ++i)
            {
                Segment seg = segments[i];
                if (i > 0)
                {
                    // A centreline on a shared edge may be emitted by both triangles.
                    if (seg.start == previous.start && seg.end == previous.end &&
                        seg.a == previous.a && seg.b == previous.b)
                        continue;
                    if (seg.start != previous.end || seg.a != previous.b)
                        throw new ArgumentException($"Ink strip {seed} branches or leaves its chart. Split it first.");
                }
                Vector2 p = Project(seg.b);
                if (p.x <= points[^1].x || !float.IsFinite(p.sqrMagnitude))
                    throw new ArgumentException($"Ink strip {seed} folds on its fitting plane. Change the plane or split it.");
                points.Add(p);
                previous = seg;
            }

            float span = (last.end - first.start) * (1f - inset);
            if (span < 1e-6f)
                throw new ArgumentException($"Ink strip {seed} has too little of its path on the mesh.");
            float trimEnd = 1f - (first.start + span);
            for (int i = 0; i < vertices.Length; ++i)
            {
                if (islands[i] != island)
                    continue;
                Vector2 p = Project(vertices[i]);
                FitLocal(points, p.x, radius, out float offset, out float slope);
                // Keep the brush texture and dry breaks in place along the body. Only
                // squeeze the ends where the mesh runs out before the authored path.
                float t = (ink[i].x - first.start) / span;
                ink[i].x += trimEnd * EndWeight(t) - first.start * EndWeight(1f - t);
                ink[i].y = p.y - offset;
                curves[i] = new Vector3(p.x, slope, p.x * slope);
            }
        }

        // t^8 leaves less than 0.4% of an end correction at mid-stroke. Extend
        // linearly with the same slope so vertices outside the path stay ordered.
        private static float EndWeight(float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f + 8f * (t - 1f);
            float t2 = t * t;
            float t4 = t2 * t2;
            return t4 * t4;
        }

        // Local quadratic regression in units of the smoothing radius. Integrate by
        // chord length so tiny triangles do not outweigh their larger neighbours.
        private static void FitLocal(List<Vector2> samples, float u, float radius, out float value, out float slope)
        {
            double x = Mathf.Clamp01(u);
            double m0 = 0, m1 = 0, m2 = 0, m3 = 0, m4 = 0;
            double y0 = 0, y1 = 0, y2 = 0;
            for (int i = 0; i < samples.Count; ++i)
            {
                Vector2 p = samples[i];
                double t = (p.x - x) / radius;
                double step = i == 0 ? samples[1].x - p.x :
                    i == samples.Count - 1 ? p.x - samples[i - 1].x :
                    (samples[i + 1].x - samples[i - 1].x) * .5;
                double w = step * Math.Exp(-.5 * t * t);
                double w1 = w * t, w2 = w1 * t;
                m0 += w; m1 += w1; m2 += w2; m3 += w2 * t; m4 += w2 * t * t;
                y0 += w * p.y; y1 += w1 * p.y; y2 += w2 * p.y;
            }

            // Solve the 3x3 normal equations. Regularize only slope and curvature.
            double a = m2 - m1 * m1 / m0 + 1e-7, b = m3 - m1 * m2 / m0, c = m4 - m2 * m2 / m0 + 1e-6;
            double d = y1 - y0 * m1 / m0, e = y2 - y0 * m2 / m0;
            double det = a * c - b * b;
            double linear = (c * d - b * e) / det, quadratic = (a * e - b * d) / det;
            double constant = (y0 - m1 * linear - m2 * quadratic) / m0;
            slope = (float)(linear / radius);
            value = (float)(constant + (u - x) * slope);
            if (!float.IsFinite(value) || !float.IsFinite(slope))
                throw new ArgumentException("Degenerate ink curve. Use a larger radius or a denser strip.");
        }
    }
}
