Shader "Hidden/Mottainai/WaveProbe"
{
    // WaterQA: evaluates the shared HLSL water model for 64 points so the editor can compare it with WaterSim (CPU).
    SubShader
    {
        Pass
        {
            ZTest Always Cull Off ZWrite Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Assets/_Mottainai/Shaders/Include/MottainaiWater.hlsl"
            float4 _Pts[64]; // x, z, damp, 0
            float _Mode;
            struct A { float4 pos : POSITION; float2 uv : TEXCOORD0; };
            struct V { float4 pos : SV_POSITION; };
            V vert (A i) { V o; o.pos = float4(i.uv * 2.0 - 1.0, 0.5, 1.0); return o; }
            float4 frag (V i) : SV_Target
            {
                float4 p = _Pts[min(63, (int)floor(i.pos.x))];
                float3 n; float jac;
                float3 d = MN_Gerstner(p.xy, p.z, n, jac);
                if (_Mode < 0.5) return float4(d, n.y);
                return float4(MN_Widen(p.x, p.y), MN_Unwiden(p.x, p.y), MN_LakeF(p.y), n.x);
            }
            ENDHLSL
        }
    }
}
