using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using VividRP.Editor.Toon;
using Axis = VividRP.Editor.Toon.ToonSurfaceInkBaker.Axis;
using Stroke = VividRP.Editor.Toon.ToonSurfaceInkBaker.Stroke;

namespace VividRP.Samples.ToonLookDev.Editor
{
    /// <summary>Optional fixture for the host project's rigid Kuro asset. No edits to its prefab or materials.</summary>
    public static class KuroInkLookDevBuilder
    {
        private const string MenuPath = "VividRP/Toon/Build Kuro Ink Comparison";
        private const string RefineMenu = "VividRP/Toon/Build Kuro Ink Refinement";
        private const string BalanceMenu = "VividRP/Toon/Build Kuro Ink Balance";
        private const string WidthMenu = "VividRP/Toon/Build Kuro Vertex Width";
        private const string SourceScene = "Assets/lookdev/KuroLookDev/KuroLookDev.unity";

        [MenuItem(MenuPath, true)]
        private static bool CanBuild() => !EditorApplication.isPlayingOrWillChangePlaymode
            && SceneManager.sceneCount == 1 && SceneManager.GetActiveScene().path == SourceScene
            && !SceneManager.GetActiveScene().isDirty;

        [MenuItem(MenuPath)]
        private static void BuildFromMenu() => Build();

        private static bool CanDeriveFrom(string suffix) => !EditorApplication.isPlayingOrWillChangePlaymode
            && SceneManager.sceneCount == 1 && !SceneManager.GetActiveScene().isDirty
            && SceneManager.GetActiveScene().path.EndsWith(suffix, StringComparison.Ordinal);

        [MenuItem(RefineMenu, true)]
        private static bool CanRefine() => CanDeriveFrom("/C_GPUJaw.unity");

        [MenuItem(RefineMenu)]
        private static void RefineFromMenu() => BuildRefined();

        public static string BuildRefined()
        {
            if (!CanRefine())
                throw new InvalidOperationException("Open the clean C_GPUJaw comparison scene alone first.");
            string path = SceneManager.GetActiveScene().path;
            string src = path.Substring(0, path.LastIndexOf('/'));
            var original = AssetDatabase.LoadAssetAtPath<ToonSurfaceInkBaker>(src + "/Kuro_HairBangs_Recipe.asset");
            RequireMesh("HairBangs", 3763);
            RequireMesh("Cloth", 5272);
            var sourceJaw = GameObject.Find("Kuro_Jaw_GPU");
            if (!original || !sourceJaw || !sourceJaw.TryGetComponent<ToonJawContourProbe>(out _))
                throw new InvalidOperationException("Missing original Kuro recipe or jaw probe.");
            var recipe = UnityEngine.Object.Instantiate(original);
            recipe.fitCurves = true;
            recipe.smoothingRadius = .07f;
            recipe.tipInset = .025f;
            var mesh = recipe.BakeMesh();

            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets/lookdev", "KuroInkRefined"));
            if (string.IsNullOrEmpty(folder))
                throw new InvalidOperationException("Could not create a new Kuro refinement folder.");
            AssetDatabase.CreateAsset(recipe, folder + "/Kuro_HairBangs_Recipe.asset");
            AssetDatabase.CreateAsset(mesh, folder + "/Kuro_HairBangs_Curves.asset");
            OpenCopy(folder + "/Kuro_Refined.unity");

            var hair = RequireMesh("HairBangs", 3763);
            hair.sharedMesh = mesh;
            PrefabUtility.RecordPrefabInstancePropertyModifications(hair);
            var jaw = GameObject.Find("Kuro_Jaw_GPU");
            CopyInk(hair.gameObject, .8f);
            CopyInk(RequireMesh("Cloth", 5272).gameObject, .58f);
            CopyInk(jaw, .64f);
            jaw.GetComponent<ToonJawContourProbe>().Stability = .95f;
            SaveActive();
            return folder;

            void CopyInk(GameObject owner, float falloff)
            {
                var renderer = owner.GetComponent<MeshRenderer>();
                var ink = new Material(renderer.sharedMaterial);
                ink.SetFloat("_InkDistanceFalloff", falloff);
                if (owner == hair.gameObject)
                    ink.SetFloat("_InkCurveFit", 1);
                if (owner == jaw)
                {
                    ink.SetFloat("_InkOutward", 1);
                    ink.SetFloat("_InkWidth", 2.3f);
                }
                AssetDatabase.CreateAsset(ink, folder + "/" + owner.name + "_Ink.mat");
                renderer.sharedMaterial = ink;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
        }

        [MenuItem(BalanceMenu, true)]
        private static bool CanBalance() => CanDeriveFrom("/Kuro_Refined.unity");

        [MenuItem(BalanceMenu)]
        private static void BalanceFromMenu() => BuildBalanced();

        public static string BuildBalanced()
        {
            if (!CanBalance())
                throw new InvalidOperationException("Open the clean Kuro_Refined comparison scene alone first.");

            var hair = RequireMesh("HairBangs", 3763).GetComponent<MeshRenderer>();
            var jaw = GameObject.Find("Kuro_Jaw_GPU");
            if (!hair || !hair.sharedMaterial || !hair.sharedMaterial.IsKeywordEnabled("_TOON_SURFACE_INK")
                || !hair.sharedMaterial.HasProperty("_InkMotionStability")
                || !jaw || !jaw.TryGetComponent<ToonJawContourProbe>(out _)
                || !jaw.TryGetComponent<MeshRenderer>(out var ribbon) || !ribbon.sharedMaterial
                || !ribbon.sharedMaterial.HasProperty("_InkFrontRelief"))
                throw new InvalidOperationException("Missing refined Kuro bangs or GPU jaw material.");

            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets/lookdev", "KuroInkBalanced"));
            if (string.IsNullOrEmpty(folder))
                throw new InvalidOperationException("Could not create a new Kuro comparison folder.");
            OpenCopy(folder + "/Kuro_Balanced.unity");
            CopyMaterial("Kuro_HairBangs", "_InkMotionStability", 1f);
            CopyMaterial("Kuro_Jaw_GPU", "_InkFrontRelief", .18f);
            SaveActive();
            return folder;

            void CopyMaterial(string owner, string property, float value)
            {
                var renderer = GameObject.Find(owner).GetComponent<MeshRenderer>();
                var material = new Material(renderer.sharedMaterial);
                material.SetFloat(property, value);
                AssetDatabase.CreateAsset(material, folder + "/" + owner + "_Ink.mat");
                renderer.sharedMaterial = material;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
        }

        [MenuItem(WidthMenu, true)]
        private static bool CanBuildWidths() => CanDeriveFrom("/Kuro_Balanced.unity");

        [MenuItem(WidthMenu)]
        private static void WidthFromMenu() => BuildVertexWidth();

        public static string BuildVertexWidth()
        {
            if (!CanBuildWidths())
                throw new InvalidOperationException("Open the clean Kuro_Balanced comparison scene alone first.");
            RequireMesh("HairBangs", 3763);
            RequireMesh("Cloth", 5272);
            RequireMesh("Face", 1511);
            var jaw = GameObject.Find("Kuro_Jaw_GPU");
            if (!jaw || !jaw.TryGetComponent<ToonJawContourProbe>(out _))
                throw new InvalidOperationException("Missing Kuro jaw probe.");

            string folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets/lookdev", "KuroVertexWidth"));
            if (string.IsNullOrEmpty(folder))
                throw new InvalidOperationException("Could not create a Kuro vertex width folder.");

            // In Kuro's front view mesh +X points to screen left. Both versions share the
            // same materials and geometry. Only COLOR.r and its derived jaw endpoints differ.
            OpenCopy(folder + "/Kuro_Left.unity");
            SetPeaks("HairBangs", 1.1f, 3.55f);
            SetPeaks("Cloth", 1.35f, 3.65f);
            SetPeaks("Jaw_GPU", 0f, 3.5f);
            BakeSide("Left", true);
            OpenCopy(folder + "/Kuro_Right.unity");
            BakeSide("Right", false);
            return folder;

            void SetPeaks(string part, float hull, float ink)
            {
                var renderer = GameObject.Find("Kuro_" + part).GetComponent<MeshRenderer>();
                if (!renderer.sharedMaterial.HasProperty("_InkVertexWidth"))
                    throw new InvalidOperationException($"Missing vertex width support on {part}.");
                var material = new Material(renderer.sharedMaterial);
                material.SetFloat("_InkVertexWidth", 1f);
                material.SetFloat("_InkWidth", ink);
                if (hull > 0f)
                    material.SetFloat("_OutlineWidth", hull);
                AssetDatabase.CreateAsset(material, folder + "/" + renderer.name + ".mat");
                renderer.sharedMaterial = material;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }

            void BakeSide(string side, bool create)
            {
                Assign("HairBangs", 3763, .35f, 1.4f, .68f);
                Assign("Cloth", 5272, .30f, 1f, .23f);
                Assign("Face", 1511, .46f, 1.5f, .85f);
                RefreshJaw(GameObject.Find("Kuro_Jaw_GPU").GetComponent<ToonJawContourProbe>());
                SaveActive();

                void Assign(string part, int count, float low, float high, float transition)
                {
                    var filter = RequireMesh(part, count);
                    string stem = folder + "/" + filter.name + "_";
                    if (create)
                    {
                        var mesh = filter.sharedMesh;
                        AssetDatabase.CreateAsset(ToonOutlineWidthBaker.BakeMesh(mesh, Vector3.right, low, high, true, transition), stem + "Left.asset");
                        AssetDatabase.CreateAsset(ToonOutlineWidthBaker.BakeMesh(mesh, Vector3.left, low, high, true, transition), stem + "Right.asset");
                    }
                    filter.sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(stem + side + ".asset");
                    PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                }
            }
        }

        [MenuItem("CONTEXT/ToonJawContourProbe/Refresh Kuro Face Widths")]
        private static void RefreshWidths(MenuCommand command)
        {
            var probe = (ToonJawContourProbe)command.context;
            Undo.RegisterCompleteObjectUndo(probe, "Refresh Kuro Face Widths");
            RefreshJaw(probe);
        }

        private static void RefreshJaw(ToonJawContourProbe probe)
        {
            var parent = probe.transform.parent;
            if (!parent || parent.name != "Kuro_Face" || !parent.TryGetComponent<MeshFilter>(out var face) ||
                !face.sharedMesh || !face.sharedMesh.isReadable || face.sharedMesh.vertexCount != 1511)
                throw new InvalidOperationException("Expected the rigid Kuro face as the jaw parent.");
            probe.RefreshVertexWidths(BuildEdgePairs(face.sharedMesh));
            PrefabUtility.RecordPrefabInstancePropertyModifications(probe);
        }

        public static string Build()
        {
            if (!CanBuild())
                throw new InvalidOperationException($"Open the clean {SourceScene} alone before building a comparison.");

            RequireMesh("HairBangs", 3763);
            RequireMesh("Cloth", 5272);
            RequireMesh("Face", 1511);
            string guid = AssetDatabase.CreateFolder("Assets/lookdev", "KuroInkLookDev");
            string folder = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(folder))
                throw new InvalidOperationException("Could not create a new Kuro comparison folder.");
            OpenCopy(folder + "/A_Hull.unity");
            var camera = Camera.main;
            camera.transform.SetPositionAndRotation(new Vector3(0, 1.503f, -0.738f), Quaternion.identity);
            camera.nearClipPlane = 0.02f;
            camera.fieldOfView = 30;
            PrefabUtility.RecordPrefabInstancePropertyModifications(camera.transform);
            PrefabUtility.RecordPrefabInstancePropertyModifications(camera);
            SaveActive();

            OpenCopy(folder + "/B_SurfaceInk.unity");
            AddSurfaceInk(folder, "HairBangs", true, new[]
            {
                // Side locks, individual fringe strips, and the accent beside the red streak.
                Line(806, Axis.V, .88f, .96f, 3390,9020, 3348,8370, 3340,7800, 3370,7280, 3416,6860),
                Line(107, Axis.V, .76f, .90f, 5040,2510, 5060,2270, 5066,1930, 5064,1730),
                Line(2113, Axis.V, .74f, .83f, 704,8580, 620,8170, 573,7730),
                Line(1916, Axis.V, .93f, 1, 4679,9040, 4708,8620, 4703,8000, 4711,7330),
                Line(1980, Axis.V, 1, 1, 6421,1860, 6395,1400, 6391,830, 6401,200),
                Line(2103, Axis.V, 1, .95f, 1680,9190, 1623,8820, 1582,8410, 1571,8050, 1578,7640),
                Line(2038, Axis.V, .86f, 1, 9900,1580, 9936,1160, 9940,740, 9914,126),
                Line(2095, Axis.V, .99f, 1, 2395,9220, 2393,8880, 2444,8490, 2545,8090, 2645,7680),
                Line(239, Axis.V, .91f, .98f, 4267,9410, 4215,8950, 4237,8420, 4267,7770, 4255,7130),
                Line(1821, Axis.V, .82f, .96f, 1517,878, 1538,737, 1550,550, 1537,464)
            });
            AddSurfaceInk(folder, "Cloth", false, new[]
            {
                // Collar band, upper piping, diagonal seam and shoulder hem.
                Line(57, Axis.V, .87f, 1, 5175,1340, 5172,950, 5178,693, 5172,448, 5177,234),
                Line(61, Axis.V, .70f, .91f, 5494,1260, 5492,750, 5497,246),
                Line(1435, Axis.U, 1, 1, 6795,6114, 6690,5996, 6473,5870, 6238,5750, 5966,5658, 5690,5586, 5430,5515),
                Line(24, Axis.V, .78f, .90f, 926,7140, 837,7212, 730,7380, 641,7570, 580,7880)
            });
            SaveActive();

            OpenCopy(folder + "/C_GPUJaw.unity");
            AddJaw(folder, RequireMesh("Face", 1511));
            SaveActive();
            return folder;
        }

        private static MeshFilter RequireMesh(string part, int count)
        {
            var go = GameObject.Find("Kuro_" + part);
            if (!go || !go.TryGetComponent<MeshFilter>(out var filter) || !filter.sharedMesh
                || filter.sharedMesh.vertexCount != count || !filter.sharedMesh.isReadable)
                throw new InvalidOperationException($"Unexpected Kuro {part} topology. Recheck ink anchors.");
            return filter;
        }

        private static void OpenCopy(string path)
        {
            if (!EditorSceneManager.SaveScene(SceneManager.GetActiveScene(), path, true))
                throw new InvalidOperationException($"Could not create {path}.");
            EditorSceneManager.OpenScene(path);
        }

        private static void SaveActive()
        {
            var scene = SceneManager.GetActiveScene();
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene))
                throw new InvalidOperationException($"Could not save {scene.path}.");
        }

        // UV0 coordinates are expressed in 1/10000 of a tile, independent of camera or output size.
        private static Stroke Line(int seed, Axis axis, float width, float flow, params int[] coords)
        {
            var path = new Vector2[coords.Length / 2];
            for (int i = 0; i < path.Length; ++i)
                path[i] = new Vector2(coords[i * 2], coords[i * 2 + 1]) * .0001f;
            return new Stroke { seedVertex = seed, along = axis, width = width, flow = flow, path = path };
        }

        private static void AddSurfaceInk(string folder, string part, bool hair, Stroke[] lines)
        {
            var filter = RequireMesh(part, hair ? 3763 : 5272);
            var renderer = filter.GetComponent<MeshRenderer>();
            var recipe = ScriptableObject.CreateInstance<ToonSurfaceInkBaker>();
            recipe.source = filter.sharedMesh;
            recipe.strokes = lines;
            recipe.pressure = new AnimationCurve(new Keyframe(0, .5f), new Keyframe(.28f, .73f),
                new Keyframe(.48f, .61f), new Keyframe(.76f, 1), new Keyframe(1, .54f));
            recipe.flow = new AnimationCurve(new Keyframe(0, .54f), new Keyframe(.3f, .92f),
                new Keyframe(.58f, .89f), new Keyframe(.78f, 1), new Keyframe(1, .75f));
            recipe.dryMask = new AnimationCurve(new Keyframe(0, 1), new Keyframe(.33f, 1),
                new Keyframe(.39f, .02f), new Keyframe(.44f, 1), new Keyframe(.53f, 1),
                new Keyframe(.55f, .59f), new Keyframe(.6f, 1), new Keyframe(1, 1));

            var mesh = recipe.BakeMesh();
            string stem = folder + "/Kuro_" + part;
            AssetDatabase.CreateAsset(recipe, stem + "_Recipe.asset");
            var profile = recipe.BakeProfile();
            AssetDatabase.CreateAsset(profile, stem + "_Profile.asset");
            AssetDatabase.CreateAsset(mesh, stem + "_UV5.asset");
            var material = new Material(renderer.sharedMaterial);
            material.SetFloat("_SurfaceInk", 1);
            material.SetColor("_InkColor", hair ? new Color(.13f, .083f, .189f, .94f) : new Color(.089f, .038f, .092f, .99f));
            material.SetFloat("_InkWidth", hair ? 2.25f : 2.45f);
            material.SetFloat("_InkTaperStart", hair ? .24f : .14f);
            material.SetFloat("_InkTaperEnd", hair ? .31f : .21f);
            material.SetFloat("_InkDryness", hair ? .85f : .43f);
            material.SetTexture("_InkProfile", profile);
            material.EnableKeyword("_TOON_SURFACE_INK");
            AssetDatabase.CreateAsset(material, stem + "_Ink.mat");
            filter.sharedMesh = mesh;
            renderer.sharedMaterial = material;
            PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
            PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
        }

        private static void AddJaw(string folder, MeshFilter face)
        {
            const string path = ToonLookDevSceneBuilder.PackageRoot + "/ToonJawContour";
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path + ".shader");
            var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(path + ".compute");
            if (!shader || !compute)
                throw new InvalidOperationException("Missing jaw contour shaders.");
            var brush = ScriptableObject.CreateInstance<ToonSurfaceInkBaker>();
            brush.pressure = new AnimationCurve(new Keyframe(0, 0), new Keyframe(.135f, .83f),
                new Keyframe(.34f, .49f), new Keyframe(.49f, .94f), new Keyframe(.59f, .75f),
                new Keyframe(.726f, .17f), new Keyframe(.85f, .60f), new Keyframe(1, 0));
            brush.flow = new AnimationCurve(new Keyframe(0, 0), new Keyframe(.1f, 1), new Keyframe(.59f, .98f),
                new Keyframe(.722f, .09f), new Keyframe(.85f, .96f), new Keyframe(1, 0));
            var profile = brush.BakeProfile();
            UnityEngine.Object.DestroyImmediate(brush);
            AssetDatabase.CreateAsset(profile, folder + "/Jaw_Profile.asset");
            var material = new Material(shader);
            material.SetTexture("_InkProfile", profile);
            material.SetColor("_InkColor", new Color(.236f, .074f, .158f, .97f));
            material.SetFloat("_InkWidth", 3.1f);
            material.SetFloat("_DepthBias", .0026f);
            AssetDatabase.CreateAsset(material, folder + "/Jaw_Ink.mat");

            var mesh = CreateRibbon(face.sharedMesh.bounds);
            AssetDatabase.CreateAsset(mesh, folder + "/Jaw_Ribbon.asset");
            var jaw = new GameObject("Kuro_Jaw_GPU") { layer = face.gameObject.layer };
            jaw.SetActive(false);
            jaw.transform.SetParent(face.transform, false);
            jaw.AddComponent<MeshFilter>().sharedMesh = mesh;
            var draw = jaw.AddComponent<MeshRenderer>();
            draw.sharedMaterial = material;
            draw.shadowCastingMode = ShadowCastingMode.Off;
            draw.receiveShadows = false;
            draw.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            var probe = jaw.AddComponent<ToonJawContourProbe>();
            probe.Configure(compute, BuildEdgePairs(face.sharedMesh), new Vector3(0, 1.441f, .036f));
            jaw.SetActive(true);
        }

        private static Mesh CreateRibbon(Bounds bounds)
        {
            const int count = ToonJawContourProbe.SampleCount;
            var vertices = new Vector3[count * 2];
            var coords = new Vector2[count * 2];
            var indices = new int[(count - 1) * 6];
            for (int i = 0; i < vertices.Length; ++i)
            {
                coords[i] = new Vector2(i >> 1, i % 2 == 0 ? -1 : 1);
                vertices[i] = new Vector3(coords[i].x, coords[i].y, 0) * .001f + bounds.center;
            }
            for (int i = 0; i < count - 1; ++i)
            {
                int j = i * 6, v = i * 2;
                indices[j] = v; indices[j + 1] = v + 1; indices[j + 2] = v + 2;
                indices[j + 3] = v + 2; indices[j + 4] = v + 1; indices[j + 5] = v + 3;
            }
            return new Mesh { vertices = vertices, uv = coords, triangles = indices, bounds = bounds };
        }

        private static Vector4[] BuildEdgePairs(Mesh source)
        {
            // Only this known rigid face permits exact-position pairing across its centre seam.
            Vector3[] p = source.vertices;
            Color[] colors = source.colors;
            Vector4 Endpoint(int index)
            {
                Vector4 v = p[index];
                // Store the difference from white in unused w. Zero keeps legacy bakes neutral.
                v.w = colors.Length == 0 ? 0f : Mathf.Clamp01(colors[index].r) - 1f;
                return v;
            }

            int[] t = source.triangles;
            var welded = new Dictionary<Vector3, int>();
            for (int i = 0; i < t.Length; ++i)
            {
                int index = t[i];
                if (!welded.TryGetValue(p[index], out int id))
                    welded.Add(p[index], id = index);
                t[i] = id;
            }
            var pairs = new Dictionary<(int, int), (int a, int b, int c, int d, int count)>();
            for (int i = 0; i < t.Length; i += 3)
            for (int j = 0; j < 3; ++j)
            {
                int a = t[i + j], b = t[i + (j + 1) % 3], c = t[i + (j + 2) % 3];
                Vector3 mid = (p[a] + p[b]) * .5f;
                float x = Mathf.Abs(mid.x);
                if (mid.y > 1.432f || mid.z <= .008f || mid.y >= 1.397f + x * .74f || x >= .064f
                    || a == b || a == c || c == b)
                    continue;
                var key = a < b ? (a, b) : (b, a);
                if (pairs.TryGetValue(key, out var first))
                    pairs[key] = (first.a, first.b, first.c, first.a == b && first.b == a ? c : -1, first.count + 1);
                else
                    pairs.Add(key, (a, b, c, -1, 1));
            }
            var edges = new List<Vector4>();
            foreach (var e in pairs.Values)
            {
                if (e.count != 2 || e.d < 0)
                    continue;
                edges.Add(Endpoint(e.a)); edges.Add(Endpoint(e.b)); edges.Add(p[e.c]); edges.Add(p[e.d]);
            }
            return edges.ToArray();
        }
    }
}
