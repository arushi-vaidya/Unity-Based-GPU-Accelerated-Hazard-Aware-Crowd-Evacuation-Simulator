// Shared vertex code for the GPU-instanced crowd (EvacCrowd.shader).
// One StructuredBuffer entry per agent, written by CrowdInstancedRenderer from the simulator's state frames.
// The mesh is a procedural low-poly human (HumanMeshFactory): vertex colour R encodes the material
// region, TEXCOORD1 = (bone, hip/shoulder pivot height, knee pivot height). The walk cycle is done here
// in the vertex shader, so animation costs nothing on the CPU and nothing per agent in draw calls.
#ifndef EVAC_CROWD_COMMON_INCLUDED
#define EVAC_CROWD_COMMON_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

struct AgentInstance
{
    float4 posYaw;   // world x, y, z, heading (radians, 0 = +z)
    float4 anim;     // walk phase (rad), stride amount 0..1, body scale, flags (1 = near fire)
    float4 colA;     // shirt rgb, skin tone 0..1
    float4 colB;     // trousers rgb, hair tone 0..1
};

StructuredBuffer<AgentInstance> _Agents;
uint _AgentOffset;

struct Attributes
{
    float4 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float4 color      : COLOR;
    float4 uv1        : TEXCOORD1;
    uint instanceID   : SV_InstanceID;
};

float3 RotX(float3 p, float a) { float s, c; sincos(a, s, c); return float3(p.x, p.y * c - p.z * s, p.y * s + p.z * c); }

// Animates one vertex of the human mesh and returns world position + normal.
void AnimateAgent(Attributes v, out float3 positionWS, out float3 normalWS, out AgentInstance inst)
{
    inst = _Agents[v.instanceID + _AgentOffset];
    float3 p = v.positionOS.xyz;
    float3 n = v.normalOS;
    int bone = (int)round(v.uv1.x);
    float pivotY = v.uv1.y, kneeY = v.uv1.z;
    float phase = inst.anim.x, amt = saturate(inst.anim.y);

    if (bone == 1 || bone == 2)            // legs: swing about the hip, bend the knee on the back swing
    {
        float off = bone == 2 ? PI : 0.0;
        float swing = sin(phase + off) * 0.48 * amt;
        if (p.y < kneeY)
        {
            float bend = max(0.0, -cos(phase + off)) * 0.85 * amt;
            float3 k = float3(0, kneeY, 0);
            p = RotX(p - k, bend) + k; n = RotX(n, bend);
        }
        float3 h = float3(0, pivotY, 0);
        p = RotX(p - h, swing) + h; n = RotX(n, swing);
    }
    else if (bone == 3 || bone == 4)       // arms: swing opposite to the legs
    {
        float off = bone == 3 ? PI : 0.0;
        float swing = sin(phase + off) * 0.42 * amt;
        float3 s = float3(0, pivotY, 0);
        p = RotX(p - s, swing) + s; n = RotX(n, swing);
    }
    // vertical bob and a slight forward lean when walking fast
    p.y += abs(sin(phase)) * 0.035 * amt;
    p.z += max(0.0, p.y - 0.95) * 0.10 * amt;

    float scale = inst.anim.z;
    float sy, cy; sincos(inst.posYaw.w, sy, cy);
    float3 r = float3(p.x * cy + p.z * sy, p.y, -p.x * sy + p.z * cy) * scale;
    positionWS = r + inst.posYaw.xyz;
    normalWS = normalize(float3(n.x * cy + n.z * sy, n.y, -n.x * sy + n.z * cy));
}

half3 AgentAlbedo(float region, AgentInstance inst)
{
    int r = (int)round(region * 4.0);
    half3 skinLight = half3(0.93, 0.76, 0.64), skinDark = half3(0.36, 0.24, 0.17);
    half3 skin = lerp(skinLight, skinDark, inst.colA.w);
    half3 hair = lerp(half3(0.42, 0.30, 0.18), half3(0.05, 0.04, 0.035), inst.colB.w);
    if (r == 0) return skin;
    if (r == 1) return inst.colA.rgb;
    if (r == 2) return inst.colB.rgb;
    if (r == 3) return half3(0.07, 0.07, 0.08);
    return hair;
}

#endif
