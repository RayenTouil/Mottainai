Shader "Mottainai/Toon"
{
    // gfx v3 phase 3: stylized PBR surface for GameObject parts (raft, crew, waste, obstacles, power-ups).
    // _Surface = preset index (MaterialLibrary.Surf): CC0 texture set, roughness, metallic, wetness, subsurface.
    // Texture detail is triplanar in scaled object space, so moving/rotating objects keep their texture.
    Properties
    {
        _BaseColor ("Color", Color) = (1,1,1,1)
        _BaseMap ("Texture", 2D) = "white" {}
        _Emission ("Emission", Range(0, 2)) = 0
        _Surface ("Surface preset", Float) = 8
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _BaseMap_ST;
            float _Emission;
            float _Surface;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP // Forward+ (High/Ultra): sky reflection + lights come from the cluster path
            #pragma multi_compile_instancing
            // fog: MottainaiAtmosphere (per-vertex inscatter), no Unity fog variants
            #define MN_BAKED_RECEIVER 0.0 // baked forest shadow (no ground AO on props)
            #include "Assets/_Mottainai/Shaders/Include/MottainaiPBR.hlsl"

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 posS : TEXCOORD1;
                float3 nS : TEXCOORD2;
                float2 uv : TEXCOORD3;
                float4 fog : TEXCOORD4;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert (Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float3 scale = MN_ObjectScale();
                o.positionWS = TransformObjectToWorld(i.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.posS = i.positionOS.xyz * scale;
                o.nS = i.normalOS / scale;
                o.uv = TRANSFORM_TEX(i.uv, _BaseMap);
                o.fog = MN_AtmosVS(o.positionWS);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                float3 dpx = ddx(i.posS), dpy = ddy(i.posS);
                float3 nS = normalize(i.nS);
                float3 palette = _BaseColor.rgb * SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).rgb;
                MNSurf s = MN_EvalSurface((int)_Surface, palette, i.posS, dpx, dpy, nS, i.positionWS.y);
                float3 nW = MN_ScaledToWorldNormal(s.normal, MN_ObjectScale());
                InputData d = MN_Input(i.positionWS, i.positionCS, nW, i.fog);
                return MN_Shade(d, s, i.fog, palette * _Emission);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On ZTest LEqual ColorMask 0
            HLSLPROGRAM
            #pragma vertex MN_ShadowVert
            #pragma fragment MN_DepthFrag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Assets/_Mottainai/Shaders/Include/MottainaiPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma vertex MN_DepthVert
            #pragma fragment MN_DepthFrag
            #pragma multi_compile_instancing
            #include "Assets/_Mottainai/Shaders/Include/MottainaiPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormals" }
            ZWrite On
            HLSLPROGRAM
            #pragma vertex MN_DepthVert
            #pragma fragment MN_DepthNormalsFrag
            #pragma multi_compile_instancing
            #include "Assets/_Mottainai/Shaders/Include/MottainaiPasses.hlsl"
            ENDHLSL
        }
    }
}
