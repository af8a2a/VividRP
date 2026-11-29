using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime;
using Object = UnityEngine.Object;

namespace VividRP.Samples.FabricLookDev.Editor
{
    public static partial class StockingLookDevSceneBuilder
    {
        private const string PressureMenu = "VividRP/Fabric/Stocking Pressure Tests/";
        private const string PressurePath = PackageRoot + "/StockingPressureLookDev.unity";
        private const string PressureAssets = PackageRoot + "/StockingPressureAssets";
        private const string PressureRoot = "PressureCases";
        private const float FishnetScale = 60.0f;
        private const float FishnetFar = -3.15f;
        private const float FishnetNear = -0.90f;
        private static readonly Vector3 s_FishnetAim = new(0.0f, 0.73f, 0.0f);
        private static readonly Vector3 s_SkinAim = new(0.0f, 0.49f, 0.0f);
        private static readonly Vector3 s_DensityAim = new(0.0f, 0.66f, 0.0f);
        private static Camera s_SweepCamera;
        private static double s_SweepStart;

        private enum PressureCase { Nude5D, Nude10D, BareSkin, Rest20D, Stretch20D, Density20D, Fishnet }

        [MenuItem(PressureMenu + "Build and Open Scene", false, 0)]
        public static void BuildPressureScene()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            StopFishnetSweep();
            var stockingShader = Shader.Find("VividRP/Material/Fabric/StockingSlab");
            var skinShader = Shader.Find("VividRP/Material/Skin/SkinSlab");
            var leg = AssetDatabase.LoadAssetAtPath<Mesh>(LegFormMeshAssetPath);
            var sphere = AssetDatabase.LoadAssetAtPath<Mesh>(SwatchSphereMeshAssetPath);
            var plinth = AssetDatabase.LoadAssetAtPath<Material>(MaterialsRoot + "/FabricStudio_Plinth.mat");
            if (stockingShader == null || skinShader == null || leg == null || sphere == null || plinth == null)
                throw new InvalidOperationException("The Stocking LookDev shaders or shared studio assets are missing.");

            EnsureFolder(PressureAssets);
            var density = CreatePressureMask("KneeAndCuffDensity", 8, 256, false, (_, v) =>
            {
                float knee = 1.0f - Mathf.SmoothStep(0.0f, 1.0f, Mathf.Abs(v - 0.65f) / 0.18f);
                float cuff = Mathf.SmoothStep(0.0f, 1.0f, (v - 0.84f) / 0.08f);
                return new Color(0.0f, 0.5f - 0.5f * knee + 0.5f * cuff, 0.0f, 1.0f);
            });
            var fishnet = CreatePressureMask("FineDiamondTile", 128, 128, true, (u, v) =>
            {
                float d = 2.0f * Mathf.Min(Mathf.Abs(Mathf.Repeat(u + v, 1.0f) - 0.5f),
                    Mathf.Abs(Mathf.Repeat(u - v, 1.0f) - 0.5f));
                float mask = 1.0f - Mathf.SmoothStep(0.0f, 1.0f, (d - 0.125f) / 0.03f);
                return new Color(mask, 0.5f, 0.0f, 1.0f);
            });

            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(PressurePath) == null && !AssetDatabase.CopyAsset(ScenePath, PressurePath))
                throw new InvalidOperationException("Could not copy the original Stocking LookDev studio.");

            var scene = EditorSceneManager.OpenScene(PressurePath, OpenSceneMode.Single);
            var studio = GetPressureStudio(scene);
            if (studio == null)
                throw new InvalidOperationException("The copied studio hierarchy is missing.");

            // Build only in the separate lab scene. Keep the original showcase, lighting and profile untouched.
            RemovePressureChild(studio, "Station01_15D_UltraSheer");
            RemovePressureChild(studio, "Station02_40D_ClassicBlack");
            RemovePressureChild(studio, "Station03_80D_OpaqueVelvet");
            RemovePressureChild(studio, "Station04_25D_FloralLace");
            RemovePressureChild(studio, "CameraRigs");
            RemovePressureChild(studio, PressureRoot);
            var cases = CreatePressureChild(studio, PressureRoot);
            var sheer5D = CreatePressureChild(cases, nameof(PressureCase.Nude5D));
            var sheer10D = CreatePressureChild(cases, nameof(PressureCase.Nude10D));
            var bare = CreatePressureChild(cases, nameof(PressureCase.BareSkin));
            var tones = new[] {
                ("Light", new Color(0.80f, 0.59f, 0.48f)),
                ("Medium", new Color(0.58f, 0.38f, 0.27f)),
                ("Deep", new Color(0.32f, 0.19f, 0.14f)),
            };
            var nudeDye = new Color(0.48f, 0.33f, 0.23f);
            for (int i = 0; i < tones.Length; i++)
            {
                var (tone, color) = tones[i];
                float x = (i - 1) * 0.47f;
                var stocking = SavePressureStocking("10D_" + tone, stockingShader, color, nudeDye, 10.0f);
                var ultraSheer = SavePressureStocking("5D_" + tone, stockingShader, color, nudeDye, 5.0f);
                var skin = CreateBarePressureSkin("Bare_" + tone, skinShader, stocking);
                CreatePressureSample(sheer5D, tone, x, sphere, true, ultraSheer, plinth);
                CreatePressureSample(sheer10D, tone, x, sphere, true, stocking, plinth);
                CreatePressureSample(bare, tone, x, sphere, true, skin, plinth);
            }

            var black = new Color(0.020f, 0.018f, 0.024f);
            var medium = tones[1].Item2;
            var rest = SavePressureStocking("20D_Rest", stockingShader, medium, black, 20.0f);
            var stretch = SavePressureStocking("20D_Stretch", stockingShader, medium, black, 20.0f, stretch: 1.0f);
            var mapped = SavePressureStocking("20D_Density", stockingShader, medium, black, 20.0f, mask: density);
            CreatePressureSample(CreatePressureChild(cases, nameof(PressureCase.Rest20D)), "Rest", 0.0f, leg, false, rest, plinth);
            CreatePressureSample(CreatePressureChild(cases, nameof(PressureCase.Stretch20D)), "UniformStretch", 0.0f, leg, false, stretch, plinth);
            CreatePressureSample(CreatePressureChild(cases, nameof(PressureCase.Density20D)), "KneeAndCuff", 0.0f, leg, false, mapped, plinth);

            var net = CreatePressureChild(cases, nameof(PressureCase.Fishnet));
            var procedural = SavePressureStocking("15D_FishnetProcedural", stockingShader, medium, black, 15.0f, patternMode: 2);
            var textured = SavePressureStocking("15D_FishnetTexture", stockingShader, medium, black, 15.0f,
                mask: fishnet, patternTiling: new Vector2(FishnetScale, FishnetScale * 1.6f));
            CreatePressureSample(net, "Procedural", -0.23f, leg, false, procedural, plinth);
            CreatePressureSample(net, "Mipmapped", 0.23f, leg, false, textured, plinth);

            FrameNudeFront();
            if (!EditorSceneManager.SaveScene(scene))
                throw new IOException("Could not save the stocking pressure scene.");
            Debug.Log("[StockingPressureLookDev] Built " + PressurePath);
        }

        [MenuItem(PressureMenu + "01 - 5D Front", false, 20)]
        private static void Frame5DFront() => FrameSkin(PressureCase.Nude5D, false);

        [MenuItem(PressureMenu + "01 - 10D Front", false, 21)]
        private static void FrameNudeFront() => FrameSkin(PressureCase.Nude10D, false);

        [MenuItem(PressureMenu + "01 - Bare Front", false, 22)]
        private static void FrameBareFront() => FrameSkin(PressureCase.BareSkin, false);

        [MenuItem(PressureMenu + "01 - 5D Oblique", false, 23)]
        private static void Frame5DOblique() => FrameSkin(PressureCase.Nude5D, true);

        [MenuItem(PressureMenu + "01 - 10D Oblique", false, 24)]
        private static void FrameNudeOblique() => FrameSkin(PressureCase.Nude10D, true);

        [MenuItem(PressureMenu + "01 - Bare Oblique", false, 25)]
        private static void FrameBareOblique() => FrameSkin(PressureCase.BareSkin, true);

        private static void FrameSkin(PressureCase pressureCase, bool oblique) =>
            FramePressureCase(pressureCase, oblique ? new Vector3(0.81f, 0.51f, -1.17f) : new Vector3(0.0f, 0.51f, -1.42f), s_SkinAim);

        [MenuItem(PressureMenu + "02 - 20D Rest", false, 40)]
        private static void FrameRest() => FrameDensity(PressureCase.Rest20D);

        [MenuItem(PressureMenu + "02 - 20D Uniform Stretch", false, 41)]
        private static void FrameStretch() => FrameDensity(PressureCase.Stretch20D);

        [MenuItem(PressureMenu + "02 - 20D Knee and Cuff Density", false, 42)]
        private static void FrameMappedDensity() => FrameDensity(PressureCase.Density20D);

        [MenuItem(PressureMenu + "03 - Fishnet Near", false, 60)]
        private static void FrameFishnetNear() => FramePressureCase(PressureCase.Fishnet, new Vector3(0.0f, 0.77f, FishnetNear), s_FishnetAim);

        [MenuItem(PressureMenu + "03 - Fishnet Far", false, 61)]
        private static void FrameFishnetFar() => FramePressureCase(PressureCase.Fishnet, new Vector3(0.0f, 0.77f, FishnetFar), s_FishnetAim);

        [MenuItem(PressureMenu + "03 - Run Fishnet Sweep", false, 62)]
        private static void StartFishnetSweep()
        {
            s_SweepCamera = FramePressureCase(PressureCase.Fishnet, new Vector3(0.0f, 0.77f, FishnetNear), s_FishnetAim);
            if (s_SweepCamera == null)
                return;
            s_SweepStart = EditorApplication.timeSinceStartup;
            EditorApplication.update += UpdateFishnetSweep;
        }

        [MenuItem(PressureMenu + "03 - Stop Fishnet Sweep", false, 63)]
        private static void StopFishnetSweep()
        {
            EditorApplication.update -= UpdateFishnetSweep;
            s_SweepCamera = null;
        }

        private static void UpdateFishnetSweep()
        {
            if (s_SweepCamera == null || s_SweepCamera.gameObject.scene != SceneManager.GetActiveScene())
            {
                StopFishnetSweep();
                return;
            }

            float seconds = (float)(EditorApplication.timeSinceStartup - s_SweepStart);
            float pull = Mathf.SmoothStep(0.0f, 1.0f, seconds / 5.0f);
            float slide = seconds < 5.0f ? -0.45f * pull : Mathf.SmoothStep(-0.45f, 0.45f, (seconds - 5.0f) / 3.0f);
            SetPressureCamera(s_SweepCamera, new Vector3(slide, 0.77f, Mathf.Lerp(FishnetNear, FishnetFar, pull)), s_FishnetAim);
            if (seconds >= 8.0f)
                StopFishnetSweep();
        }

        private static void FrameDensity(PressureCase pressureCase) =>
            FramePressureCase(pressureCase, new Vector3(0.0f, 0.72f, -1.78f), s_DensityAim);

        private static Camera FramePressureCase(PressureCase pressureCase, Vector3 position, Vector3 aim)
        {
            StopFishnetSweep();
            var scene = SceneManager.GetActiveScene();
            var studio = scene.path == PressurePath ? GetPressureStudio(scene) : null;
            var cases = studio == null ? null : studio.Find(PressureRoot);
            var camera = studio == null ? null : studio.Find("Main Camera")?.GetComponent<Camera>();
            if (cases == null || camera == null)
            {
                Debug.LogWarning("[StockingPressureLookDev] Open the pressure scene first.");
                return null;
            }

            var selected = cases.Find(pressureCase.ToString());
            if (selected == null)
                throw new InvalidOperationException("Missing pressure case: " + pressureCase);
            foreach (Transform child in cases)
                child.gameObject.SetActive(child == selected);
            camera.GetComponent<VividAdditionalCameraData>().ResetPostProcessingHistory();
            SetPressureCamera(camera, position, aim);
            return camera;
        }

        private static void SetPressureCamera(Camera camera, Vector3 position, Vector3 aim)
        {
            camera.transform.SetPositionAndRotation(position, Quaternion.LookRotation(aim - position));
            EditorApplication.QueuePlayerLoopUpdate();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }

        private static Transform GetPressureStudio(Scene scene)
        {
            foreach (var root in scene.GetRootGameObjects())
                if (root.name == "StockingLookDev_Studio")
                    return root.transform;
            return null;
        }

        private static Transform CreatePressureChild(Transform parent, string name)
        {
            var child = new GameObject(name).transform;
            child.SetParent(parent, false);
            return child;
        }

        private static void RemovePressureChild(Transform parent, string name)
        {
            var child = parent.Find(name);
            if (child != null)
                Object.DestroyImmediate(child.gameObject);
        }

        private static void CreatePressureSample(Transform parent, string name, float x, Mesh mesh,
            bool sphere, Material material, Material plinth)
        {
            var station = CreatePressureChild(parent, name);
            station.localPosition = new Vector3(x, 0.0f, 0.0f);
            float standHeight = sphere ? 0.34f : 0.18f;
            CreateBox(station, "Stand", new Vector3(0.0f, standHeight * 0.5f, 0.0f), new Vector3(0.38f, standHeight, 0.34f), plinth);
            var swatch = CreatePressureChild(station, "Swatch");
            swatch.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            swatch.gameObject.AddComponent<MeshRenderer>().sharedMaterial = material;
            swatch.localPosition = new Vector3(0.0f, standHeight + (sphere ? 0.16f : 0.0f), 0.0f);
            if (sphere)
                swatch.localScale = Vector3.one * 0.32f;
        }

        private static Material SavePressureStocking(string name, Shader shader, Color skin, Color dye, float denier,
            float stretch = 0.0f, int patternMode = 0, Texture2D mask = null, Vector2? patternTiling = null)
        {
            var material = CreateOrUpdateStockingMaterial(PressureAssets + "/" + name + ".mat", shader,
                skin, denier, 1.0f, stretch, dye, new Color(0.53f, 0.50f, 0.49f),
                smoothness: 0.53f, specularBoost: 0.45f, anisotropy: 0.50f, fuzzWeight: 0.24f, fuzzRoughness: 0.50f,
                knitScale: 155.0f, knitStrength: 0.0f, patternMode: patternMode, patternScale: FishnetScale,
                patternWeight: patternMode == 0 ? 0.0f : 1.0f, patternColor: new Color(0.012f, 0.010f, 0.013f));
            material.SetFloat("_UseProceduralKnit", 0.0f);
            material.SetTexture("_PatternMap", mask);
            material.SetFloat("_PatternMapStrength", mask != null ? 1.0f : 0.0f);
            material.SetTextureScale("_PatternMap", patternTiling ?? Vector2.one);
            material.SetTextureOffset("_PatternMap", Vector2.zero);
            AssetDatabase.SaveAssetIfDirty(material);
            return material;
        }

        private static Material CreateBarePressureSkin(string name, Shader shader, Material underlayer)
        {
            string path = PressureAssets + "/" + name + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                material = new Material(shader) { name = name };
                AssetDatabase.CreateAsset(material, path);
            }
            material.shader = shader;
            material.SetColor("_SkinColor", underlayer.GetColor("_SkinColor"));
            material.SetFloat("_SkinRoughness", underlayer.GetFloat("_SkinRoughness"));
            material.SetFloat("_SkinIor", underlayer.GetFloat("_SkinIor"));
            material.SetFloat("_SubsurfaceWeight", underlayer.GetFloat("_SubsurfaceWeight"));
            material.SetColor("_SubsurfaceColor", underlayer.GetColor("_SubsurfaceColor"));
            material.SetFloat("_SubsurfaceRadiusMm", underlayer.GetFloat("_SubsurfaceRadiusMm"));
            material.SetVector("_SubsurfaceRadiusScale", underlayer.GetVector("_SubsurfaceRadiusScale"));
            material.SetFloat("_SubsurfaceTransmission", underlayer.GetFloat("_SubsurfaceTransmission"));
            material.SetFloat("_SebumWeight", 0.0f);
            material.SetFloat("_FuzzWeight", 0.0f);
            material.SetFloat("_PoreNormalStrength", 0.0f);
            material.SetFloat("_ComplexionVariation", 0.0f);
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssetIfDirty(material);
            return material;
        }

        private static Texture2D CreatePressureMask(string name, int width, int height, bool tile, Func<float, float, Color> sample)
        {
            string assetPath = PressureAssets + "/" + name + ".png";
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(ScenePath);
            string absolutePath = Path.Combine(package.resolvedPath, assetPath.Substring(package.assetPath.Length + 1));
            var texture = new Texture2D(width, height, TextureFormat.RGB24, false, true);
            try
            {
                var pixels = new Color32[width * height];
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                        pixels[y * width + x] = sample((x + 0.5f) / width, (y + 0.5f) / height);
                texture.SetPixels32(pixels);
                texture.Apply(false);
                File.WriteAllBytes(absolutePath, texture.EncodeToPNG());
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(assetPath);
            importer.sRGBTexture = false;
            importer.mipmapEnabled = true;
            importer.textureCompression = TextureImporterCompression.Uncompressed;
            importer.filterMode = FilterMode.Trilinear;
            importer.anisoLevel = tile ? 8 : 1;
            importer.wrapMode = tile ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }
    }
}
