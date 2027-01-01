Shader "Mottainai/Foliage"
{
    // Vertex-coloured instanced scenery (trees, reeds, grass, rocks, bank kit). Vertex alpha = wind sway weight.
    // Per-instance variation and gusts come from the instance origin through the shared noise library.
    Properties
    {
        _Wind ("Wind", Range(0, 2)) = 1
        _Variation ("Colour variation", Range(0, 0.4)) = 0.14
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Assets/_Mottainai/Shaders/Include/MottainaiNoise.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Wind;
                float _Variation;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float4 color : COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; float3 positionWS : TEXCOORD1; half4 color : TEXCOORD2; float fog : TEXCOORD3; UNITY_VERTEX_INPUT_INSTANCE_ID };

            Varyings vert (Attributes i)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                float3 origin = float3(UNITY_MATRIX_M._m03, UNITY_MATRIX_M._m13, UNITY_MATRIX_M._m23);
                float h = MN_Hash01(MN_Hash2(int2(floor(origin.xz * 4.0)), 7u));
                float3 wp = TransformObjectToWorld(i.positionOS.xyz);
                float t = _Time.y;
                float gust = MN_Perlin(origin.xz * 0.04 + float2(t * 0.35, t * 0.1), 3u) * 0.5 + 0.5;
                float sway = i.color.a * _Wind * (0.05 + 0.09 * gust);
                wp.xz += float2(sin(t * 1.7 + h * 6.283), cos(t * 1.3 + h * 6.283) * 0.6) * sway;
                o.positionCS = TransformWorldToHClip(wp);
                o.normalWS = TransformObjectToWorldNormal(i.normalOS);
                o.positionWS = wp;
                float v = (h - 0.5) * 2.0 * _Variation;
                o.color = half4(i.color.rgb * float3(1.0 + v * 0.6, 1.0 + v * 0.25, 1.0 - v * 0.3) * (1.0 + v * 0.3), 1);
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                Light l = GetMainLight();
                float3 n = normalize(i.normalWS);
                float toon = smoothstep(-0.05, 0.2, dot(n, l.direction)) * 0.5 + 0.5;
                float3 v = normalize(GetWorldSpaceViewDir(i.positionWS));
                float rim = pow(1.0 - saturate(dot(n, v)), 3.0) * 0.18;
                float3 c = i.color.rgb;
                float3 col = c * (toon * l.color + SampleSH(n) * 0.35) + rim * c;
                return half4(MixFog(col, i.fog), 1);
            }
            ENDHLSL
        }
    }
}
