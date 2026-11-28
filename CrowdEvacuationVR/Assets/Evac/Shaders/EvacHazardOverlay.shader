// Floor overlay for the simulator's hazard grid (HazardOverlay.cs).
// _HazardTex per hazard cell: R burning, G burnt-out, B smoke, A danger zone (within ~2 m of fire).
// Burning cells glow (HDR, picked up by bloom), burnt cells are charred, danger zones get animated red
// hazard stripes so unsafe floor is readable at a glance from any height.
Shader "Evac/HazardOverlay"
{
    Properties
    {
        _HazardTex ("Hazard (R burn, G burnt, B smoke, A danger)", 2D) = "black" {}
        _NoiseTex ("Noise", 2D) = "gray" {}
        _Opacity ("Opacity", Range(0,1)) = 1
        _FireColorA ("Fire Deep", Color) = (1, 0.22, 0.02, 1)
        _FireColorB ("Fire Hot", Color) = (1, 0.75, 0.25, 1)
        _DangerColor ("Danger Stripe", Color) = (0.95, 0.12, 0.08, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-20" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "Overlay"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off ZTest LEqual Cull Off
            Offset -1, -1

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_HazardTex); SAMPLER(sampler_HazardTex);
            TEXTURE2D(_NoiseTex); SAMPLER(sampler_NoiseTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _HazardTex_ST; float _Opacity;
                float4 _FireColorA, _FireColorB, _DangerColor;
            CBUFFER_END

            struct A { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 positionWS : TEXCOORD1; };

            V vert(A v)
            {
                V o; o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS); o.uv = v.uv; return o;
            }

            half4 frag(V i) : SV_Target
            {
                half4 h = SAMPLE_TEXTURE2D(_HazardTex, sampler_HazardTex, i.uv);
                float2 wp = i.positionWS.xz;
                float t = _Time.y;
                half n1 = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, wp * 0.35 + float2(0, -t * 0.35)).r;
                half n2 = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, wp * 0.9 + float2(t * 0.21, t * 0.17)).r;
                half n = saturate(n1 * 0.6 + n2 * 0.6 - 0.1);

                // burning: HDR flame floor with flickering noise
                half burn = saturate(h.r * 1.4);
                half3 fire = lerp(_FireColorA.rgb, _FireColorB.rgb, n) * (2.2 + 2.4 * n);
                half4 c = half4(fire * burn, burn * 0.92);

                // burnt: charcoal with dying embers
                half charA = saturate(h.g * 1.3) * (1 - burn);
                half ember = smoothstep(0.72, 0.95, n2) * (0.6 + 0.4 * sin(t * 3 + n1 * 6));
                half3 charC = half3(0.035, 0.03, 0.028) + half3(1.6, 0.35, 0.05) * ember;
                c.rgb += charC * charA * 0.9 * (1 - c.a); c.a += charA * 0.9 * (1 - c.a);

                // danger zone: animated diagonal hazard stripes
                half danger = saturate(h.a) * (1 - burn) * (1 - charA * 0.8);
                half stripe = step(0.5, frac((wp.x + wp.y) * 0.9 - t * 0.4));
                half pulse = 0.75 + 0.25 * sin(t * 4);
                half da = danger * lerp(0.16, 0.42, stripe) * pulse;
                c.rgb += _DangerColor.rgb * da * (1 - c.a); c.a += da * (1 - c.a);

                return c * _Opacity;
            }
            ENDHLSL
        }
    }
}
