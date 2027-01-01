Shader "Mottainai/Terrain"
{
    // Baked bank/valley tiles. Vertex colour: R = baked AO/cavity, G = sediment, B = exposed earth/rock, A = forest floor.
    // gfx v3 phase 3: 4 CC0 layers (grass, earth, sand, rock) from the terrain texture array, world space (tiles are
    // mirrored), height-blended with each layer's height map, palette-tinted, wet + glossy just above the waterline.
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

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Assets/_Mottainai/Shaders/Include/MottainaiWater.hlsl"
        #define MN_DEFORM_WS(p, c) MN_WidenWS(p) // phase 4: banks open into the mirror lake (all passes)
        CBUFFER_START(UnityPerMaterial)
            float4 _GrassA, _GrassB, _Forest, _Sand, _Earth, _EarthDark, _Rock;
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
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            // fog: MottainaiAtmosphere (per-vertex inscatter), no Unity fog variants
            #define MN_BAKED_RECEIVER 1.0 // baked forest shadow + AO
            #include "Assets/_Mottainai/Shaders/Include/MottainaiPBR.hlsl"
            #if defined(LOD_FADE_CROSSFADE)
                #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/LODCrossFade.hlsl"
            #endif

            // surface presets used for the 4 layers (MaterialLibrary.Surf)
            #define SURF_GRASS 16
            #define SURF_EARTH 17
            #define SURF_SAND 18
            #define SURF_ROCK 2

            TEXTURE2D(_MottainaiNoise); SAMPLER(sampler_MottainaiNoise);

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; float3 positionWS : TEXCOORD1; half4 color : TEXCOORD2; float4 fog : TEXCOORD3; };

            Varyings vert (Attributes i)
            {
                Varyings o;
                float3 wp = MN_WidenWS(TransformObjectToWorld(i.positionOS.xyz));
                o.positionCS = TransformWorldToHClip(wp);
                o.normalWS = TransformObjectToWorldNormal(i.normalOS);
                o.positionWS = wp;
                o.color = i.color;
                o.fog = MN_AtmosVS(o.positionWS);
                return o;
            }

            void Tri(int id, float3 p, float3 dpx, float3 dpy, float3 n, out float3 alb, out float3 nw, out float4 mk)
            {
                float4 A = _MN_SurfA[id];
                MN_Triplanar(2, A.y, p * A.z, dpx * A.z, dpy * A.z, n, _MN_SurfB[id].w, alb, nw, mk);
            }

            // top-down sample of one layer on flat ground (1 fetch per map), triplanar on steep faces (no stretching)
            void Planar(int id, float3 p, float3 dpx, float3 dpy, float3 n, out float3 alb, out float3 nw, out float4 mk)
            {
                [branch] if (n.y < 0.75) { Tri(id, p, dpx, dpy, n, alb, nw, mk); return; }
                float4 A = _MN_SurfA[id];
                float2 uv = p.xz * A.z, gx = dpx.xz * A.z, gy = dpy.xz * A.z;
                half4 a, t, m;
                MN_FETCH(Terrain, uv, A.y, gx, gy, a, t, m)
                float3 tn = MN_NormalRG(t, _MN_SurfB[id].w);
                nw = normalize(float3(tn.x + n.x, abs(tn.z) * n.y, tn.y + n.z));
                alb = a.rgb; mk = m;
            }

            half4 frag (Varyings i) : SV_Target
            {
            #if defined(LOD_FADE_CROSSFADE)
                LODFadeCrossFade(i.positionCS);
            #endif
                float3 p = i.positionWS;
                float3 dpx = ddx(p), dpy = ddy(p);
                float3 n = normalize(i.normalWS);
                half4 nz = SAMPLE_TEXTURE2D(_MottainaiNoise, sampler_MottainaiNoise, p.xz * 0.045);
                half4 nf = SAMPLE_TEXTURE2D(_MottainaiNoise, sampler_MottainaiNoise, p.xz * 0.21 + 0.37);
                float breakup = saturate(nz.g * 1.3 - 0.15 + (nf.r - 0.5) * 0.5);

                // layer weights from the baked masks (same rules as the phase 2 colour look)
                float exposed = saturate(i.color.b * 1.15 + (nf.r - 0.5) * 0.3);
                float rockF = saturate((p.y - 4.0) * 0.12 + (1.0 - n.y) * 0.6 - 0.25);
                float sand = saturate(i.color.g * 1.1 + (nf.g - 0.5) * 0.25) * saturate(n.y * 2.5 - 0.6); // steep sediment reads as wet earth
                float4 w;
                w.w = exposed * rockF;                  // rock
                w.y = exposed * (1.0 - rockF) + i.color.a * 0.3 * (1.0 - exposed); // earth (+ forest floor litter)
                w.x = saturate(1.0 - exposed) * (1.0 - i.color.a * 0.3);           // grass
                w.xyw *= 1.0 - sand;
                w.z = sand;

                float3 alb[4], nw[4]; float4 mk[4];
                [unroll] for (int k = 0; k < 4; k++) { alb[k] = 0.5; nw[k] = n; mk[k] = float4(1, 0.5, 0.5, 0); }
                [branch] if (w.x > 0.01) Planar(SURF_GRASS, p, dpx, dpy, n, alb[0], nw[0], mk[0]);
                [branch] if (w.y > 0.01) Tri(SURF_EARTH, p, dpx, dpy, n, alb[1], nw[1], mk[1]);
                [branch] if (w.z > 0.01) Planar(SURF_SAND, p, dpx, dpy, n, alb[2], nw[2], mk[2]);
                [branch] if (w.w > 0.01) Tri(SURF_ROCK, p, dpx, dpy, n, alb[3], nw[3], mk[3]);

                // height blend: the taller layer wins inside transitions (pebbles poke through sand, grass tufts over earth)
                float4 h = float4(mk[0].b, mk[1].b, mk[2].b, mk[3].b);
                float4 hw = w + h * 0.5 * saturate(w * 8.0);
                float top = max(max(hw.x, hw.y), max(hw.z, hw.w));
                float4 bw = max(hw - top + 0.18, 0.0) * step(0.01, w);
                bw /= max(bw.x + bw.y + bw.z + bw.w, 1e-4);

                float3 grassC = lerp(_GrassB.rgb, _GrassA.rgb, breakup);
                grassC = lerp(grassC, _Forest.rgb, saturate(i.color.a * (0.8 + nf.r * 0.5)));
                float3 earthC = lerp(_EarthDark.rgb, _Earth.rgb, saturate(p.y * 0.6 + nf.g * 0.4));
                float3 pal[4] = { grassC, earthC, _Sand.rgb * (0.92 + nf.g * 0.16), _Rock.rgb * (0.85 + nf.r * 0.3) };
                int ids[4] = { SURF_GRASS, SURF_EARTH, SURF_SAND, SURF_ROCK };

                MNSurf s;
                s.albedo = 0; s.normal = 0; s.smoothness = 0; s.metallic = 0; s.occlusion = 0;
                s.sss = 0; s.thickness = 1; s.sssColor = 0;
                float wetR = 0;
                [unroll] for (int j = 0; j < 4; j++)
                {
                    int id = ids[j];
                    float4 A = _MN_SurfA[id], B = _MN_SurfB[id], C = _MN_SurfC[id];
                    float3 c = MN_Tint(alb[j], _MN_TerrainMean[(int)A.y].rgb, pal[j], A.w, C.w);
                    s.albedo += c * bw[j];
                    s.normal += nw[j] * bw[j];
                    s.smoothness += (1.0 - lerp(B.x, B.y, mk[j].g)) * bw[j];
                    s.occlusion += lerp(1.0, mk[j].r, 0.85) * bw[j];
                    wetR += C.z * bw[j];
                }
                s.normal = normalize(s.normal);
                float wet = saturate(1.0 - (p.y - _MN_WaterLevel - 0.05) / 0.9) * wetR; // splash zone
                s.albedo *= lerp(1.0, 0.55, wet);
                s.smoothness = lerp(s.smoothness, 0.7, wet * 0.85);
                s.occlusion *= lerp(0.5, 1.0, i.color.r);

                InputData d = MN_Input(p, i.positionCS, s.normal, i.fog);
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
            #pragma multi_compile _ LOD_FADE_CROSSFADE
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
            #pragma multi_compile _ LOD_FADE_CROSSFADE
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
            #pragma multi_compile _ LOD_FADE_CROSSFADE
            #include "Assets/_Mottainai/Shaders/Include/MottainaiPasses.hlsl"
            ENDHLSL
        }
    }
}
