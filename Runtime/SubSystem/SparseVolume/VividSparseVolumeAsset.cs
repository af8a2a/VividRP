using System;
using System.IO;
using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Metadata asset referencing a companion <c>.vividsvt</c> streaming sparse volume sequence
    /// (baked from OpenVDB <c>.vdb</c> sequences, <see cref="VividFluidSmokeVolume"/>, or procedural generators).
    /// </summary>
    [CreateAssetMenu(fileName = "NewSparseVolume", menuName = "VividRP/Fluid Smoke/Sparse Volume Asset (SVT)")]
    public sealed class VividSparseVolumeAsset : ScriptableObject
    {
        [Header("Stream Source")]
        [Tooltip("Project-relative path to the companion .vividsvt binary stream (e.g. Assets/... or Packages/com.vivid.render-pipelines/...).")]
        public string streamAssetPath = string.Empty;

        [Header("Baked Sequence Metadata")]
        [Min(1)]
        public int frameCount = 1;

        [Min(1.0f)]
        public float frameRate = 24.0f;

        public Vector3Int volumeResolution = new Vector3Int(64, 64, 64);

        public Vector3Int pageTableResolution = new Vector3Int(4, 4, 4);

        [Min(1)]
        [Tooltip("Number of 3D sparse mip levels baked into the .vividsvt stream (Mip 0 = full resolution).")]
        public int mipLevelCount = 1;

        [Tooltip("Full world-space bounding box dimensions (meters) baked from OpenVDB / FluidSmoke.")]
        public Vector3 boundsSizeMeters = new Vector3(6.0f, 6.0f, 6.0f);

        public int maxActiveBricksPerFrame;

        public long totalDiskBytes;

        public float averageOccupancyRatio;

        public string sourceDescription = string.Empty;

        public bool HasValidStream => !string.IsNullOrEmpty(streamAssetPath) && frameCount > 0 && pageTableResolution.x > 0;

        /// <summary>
        /// Resolves <see cref="streamAssetPath"/> to an absolute OS filesystem path for random-access streaming I/O.
        /// </summary>
        public string ResolveStreamFullPath()
        {
            if (string.IsNullOrEmpty(streamAssetPath))
                return null;

            if (Path.IsPathRooted(streamAssetPath))
                return streamAssetPath;

            var normalized = streamAssetPath.Replace('\\', '/');
            var projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
            if (string.IsNullOrEmpty(projectRoot))
                return null;

            if (normalized.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
#if UNITY_EDITOR
                var pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(normalized);
                if (pkgInfo != null && !string.IsNullOrEmpty(pkgInfo.resolvedPath))
                {
                    var prefix = "Packages/" + pkgInfo.name + "/";
                    if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var rel = normalized.Substring(prefix.Length);
                        return Path.Combine(pkgInfo.resolvedPath, rel);
                    }
                }
#endif
                return Path.GetFullPath(normalized);
            }

            return Path.Combine(projectRoot, normalized);
        }
    }
}
