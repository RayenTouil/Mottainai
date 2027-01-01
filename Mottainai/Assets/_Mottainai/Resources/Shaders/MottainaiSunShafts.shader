// gfx v3 phase 5 sun shafts (SunShaftsFeature). Ultra: quarter-res raymarch of the main-light shadow map through a height
// fog + bilateral (depth-aware) upsample. High: screen-space shafts (sky mask radially blurred toward the sun).
// All composites are additive onto the camera colour before post-processing.
Shader "Hidden/Mottainai/SunShafts"
{
    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
    #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Random.hlsl"

    TEXTURE2D_X_FLOAT(_CameraDepthTexture);
    TEXTURE2D(_MN_ShaftTex); SAMPLER(sampler_MN_ShaftTex);
    float4 _MN_ShaftTex_TexelSize;
    float4 _MN_SunDirW;   // towards the sun
    float4 _MN_SunColW;   // rgb colour * intensity
    float4 _MN_Shaft;     // x density, y height falloff, z max distance, w intensity
    float4 _MN_ShaftB;    // x HG g, y steps, z frame index, w view fade (SS: sun towards camera)

    float RawDepth(float2 uv) { return SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_PointClamp, uv, 0).r; }
    bool IsSky(float raw)
    {
    #if UNITY_REVERSED_Z
        return raw < 1e-6;
    #else
        return raw > 1.0 - 1e-6;
    #endif
    }
    float HG(float mu, float g) { float g2 = g * g; return (1.0 - g2) / (4.0 * PI * pow(max(1e-4, 1.0 + g2 - 2.0 * g * mu), 1.5)); }

    half ShadowAt(float3 p)
    {
        half ci = ComputeCascadeIndex(p);
        float4 sc = mul(_MainLightWorldToShadow[ci], float4(p, 1.0));
        if (BEYOND_SHADOW_FAR(sc)) return 1.0; // beyond the last cascade URP's no-op matrix lands here
        return SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture, sampler_LinearClampCompare, sc.xyz);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off

        Pass // 0: volumetric raymarch (quarter res): rgb inscatter, a linear eye depth
        {
            Name "VolumetricMarch"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(Varyings i) : SV_Target
            {
                float2 uv = i.texcoord;
                float raw = RawDepth(uv);
                float3 wp = ComputeWorldSpacePosition(uv, raw, UNITY_MATRIX_I_VP);
                float3 ro = _WorldSpaceCameraPos, rd = wp - ro;
                float len = length(rd); rd /= max(len, 1e-4);
                float eye = IsSky(raw) ? 1e4 : LinearEyeDepth(raw, _ZBufferParams);
                float L = min(IsSky(raw) ? _MN_Shaft.z : len, _MN_Shaft.z);
                int n = (int)_MN_ShaftB.y;
                float dt = L / n;
                float jit = InterleavedGradientNoise(i.positionCS.xy, (int)_MN_ShaftB.z);
                float acc = 0.0;
                for (int k = 0; k < n; k++)
                {
                    float3 p = ro + rd * ((k + jit) * dt);
                    float dens = exp(-max(p.y, 0.0) * _MN_Shaft.y);
                    acc += dens * ShadowAt(p);
                }
                float mu = dot(rd, _MN_SunDirW.xyz);
                float phase = lerp(0.08, HG(mu, _MN_ShaftB.x), 0.75);
                float3 c = _MN_SunColW.rgb * (acc * dt * _MN_Shaft.x * phase * _MN_Shaft.w);
                return float4(c, eye);
            }
            ENDHLSL
        }

        Pass // 1: bilateral upsample + additive composite
        {
            Name "VolumetricComposite"
            Blend One One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(Varyings i) : SV_Target
            {
                float2 uv = i.texcoord;
                float raw = RawDepth(uv);
                float z = IsSky(raw) ? 1e4 : LinearEyeDepth(raw, _ZBufferParams);
                float2 ts = _MN_ShaftTex_TexelSize.xy;
                float2 p = uv / ts - 0.5, f = frac(p);
                float2 b = (floor(p) + 0.5) * ts;
                float4 s00 = SAMPLE_TEXTURE2D_LOD(_MN_ShaftTex, sampler_PointClamp, b, 0);
                float4 s10 = SAMPLE_TEXTURE2D_LOD(_MN_ShaftTex, sampler_PointClamp, b + float2(ts.x, 0), 0);
                float4 s01 = SAMPLE_TEXTURE2D_LOD(_MN_ShaftTex, sampler_PointClamp, b + float2(0, ts.y), 0);
                float4 s11 = SAMPLE_TEXTURE2D_LOD(_MN_ShaftTex, sampler_PointClamp, b + ts, 0);
                float4 w = float4((1 - f.x) * (1 - f.y), f.x * (1 - f.y), (1 - f.x) * f.y, f.x * f.y);
                float tol = 0.08 * min(z, 200.0) + 0.05;
                w *= 1.0 / (1e-3 + abs(float4(s00.a, s10.a, s01.a, s11.a) - z) / tol);
                float3 c = (s00.rgb * w.x + s10.rgb * w.y + s01.rgb * w.z + s11.rgb * w.w) / max(dot(w, 1.0), 1e-4);
                return float4(c, 0);
            }
            ENDHLSL
        }

        Pass // 2: screen-space mask (quarter res): sky seen between the trees, weighted by the sun glow
        {
            Name "ScreenMask"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(Varyings i) : SV_Target
            {
                float2 uv = i.texcoord;
                float raw = RawDepth(uv);
                if (!IsSky(raw)) return 0;
                float3 v = normalize(ComputeWorldSpacePosition(uv, 0.5, UNITY_MATRIX_I_VP) - _WorldSpaceCameraPos);
                float mu = saturate(dot(v, _MN_SunDirW.xyz));
                return float4(_MN_SunColW.rgb * (pow(mu, 24.0) * 0.5 + pow(mu, 180.0) * 1.5), 1);
            }
            ENDHLSL
        }

        Pass // 3: radial blur toward the sun's screen position
        {
            Name "ScreenRadial"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(Varyings i) : SV_Target
            {
                float2 uv = i.texcoord;
                float2 sun = ComputeNormalizedDeviceCoordinates(_WorldSpaceCameraPos + _MN_SunDirW.xyz * 1000.0, UNITY_MATRIX_VP);
                const int N = 28;
                float2 d = (sun - uv) * (0.9 / N);
                float jit = InterleavedGradientNoise(i.positionCS.xy, (int)_MN_ShaftB.z);
                float2 p = uv + d * jit;
                float3 acc = 0; float wgt = 1.0;
                for (int k = 0; k < N; k++)
                {
                    acc += SAMPLE_TEXTURE2D_LOD(_MN_ShaftTex, sampler_LinearClamp, p, 0).rgb * wgt;
                    wgt *= 0.955; p += d;
                }
                return float4(acc / N, 1);
            }
            ENDHLSL
        }

        Pass // 4: screen-space composite (additive, bilinear upsample)
        {
            Name "ScreenComposite"
            Blend One One
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(Varyings i) : SV_Target
            {
                float3 c = SAMPLE_TEXTURE2D_LOD(_MN_ShaftTex, sampler_LinearClamp, i.texcoord, 0).rgb;
                return float4(c * _MN_Shaft.w * _MN_ShaftB.w, 0);
            }
            ENDHLSL
        }
    }
}
