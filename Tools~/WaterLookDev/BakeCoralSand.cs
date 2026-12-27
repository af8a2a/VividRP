// Unity CLI, from Packages/VividRP with OceanCaribbeanIslandDemo open:
// unity command script eval --file Tools~/WaterLookDev/BakeCoralSand.cs --project-path ../.. --timeout 180
// Re-run after moving the cove boulders. The bank is a static terrain layer in the host project.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

const string root = "Assets/lookdev/OceanCaribbeanIsland/";
const string prefix = root + "Textures/CoralSand_";
const string dryLayerPath = root + "Terrain/Layer_WindblownSand.terrainlayer";
const string bankLayerPath = root + "Terrain/Layer_RockFootSand.terrainlayer";
const int size = 2048;
const float tileMeters = 8f;
const float step = tileMeters / size;

// The island lives in the host project's Assets. Keep Sand_A and other terrain layers shared.
var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
if (Application.isPlaying || scene.path != root + "OceanCaribbeanIslandDemo.unity")
    throw new InvalidOperationException("Open OceanCaribbeanIslandDemo in Edit Mode first.");

var source = Terrain.activeTerrains.Single(t => t.gameObject.scene == scene && t.name == "CaribbeanIsland_Terrain");
var terrain = source.GetComponent<VividTerrain>();
var data = source.terrainData;
var layers = data.terrainLayers;
var layer = layers.FirstOrDefault();
var dryLayer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(dryLayerPath);
var bankLayer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(bankLayerPath);
var rocks = GameObject.Find("CoastalVolcanicBoulders");
var ocean = UnityEngine.Object.FindObjectsByType<VividOceanClipmapSurface>().Single(o => o.gameObject.scene == scene);
float seaLevel = ocean.seaLevelY;
float wind = ocean.GetComponent<VividOceanSpectrumSettings>().windDirectionDegrees * Mathf.Deg2Rad;
if (!terrain || !terrain.HasBakedData || terrain.IsGeometryOutdated || !layer ||
    AssetDatabase.GetAssetPath(data) != root + "Terrain/CaribbeanIsland_TerrainData.asset" ||
    AssetDatabase.GetAssetPath(layer) != root + "Terrain/Layer_CoralSand.terrainlayer" ||
    EditorUtility.IsDirty(layer) || EditorUtility.IsDirty(source.terrainData) || EditorUtility.IsDirty(terrain.Data))
    throw new InvalidOperationException("Check the island's source terrain, sand layer and pending edits before baking.");

if (layers.Length < 4 || layers.Length > 6 || (layers.Length >= 5 && (!dryLayer || layers[4] != dryLayer)) ||
    (layers.Length == 6 && (!bankLayer || layers[5] != bankLayer)) || (dryLayer && EditorUtility.IsDirty(dryLayer)) ||
    (bankLayer && EditorUtility.IsDirty(bankLayer)) || !rocks || rocks.scene != scene)
    throw new InvalidOperationException("Check the island's rock group, sand layers and pending edits.");

string original = AssetDatabase.GetAssetPath(layer.diffuseTexture);
if (original != "Assets/Terrain/Textures/Sand_A/Sand_A_BaseColor.tif" && original != prefix + "BaseColor.png")
    throw new InvalidOperationException("A custom sand material is already assigned.");

// Use the same incremental bake as the VividTerrain inspector. The editor API is internal.
var utility = Type.GetType("VividRP.Editor.TerrainTools.VividTerrainConversionUtility, VividRP.Editor", true);
var rebuild = utility.GetMethod("RebuildTerrainIncremental", BindingFlags.Static | BindingFlags.NonPublic);
if (rebuild == null || rebuild.GetParameters().Length != 3)
    throw new MissingMethodException(utility.FullName, "RebuildTerrainIncremental");
var geometryHash = terrain.Data.GeometryContentHash;

// All noise lattices wrap, including the domain warp and the height derivatives.
float Hash(int x, int y, int seed)
{
    uint a = unchecked((uint)x * 0x1f123bb5u ^ (uint)y * 0x5f356495u ^ (uint)seed * 0x9e3779b9u);
    a = unchecked((a ^ (a >> 16)) * 0x7feb352du);
    a = unchecked((a ^ (a >> 15)) * 0x846ca68bu);
    return (a ^ (a >> 16)) * (2f / uint.MaxValue) - 1f;
}

float Smooth(float f) => f * f * (3f - 2f * f);
float Saturate(float f) => Math.Max(0f, Math.Min(f, 1f));
int Wrap(int x, int n) => (x % n + n) % n;
int Index(int x, int y) => (y & (size - 1)) * size + (x & (size - 1));
byte Channel(float v) => (byte)Math.Min(255f, Math.Max(0f, v + 0.5f));

float Noise(float u, float v, int nx, int ny, int seed)
{
    float x = u * nx, y = v * ny;
    int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
    float s = Smooth(x - ix), t = Smooth(y - iy);
    int x0 = Wrap(ix, nx), y0 = Wrap(iy, ny), x1 = (x0 + 1) % nx, y1 = (y0 + 1) % ny;
    float a = (1f - s) * Hash(x0, y0, seed) + s * Hash(x1, y0, seed);
    float b = (1f - s) * Hash(x0, y1, seed) + s * Hash(x1, y1, seed);
    return a + (b - a) * t;
}

var albedo = new Color32[size * size];
var normals = new Color32[size * size];
var masks = new Color32[size * size];
var relief = new float[size * size];
var chips = new float[size * size];
var dryAlbedo = new Color32[size * size];
var dryNormals = new Color32[size * size];
var dryMasks = new Color32[size * size];
var windHeight = new float[size * size];

// Integer wave vectors keep both ripple trains periodic across the tile seam.
// The two spacings (about 39 and 26 cm) meet and split where shelter changes.
Vector2 WaveVector(float angle, float cycles) => new Vector2(
    Mathf.Round(cycles * Mathf.Cos(angle)), Mathf.Round(cycles * Mathf.Sin(angle)));
var primary = WaveVector(wind, 20.5f);
var secondary = WaveVector(wind - 0.23f, 30.5f);
float Ridge(float cycles)
{
    float a = cycles * (2f * (float)Math.PI);
    return (float)(Math.Sin(a) + 0.15 * Math.Sin(2f * a - 0.8f));
}

Parallel.For(0, size, y =>
{
    for (int x = 0; x < size; ++x)
    {
        int i = Index(x, y);
        float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
        float drift = Noise(u, v, 5, 4, 1);
        float bend = Noise(u, v, 11, 8, 2);
        float wash = v + 0.026f * drift + 0.009f * bend + 0.002f * Noise(u, v, 22, 21, 3);
        float bank = Noise(u, wash, 6, 17, 4);
        float trough = Noise(u, wash, 19, 81, 5);
        float patch = Smooth(Saturate(0.50f + 0.48f * Noise(u, v, 6, 7, 6) + 0.19f * bend));
        float shifted = wash + 0.004f * Noise(u, wash, 16, 26, 14);
        float ridges = Noise(u, shifted, 12, 87, 15);
        float phase = (shifted * 36f - 5f * u + 0.10f * trough) * (2f * (float)Math.PI);
        float ripple = patch * (0.65f * (float)Math.Sin(phase) + 0.64f * ridges);
        float drifts = Noise(u, shifted, 30, 157, 16);
        float mottling = Noise(u, v, 38, 39, 17);
        float coarse = Smooth(Saturate(0.34f + 0.48f * drifts - 0.44f * ridges + 0.32f * mottling));
        float grit = Noise(u, v, 143, 157, 7);
        float fines = Noise(u, v, 546, 511, 8);
        float grain = Hash(x, y, 9);
        float detail = 6.3f * grit + 12f * fines + 16f * grain;
        float mineral = 6.4f * drift + 8.5f * bank + 3.3f * trough + 4.6f * ripple
            + 3.2f * mottling - 9.5f * coarse;
        float pigment = 0.52f * mineral - 1.5f + (0.69f + 0.22f * coarse) * detail;
        float warmth = 3f * Noise(u, wash, 9, 29, 10) - bank * 2.5f;
        albedo[i] = new Color32(Channel(171f + pigment + warmth), Channel(155f + pigment),
            Channel(130f + pigment - warmth), 255);
        // Keep the grain and shell positions in register as the surface becomes compacted.
        relief[i] = 0.0015f * bank + 0.00042f * trough + 0.00035f * ripple
            + 0.00032f * mottling + 0.00024f * grit + 0.00015f * fines;
        float warp = 0.88f * drift + 0.31f * bend + 0.09f * Noise(u, v, 17, 25, 24);
        float crossWind = Noise(u, v, 6, 8, 25);
        // Sheltered patches interrupt long, straight bands on the upper beach.
        float pocket = Noise(u, v, 12, 13, 27);
        float blend = Smooth(Saturate(0.44f + 0.54f * crossWind + 0.24f * pocket + 0.12f * bank));
        float exposure = 0.65f + 0.60f * Noise(u, v, 6, 7, 26) + 0.37f * pocket + 0.23f * trough;
        float strength = 0.14f + 0.86f * Smooth(Saturate(exposure));
        float a = Ridge(primary.x * u + primary.y * v + warp);
        float b = Ridge(secondary.x * u + secondary.y * v + 0.54f * warp + 0.52f * crossWind - 0.19f * bend);
        float crest = strength * (a * (1f - blend) + 0.86f * b * blend);
        float ridgeHeight = 0.014f * crest + 0.005f * bank + 0.0035f * drift + 0.0017f * trough;
        // Round the deepest troughs before packing the inverted height. Leave room for the grains.
        windHeight[i] = (ridgeHeight < 0f ? 0.012f * (float)Math.Tanh(ridgeHeight / 0.012f) : ridgeHeight)
            + 0.0008f * drifts + 0.00062f * mottling + 0.00066f * grit + 0.00033f * fines;
        // Lighter sand at the crests, slightly darker sorted grains in the troughs.
        float tint = 0.81f * mineral + (0.86f + 0.55f * coarse) * detail + 16f * crest;
        dryAlbedo[i] = new Color32(Channel(171f + tint + warmth), Channel(155f + tint),
            Channel(130f + tint - warmth), 255);
    }
});

// Scatter shell and mineral fragments along broken strands of sorted sand.
var rng = new System.Random(7143);
float Rand() => (float)rng.NextDouble();
for (int j = 0; j < 23500; ++j)
{
    float cx = Rand() * size, cy = Rand() * size;
    float concentration = Noise(cx / size, cy / size, 11, 27, 13) + 0.7f * Noise(cx / size, cy / size, 24, 58, 18);
    if (Rand() > 0.22f + 0.63f * concentration)
        continue;
    float r = 0.74f + 5.6f * (float)Math.Pow(Rand(), 8);
    float width = r * (0.38f + 0.58f * Rand());
    float angle = 6.2831853f * Rand();
    float c = (float)Math.Cos(angle), s = (float)Math.Sin(angle);
    float tone = Rand() < 0.54f ? 30f + 33f * Rand() : -32f - 54f * Rand();
    float rust = 19f * Rand();
    int count = (int)Math.Ceiling(1.4f * r);
    for (int y = (int)cy - count; y <= (int)cy + count; ++y)
    for (int x = (int)cx - count; x <= (int)cx + count; ++x)
    {
        float a = ((x - cx) * c - (y - cy) * s) / r;
        float b = ((x - cx) * s + (y - cy) * c) / width;
        float d = a * a + b * b * (1f + 0.5f * a) + 0.15f * Hash(x, y, j);
        float coverage = Smooth(Saturate((1.16f - d) * 1.8f));
        if (coverage <= 0f)
            continue;
        int i = Index(x, y);
        Color32 Chip(Color32 p) => new Color32(Channel(p.r + (tone + rust) * coverage),
            Channel(p.g + tone * coverage), Channel(p.b + (tone - rust) * coverage), 255);
        albedo[i] = Chip(albedo[i]);
        dryAlbedo[i] = Chip(dryAlbedo[i]);
        chips[i] = Math.Max(chips[i], coverage);
        float thickness = Math.Min(0.004f, 0.00135f * width) * (float)Math.Sqrt(Saturate(1f - d));
        relief[i] += 0.45f * thickness;
        windHeight[i] += thickness;
    }
}

Color32 EncodeNormal(float dx, float dz)
{
    float z = 127.5f / (float)Math.Sqrt(1f + dx * dx + dz * dz);
    return new Color32(Channel(127.5f + dx * z), Channel(127.5f + dz * z), Channel(127.5f + z), 255);
}

void Surface(float[] heights, Color32[] normalPixels, Color32[] maskPixels, float grainSlope, float smoothness)
{
    Parallel.For(0, size, y =>
    {
        for (int x = 0; x < size; ++x)
        {
            int i = Index(x, y);
            float dx = (heights[Index(x - 1, y)] - heights[Index(x + 1, y)]) / (2f * step);
            float dy = (heights[Index(x, y - 1)] - heights[Index(x, y + 1)]) / (2f * step);
            dx += grainSlope * Hash(x, y, 20);
            dy += grainSlope * Hash(x, y, 21);
            normalPixels[i] = EncodeNormal(dx, dy);
            // Linear mask in VividTerrain order. The island uses inverted height with 8 cm displacement.
            // Centre the surface just above the 0.15 pivot to keep small stones embedded.
            maskPixels[i] = new Color32(0, Channel(248f - 7f * Math.Abs(Hash(x, y, 22))),
                Channel(255f * (0.825f - heights[i] / 0.08f)),
                Channel(smoothness + 10f * Hash(x, y, 23) + 29f * chips[i]));
        }
    });
}
Surface(relief, normals, masks, 0.065f, 53f);
Surface(windHeight, dryNormals, dryMasks, 0.16f, 37f);

// A single, non-repeating patch over the cove, aligned to the original 8 m sand tiles.
// Only control texels near the feet use it. No view-dependent depth sampling or decal geometry.
const int tilesX = 5, tilesZ = 4;
var bankSize = new Vector2(tilesX, tilesZ) * tileMeters;
var bankOffset = new Vector2(18, 23) * tileMeters; // Terrain-local, world X [-31, 9], Z [-11, 21].
var corner = source.transform.position + new Vector3(bankOffset.x, 0, bankOffset.y);
float dxBank = bankSize.x / size, dzBank = bankSize.y / size;
var extent = data.size;
if (extent.x < bankOffset.x + bankSize.x || extent.z < bankOffset.y + bankSize.y)
    throw new InvalidOperationException("The island terrain no longer contains the cove sand patch.");
int widthMap = data.alphamapWidth, heightMap = data.alphamapHeight;
var paintBank = new float[heightMap, widthMap];

float DryFraction(float u, float v, float altitude)
{
    float reach = 0.078f * Noise(u, v, 49, 63, 35) + 0.035f * Noise(u, v, 109, 138, 36);
    return Smooth(Saturate((altitude - 0.14f - reach) / 0.56f));
}

float[] SampleCoveBed()
{
    int res = data.heightmapResolution;
    var samples = data.GetHeights(0, 0, res, res);
    var ground = new float[size * size];
    // Match the bottom-right to top-left diagonal in VividTerrainBaker. The source heightmap
    // is much coarser than a cobble, so compute the contact before filtering on the fine grid.
    for (int y = 0; y < size; ++y)
    for (int x = 0; x < size; ++x)
    {
        float u = (bankOffset.x + (x + 0.5f) * dxBank) * (res - 1) / extent.x;
        float v = (bankOffset.y + (y + 0.5f) * dzBank) * (res - 1) / extent.z;
        int ix = (int)u, iy = (int)v;
        u -= ix;
        v -= iy;
        float a = samples[iy, ix], b = samples[iy, ix + 1], c = samples[iy + 1, ix], d = samples[iy + 1, ix + 1];
        ground[Index(x, y)] = corner.y + extent.y * (a + (b - a) * u + (c - a) * v
            + (a + d - b - c) * Math.Max(0f, u + v - 1f));
    }
    return ground;
}

int RasterizeRockFeet(float[] ground, float[] foot, float[] cover)
{
    var bottom = new float[size * size];
    var top = new float[size * size];
    int contacts = 0;
    foreach (var filter in rocks.GetComponentsInChildren<MeshFilter>())
    {
        var mesh = filter.sharedMesh;
        if (!mesh)
            continue;
        var points = mesh.vertices;
        var bounds = new Bounds();
        var matrix = filter.transform.localToWorldMatrix;
        for (int i = 0; i < points.Length; ++i)
        {
            var p = matrix.MultiplyPoint3x4(points[i]);
            points[i] = new Vector3((p.x - corner.x) / dxBank - 0.5f, p.y, (p.z - corner.z) / dzBank - 0.5f);
            if (i == 0)
                bounds.center = points[i];
            else
                bounds.Encapsulate(points[i]);
        }
        int x0 = Math.Max(0, Mathf.CeilToInt(bounds.min.x)), x1 = Math.Min(size - 1, Mathf.FloorToInt(bounds.max.x));
        int y0 = Math.Max(0, Mathf.CeilToInt(bounds.min.z)), y1 = Math.Min(size - 1, Mathf.FloorToInt(bounds.max.z));
        if (x0 > x1 || y0 > y1)
            continue;

        // Rasterize both sides per rock. A ledge can shade the ground without piling up sand
        // across the empty space underneath, and separate overlapping rocks cannot bridge a gap.
        for (int y = y0; y <= y1; ++y)
        for (int x = x0; x <= x1; ++x)
        {
            bottom[Index(x, y)] = float.MaxValue;
            top[Index(x, y)] = float.MinValue;
        }
        var tris = mesh.triangles;
        for (int t = 0; t < tris.Length; t += 3)
        {
            Vector3 a = points[tris[t]], b = points[tris[t + 1]], c = points[tris[t + 2]];
            Vector3 e = b - a, f = c - a;
            float det = e.x * f.z - e.z * f.x;
            if (Math.Abs(det) < 1e-6f)
                continue;
            Vector3 lo = Vector3.Min(a, Vector3.Min(b, c)), hi = Vector3.Max(a, Vector3.Max(b, c));
            int xmin = Math.Max(x0, Mathf.CeilToInt(lo.x)), xmax = Math.Min(x1, Mathf.FloorToInt(hi.x));
            int ymin = Math.Max(y0, Mathf.CeilToInt(lo.z)), ymax = Math.Min(y1, Mathf.FloorToInt(hi.z));
            for (int y = ymin; y <= ymax; ++y)
            for (int x = xmin; x <= xmax; ++x)
            {
                float u = ((x - a.x) * f.z - (y - a.z) * f.x) / det;
                float v = ((y - a.z) * e.x - (x - a.x) * e.z) / det;
                if (u < 0f || v < 0f || u + v > 1f)
                    continue;
                int i = Index(x, y);
                float h = a.y + u * e.y + v * f.y - ground[i];
                bottom[i] = Math.Min(bottom[i], h);
                top[i] = Math.Max(top[i], h);
            }
        }
        bool touches = false;
        for (int y = y0; y <= y1; ++y)
        for (int x = x0; x <= x1; ++x)
        {
            int i = Index(x, y);
            if (top[i] <= 0.006f || bottom[i] >= 0.28f)
                continue;
            // Reserve room for the deposit: a flake almost buried in sand casts little shadow.
            float baseMask = Smooth(Saturate((top[i] - 0.006f) / 0.038f)) * Smooth(Saturate((0.055f - bottom[i]) / 0.05f));
            foot[i] = Math.Max(foot[i], baseMask);
            cover[i] = Math.Max(cover[i], Smooth(Saturate((top[i] - 0.006f) / 0.18f)) * Smooth(Saturate(1f - bottom[i] / 0.28f)));
            touches |= baseMask > 0.5f;
        }
        if (touches)
            ++contacts;
    }
    if (contacts == 0)
        throw new InvalidOperationException("No rocks intersect the cove sand patch.");
    return contacts;
}

// Three separable boxes approximate a Gaussian. Use metres for both axes and no stochastic taps.
float[] Blur(float[] input, float[] scratch, float radius)
{
    var output = new float[size * size];
    void Sweep(float[] src, float[] dst, int across, int along, int r)
    {
        Parallel.For(0, size, j =>
        {
            int start = j * across;
            double sum = 0;
            for (int k = 0; k < r; ++k)
                sum += src[start + k * along];
            for (int k = 0; k < size; ++k)
            {
                if (k + r < size)
                    sum += src[start + (k + r) * along];
                if (k > r)
                    sum -= src[start + (k - r - 1) * along];
                dst[start + k * along] = (float)(sum / (2 * r + 1));
            }
        });
    }
    for (int pass = 0; pass < 3; ++pass)
    {
        Sweep(pass == 0 ? input : output, scratch, size, 1, Mathf.RoundToInt(radius / dxBank));
        Sweep(scratch, output, 1, size, Mathf.RoundToInt(radius / dzBank));
    }
    return output;
}
void SelectBankTexels(float[] slope, float[] shelter)
{
    // The broad control map only selects the material. The contact itself stays in the
    // high-resolution layer. Keep a full control cell of clearance from any repeating edge.
    float cellX = extent.x / widthMap, cellZ = extent.z / heightMap;
    for (int y = 0; y < size; ++y)
    for (int x = 0; x < size; ++x)
    {
        int i = Index(x, y);
        float weight = Smooth(Saturate(7f * slope[i] + 3.5f * shelter[i]));
        if (weight <= 0f)
            continue;
        int cx = (int)((bankOffset.x + (x + 0.5f) * dxBank) / cellX - 0.5f);
        int cy = (int)((bankOffset.y + (y + 0.5f) * dzBank) / cellZ - 0.5f);
        for (int j = cy; j <= cy + 1; ++j)
        for (int k = cx; k <= cx + 1; ++k)
        {
            float u = (k + 0.5f) * cellX - bankOffset.x, v = (j + 0.5f) * cellZ - bankOffset.y;
            if (u > cellX && u < bankSize.x - cellX && v > cellZ && v < bankSize.y - cellZ)
                paintBank[j, k] = Math.Max(paintBank[j, k], weight);
        }
    }
}

var bankColor = new Color32[size * size];
var bankNormal = new Color32[size * size];
var bankMask = new Color32[size * size];

int BuildRockFootSand()
{
    var ground = SampleCoveBed();
    var foot = new float[size * size];
    var cover = new float[size * size];
    int contacts = RasterizeRockFeet(ground, foot, cover);
    var scratch = new float[size * size];
    var tight = Blur(foot, scratch, 0.035f);
    var slope = Blur(foot, scratch, 0.115f);
    var shelter = Blur(cover, scratch, 0.27f);
    SelectBankTexels(slope, shelter);
    var bankHeight = scratch; // Neither filter pass reads this buffer again.
    int driftX = Mathf.RoundToInt(0.10f * Mathf.Cos(wind) / dxBank);
    int driftZ = Mathf.RoundToInt(0.10f * Mathf.Sin(wind) / dzBank);
    Parallel.For(0, size, y =>
    {
        for (int x = 0; x < size; ++x)
        {
            int i = Index(x, y);
            float u = (x + 0.5f) / size, v = (y + 0.5f) / size;
            float dry = DryFraction((bankOffset.x + u * bankSize.x) / extent.x,
                (bankOffset.y + v * bankSize.y) / extent.z, ground[i] - seaLevel);

            // Shift the tail downwind. The wave-washed toe retains less sand than the dry side.
            int lee = Index(Mathf.Clamp(x - driftX, 0, size - 1), Mathf.Clamp(y - driftZ, 0, size - 1));
            float drift = shelter[lee];
            float pocket = Noise(u, v, 58, 46, 38);
            float shape = 0.96f + 0.29f * pocket + 0.10f * Noise(u, v, 113, 91, 39);
            float mound = Saturate(0.82f * slope[i] + 0.50f * slope[lee] + 1.15f * drift);
            // On steep banks a high, short ridge makes the shoreline classify sand as a rock wall.
            float gx = (ground[Index(x + 1, y)] - ground[Index(x - 1, y)]) / (2f * dxBank);
            float gz = (ground[Index(x, y + 1)] - ground[Index(x, y - 1)]) / (2f * dzBank);
            float retention = 1f - 0.65f * Smooth(Saturate((gx * gx + gz * gz - 0.15f) / 0.23f));
            float deposit = (0.014f + 0.003f * dry + 0.014f * drift) * mound * shape * retention;

            // Box-filter the matching sand tile to this layer's texel footprint. Preserve
            // the original grain, shell positions and the transition from wet to dry sand.
            float r = 0f, g = 0f, b = 0f, height = 0f, spec = 0f;
            for (int j = 0; j < tilesZ; ++j)
            for (int k = 0; k < tilesX; ++k)
            {
                int p = Index(x * tilesX + k, y * tilesZ + j);
                Color32 a = albedo[p], d = dryAlbedo[p];
                r += a.r + (d.r - a.r) * dry;
                g += a.g + (d.g - a.g) * dry;
                b += a.b + (d.b - a.b) * dry;
                height += relief[p] + (windHeight[p] - relief[p]) * dry;
                spec += masks[p].a + (dryMasks[p].a - masks[p].a) * dry;
            }
            const float norm = 1f / (tilesX * tilesZ);
            bankHeight[i] = height * norm * (1f - 0.60f * mound) + deposit;
            float ao = Saturate(1.11f * tight[i] + 0.51f * slope[i] + 0.30f * shelter[i]);
            // Lighter, wind-sorted fines on the exposed shoulder, stopping at the actual contact.
            float shoulder = Saturate(1.3f * slope[i] + 1.2f * slope[lee] + 1.65f * drift)
                * (1f - Smooth(Saturate(tight[i] * 6f)));
            float fines = 0.106f + 0.096f * pocket + 0.097f * Noise(u, v, 154, 122, 40)
                + 0.059f * Noise(u, v, 373, 297, 41);
            float shade = 1f - 0.52f * ao + shoulder * fines;
            bankColor[i] = new Color32(Channel(r * norm * shade), Channel(g * norm * shade),
                Channel(b * norm * (shade + 0.025f * ao)), 255);
            bankMask[i] = new Color32(0, Channel(245f * (1f - 0.52f * ao)),
                Channel(255f * (0.825f - bankHeight[i] / 0.08f)), Channel(spec * norm));
        }
    });
    Parallel.For(0, size, y =>
    {
        for (int x = 0; x < size; ++x)
        {
            float dx = (bankHeight[Index(x - 1, y)] - bankHeight[Index(x + 1, y)]) / (2f * dxBank);
            float dz = (bankHeight[Index(x, y - 1)] - bankHeight[Index(x, y + 1)]) / (2f * dzBank);
            bankNormal[Index(x, y)] = EncodeNormal(dx, dz);
        }
    });
    return contacts;
}

int rockCount = BuildRockFootSand();

// Batch the source imports so a rebake doesn't rebuild the composite VT for each map.
void Write(string suffix, Color32[] pixels, bool color)
{
    string path = prefix + suffix + ".png";
    var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, !color);
    try
    {
        tex.SetPixels32(pixels);
        tex.Apply(false, false);
        byte[] png = tex.EncodeToPNG();
        if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(png))
            return;
        File.WriteAllBytes(path, png);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
    }
    finally
    {
        UnityEngine.Object.DestroyImmediate(tex);
    }
}

AssetDatabase.StartAssetEditing();
try
{
    Write("BaseColor", albedo, true);
    Write("Normal", normals, false);
    Write("MaskMap", masks, false);
    Write("Wind_BaseColor", dryAlbedo, true);
    Write("Wind_Normal", dryNormals, false);
    Write("Wind_MaskMap", dryMasks, false);
    Write("RockFoot_BaseColor", bankColor, true);
    Write("RockFoot_Normal", bankNormal, false);
    Write("RockFoot_MaskMap", bankMask, false);
}
finally
{
    AssetDatabase.StopAssetEditing();
}

Texture2D Import(string suffix, bool color = false, bool normal = false)
{
    string path = prefix + suffix + ".png";
    var importer = (TextureImporter)AssetImporter.GetAtPath(path);
    var kind = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
    var alpha = color || normal ? TextureImporterAlphaSource.None : TextureImporterAlphaSource.FromInput;
    if (importer.textureType != kind || importer.sRGBTexture != color || importer.alphaSource != alpha ||
        importer.maxTextureSize != size || importer.wrapMode != TextureWrapMode.Repeat || !importer.mipmapEnabled ||
        importer.filterMode != FilterMode.Trilinear || importer.anisoLevel != 8 ||
        importer.textureCompression != TextureImporterCompression.CompressedHQ)
    {
        importer.textureType = kind;
        importer.alphaSource = alpha;
        importer.sRGBTexture = color;
        importer.maxTextureSize = size;
        importer.wrapMode = TextureWrapMode.Repeat;
        importer.mipmapEnabled = true;
        importer.filterMode = FilterMode.Trilinear;
        importer.anisoLevel = 8;
        importer.textureCompression = TextureImporterCompression.CompressedHQ;
        importer.SaveAndReimport();
    }
    var map = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    if (!map || map.width != size || map.height != size)
        throw new InvalidOperationException("Unexpected import for " + path);
    return map;
}

void Bind(TerrainLayer target, string variant)
{
    var diffuse = Import(variant + "BaseColor", color: true);
    var normalMap = Import(variant + "Normal", normal: true);
    var mask = Import(variant + "MaskMap");
    var tile = target == bankLayer ? bankSize : Vector2.one * tileMeters;
    var offset = target == bankLayer ? bankOffset : target.tileOffset;
    float normalScale = target == layer ? 0.82f : 1.0f;
    if (target.diffuseTexture == diffuse && target.normalMapTexture == normalMap && target.maskMapTexture == mask &&
        target.tileSize == tile && target.tileOffset == offset && target.normalScale == normalScale)
        return;
    target.diffuseTexture = diffuse;
    target.normalMapTexture = normalMap;
    target.maskMapTexture = mask;
    target.tileSize = tile;
    target.tileOffset = offset;
    target.normalScale = normalScale;
    EditorUtility.SetDirty(target);
    AssetDatabase.SaveAssetIfDirty(target);
}

Bind(layer, "");
if (!dryLayer)
{
    dryLayer = UnityEngine.Object.Instantiate(layer);
    dryLayer.name = Path.GetFileNameWithoutExtension(dryLayerPath);
    AssetDatabase.CreateAsset(dryLayer, dryLayerPath);
}
Bind(dryLayer, "Wind_");
if (!bankLayer)
{
    bankLayer = UnityEngine.Object.Instantiate(layer);
    bankLayer.name = Path.GetFileNameWithoutExtension(bankLayerPath);
    AssetDatabase.CreateAsset(bankLayer, bankLayerPath);
}
Bind(bankLayer, "RockFoot_");

// Stable long-term swash zone. OceanWetSand still supplies each wave's transient film and moisture.
// Split only coral sand in byte units so repeated bakes cannot dilute the paint or shift other layers.
var painted = data.GetAlphamaps(0, 0, widthMap, heightMap);
var weights = new float[heightMap, widthMap, 6];
bool addLayer = layers.Length < 6;
bool repaint = addLayer;
int bankTexels = 0;
float baseAltitude = source.transform.position.y - seaLevel;
for (int y = 0; y < heightMap; ++y)
for (int x = 0; x < widthMap; ++x)
{
    for (int k = 1; k < 4; ++k)
        weights[y, x, k] = painted[y, x, k];
    int previousDry = layers.Length < 5 ? 0 : Channel(painted[y, x, 4] * 255f);
    int previousBank = addLayer ? 0 : Channel(painted[y, x, 5] * 255f);
    int sand = Channel(painted[y, x, 0] * 255f) + previousDry + previousBank;
    if (sand == 0)
        continue;
    float u = (x + 0.5f) / widthMap, v = (y + 0.5f) / heightMap;
    float altitude = baseAltitude + data.GetInterpolatedHeight(u, v);
    int bank = Mathf.RoundToInt(sand * paintBank[y, x]);
    if (bank > 0)
        ++bankTexels;
    int drySand = Mathf.RoundToInt((sand - bank) * DryFraction(u, v, altitude));
    weights[y, x, 0] = (sand - bank - drySand) / 255f;
    weights[y, x, 4] = drySand / 255f;
    weights[y, x, 5] = bank / 255f;
    repaint |= previousDry != drySand || previousBank != bank;
}
if (bankTexels == 0)
    throw new InvalidOperationException("No painted sand overlaps the rock footprints.");
if (repaint)
{
    if (addLayer)
        data.terrainLayers = layers.Take(4).Append(dryLayer).Append(bankLayer).ToArray();
    data.SetAlphamaps(0, 0, weights);
    EditorUtility.SetDirty(data);
    AssetDatabase.SaveAssetIfDirty(data);
}

var result = rebuild.Invoke(null, new object[] { terrain, false, null });
if (!terrain.HasBakedData || terrain.IsBakedDataOutdated || terrain.Data.GeometryContentHash != geometryHash ||
    terrain.Data.Layers.Count != 6 || terrain.Data.Layers[0].DiffuseTexture != layer.diffuseTexture ||
    terrain.Data.Layers[4].DiffuseTexture != dryLayer.diffuseTexture ||
    terrain.Data.Layers[5].DiffuseTexture != bankLayer.diffuseTexture)
    throw new InvalidOperationException("Verify the island's incremental surface bake.");
SceneView.RepaintAll();
return new { repaint, rockCount, bankTexels, terrain.Data.GeometryContentHash, terrain.Data.SurfaceContentHash,
    rebuiltChunks = result.GetType().GetProperty("RebuiltChunkCount").GetValue(result) };
