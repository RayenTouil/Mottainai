Shader "Mottainai/Foliage"
{
    // Vertex-coloured instanced scenery (trees, reeds, grass, rocks, bank kit). Vertex alpha = wind sway weight,
    // uv0.x = surface preset (MaterialLibrary.Surf): leaves/reeds get subsurface, trunks bark, rocks wet rock, kit wood/paint.
    // Per-instance variation and gusts come from the instance origin through the shared noise library.
    Properties
    {
        _Wind ("Wind", Range(0, 2)) = 1
        _Variation ("Colour variation", Range(0, 0.4)) = 0.14
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Assets/_Mottainai/Shaders/Include/MottainaiNoise.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float _Wind;
            float _Variation;
        CBUFFER_END

        float3 FoliageOrigin() { return float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23); }
        float FoliageHash(float3 origin) { return MN_Hash01(MN_Hash2(int2(floor(origin.xz * 4.0)), 7u)); }

        float3 FoliageWind(float3 wp, float4 color)
        {
            float3 origin = FoliageOrigin();
            float h = FoliageHash(origin);
            float t = _Time.y;
            float gust = MN_Perlin(origin.xz * 0.04 + float2(t * 0.35, t * 0.1), 3u) * 0.5 + 0.5;
            float sway = color.a * _Wind * (0.05 + 0.09 * gust);
            wp.xz += float2(sin(t * 1.7 + h * 6.283), cos(t * 1.3 + h * 6.283) * 0.6) * sway;
            return wp;
        }
        #define MN_DEFORM_WS(p, c) FoliageWind(p, c)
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
            #include "Assets/_Mottainai/Shaders/Include/MottainaiPBR.hlsl"

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float4 color : COLOR; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 posS : TEXCOORD1;
                float3 nS : TEXCOORD2;
                half3 color : TEXCOORD3;
                nointerpolation float surf : TEXCOORD4;
                float4 fog : TEXCOORD5;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert (Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float3 origin = FoliageOrigin();
                float h = FoliageHash(origin);
                float3 wp = FoliageWind(TransformObjectToWorld(i.positionOS.xyz), i.color);
                o.positionWS = wp;
                o.positionCS = TransformWorldToHClip(wp);
                float3 scale = MN_ObjectScale();
                o.posS = i.positionOS.xyz * scale + origin * 0.37; // instances do not share texture phase
                o.nS = i.normalOS / scale;
                float v = (h - 0.5) * 2.0 * _Variation;
                o.color = i.color.rgb * float3(1.0 + v * 0.6, 1.0 + v * 0.25, 1.0 - v * 0.3) * (1.0 + v * 0.3);
                o.surf = i.uv.x;
                o.fog = MN_AtmosVS(o.positionWS);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                float3 dpx = ddx(i.posS), dpy = ddy(i.posS);
                float3 nS = normalize(i.nS);
                MNSurf s = MN_EvalSurface((int)(i.surf + 0.5), i.color, i.posS, dpx, dpy, nS, i.positionWS.y);
                float3 nW = MN_ScaledToWorldNormal(s.normal, MN_ObjectScale());
                InputData d = MN_Input(i.positionWS, i.positionCS, nW, i.fog);
                return MN_Shade(d, s, i.fog, 0);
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
