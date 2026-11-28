// GPU-instanced crowd: drawn with Graphics.RenderMeshPrimitives from CrowdInstancedRenderer.
// Lit by URP (main light + shadows, Forward+ additional lights such as fire lights, SH ambient, SSAO).
Shader "Evac/Crowd"
{
    Properties
    {
        _Smoothness ("Smoothness", Range(0,1)) = 0.28
        _DangerColor ("Danger Rim Colour", Color) = (1, 0.25, 0.05, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fog

            #include "EvacCrowdCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            float _Smoothness;
            float4 _DangerColor;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                half3 albedo      : TEXCOORD2;
                float4 extra      : TEXCOORD3; // x danger, y height
                float fog         : TEXCOORD4;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                AgentInstance inst; float3 pw, nw;
                AnimateAgent(v, pw, nw, inst);
                o.positionWS = pw; o.normalWS = nw;
                o.positionCS = TransformWorldToHClip(pw);
                o.albedo = AgentAlbedo(v.color.r, inst);
                o.extra = float4(inst.anim.w, v.positionOS.y, 0, 0);
                o.fog = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                InputData d = (InputData)0;
                d.positionWS = i.positionWS;
                d.positionCS = i.positionCS;
                d.normalWS = normalize(i.normalWS);
                d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
                d.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
                d.fogCoord = i.fog;
                d.bakedGI = SampleSH(d.normalWS);
                d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                d.shadowMask = half4(1, 1, 1, 1);

                SurfaceData s = (SurfaceData)0;
                s.albedo = i.albedo;
                s.smoothness = _Smoothness;
                s.occlusion = lerp(0.55, 1.0, saturate(i.extra.y / 0.4)); // feet darker: cheap contact shading
                s.alpha = 1;
                // agents next to fire get a pulsing hot rim so the danger is readable from a distance
                half rim = pow(1 - saturate(dot(d.normalWS, d.viewDirectionWS)), 2.5);
                half pulse = 0.6 + 0.4 * sin(_Time.y * 9.0);
                s.emission = _DangerColor.rgb * rim * pulse * 1.6 * i.extra.x;
                half4 c = UniversalFragmentPBR(d, s);
                c.rgb = MixFog(c.rgb, i.fog);
                return c;
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ZTest LEqual ColorMask 0 Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "EvacCrowdCommon.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float3 _LightPosition;

            float4 vert(Attributes v) : SV_POSITION
            {
                AgentInstance inst; float3 pw, nw;
                AnimateAgent(v, pw, nw, inst);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 L = normalize(_LightPosition - pw);
            #else
                float3 L = _LightDirection;
            #endif
                float4 cs = TransformWorldToHClip(ApplyShadowBias(pw, nw, L));
                cs.z = ApplyShadowClamping(cs);
                return cs;
            }
            half4 frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On ColorMask R Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "EvacCrowdCommon.hlsl"
            float4 vert(Attributes v) : SV_POSITION
            {
                AgentInstance inst; float3 pw, nw;
                AnimateAgent(v, pw, nw, inst);
                return TransformWorldToHClip(pw);
            }
            half frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "EvacCrowdCommon.hlsl"
            struct V2F { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; };
            V2F vert(Attributes v)
            {
                V2F o; AgentInstance inst; float3 pw, nw;
                AnimateAgent(v, pw, nw, inst);
                o.positionCS = TransformWorldToHClip(pw); o.normalWS = nw;
                return o;
            }
            half4 frag(V2F i) : SV_Target { return half4(NormalizeNormalPerPixel(i.normalWS), 0); }
            ENDHLSL
        }
    }
}
