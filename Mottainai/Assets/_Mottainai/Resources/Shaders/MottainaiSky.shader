Shader "Mottainai/Sky"
{
    // gfx v3 phase 5: CC0 evening HDRI dome (SkyBaker) + analytic sun disc + Rayleigh/Mie haze blended over the horizon.
    Properties { }
    SubShader
    {
        Tags { "RenderType"="Background" "Queue"="Background" "RenderPipeline"="UniversalPipeline" "PreviewType"="Skybox" }
        Pass
        {
            Name "Sky"
            Tags { "LightMode"="UniversalForward" }
            Cull Front
            ZWrite Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/_Mottainai/Shaders/Include/MottainaiAtmosphere.hlsl"

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 dir : TEXCOORD0; };

            Varyings vert (Attributes i)
            {
                Varyings o;
                o.positionCS = TransformWorldToHClip(TransformObjectToWorld(i.positionOS.xyz));
                o.dir = i.positionOS.xyz;
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                float3 d = normalize(i.dir);
                float3 col = d.y >= 0.0 ? MN_SkyLod(d, 0.0)
                                        : MN_SkyLod(normalize(float3(d.x, 0.01, d.z)), 3.0) * lerp(1.0, 0.8, saturate(-d.y * 4.0));
                // Rayleigh (1 + mu^2) brightening + Mie glow of the haze layer, strongest at the horizon
                float mu = dot(d, _MN_SunDirW.xyz);
                float haze = exp(-max(d.y, 0.0) * 14.0) * _MN_SkyRot.w;
                col = lerp(col, MN_Inscatter(d) * (0.94 + 0.06 * (1.0 + mu * mu)), haze);
                // sun disc (removed from the HDRI by the baker) + corona; HDR tiers bloom it, Low clips to white
                float disc = smoothstep(_MN_SunDirW.w - 0.00003, _MN_SunDirW.w + 0.00002, mu);
                col += _MN_SunColW.rgb * (disc * 8.0 + pow(saturate(mu), 900.0) * 0.5 + pow(saturate(mu), 60.0) * 0.08);
                return half4(col, 1);
            }
            ENDHLSL
        }
    }
}
