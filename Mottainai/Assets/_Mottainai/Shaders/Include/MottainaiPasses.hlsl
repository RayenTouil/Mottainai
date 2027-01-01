// ShadowCaster / DepthOnly / DepthNormals for the gfx v3 opaque shaders (needed by soft shadows, SSAO, depth texture).
// Define MN_DEFORM_WS(positionWS, color) before including to displace vertices the same way as the forward pass.
#ifndef MOTTAINAI_PASSES_INCLUDED
#define MOTTAINAI_PASSES_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
#if defined(LOD_FADE_CROSSFADE)
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
#endif

#ifndef MN_DEFORM_WS
    #define MN_DEFORM_WS(p, c) (p)
#endif

float3 _LightDirection;
float3 _LightPosition;

struct MNDepthAttributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float4 color : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
struct MNDepthVaryings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };

MNDepthVaryings MN_DepthVert(MNDepthAttributes i)
{
    MNDepthVaryings o;
    UNITY_SETUP_INSTANCE_ID(i);
    UNITY_TRANSFER_INSTANCE_ID(i, o);
    float3 wp = TransformObjectToWorld(i.positionOS.xyz);
    wp = MN_DEFORM_WS(wp, i.color);
    o.normalWS = TransformObjectToWorldNormal(i.normalOS);
    o.positionCS = TransformWorldToHClip(wp);
    return o;
}

MNDepthVaryings MN_ShadowVert(MNDepthAttributes i)
{
    MNDepthVaryings o;
    UNITY_SETUP_INSTANCE_ID(i);
    UNITY_TRANSFER_INSTANCE_ID(i, o);
    float3 wp = TransformObjectToWorld(i.positionOS.xyz);
    wp = MN_DEFORM_WS(wp, i.color);
    float3 n = TransformObjectToWorldNormal(i.normalOS);
#if _CASTING_PUNCTUAL_LIGHT_SHADOW
    float3 ld = normalize(_LightPosition - wp);
#else
    float3 ld = _LightDirection;
#endif
    o.positionCS = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(wp, n, ld)));
    o.normalWS = n;
    return o;
}

half4 MN_DepthFrag(MNDepthVaryings i) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(i);
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(i.positionCS);
#endif
    return 0;
}

half4 MN_DepthNormalsFrag(MNDepthVaryings i) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(i);
#if defined(LOD_FADE_CROSSFADE)
    LODFadeCrossFade(i.positionCS);
#endif
    return half4(NormalizeNormalPerPixel(i.normalWS), 0.0);
}

#endif
