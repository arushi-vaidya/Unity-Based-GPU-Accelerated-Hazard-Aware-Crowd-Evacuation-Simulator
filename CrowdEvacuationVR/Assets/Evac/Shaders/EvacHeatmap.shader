// Crowd density heat-map on the floor (DensityHeatmap.cs). _DensityTex.R = density / max density (0..1),
// computed from the simulator's agent positions. Gradient: blue / green (low) -> yellow -> orange -> red (high),
// with faint contour lines in analysis mode so bottlenecks stand out.
Shader "Evac/Heatmap"
{
    Properties
    {
        _DensityTex ("Density", 2D) = "black" {}
        _Opacity ("Opacity", Range(0,1)) = 0.8
        _Contours ("Contours", Range(0,1)) = 0.35
        _MinVisible ("Min Visible", Range(0,0.2)) = 0.015
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-15" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off Cull Off
            Offset -2, -2
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_DensityTex); SAMPLER(sampler_DensityTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _DensityTex_ST; float _Opacity, _Contours, _MinVisible;
            CBUFFER_END
            struct A { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
            V vert(A v) { V o; o.positionCS = TransformObjectToHClip(v.positionOS.xyz); o.uv = v.uv; return o; }

            half3 Ramp(half x)
            {
                const half3 c0 = half3(0.10, 0.28, 0.95), c1 = half3(0.05, 0.78, 0.62), c2 = half3(0.35, 0.88, 0.22),
                            c3 = half3(1.00, 0.88, 0.12), c4 = half3(1.00, 0.48, 0.06), c5 = half3(0.92, 0.08, 0.10);
                x = saturate(x) * 5;
                if (x < 1) return lerp(c0, c1, x);
                if (x < 2) return lerp(c1, c2, x - 1);
                if (x < 3) return lerp(c2, c3, x - 2);
                if (x < 4) return lerp(c3, c4, x - 3);
                return lerp(c4, c5, x - 4);
            }

            half4 frag(V i) : SV_Target
            {
                half d = SAMPLE_TEXTURE2D(_DensityTex, sampler_DensityTex, i.uv).r;
                if (d < _MinVisible) return 0;
                half3 c = Ramp(d);
                // contour lines every 1/6 of the range
                half f = frac(d * 6);
                half w = fwidth(d * 6) * 1.2;
                half iso = 1 - smoothstep(0, w, min(f, 1 - f));
                c = lerp(c, c * 0.35, iso * _Contours);
                // low densities stay clearly visible (blue/green), high densities nearly opaque
                half a = saturate(smoothstep(_MinVisible, 0.09, d) * lerp(0.58, 0.92, saturate(d * 1.4))) * _Opacity;
                // high-density cells pulse so bottlenecks are noticed
                c *= 1 + step(0.8, d) * 0.35 * (0.5 + 0.5 * sin(_Time.y * 5));
                return half4(c, a);
            }
            ENDHLSL
        }
    }
}
