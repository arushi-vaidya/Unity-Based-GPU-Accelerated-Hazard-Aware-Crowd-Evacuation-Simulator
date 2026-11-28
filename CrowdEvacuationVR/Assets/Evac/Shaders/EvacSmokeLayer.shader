// Smoke accumulating under the ceiling (HazardOverlay.cs smoke layer). Reads the B (smoke) channel of the
// hazard texture; drifting noise breaks it into billows. Two-sided so it reads from below and above.
Shader "Evac/SmokeLayer"
{
    Properties
    {
        _HazardTex ("Hazard", 2D) = "black" {}
        _NoiseTex ("Noise", 2D) = "gray" {}
        _SmokeColor ("Smoke", Color) = (0.16, 0.16, 0.17, 1)
        _Density ("Density", Range(0,1.5)) = 1
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+10" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_HazardTex); SAMPLER(sampler_HazardTex);
            TEXTURE2D(_NoiseTex); SAMPLER(sampler_NoiseTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _HazardTex_ST; float4 _SmokeColor; float _Density;
            CBUFFER_END
            struct A { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 positionWS : TEXCOORD1; float fog : TEXCOORD2; };
            V vert(A v)
            {
                V o; o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS); o.uv = v.uv; o.fog = ComputeFogFactor(o.positionCS.z); return o;
            }
            half4 frag(V i) : SV_Target
            {
                half s = SAMPLE_TEXTURE2D(_HazardTex, sampler_HazardTex, i.uv).b;
                float t = _Time.y;
                half n = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, i.positionWS.xz * 0.12 + float2(t * 0.02, t * 0.013)).r;
                half n2 = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, i.positionWS.xz * 0.31 - float2(t * 0.031, 0)).r;
                half a = saturate(s * 1.6) * saturate(0.55 + n * 0.7 + n2 * 0.3) * _Density;
                half3 col = _SmokeColor.rgb * (0.75 + 0.5 * n2);
                col = MixFog(col, i.fog);
                return half4(col, saturate(a) * 0.92);
            }
            ENDHLSL
        }
    }
}
