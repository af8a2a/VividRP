using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.Particle;

namespace VividRP.Editor
{
    /// <summary>
    /// Scene View gizmo rendering for <see cref="VividParticleSystem"/> and
    /// <see cref="VividParticleForceField"/> (pickable icons, all 9 emitter shapes,
    /// collision planes with normals, force vectors, and force-field bounds).
    /// </summary>
    internal static class VividParticleSystemGizmos
    {
        private const string ParticleSystemIconName = "ParticleSystem Gizmo";
        private const string ForceFieldIconName = "ParticleSystemForceField Gizmo";

        private static readonly Color s_CpuSelectedColor = new(0.25f, 0.88f, 1.0f, 0.92f);
        private static readonly Color s_CpuSelectedBehindColor = new(0.25f, 0.88f, 1.0f, 0.22f);
        private static readonly Color s_CpuUnselectedColor = new(0.25f, 0.85f, 1.0f, 0.30f);

        private static readonly Color s_GpuSelectedColor = new(0.58f, 0.72f, 1.0f, 0.95f);
        private static readonly Color s_GpuSelectedBehindColor = new(0.58f, 0.72f, 1.0f, 0.24f);
        private static readonly Color s_GpuUnselectedColor = new(0.58f, 0.72f, 1.0f, 0.32f);

        private static readonly Color s_DisabledColor = new(0.65f, 0.68f, 0.72f, 0.35f);
        private static readonly Color s_InnerThicknessColor = new(1.0f, 1.0f, 1.0f, 0.45f);
        private static readonly Color s_MeshWireColor = new(0.32f, 0.90f, 1.0f, 0.42f);

        private static readonly Color s_CollisionPlaneFillColor = new(0.20f, 0.92f, 0.56f, 0.14f);
        private static readonly Color s_CollisionPlaneWireColor = new(0.20f, 0.95f, 0.58f, 0.88f);
        private static readonly Color s_CollisionPlaneBehindColor = new(0.20f, 0.95f, 0.58f, 0.22f);

        private static readonly Color s_ForceVectorColor = new(1.0f, 0.76f, 0.24f, 0.92f);
        private static readonly Color s_ForceFieldUnselectedColor = new(0.30f, 0.82f, 1.0f, 0.32f);

        private static readonly Vector3[] s_CardinalXY =
        {
            Vector3.right,
            Vector3.left,
            Vector3.up,
            Vector3.down,
        };

        private static readonly Vector3[] s_CollisionPlaneQuadBuffer = new Vector3[4];

        [DrawGizmo(GizmoType.Selected | GizmoType.NonSelected | GizmoType.Pickable)]
        private static void DrawParticleSystemGizmo(VividParticleSystem system, GizmoType gizmoType)
        {
            if (system == null)
                return;

            Gizmos.DrawIcon(system.transform.position, ParticleSystemIconName, allowScaling: true);

            bool isSelected = (gizmoType & (GizmoType.Selected | GizmoType.Active | GizmoType.InSelectionHierarchy)) != 0;
            bool isActive = system.enabled && system.gameObject.activeInHierarchy;
            bool isGpu = system.main != null && system.main.simulationBackend == VividParticleSimulationBackend.GpuCompute;

            if (!isSelected)
            {
                if (!VividParticleSystemEditorUtility.TryReadShapeSceneData(system.shape, out VividParticleShapeSceneData nonSelectedData)
                    || !nonSelectedData.Enabled)
                {
                    return;
                }

                Color wireColor = !isActive
                    ? s_DisabledColor
                    : (isGpu ? s_GpuUnselectedColor : s_CpuUnselectedColor);

                CompareFunction previousZTest = Handles.zTest;
                Color previousColor = Handles.color;
                using (new Handles.DrawingScope(wireColor, system.transform.localToWorldMatrix))
                {
                    Handles.zTest = CompareFunction.LessEqual;
                    DrawShapeWire(nonSelectedData, detailed: false);
                }

                if (nonSelectedData.ShapeType == VividParticleShapeType.Mesh && nonSelectedData.Mesh != null)
                    DrawMeshShapeWire(system.transform, nonSelectedData.Mesh, wireColor * 0.65f);

                Handles.color = previousColor;
                Handles.zTest = previousZTest;
                return;
            }

            Color frontColor = !isActive
                ? s_DisabledColor
                : (isGpu ? s_GpuSelectedColor : s_CpuSelectedColor);
            Color behindColor = !isActive
                ? s_DisabledColor * 0.4f
                : (isGpu ? s_GpuSelectedBehindColor : s_CpuSelectedBehindColor);

            if (VividParticleSystemEditorUtility.TryReadShapeSceneData(system.shape, out VividParticleShapeSceneData data)
                && data.Enabled)
            {
                DrawShapeWireDualPass(system.transform, data, frontColor, behindColor);
            }
            else
            {
                DrawOriginCrosshairDualPass(system.transform, frontColor, behindColor);
            }

            DrawCollisionPlanes(system);
            DrawForceOverLifetimeVector(system);
        }

        [DrawGizmo(GizmoType.Selected | GizmoType.NonSelected | GizmoType.Pickable)]
        private static void DrawForceFieldGizmo(VividParticleForceField field, GizmoType gizmoType)
        {
            if (field == null)
                return;

            Gizmos.DrawIcon(field.transform.position, ForceFieldIconName, allowScaling: true);

            if ((gizmoType & (GizmoType.Selected | GizmoType.Active)) != 0)
                return;

            float range = Mathf.Max(0.01f, field.endRange);
            Color wireColor = field.enabled && field.gameObject.activeInHierarchy
                ? s_ForceFieldUnselectedColor
                : s_DisabledColor;

            CompareFunction previousZTest = Handles.zTest;
            Color previousColor = Handles.color;
            using (new Handles.DrawingScope(wireColor, field.transform.localToWorldMatrix))
            {
                Handles.zTest = CompareFunction.LessEqual;
                switch (field.shape)
                {
                    case VividParticleForceFieldShape.Box:
                        Handles.DrawWireCube(Vector3.zero, Vector3.one * (range * 2.0f));
                        break;
                    case VividParticleForceFieldShape.Cylinder:
                    {
                        float halfLength = Mathf.Max(0.01f, field.length) * 0.5f;
                        Handles.DrawWireDisc(Vector3.up * halfLength, Vector3.up, range);
                        Handles.DrawWireDisc(Vector3.down * halfLength, Vector3.up, range);
                        Handles.DrawLine(new Vector3(range, -halfLength, 0.0f), new Vector3(range, halfLength, 0.0f));
                        Handles.DrawLine(new Vector3(-range, -halfLength, 0.0f), new Vector3(-range, halfLength, 0.0f));
                        break;
                    }
                    case VividParticleForceFieldShape.Hemisphere:
                        Handles.DrawWireDisc(Vector3.zero, Vector3.up, range);
                        Handles.DrawWireArc(Vector3.zero, Vector3.forward, Vector3.right, 180.0f, range);
                        Handles.DrawWireArc(Vector3.zero, Vector3.right, Vector3.back, 180.0f, range);
                        break;
                    default:
                        Handles.DrawWireDisc(Vector3.zero, Vector3.up, range);
                        Handles.DrawWireDisc(Vector3.zero, Vector3.right, range);
                        Handles.DrawWireDisc(Vector3.zero, Vector3.forward, range);
                        break;
                }
            }

            Handles.color = previousColor;
            Handles.zTest = previousZTest;
        }

        internal static void DrawShapeWireDualPass(
            Transform ownerTransform,
            in VividParticleShapeSceneData data,
            Color frontColor,
            Color behindColor)
        {
            Matrix4x4 matrix = ownerTransform != null
                ? ownerTransform.localToWorldMatrix
                : Matrix4x4.identity;

            CompareFunction previousZTest = Handles.zTest;
            Color previousColor = Handles.color;
            using (new Handles.DrawingScope(frontColor, matrix))
            {
                Handles.zTest = CompareFunction.Greater;
                Handles.color = behindColor;
                DrawShapeWire(data, detailed: false);

                Handles.zTest = CompareFunction.LessEqual;
                Handles.color = frontColor;
                DrawShapeWire(data, detailed: true);
            }

            if (data.ShapeType == VividParticleShapeType.Mesh && data.Mesh != null)
                DrawMeshShapeWire(ownerTransform, data.Mesh, s_MeshWireColor);

            Handles.color = previousColor;
            Handles.zTest = previousZTest;
        }

        internal static void DrawShapeWire(in VividParticleShapeSceneData data, bool detailed)
        {
            switch (data.ShapeType)
            {
                case VividParticleShapeType.Point:
                    DrawPointWire(detailed);
                    break;
                case VividParticleShapeType.Sphere:
                    DrawSphereWire(data.Radius, data.RadiusThickness, detailed);
                    break;
                case VividParticleShapeType.Box:
                    DrawBoxWire(data.BoxSize, detailed);
                    break;
                case VividParticleShapeType.Cone:
                    DrawConeWire(data.Radius, data.Angle, data.RadiusThickness, detailed);
                    break;
                case VividParticleShapeType.Hemisphere:
                    DrawHemisphereWire(data.Radius, data.RadiusThickness, detailed);
                    break;
                case VividParticleShapeType.Circle:
                    DrawCircleWire(data.Radius, data.Arc, data.RadiusThickness, detailed);
                    break;
                case VividParticleShapeType.Edge:
                    DrawEdgeWire(data.Radius, detailed);
                    break;
                case VividParticleShapeType.Donut:
                    DrawDonutWire(data.Radius, data.DonutRadius, data.Arc, detailed);
                    break;
                case VividParticleShapeType.Mesh:
                    if (data.Mesh == null)
                        DrawPointWire(detailed);
                    break;
            }
        }

        private static void DrawOriginCrosshairDualPass(Transform ownerTransform, Color frontColor, Color behindColor)
        {
            Matrix4x4 matrix = ownerTransform != null
                ? ownerTransform.localToWorldMatrix
                : Matrix4x4.identity;

            CompareFunction previousZTest = Handles.zTest;
            Color previousColor = Handles.color;
            using (new Handles.DrawingScope(frontColor, matrix))
            {
                Handles.zTest = CompareFunction.Greater;
                Handles.color = behindColor;
                DrawPointWire(detailed: false);

                Handles.zTest = CompareFunction.LessEqual;
                Handles.color = frontColor;
                DrawPointWire(detailed: true);
            }

            Handles.color = previousColor;
            Handles.zTest = previousZTest;
        }

        private static void DrawPointWire(bool detailed)
        {
            const float axisHalf = 0.14f;
            Handles.DrawLine(new Vector3(-axisHalf, 0.0f, 0.0f), new Vector3(axisHalf, 0.0f, 0.0f));
            Handles.DrawLine(new Vector3(0.0f, -axisHalf, 0.0f), new Vector3(0.0f, axisHalf, 0.0f));
            Handles.DrawLine(new Vector3(0.0f, 0.0f, -axisHalf), new Vector3(0.0f, 0.0f, axisHalf));
            if (detailed)
                DrawArrow(Vector3.zero, Vector3.forward, 0.36f, 0.08f);
        }

        private static void DrawSphereWire(float radius, float radiusThickness, bool detailed)
        {
            Handles.DrawWireDisc(Vector3.zero, Vector3.right, radius);
            Handles.DrawWireDisc(Vector3.zero, Vector3.up, radius);
            Handles.DrawWireDisc(Vector3.zero, Vector3.forward, radius);

            if (detailed && radiusThickness > 0.01f && radiusThickness < 0.99f)
            {
                float innerRadius = radius * (1.0f - radiusThickness);
                if (innerRadius > 0.005f)
                {
                    Color prev = Handles.color;
                    Handles.color = prev * s_InnerThicknessColor;
                    Handles.DrawWireDisc(Vector3.zero, Vector3.right, innerRadius);
                    Handles.DrawWireDisc(Vector3.zero, Vector3.up, innerRadius);
                    Handles.DrawWireDisc(Vector3.zero, Vector3.forward, innerRadius);
                    Handles.color = prev;
                }
            }
        }

        private static void DrawBoxWire(Vector3 boxSize, bool detailed)
        {
            Handles.DrawWireCube(Vector3.zero, boxSize);
            if (detailed)
            {
                float arrowLength = Mathf.Clamp(Mathf.Max(boxSize.x, Mathf.Max(boxSize.y, boxSize.z)) * 0.45f, 0.25f, 1.0f);
                DrawArrow(Vector3.forward * (boxSize.z * 0.5f), Vector3.forward, arrowLength, arrowLength * 0.24f);
            }
        }

        private static void DrawConeWire(float radius, float angle, float radiusThickness, bool detailed)
        {
            radius = VividParticleSystemEditorUtility.ClampShapeRadius(radius);
            float clampedAngle = VividParticleSystemEditorUtility.ClampShapeAngle(angle);
            float length = VividParticleSystemEditorUtility.GetConePreviewLength(radius, clampedAngle);
            float endRadius = radius + Mathf.Tan(Mathf.Deg2Rad * clampedAngle) * length;

            Handles.DrawWireDisc(Vector3.zero, Vector3.forward, radius);
            Handles.DrawWireDisc(Vector3.forward * length, Vector3.forward, endRadius);

            for (int i = 0; i < s_CardinalXY.Length; i++)
            {
                Vector3 dir = s_CardinalXY[i];
                Handles.DrawLine(dir * radius, Vector3.forward * length + dir * endRadius);
            }

            if (detailed)
            {
                if (radiusThickness > 0.01f && radiusThickness < 0.99f)
                {
                    float innerRadius = radius * (1.0f - radiusThickness);
                    if (innerRadius > 0.005f)
                    {
                        Color prev = Handles.color;
                        Handles.color = prev * s_InnerThicknessColor;
                        Handles.DrawWireDisc(Vector3.zero, Vector3.forward, innerRadius);
                        Handles.color = prev;
                    }
                }

                DrawArrow(Vector3.zero, Vector3.forward, Mathf.Min(length * 0.55f, 0.5f), 0.08f);
            }
        }

        private static void DrawHemisphereWire(float radius, float radiusThickness, bool detailed)
        {
            Handles.DrawWireDisc(Vector3.zero, Vector3.forward, radius);
            Handles.DrawWireArc(Vector3.zero, Vector3.up, Vector3.right, -180.0f, radius);
            Handles.DrawWireArc(Vector3.zero, Vector3.right, Vector3.up, 180.0f, radius);

            if (detailed)
            {
                if (radiusThickness > 0.01f && radiusThickness < 0.99f)
                {
                    float innerRadius = radius * (1.0f - radiusThickness);
                    if (innerRadius > 0.005f)
                    {
                        Color prev = Handles.color;
                        Handles.color = prev * s_InnerThicknessColor;
                        Handles.DrawWireDisc(Vector3.zero, Vector3.forward, innerRadius);
                        Handles.color = prev;
                    }
                }

                DrawArrow(Vector3.zero, Vector3.forward, Mathf.Clamp(radius * 0.65f, 0.2f, 0.6f), 0.08f);
            }
        }

        private static void DrawCircleWire(float radius, float arc, float radiusThickness, bool detailed)
        {
            float clampedArc = Mathf.Clamp(arc, 0.01f, 360.0f);
            Handles.DrawWireArc(Vector3.zero, Vector3.forward, Vector3.right, clampedArc, radius);

            float innerRadius = (radiusThickness > 0.01f && radiusThickness < 0.99f)
                ? radius * (1.0f - radiusThickness)
                : 0.0f;

            if (detailed && innerRadius > 0.005f)
            {
                Color prev = Handles.color;
                Handles.color = prev * s_InnerThicknessColor;
                Handles.DrawWireArc(Vector3.zero, Vector3.forward, Vector3.right, clampedArc, innerRadius);
                Handles.color = prev;
            }

            if (clampedArc < 359.5f)
            {
                float rad = clampedArc * Mathf.Deg2Rad;
                Vector3 endDir = new(Mathf.Cos(rad), Mathf.Sin(rad), 0.0f);
                Handles.DrawLine(Vector3.right * innerRadius, Vector3.right * radius);
                Handles.DrawLine(endDir * innerRadius, endDir * radius);
            }

            if (detailed)
            {
                int tickCount = Mathf.Clamp(Mathf.RoundToInt(clampedArc / 90.0f), 1, 4);
                float tickLen = Mathf.Clamp(radius * 0.28f, 0.08f, 0.24f);
                for (int i = 0; i < tickCount; i++)
                {
                    float deg = tickCount == 1 ? clampedArc * 0.5f : (clampedArc * i) / tickCount;
                    float rad = deg * Mathf.Deg2Rad;
                    Vector3 dir = new(Mathf.Cos(rad), Mathf.Sin(rad), 0.0f);
                    DrawArrow(dir * radius, dir, tickLen, tickLen * 0.35f);
                }
            }
        }

        private static void DrawEdgeWire(float radius, bool detailed)
        {
            Vector3 left = new(-radius, 0.0f, 0.0f);
            Vector3 right = new(radius, 0.0f, 0.0f);
            Handles.DrawLine(left, right);

            if (detailed)
            {
                float arrowLen = Mathf.Clamp(radius * 0.55f, 0.20f, 0.55f);
                float headLen = arrowLen * 0.28f;
                DrawArrow(left, Vector3.up, arrowLen, headLen);
                DrawArrow(Vector3.zero, Vector3.up, arrowLen, headLen);
                DrawArrow(right, Vector3.up, arrowLen, headLen);
            }
        }

        private static void DrawDonutWire(float radius, float donutRadius, float arc, bool detailed)
        {
            float clampedArc = Mathf.Clamp(arc, 0.01f, 360.0f);
            float tube = Mathf.Max(0.005f, donutRadius);

            // Center spine + outer/inner equator + top/bottom crown arcs
            Handles.DrawWireArc(Vector3.zero, Vector3.forward, Vector3.right, clampedArc, radius);
            Handles.DrawWireArc(Vector3.zero, Vector3.forward, Vector3.right, clampedArc, radius + tube);
            if (radius > tube + 0.005f)
                Handles.DrawWireArc(Vector3.zero, Vector3.forward, Vector3.right, clampedArc, radius - tube);

            if (!detailed)
                return;

            Handles.DrawWireArc(Vector3.forward * tube, Vector3.forward, Vector3.right, clampedArc, radius);
            Handles.DrawWireArc(Vector3.back * tube, Vector3.forward, Vector3.right, clampedArc, radius);

            int ringCount = Mathf.Clamp(Mathf.RoundToInt(clampedArc / 45.0f), 2, 8);
            bool fullCircle = clampedArc >= 359.5f;
            int loopCount = fullCircle ? ringCount : ringCount + 1;
            for (int i = 0; i < loopCount; i++)
            {
                float deg = fullCircle
                    ? (360.0f * i) / ringCount
                    : (clampedArc * i) / ringCount;
                float rad = deg * Mathf.Deg2Rad;
                Vector3 radial = new(Mathf.Cos(rad), Mathf.Sin(rad), 0.0f);
                Vector3 tangent = new(-radial.y, radial.x, 0.0f);
                Handles.DrawWireDisc(radial * radius, tangent, tube);
            }
        }

        private static void DrawMeshShapeWire(Transform ownerTransform, Mesh mesh, Color color)
        {
            if (mesh == null)
                return;

            Color prevColor = Gizmos.color;
            Matrix4x4 prevMatrix = Gizmos.matrix;
            Gizmos.color = color;
            Gizmos.matrix = ownerTransform != null ? ownerTransform.localToWorldMatrix : Matrix4x4.identity;
            Gizmos.DrawWireMesh(mesh);
            Gizmos.matrix = prevMatrix;
            Gizmos.color = prevColor;
        }

        private static void DrawCollisionPlanes(VividParticleSystem system)
        {
            VividParticleCollisionModule collision = system.collision;
            if (collision == null
                || !collision.enabled
                || collision.type != VividParticleCollisionType.Planes
                || collision.planeCount <= 0)
            {
                return;
            }

            CompareFunction previousZTest = Handles.zTest;
            Color previousColor = Handles.color;

            for (int i = 0; i < collision.planeCount; i++)
            {
                Transform plane = collision.GetPlane(i);
                if (plane == null)
                    continue;

                Vector3 pos = plane.position;
                Vector3 normal = plane.up.sqrMagnitude > 1e-6f ? plane.up.normalized : Vector3.up;
                Vector3 right = plane.right.sqrMagnitude > 1e-6f ? plane.right.normalized : Vector3.right;
                Vector3 forward = Vector3.Cross(right, normal).normalized;
                if (forward.sqrMagnitude <= 1e-6f)
                    forward = Vector3.forward;

                const float halfExtent = 0.45f;
                s_CollisionPlaneQuadBuffer[0] = pos - right * halfExtent - forward * halfExtent;
                s_CollisionPlaneQuadBuffer[1] = pos + right * halfExtent - forward * halfExtent;
                s_CollisionPlaneQuadBuffer[2] = pos + right * halfExtent + forward * halfExtent;
                s_CollisionPlaneQuadBuffer[3] = pos - right * halfExtent + forward * halfExtent;

                Handles.zTest = CompareFunction.LessEqual;
                Handles.DrawSolidRectangleWithOutline(
                    s_CollisionPlaneQuadBuffer,
                    s_CollisionPlaneFillColor,
                    s_CollisionPlaneWireColor);

                Handles.zTest = CompareFunction.Greater;
                Handles.color = s_CollisionPlaneBehindColor;
                Handles.DrawLine(pos - right * halfExtent, pos + right * halfExtent);
                Handles.DrawLine(pos - forward * halfExtent, pos + forward * halfExtent);

                Handles.zTest = CompareFunction.LessEqual;
                Handles.color = s_CollisionPlaneWireColor;
                Handles.DrawLine(pos - right * halfExtent, pos + right * halfExtent);
                Handles.DrawLine(pos - forward * halfExtent, pos + forward * halfExtent);
                DrawArrow(pos, normal, 0.42f, 0.10f);
            }

            Handles.color = previousColor;
            Handles.zTest = previousZTest;
        }

        private static void DrawForceOverLifetimeVector(VividParticleSystem system)
        {
            VividParticleForceOverLifetimeModule forceModule = system.forceOverLifetime;
            if (forceModule == null || !forceModule.enabled)
                return;

            Vector3 force = forceModule.force;
            float magnitude = force.magnitude;
            if (magnitude <= 1e-4f)
                return;

            Vector3 worldDir = forceModule.space == VividParticleForceSpace.Local
                ? system.transform.TransformDirection(force).normalized
                : (force / magnitude);
            if (worldDir.sqrMagnitude <= 1e-6f)
                return;

            float arrowLength = Mathf.Clamp(0.28f + magnitude * 0.16f, 0.30f, 1.15f);
            CompareFunction previousZTest = Handles.zTest;
            Color previousColor = Handles.color;
            Handles.zTest = CompareFunction.LessEqual;
            Handles.color = s_ForceVectorColor;
            DrawArrow(system.transform.position, worldDir, arrowLength, arrowLength * 0.24f);
            Handles.color = previousColor;
            Handles.zTest = previousZTest;
        }

        private static void DrawArrow(Vector3 origin, Vector3 direction, float length, float headSize)
        {
            if (length <= 1e-4f || direction.sqrMagnitude <= 1e-6f)
                return;

            Vector3 dir = direction.normalized;
            Vector3 tip = origin + dir * length;
            Handles.DrawLine(origin, tip);

            Vector3 side = Vector3.Cross(dir, Vector3.up);
            if (side.sqrMagnitude <= 1e-4f)
                side = Vector3.Cross(dir, Vector3.right);
            side.Normalize();
            Vector3 ortho = Vector3.Cross(dir, side).normalized;

            Vector3 headBase = tip - dir * headSize;
            float halfWidth = headSize * 0.48f;
            Handles.DrawLine(tip, headBase + side * halfWidth);
            Handles.DrawLine(tip, headBase - side * halfWidth);
            Handles.DrawLine(tip, headBase + ortho * halfWidth);
            Handles.DrawLine(tip, headBase - ortho * halfWidth);
        }
    }
}
