// Instanced floor chevrons showing the simulator's route field (RouteFlowVisualizer.cs).
// _Arrows[i] = (world x, world z, heading radians, class) where class 0 = safe route, 1 = smoke/danger, 2 = blocked.
// A brightness wave travels along each arrow's direction, so the flow towards the exits is visible even
// in a still screenshot. Drawn with one Graphics.RenderMeshPrimitives call.
Shader "Evac/FloorArrow"
{
    Properties
    {
        _SafeColor ("Safe", Color) = (0.15, 1, 0.55, 1)
        _WarnColor ("Unsafe", Color) = (1, 0.62, 0.1, 1)
        _BlockColor ("Blocked", Color) = (1, 0.12, 0.1, 1)
        _Opacity ("Opacity", Range(0,1)) = 0.85
        _Height ("Height", Float) = 0.025
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-10" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            StructuredBuffer<float4> _Arrows;
            float4 _SafeColor, _WarnColor, _BlockColor; float _Opacity, _Height;
            struct A { float4 positionOS : POSITION; float2 uv : TEXCOORD0; uint id : SV_InstanceID; };
            struct V { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; half4 col : COLOR; };
            V vert(A v)
            {
                float4 a = _Arrows[v.id];
                float s, c; sincos(a.z, s, c);
                float3 p = v.positionOS.xyz;
                float3 w = float3(p.x * c + p.z * s, _Height, -p.x * s + p.z * c) + float3(a.x, 0, a.y);
                V o; o.positionCS = TransformWorldToHClip(w); o.uv = v.uv;
                int k = (int)a.w;
                half3 col = k == 0 ? _SafeColor.rgb : (k == 1 ? _WarnColor.rgb : _BlockColor.rgb);
                float wave = 0.45 + 0.55 * saturate(sin((a.x * s + a.y * c) * 1.4 - _Time.y * 3.2) * 0.5 + 0.5);
                o.col = half4(col * (k == 2 ? 1 : wave) * 1.6, (k == 2 ? 0.75 : wave) * _Opacity);
                return o;
            }
            half4 frag(V i) : SV_Target
            {
                half edge = smoothstep(0.0, 0.25, i.uv.y) * smoothstep(1.0, 0.75, i.uv.y);
                return half4(i.col.rgb * i.col.a * edge, i.col.a * edge);
            }
            ENDHLSL
        }
    }
}
