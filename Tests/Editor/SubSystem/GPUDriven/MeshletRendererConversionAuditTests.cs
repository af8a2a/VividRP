using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Editor.GPUDriven;
using VividRP.Runtime.GPUDriven;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests
{
    public class MeshletRendererConversionAuditTests
    {
        private const string TempFolder = "Assets/VividRP_Temp_MeshletConversionAuditTests";

        [SetUp]
        public void SetUp()
        {
            DeleteTempFolder();
            EnsureTempFolderExists();
            VividMeshletRendererDatabase.instance.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            VividMeshletRendererDatabase.instance.Clear();
            DeleteTempFolder();
        }

        [Test]
        public void AuditMeshRenderersForConversion_DetectsDefaultEmbeddedTransparentAndMissingAlphaClip()
        {
            Shader stdShader = Shader.Find("VividRP/Material/StandardLitSlab");
            if (stdShader == null)
            {
                Assert.Ignore("VividRP/Material/StandardLitSlab shader is not available.");
            }

            Mesh mesh = CreateSingleSubMeshMesh("AuditTestMesh");
            AssetDatabase.CreateAsset(mesh, TempFolder + "/AuditTestMesh.asset");
            mesh = AssetDatabase.LoadAssetAtPath<Mesh>(TempFolder + "/AuditTestMesh.asset");

            // 1. Embedded sub-asset material inside a non-.mat container
            var embeddedMat = new Material(stdShader) { name = "EmbeddedLeafMat" };
            AssetDatabase.AddObjectToAsset(embeddedMat, TempFolder + "/AuditTestMesh.asset");
            AssetDatabase.SaveAssets();

            // 2. DefaultMaterial fallback
            var defaultMat = new Material(stdShader) { name = "DefaultMaterial" };
            AssetDatabase.CreateAsset(defaultMat, TempFolder + "/DefaultMaterial.mat");
            defaultMat = AssetDatabase.LoadAssetAtPath<Material>(TempFolder + "/DefaultMaterial.mat");

            // 3. Transparent material
            var transparentMat = new Material(stdShader)
            {
                name = "GlassBottle",
                renderQueue = (int)RenderQueue.Transparent,
            };
            AssetDatabase.CreateAsset(transparentMat, TempFolder + "/GlassBottle.mat");
            transparentMat = AssetDatabase.LoadAssetAtPath<Material>(TempFolder + "/GlassBottle.mat");

            // 4. Foliage material with alpha-capable BaseMap but AlphaClip disabled
            var alphaTex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            alphaTex.Apply();
            AssetDatabase.CreateAsset(alphaTex, TempFolder + "/LeafAlpha.asset");
            alphaTex = AssetDatabase.LoadAssetAtPath<Texture2D>(TempFolder + "/LeafAlpha.asset");

            var foliageNoClip = new Material(stdShader) { name = "Foliage_Leaves.DoubleSided" };
            foliageNoClip.SetTexture("_BaseMap", alphaTex);
            foliageNoClip.SetFloat("_AlphaClip", 0.0f);
            foliageNoClip.DisableKeyword("_ALPHATEST_ON");
            AssetDatabase.CreateAsset(foliageNoClip, TempFolder + "/Foliage_Leaves.DoubleSided.mat");
            foliageNoClip = AssetDatabase.LoadAssetAtPath<Material>(TempFolder + "/Foliage_Leaves.DoubleSided.mat");

            var root = new GameObject("AuditRoot");
            try
            {
                CreateMeshRendererChild(root, "Obj_Embedded", mesh, embeddedMat);
                CreateMeshRendererChild(root, "Obj_Default", mesh, defaultMat);
                CreateMeshRendererChild(root, "Obj_Transparent", mesh, transparentMat);
                CreateMeshRendererChild(root, "Obj_FoliageNoClip", mesh, foliageNoClip);

                MeshletRendererAuditReport report =
                    MeshletRendererConversionAuditUtility.AuditMeshRenderersForConversion(new[] { root });

                Assert.That(report.InspectedRendererCount, Is.EqualTo(4));
                Assert.That(report.InspectedSlotCount, Is.EqualTo(4));
                Assert.That(report.GetCount(MeshletRendererAuditIssueKind.DefaultOrFallbackMaterial), Is.EqualTo(1));
                Assert.That(report.GetCount(MeshletRendererAuditIssueKind.EmbeddedModelMaterial), Is.EqualTo(1));
                Assert.That(report.GetCount(MeshletRendererAuditIssueKind.TransparentMaterial), Is.EqualTo(1));
                Assert.That(report.GetCount(MeshletRendererAuditIssueKind.SuspectedMissingAlphaClip), Is.EqualTo(1));

                string summary = report.FormatGroupedSummary("Test Audit", maxSamplesPerCategory: 2);
                Assert.That(summary, Does.Contain("Default / Fallback Material: 1"));
                Assert.That(summary, Does.Contain("Embedded Non-.mat Material"));
                Assert.That(summary, Does.Contain("Transparent Material"));
                Assert.That(summary, Does.Contain("Suspected Missing AlphaClip"));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void RecursiveConversion_SafeOnly_SkipsProblematicAndConvertsHealthy()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
            {
                Assert.Ignore("Meshlet native plugins are configured for Windows Editor only.");
            }

            Shader stdShader = Shader.Find("VividRP/Material/StandardLitSlab");
            if (stdShader == null)
            {
                Assert.Ignore("VividRP/Material/StandardLitSlab shader is not available.");
            }

            Mesh mesh = CreateSingleSubMeshMesh("SafeOnlyMesh");
            AssetDatabase.CreateAsset(mesh, TempFolder + "/SafeOnlyMesh.asset");
            mesh = AssetDatabase.LoadAssetAtPath<Mesh>(TempFolder + "/SafeOnlyMesh.asset");

            var healthyMat = new Material(stdShader) { name = "HealthyBrick" };
            AssetDatabase.CreateAsset(healthyMat, TempFolder + "/HealthyBrick.mat");
            healthyMat = AssetDatabase.LoadAssetAtPath<Material>(TempFolder + "/HealthyBrick.mat");

            var defaultMat = new Material(stdShader) { name = "DefaultMaterial" };
            AssetDatabase.CreateAsset(defaultMat, TempFolder + "/DefaultMaterial.mat");
            defaultMat = AssetDatabase.LoadAssetAtPath<Material>(TempFolder + "/DefaultMaterial.mat");

            var glassMat = new Material(stdShader)
            {
                name = "Glass",
                renderQueue = (int)RenderQueue.Transparent,
            };
            AssetDatabase.CreateAsset(glassMat, TempFolder + "/Glass.mat");
            glassMat = AssetDatabase.LoadAssetAtPath<Material>(TempFolder + "/Glass.mat");

            var root = new GameObject("SafeOnlyRoot");
            try
            {
                GameObject healthyObj = CreateMeshRendererChild(root, "Healthy", mesh, healthyMat);
                GameObject defaultObj = CreateMeshRendererChild(root, "BrokenDefault", mesh, defaultMat);
                GameObject glassObj = CreateMeshRendererChild(root, "TransparentGlass", mesh, glassMat);

                MeshletRendererRecursiveConversionResult result =
                    MeshletRendererEditorUtility.TakeOverAndRemoveSourceMeshRenderersRecursively(
                        root,
                        null,
                        MeshletRendererConversionOptions.SafeOnly);

                Assert.That(result.Success, Is.True, result.ErrorMessage);
                Assert.That(result.ConvertedRendererCount, Is.EqualTo(1));
                Assert.That(result.SkippedRendererCount, Is.EqualTo(2));

                Assert.That(healthyObj.GetComponent<MeshRenderer>(), Is.Null);
                Assert.That(healthyObj.GetComponent<MeshletRenderer>(), Is.Not.Null);

                Assert.That(defaultObj.GetComponent<MeshRenderer>(), Is.Not.Null);
                Assert.That(defaultObj.GetComponent<MeshletRenderer>(), Is.Null);

                Assert.That(glassObj.GetComponent<MeshRenderer>(), Is.Not.Null);
                Assert.That(glassObj.GetComponent<MeshletRenderer>(), Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ResolveProxyAssetPath_DeduplicatesSharedEmbeddedMaterialAcrossMeshes()
        {
            Shader shader = Shader.Find("Hidden/InternalErrorShader");
            Assert.That(shader, Is.Not.Null);

            string containerPath = TempFolder + "/ModelContainer.asset";
            Mesh meshA = CreateSingleSubMeshMesh("MeshA");
            Mesh meshB = CreateSingleSubMeshMesh("MeshB");
            var embeddedMat = new Material(shader) { name = "SharedEmbeddedMat" };

            AssetDatabase.CreateAsset(meshA, containerPath);
            AssetDatabase.AddObjectToAsset(meshB, containerPath);
            AssetDatabase.AddObjectToAsset(embeddedMat, containerPath);
            AssetDatabase.SaveAssets();

            string pathA = GPUDrivenMaterialProxyEditorUtility.ResolveProxyAssetPath(embeddedMat, meshA, 0);
            string pathB = GPUDrivenMaterialProxyEditorUtility.ResolveProxyAssetPath(embeddedMat, meshB, 1);

            Assert.That(pathA, Is.Not.Empty);
            Assert.That(pathA, Is.EqualTo(pathB));
            Assert.That(pathA, Does.Contain("SharedEmbeddedMat_"));
            Assert.That(pathA, Does.Not.Contain("_SubMesh"));

            // Transient in-memory material still falls back to mesh + submesh index.
            var runtimeMat = new Material(shader) { name = "TransientMat" };
            try
            {
                string transientPath0 = GPUDrivenMaterialProxyEditorUtility.ResolveProxyAssetPath(runtimeMat, meshA, 0);
                string transientPath1 = GPUDrivenMaterialProxyEditorUtility.ResolveProxyAssetPath(runtimeMat, meshA, 1);
                Assert.That(transientPath0, Does.Contain("_SubMesh0_GPUDriven.asset"));
                Assert.That(transientPath1, Does.Contain("_SubMesh1_GPUDriven.asset"));
            }
            finally
            {
                Object.DestroyImmediate(runtimeMat);
            }
        }

        [Test]
        public void SyncFromSourceMaterial_RecognizesRegisteredFoliageSlabWithoutUnsupportedShaderWarning()
        {
            Shader foliageShader = Shader.Find("VividRP/Material/Foliage/FoliageSlab");
            if (foliageShader == null)
            {
                Assert.Ignore("VividRP/Material/Foliage/FoliageSlab shader is not available.");
            }

            Assert.That(GPUDrivenMaterialProxySyncUtility.IsRegisteredSlabShader(foliageShader), Is.True);
            Assert.That(GPUDrivenMaterialProxySyncUtility.IsSupportedGPUDrivenShader(foliageShader), Is.True);

            var foliageMat = new Material(foliageShader) { name = "TestFoliage" };
            foliageMat.SetFloat("_Roughness", 0.62f);
            foliageMat.SetFloat("_SpecularIor", 1.42f);
            foliageMat.SetFloat("_AlphaClip", 1.0f);
            foliageMat.SetFloat("_Cutoff", 0.45f);
            foliageMat.SetFloat("_Cull", (float)CullMode.Off);

            var proxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
            try
            {
                GPUDrivenMaterialProxySyncResult syncResult = proxy.SyncFromSourceMaterial(
                    foliageMat,
                    GPUDrivenMaterialProxyTextureMode.Bindless,
                    recordUndo: false,
                    saveAsset: false);

                Assert.That(syncResult.Success, Is.True, syncResult.ErrorMessage);
                Assert.That(
                    syncResult.Warnings.Any(w => w.Contains("neither StandardLit nor a registered VividSlab")),
                    Is.False);
                Assert.That(proxy.Roughness, Is.EqualTo(0.62f).Within(0.0001f));
                Assert.That(proxy.SpecularIOR, Is.EqualTo(1.42f).Within(0.0001f));
                Assert.That(proxy.AlphaClip, Is.True);
                Assert.That(proxy.Cutoff, Is.EqualTo(0.45f).Within(0.0001f));
                Assert.That(proxy.CullMode, Is.EqualTo(CullMode.Off));
            }
            finally
            {
                Object.DestroyImmediate(proxy);
                Object.DestroyImmediate(foliageMat);
            }
        }

        [Test]
        public void AuditMeshletRenderers_DetectsMissingStreamedVirtualTextureAndMismatch()
        {
            Shader stdShader = Shader.Find("VividRP/Material/StandardLitSlab");
            if (stdShader == null)
            {
                Assert.Ignore("VividRP/Material/StandardLitSlab shader is not available.");
            }

            Mesh mesh = CreateSingleSubMeshMesh("AuditProxyMesh");
            var tex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            tex.Apply();
            var matA = new Material(stdShader) { name = "MatA" };
            matA.SetTexture("_BaseMap", tex);
            var matB = new Material(stdShader) { name = "MatB" };

            var proxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
            proxy.SourceMaterial = matB;
            proxy.TextureMode = GPUDrivenMaterialProxyTextureMode.VirtualTexture;
            proxy.StreamedVirtualTexture = null;

            var go = new GameObject("AuditMeshletObj");
            try
            {
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = matA;
                MeshletRenderer meshletRenderer = go.AddComponent<MeshletRenderer>();
                meshletRenderer.CaptureSourceFromRenderer(mr);
                meshletRenderer.SetMaterialProxies(new[] { proxy });

                MeshletRendererAuditReport report =
                    MeshletRendererConversionAuditUtility.AuditMeshletRenderers(new[] { meshletRenderer });

                Assert.That(report.GetCount(MeshletRendererAuditIssueKind.ProxySourceMaterialMismatch), Is.EqualTo(1));
                Assert.That(
                    MeshletRendererConversionAuditUtility.HasSlotHealthWarning(matA, proxy, out string warning),
                    Is.True);
                Assert.That(warning, Does.Contain("StreamedVirtualTexture"));
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(proxy);
                Object.DestroyImmediate(matA);
                Object.DestroyImmediate(matB);
                Object.DestroyImmediate(tex);
                Object.DestroyImmediate(mesh);
            }
        }

        private static GameObject CreateMeshRendererChild(GameObject parent, string name, Mesh mesh, Material material)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent.transform);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            child.AddComponent<MeshRenderer>().sharedMaterial = material;
            return child;
        }

        private static Mesh CreateSingleSubMeshMesh(string meshName)
        {
            var mesh = new Mesh
            {
                name = meshName,
                vertices = new[]
                {
                    new Vector3(0.0f, 0.0f, 0.0f),
                    new Vector3(1.0f, 0.0f, 0.0f),
                    new Vector3(0.0f, 1.0f, 0.0f),
                },
                normals = new[]
                {
                    Vector3.forward,
                    Vector3.forward,
                    Vector3.forward,
                },
                uv = new[]
                {
                    new Vector2(0.0f, 0.0f),
                    new Vector2(1.0f, 0.0f),
                    new Vector2(0.0f, 1.0f),
                },
            };
            mesh.SetTriangles(new[] { 0, 2, 1 }, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void EnsureTempFolderExists()
        {
            if (!AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(TempFolder));
            }
        }

        private static void DeleteTempFolder()
        {
            if (AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.DeleteAsset(TempFolder);
            }
        }
    }
}
