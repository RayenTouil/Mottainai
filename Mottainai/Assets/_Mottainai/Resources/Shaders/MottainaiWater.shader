Shader "Mottainai/Water"
{
    // gfx v3 phase 4: Gerstner waves shared with the CPU bobbing (MottainaiWater.hlsl), flow-mapped detail normals and
    // foam streaks, depth colour (Beer-Lambert over the refracted riverbed on High/Ultra; baked depth + alpha on Low),
    // riverbed caustics, SSS on crests, foam and shallow edges, sun glints, sky reflection, mirror-lake planar reflection
    // (High half res, Ultra full res) or box-projected lake probe + raft smear (Low); clarity follows the team score.
    Properties
    {
        _Shallow ("Shallow", Color) = (0.247, 0.827, 0.890, 1)
        _Deep ("Deep", Color) = (0.090, 0.549, 0.722, 1)
        _Horizon ("Horizon", Color) = (0.561, 0.902, 0.941, 1)
        _FoamColor ("Foam", Color) = (0.957, 0.984, 1, 1)
        _CausticColor ("Caustic", Color) = (0.812, 0.984, 1, 1)
        _Murky ("Polluted tint", Color) = (0.34, 0.42, 0.27, 1)
        _SssColor ("Subsurface", Color) = (0.32, 0.95, 0.78, 1)
        _RaftRefl ("Raft smear (Low lake)", Color) = (0.95, 0.76, 0.05, 1)
        _Caustics ("Caustics", 2D) = "black" {}
        _DetailA ("Detail normals A (RG)", 2D) = "gray" {}
        _DetailB ("Detail normals B (RG)", 2D) = "gray" {}
        _FoamTex ("Foam (R lace, G streaks, B bubbles)", 2D) = "black" {}
        _HalfWidth ("River half width", Float) = 12
        _Tier ("Tier", Float) = 0
        [HideInInspector] _SrcBlend ("", Float) = 1
        [HideInInspector] _DstBlend ("", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-499" } // after opaques: depth/opaque copies exist, not in after-opaque SSAO
        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite On
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local _ MN_WATER_LOW
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            // fog: MottainaiAtmosphere (per-vertex inscatter), no Unity fog variants
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Assets/_Mottainai/Shaders/Include/MottainaiAtmosphere.hlsl"
            #include "Assets/_Mottainai/Shaders/Include/MottainaiBakedLight.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "Assets/_Mottainai/Shaders/Include/MottainaiWater.hlsl"

            TEXTURE2D(_Caustics); SAMPLER(sampler_Caustics);
            TEXTURE2D(_DetailA); SAMPLER(sampler_DetailA);
            TEXTURE2D(_DetailB); SAMPLER(sampler_DetailB);
            TEXTURE2D(_FoamTex); SAMPLER(sampler_FoamTex);
            TEXTURE2D(_MottainaiFx); SAMPLER(sampler_MottainaiFx);
            TEXTURE2D(_MN_PlanarTex); SAMPLER(sampler_MN_PlanarTex);
            TEXTURECUBE(_MN_LakeCube); SAMPLER(sampler_MN_LakeCube);
            float4 _MottainaiFxRect; // x0, z0, 1/spanX, 1/spanZ (R obstacle foam, G waste dirt, B raft wake, A raft smear)
            float4 _MN_LakeCubePos, _MN_LakeBoxMin, _MN_LakeBoxMax;
            float _MottainaiTier;
            CBUFFER_START(UnityPerMaterial)
                float4 _Shallow, _Deep, _Horizon, _FoamColor, _CausticColor, _Murky, _SssColor, _RaftRefl;
                float _HalfWidth, _Tier, _SrcBlend, _DstBlend;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 rest : TEXCOORD1;      // rest xz (widened world), unwidened x, crest 0..1
                float4 normalJac : TEXCOORD2; // vertex Gerstner normal, jacobian
                float4 screenPos : TEXCOORD3;
                float4 fog : TEXCOORD4;
            };

            Varyings vert (Attributes i)
            {
                Varyings o;
                float3 wp = TransformObjectToWorld(i.positionOS.xyz);
                float xu = wp.x;
                wp = MN_WidenWS(wp);
                float4 fl = MN_FlowSample(xu, wp.z);
                float3 n; float jac;
                float3 d = MN_Gerstner(wp.xz, MN_WaveDamp(fl.z, wp.z), n, jac);
                o.rest = float4(wp.xz, xu, saturate(d.y * 5.0 + 0.5));
                wp += d;
                o.positionWS = wp;
                o.normalJac = float4(n, jac);
                o.positionCS = TransformWorldToHClip(wp);
                o.screenPos = ComputeScreenPos(o.positionCS);
                o.fog = MN_AtmosVS(o.positionWS);
                return o;
            }

            float2 DetailN(TEXTURE2D_PARAM(tex, smp), float2 uv) { return SAMPLE_TEXTURE2D(tex, smp, uv).rg * 2.0 - 1.0; }

            float3 BoxProject(float3 r, float3 p)
            {
                float3 fa = (_MN_LakeBoxMax.xyz - p) / r, fb = (_MN_LakeBoxMin.xyz - p) / r;
                float3 f = max(fa, fb);
                return p + r * min(min(f.x, f.y), f.z) - _MN_LakeCubePos.xyz;
            }

            half4 frag (Varyings i) : SV_Target
            {
                float t = _MN_WaterP.x, clarity = _MN_WaterP.z, murk = 1.0 - clarity;
                float2 rest = i.rest.xy;
                float lakeF = MN_LakeF(rest.y);
                float4 fl = MN_FlowSample(i.rest.z, rest.y);
                float2 flow = fl.xy * (_MN_LakeB.z * lerp(1.0, _MN_LakeB.y, lakeF));
                float bakedDepth = fl.z;
                float turb = fl.w * (1.0 - 0.8 * lakeF);

                float3 posWS = i.positionWS;
                float3 camV = posWS - _WorldSpaceCameraPos;
                float viewLen = length(camV);
                float3 vdir = camV / viewLen;
                float distFade = saturate(viewLen / 90.0);

                // --- waves: per-pixel Gerstner (High/Ultra) or the vertex normal (Low)
                float3 nG; float jac;
            #if defined(MN_WATER_LOW)
                nG = normalize(i.normalJac.xyz); jac = i.normalJac.w;
            #else
                MN_Gerstner(rest, MN_WaveDamp(bakedDepth, rest.y), nG, jac);
            #endif

                // --- detail normals: uniform advection along the river + two-phase flow-map deviation (no shear over time)
                float2 adv = float2(0.0, _MN_WaterP.y);
                const float cycle = 1.5;
                float ph0 = frac(t / cycle), ph1 = frac(t / cycle + 0.5);
                float2 dev = flow - float2(0.0, _MN_FlowRect.w);
                float2 q0 = rest - adv - dev * (ph0 * cycle);
                float2 q1 = rest - adv - dev * (ph1 * cycle);
                float wb = abs(1.0 - 2.0 * ph0);
                const float2x2 rotB = float2x2(0.8, -0.6, 0.6, 0.8);
            #if defined(MN_WATER_LOW)
                q0 = rest - adv; q1 = q0; wb = 0.0;
                float2 dA = DetailN(TEXTURE2D_ARGS(_DetailA, sampler_DetailA), q0 / 5.5);
                float2 dB = DetailN(TEXTURE2D_ARGS(_DetailB, sampler_DetailB), mul(rotB, q0) / 1.8);
            #else
                float2 dA = lerp(DetailN(TEXTURE2D_ARGS(_DetailA, sampler_DetailA), q0 / 5.5), DetailN(TEXTURE2D_ARGS(_DetailA, sampler_DetailA), q1 / 5.5 + 0.5), wb);
                float2 dB = lerp(DetailN(TEXTURE2D_ARGS(_DetailB, sampler_DetailB), mul(rotB, q0) / 1.8), DetailN(TEXTURE2D_ARGS(_DetailB, sampler_DetailB), mul(rotB, q1) / 1.8 + 0.5), wb);
            #endif
                float speedF = saturate(length(flow) / 3.0);
                float2 dn = (dA * 0.55 + dB * 0.35) * (1.0 - 0.75 * lakeF) * (0.75 + 0.5 * speedF) * (1.0 - 0.65 * distFade);
                float3 n = normalize(float3(nG.x + dn.x, nG.y, nG.z + dn.y));

                // --- light
                Light light = GetMainLight(TransformWorldToShadowCoord(posWS));
                light.shadowAttenuation = MN_MixShadow(lerp(light.shadowAttenuation, 1.0, GetMainLightShadowFade(posWS)), MN_Baked(posWS), posWS);
                float shadow = lerp(1.0, light.shadowAttenuation, 0.75);
                float3 L = light.direction, lightC = light.color;
                float3 amb = SampleSH(float3(0, 1, 0));
                float lum = saturate(L.y + 0.15);
                float3 tint = min(lightC * (0.3 + 0.4 * lum) * shadow + amb * 0.55, 1.3);
                float3 sigma = float3(0.42, 0.13, 0.10) * (1.0 + murk * (0.6 * lakeF + 0.25));
                float2 suv = i.screenPos.xy / i.screenPos.w;
                float surfEye = i.screenPos.w;

                // --- water body: absorption + in-scattering over the (refracted) riverbed
            #if defined(MN_WATER_LOW)
                // no scene textures: a virtual sandy bed seen through the same absorption as High/Ultra, the real bed only in the shallows
                float depthV = bakedDepth, contactD = bakedDepth;
                float3 T = exp(-sigma * depthV / max(0.2, -vdir.y));
                float3 inscatter = lerp(lerp(_Shallow.rgb, _Deep.rgb, saturate(depthV / 2.2)), _Murky.rgb, murk * (0.45 * lakeF + 0.12)) * tint;
                float c = SAMPLE_TEXTURE2D(_Caustics, sampler_Caustics, rest / 3.2 - adv / 6.4 + float2(0.03, 0.05) * t).r;
                float3 bed = float3(0.58, 0.52, 0.37) * tint * (1.0 + c * 0.22 * (1.0 - lakeF) * lum);
                float3 body = bed * T + inscatter * (1.0 - T);
                float alpha = lerp(0.25, 1.0, saturate(depthV / 0.9));
            #else
                float sceneEye = LinearEyeDepth(SampleSceneDepth(suv), _ZBufferParams);
                float contactD = max(0.0, sceneEye - surfEye) * (viewLen / surfEye); // path in water: thin shore line even at grazing views
                float2 ruv = suv + dn * (0.045 * saturate(contactD * 1.2) / (1.0 + surfEye * 0.04));
                float sceneEyeR = LinearEyeDepth(SampleSceneDepth(ruv), _ZBufferParams);
                if (sceneEyeR < surfEye) { ruv = suv; sceneEyeR = sceneEye; }
                float pathR = max(0.0, sceneEyeR - surfEye) * (viewLen / surfEye);
                float depthV = pathR * saturate(-vdir.y);
                float3 bg = SampleSceneColor(ruv);
                // caustics on the seen riverbed, fading with depth, calmer on the lake
                float3 bedP = _WorldSpaceCameraPos + vdir * (viewLen + pathR);
                float2 cuv = bedP.xz / 3.2 - adv / 6.4;
                float c1 = SAMPLE_TEXTURE2D(_Caustics, sampler_Caustics, cuv + float2(0.03, 0.05) * t).r;
                float c2 = SAMPLE_TEXTURE2D(_Caustics, sampler_Caustics, cuv * 1.37 + float2(-0.04, 0.02) * t + 0.37).r;
                float3 caus = min(c1, c2).xxx;
                if (_MottainaiTier > 1.5) // Ultra: chromatic split
                {
                    caus.r = min(SAMPLE_TEXTURE2D(_Caustics, sampler_Caustics, cuv + float2(0.03, 0.05) * t + 0.006).r, c2);
                    caus.b = min(SAMPLE_TEXTURE2D(_Caustics, sampler_Caustics, cuv + float2(0.03, 0.05) * t - 0.006).r, c2);
                }
                bg += _CausticColor.rgb * caus * (1.0 * saturate(depthV * 3.0) * exp(-depthV * 0.45) * (1.0 - 0.6 * lakeF) * lum) * lightC * light.shadowAttenuation;
                float3 T = exp(-sigma * pathR);
                float3 inscatter = lerp(lerp(_Shallow.rgb, _Deep.rgb, saturate(depthV / 2.2)), _Murky.rgb, murk * (0.45 * lakeF + 0.12)) * tint;
                float3 body = bg * T + inscatter * (1.0 - T);
            #endif
                body *= lerp(0.62, 1.0, light.shadowAttenuation); // tree / bank shadows read on the water (low sun: direct light alone is weak)

                // --- subsurface: light through crests and shallow edges
                float sssView = pow(saturate(dot(vdir, normalize(L + n * 0.4))), 4.0);
                float sssAmt = sssView * (0.25 + 0.9 * i.rest.w) * (1.0 - 0.5 * lakeF) + (1.0 - saturate(contactD / 0.6)) * 0.25 * saturate(dot(n, L) * 0.5 + 0.5);
                float3 sss = _SssColor.rgb * lightC * (sssAmt * 0.55 * shadow);

                // --- reflection: sky everywhere, the mirror lake on top (planar on High/Ultra, probe on Low)
                float3 R = reflect(vdir, n);
                R.y = abs(R.y);
                float3 env = GlossyEnvironmentReflection(R, posWS, 0.07, 1.0, suv);
                float NdotV = saturate(dot(n, -vdir));
                float F = 0.02 + 0.98 * pow(1.0 - NdotV, 5.0);
            #if defined(MN_WATER_LOW)
                if (_MN_LakeB.w > 0.5 && lakeF > 0.001)
                    env = lerp(env, SAMPLE_TEXTURECUBE_LOD(_MN_LakeCube, sampler_MN_LakeCube, BoxProject(R, posWS), 1.0).rgb, lakeF);
            #else
                if (_MN_WaterP.w > 0.5 && lakeF > 0.001)
                {
                    float2 puv = float2(1.0 - suv.x, suv.y) + n.xz * lerp(0.06, 0.015, clarity);
                    env = lerp(env, SAMPLE_TEXTURE2D_LOD(_MN_PlanarTex, sampler_MN_PlanarTex, puv, 0).rgb, lakeF);
                }
            #endif
                float refl = lerp(F, max(F, 0.1 + 0.6 * lerp(0.35, 1.0, clarity)), lakeF) * lerp(0.7, 1.0, light.shadowAttenuation); // shadowed water: less specular
                float3 col = lerp(body, env, refl);

                // --- sun glints (GGX on the detail normal)
                float3 H = normalize(L - vdir);
                float NdotH = saturate(dot(n, H));
                float a2 = lerp(0.045, 0.022, lakeF); a2 *= a2;
                float dd = NdotH * NdotH * (a2 - 1.0) + 1.0;
                float FH = 0.02 + 0.98 * pow(1.0 - saturate(dot(H, -vdir)), 5.0);
                col += min(lightC * (a2 / (PI * dd * dd) * FH * 0.25 * saturate(dot(n, L)) * light.shadowAttenuation), 8.0);
                col += sss;

                // --- foam: shore/contact lace, flow streaks, crest whitecaps, obstacle collars + raft wake (effects map)
                float2 fxuv = (rest - _MottainaiFxRect.xy) * _MottainaiFxRect.zw;
                float inside = step(0.0, fxuv.x) * step(fxuv.x, 1.0) * step(0.0, fxuv.y) * step(fxuv.y, 1.0);
                float4 fx = SAMPLE_TEXTURE2D(_MottainaiFx, sampler_MottainaiFx, fxuv) * inside;
                float3 f = SAMPLE_TEXTURE2D(_FoamTex, sampler_FoamTex, q0 / 2.2).rgb;
                float2 sk = float2(1.0 / 1.3, 1.0 / 7.0); // streaks stretched along the river
                float sn = SAMPLE_TEXTURE2D(_FoamTex, sampler_FoamTex, q0 * sk).g;
            #if !defined(MN_WATER_LOW)
                f = lerp(f, SAMPLE_TEXTURE2D(_FoamTex, sampler_FoamTex, q1 / 2.2 + 0.5).rgb, wb);
                sn = lerp(sn, SAMPLE_TEXTURE2D(_FoamTex, sampler_FoamTex, q1 * sk + 0.5).g, wb);
            #endif
                float lap = 0.42 + 0.14 * sin(t * 1.4 + rest.y * 0.35 + rest.x * 0.2);
                float shore = 1.0 - smoothstep(0.0, lap, contactD);
                float shoreFoam = smoothstep(0.2, 0.6, f.r * 0.8 + shore * 0.9 - 0.25) * shore;
                float streaks = smoothstep(0.58, 0.82, sn) * saturate(turb * 1.4) * (1.0 - 0.5 * distFade);
                float crestFoam = smoothstep(0.86, 0.62, jac) * f.b * (1.0 - lakeF) * 0.8;
                float fxFoam = max(fx.r * 0.75, fx.b * 0.85) * smoothstep(0.25, 0.6, f.r + max(fx.r, fx.b) * 0.45);
                float foam = saturate(max(max(shoreFoam, streaks * 0.85), max(crestFoam, fxFoam))) * lerp(1.0, 0.55, lakeF);
                float3 foamC = _FoamColor.rgb * (lightC * shadow * (0.45 + 0.55 * saturate(dot(n, L) * 0.5 + 0.5)) + amb * 0.55)
                             + _SssColor.rgb * lightC * (pow(saturate(dot(vdir, L)), 3.0) * 0.35);
                col = lerp(col, _Murky.rgb * tint, fx.g * 0.35 * (1.0 - 0.7 * clarity)); // oily halo around waste
            #if defined(MN_WATER_LOW)
                col = lerp(col, _RaftRefl.rgb * tint, fx.a * lakeF * 0.55);             // fake raft reflection
            #endif
                col = lerp(col, foamC, foam);
                col = MN_ApplyAtmos(col, i.fog);
            #if defined(MN_WATER_LOW)
                return half4(col, max(alpha, max(refl, foam)));
            #else
                return half4(col, 1.0);
            #endif
            }
            ENDHLSL
        }
    }
}
