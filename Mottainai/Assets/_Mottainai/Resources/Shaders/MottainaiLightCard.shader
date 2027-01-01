// gfx v3 phase 5 Low-tier light-ray cards (LightCards.cs): additive beams along the sun direction, camera-facing around
// the beam axis, soft across and along, faded when seen end-on and by the atmosphere.
Shader "Mottainai/LightCard"
{
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+10" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            Blend One One
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/_Mottainai/Shaders/Include/MottainaiAtmosphere.hlsl"

            struct A { float3 positionOS : POSITION; float2 uv : TEXCOORD0; float4 beam : TEXCOORD1; };
            struct V { float4 positionCS : SV_POSITION; float3 uv : TEXCOORD0; };

            V vert(A i)
            {
                V o;
                float3 axis = -_MN_SunDirW.xyz;
                float3 start = TransformObjectToWorld(i.positionOS);
                float3 p0 = start + axis * (i.uv.y * i.beam.x);
                float3 toCam = normalize(_WorldSpaceCameraPos - p0);
                float3 side = normalize(cross(axis, toCam));
                float3 p = p0 + side * (i.uv.x * i.beam.y * lerp(0.7, 1.35, i.uv.y));
                o.positionCS = TransformWorldToHClip(p);
                float facing = saturate(1.0 - abs(dot(toCam, axis)));
                float flicker = 0.85 + 0.15 * sin(_Time.y * 0.6 + i.beam.w * 6.283);
                float4 atm = MN_AtmosVS(p);
                o.uv = float3(i.uv, i.beam.z * facing * flicker * (1.0 - saturate(atm.a)));
                return o;
            }

            half4 frag(V i) : SV_Target
            {
                float u = i.uv.x, v = i.uv.y;
                float across = (1.0 - u * u); across *= across;
                float along = smoothstep(0.0, 0.18, v) * (1.0 - smoothstep(0.5, 1.0, v));
                return half4(_MN_SunColW.rgb * (0.2 * across * along * i.uv.z), 0);
            }
            ENDHLSL
        }
    }
}
