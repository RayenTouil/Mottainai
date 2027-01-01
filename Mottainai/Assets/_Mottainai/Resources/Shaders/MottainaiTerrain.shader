Shader "Mottainai/Terrain"
{
    // Baked bank/valley tiles. Vertex colour: R = baked AO/cavity, G = sediment, B = exposed earth/rock, A = forest floor.
    Properties
    {
        _GrassA ("Grass light", Color) = (0.49, 0.76, 0.26, 1)
        _GrassB ("Grass dark", Color) = (0.37, 0.66, 0.2, 1)
        _Forest ("Forest floor", Color) = (0.25, 0.5, 0.24, 1)
        _Sand ("Sediment", Color) = (0.85, 0.74, 0.52, 1)
        _Earth ("Earth", Color) = (0.85, 0.64, 0.39, 1)
        _EarthDark ("Earth wet", Color) = (0.73, 0.52, 0.29, 1)
        _Rock ("Rock", Color) = (0.56, 0.58, 0.61, 1)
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
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_MottainaiNoise); SAMPLER(sampler_MottainaiNoise);
            CBUFFER_START(UnityPerMaterial)
                float4 _GrassA, _GrassB, _Forest, _Sand, _Earth, _EarthDark, _Rock;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; float3 positionWS : TEXCOORD1; half4 color : TEXCOORD2; float fog : TEXCOORD3; };

            Varyings vert (Attributes i)
            {
                Varyings o;
                float3 wp = TransformObjectToWorld(i.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(wp);
                o.normalWS = TransformObjectToWorldNormal(i.normalOS);
                o.positionWS = wp;
                o.color = i.color;
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                float3 p = i.positionWS;
                half4 nz = SAMPLE_TEXTURE2D(_MottainaiNoise, sampler_MottainaiNoise, p.xz * 0.045);
                half4 nf = SAMPLE_TEXTURE2D(_MottainaiNoise, sampler_MottainaiNoise, p.xz * 0.21 + 0.37);
                float breakup = saturate(nz.g * 1.3 - 0.15 + (nf.r - 0.5) * 0.5);
                float3 grass = lerp(_GrassB.rgb, _GrassA.rgb, breakup);
                grass = lerp(grass, _Forest.rgb, saturate(i.color.a * (0.8 + nf.r * 0.5)));
                float3 earth = lerp(_EarthDark.rgb, _Earth.rgb, saturate(p.y * 0.6 + nf.g * 0.4));
                earth = lerp(earth, _Rock.rgb * (0.85 + nf.r * 0.3), saturate((p.y - 4.0) * 0.12));
                float3 c = lerp(grass, earth, saturate(i.color.b * 1.15 + (nf.r - 0.5) * 0.3));
                c = lerp(c, _Sand.rgb * (0.92 + nf.g * 0.16), saturate(i.color.g * 1.1 + (nf.g - 0.5) * 0.25));
                c *= lerp(0.55, 1.0, i.color.r);

                Light l = GetMainLight();
                float3 n = normalize(i.normalWS);
                float toon = smoothstep(-0.05, 0.3, dot(n, l.direction)) * 0.5 + 0.5;
                float3 col = c * (toon * l.color + SampleSH(n) * 0.35);
                return half4(MixFog(col, i.fog), 1);
            }
            ENDHLSL
        }
    }
}
