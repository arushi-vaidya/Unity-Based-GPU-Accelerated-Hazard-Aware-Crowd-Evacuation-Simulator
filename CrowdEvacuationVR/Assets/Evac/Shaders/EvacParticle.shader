// Lightweight particle shader for fire (additive, HDR for bloom) and smoke (alpha blended, soft near
// geometry and near the camera so it never pops). Vertex colour x texture; one variant per blend mode.
Shader "Evac/Particle"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Tint ("Tint", Color) = (1,1,1,1)
        _Intensity ("Intensity", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst", Float) = 10
        _SoftDistance ("Soft Distance", Float) = 0.6
        _CameraFade ("Camera Fade Distance", Float) = 0.8
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST; float4 _Tint; float _Intensity, _SoftDistance, _CameraFade, _SrcBlend, _DstBlend;
            CBUFFER_END
            struct A { float4 positionOS : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct V { float4 positionCS : SV_POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; float4 screen : TEXCOORD1; float eyeDepth : TEXCOORD2; float fog : TEXCOORD3; };
            V vert(A v)
            {
                V o; float3 w = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(w); o.color = v.color; o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.screen = ComputeScreenPos(o.positionCS); o.eyeDepth = -TransformWorldToView(w).z; o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }
            half4 frag(V i) : SV_Target
            {
                half4 t = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * i.color * _Tint;
                float2 suv = i.screen.xy / i.screen.w;
                float scene = LinearEyeDepth(SampleSceneDepth(suv), _ZBufferParams);
                half soft = saturate((scene - i.eyeDepth) / _SoftDistance);
                half camFade = saturate((i.eyeDepth - 0.2) / _CameraFade);
                t.a *= soft * camFade;
                t.rgb *= _Intensity;
                bool additive = _DstBlend < 1.5; // One
                if (additive) { t.rgb *= t.a; } else { t.rgb = MixFog(t.rgb, i.fog); }
                return t;
            }
            ENDHLSL
        }
    }
}
