#ifndef VIVIDRP_SLAB_IDE_CONTRACT_INCLUDED
#define VIVIDRP_SLAB_IDE_CONTRACT_INCLUDED

// IDE-only HLSL contract header for *.slab.shader files.
// During Slab assembly (VividSlabShaderAssembler), the outer SubShader { HLSLINCLUDE ... ENDHLSL }
// wrapper containing this include is replaced by the @vivid-base template SubShader, and each
// compilation target (Raster / VisibilityRaster / GPUDriven Compute) injects its own target macro,
// headers, and reflected parameter/texture accessors.
// When opened directly in an IDE (Rider, Visual Studio, VS Code), none of the target macros are
// defined, so this header provides complete HLSL symbol visibility, macro expansion, and navigation.
#if !defined(VIVID_SLAB_TARGET_RASTER) && !defined(VIVID_SLAB_TARGET_GPUDRIVEN_COMPUTE) && !defined(VIVID_SLAB_TARGET_VISIBILITY_RASTER)
#define VIVID_SLAB_TARGET_RASTER 1

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
#ifndef VIVIDRP_STANDARD_LIT_TO_OPENPBR_SUBSTRATE_ONLY
#define VIVIDRP_STANDARD_LIT_TO_OPENPBR_SUBSTRATE_ONLY 1
#endif
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividStandardLitToOpenPBR.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSlabSurfaceContract.hlsl"

#ifndef VIVID_SLAB_PARAM
#define VIVID_SLAB_PARAM(ctx, propName) (propName)
#endif

#ifndef VIVID_SLAB_SAMPLE_TEX2D
#define VIVID_SLAB_SAMPLE_TEX2D(ctx, texName, uv) SAMPLE_TEXTURE2D(texName, sampler##texName, (uv))
#endif

#ifndef VIVID_SLAB_SAMPLE_TEX2D_GRAD
#define VIVID_SLAB_SAMPLE_TEX2D_GRAD(ctx, texName, uv, ddxUv, ddyUv) SAMPLE_TEXTURE2D_GRAD(texName, sampler##texName, (uv), (ddxUv), (ddyUv))
#endif

#ifndef VIVID_SLAB_SAMPLE_TEX2D_LOD
#define VIVID_SLAB_SAMPLE_TEX2D_LOD(ctx, texName, uv, lod) SAMPLE_TEXTURE2D_LOD(texName, sampler##texName, (uv), (lod))
#endif

#ifndef VIVID_SLAB_TEX_CACHE_DECL
#define VIVID_SLAB_TEX_CACHE_DECL(cacheName) uint cacheName = 0u
#endif

#ifndef VIVID_SLAB_SAMPLE_TEX2D_CACHED
#define VIVID_SLAB_SAMPLE_TEX2D_CACHED(ctx, cacheName, texName, uv) VIVID_SLAB_SAMPLE_TEX2D(ctx, texName, uv)
#endif

#ifndef VIVID_SLAB_SAMPLE_TEX2D_TRIPLET
#define VIVID_SLAB_SAMPLE_TEX2D_TRIPLET(ctx, tex0, uv0, out0, tex1, uv1, out1, tex2, uv2, out2) \
    do { \
        out0 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex0, uv0); \
        out1 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex1, uv1); \
        out2 = VIVID_SLAB_SAMPLE_TEX2D(ctx, tex2, uv2); \
    } while (0)
#endif

#endif // !VIVID_SLAB_TARGET_*

#endif // VIVIDRP_SLAB_IDE_CONTRACT_INCLUDED
