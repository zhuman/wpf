// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

// Native D3D11On12 SM 5.0 shaders for WPF 3D mesh rendering (Diffuse, Specular, Emissive).
// Reproduces WPF ViewSpace Gouraud lighting (Ambient, Directional, Point, Spot) and
// premultiplied BGRA8 brush modulation matching legacy WpfGfx HwHLSLShaderFragments.

static const uint MAX_DIR_LIGHTS   = 16;
static const uint MAX_POINT_LIGHTS = 16;
static const uint MAX_SPOT_LIGHTS  = 16;

struct DirLightData
{
    float4 Color;   // rgb = premultiplied sRGB (light.Color * materialColor), a = 0
    float4 InvDir;  // xyz = normalized ViewSpace vector toward light, w = 0
};

struct PointLightData
{
    float4 Color;         // rgb = premultiplied sRGB (light.Color * materialColor), a = 0
    float4 Pos;           // xyz = ViewSpace position, w = 1
    float4 AttenAndRange; // x = att0, y = att1, z = att2, w = range (ViewSpace)
};

struct SpotLightData
{
    float4 Color;                // rgb = premultiplied sRGB (light.Color * materialColor), a = 0
    float4 Pos;                  // xyz = ViewSpace position, w = 1
    float4 AttenAndRange;        // x = att0, y = att1, z = att2, w = range (ViewSpace)
    float4 InvDir;               // xyz = normalized ViewSpace vector toward light, w = 0
    float4 CosHalfPhiAndCosDiff; // x = cos(Phi/2), y = cos(Theta/2) - cos(Phi/2), z = 0, w = 0
};

cbuffer TransformCB : register(b0)
{
    row_major float4x4 WorldView;
    row_major float4x4 WorldViewProj;
    row_major float4x4 WorldViewNormal;
    float4 UvTransformRow0; // (m11, m21, dx, 0)
    float4 UvTransformRow1; // (m12, m22, dy, 0)
};

cbuffer LightCB : register(b1)
{
    float4 BaseLightColor; // Diffuse: (amb*matAmb, matDiff.a); Specular: (0,0,0,0); Emissive: (matEmissive.rgb, 0)
    uint4  LightCounts;    // x = passMode (0=Diffuse, 1=Specular, 2=Emissive), y = numDir, z = numPoint, w = numSpot
    float4 LightParams;    // x = specularPower, y = normalScale (+1 or -1), z = 0, w = 0
    DirLightData   DirLights[MAX_DIR_LIGHTS];
    PointLightData PointLights[MAX_POINT_LIGHTS];
    SpotLightData  SpotLights[MAX_SPOT_LIGHTS];
};

cbuffer MaterialPSCB : register(b2)
{
    float4 SolidColor;     // Premultiplied sRGB solid brush color, or (1,1,1,1) for textured
    float4 BrushParams;    // x = useTexture (0/1), y = opacity, z = useSourceClip (0/1), w = 0
    float4 SourceClipRect; // (minU, minV, maxU, maxV) when useSourceClip > 0.5
};

Texture2D    BrushTex     : register(t0);
SamplerState BrushSampler : register(s0);

struct VSInput
{
    float3 Pos    : POSITION;
    float3 Normal : NORMAL;
    float2 UV     : TEXCOORD0;
};

struct VSOutput
{
    float4 Pos        : SV_POSITION;
    float4 LightColor : COLOR0;
    float2 UV         : TEXCOORD0;
};

float SafePowSpecular(float nDotH, float specPower)
{
    if (specPower <= 0.0)
    {
        return 1.0;
    }
    return (nDotH > 0.0) ? pow(nDotH, specPower) : 0.0;
}

VSOutput Mesh3DVS(VSInput input)
{
    VSOutput output;

    float4 posModel = float4(input.Pos, 1.0);
    float4 posView  = mul(posModel, WorldView);
    output.Pos      = mul(posModel, WorldViewProj);

    float3 rawN   = mul(input.Normal, (float3x3)WorldViewNormal);
    float  nLenSq = dot(rawN, rawN);
    float3 N      = (nLenSq > 1e-20) ? (rawN * rsqrt(nLenSq) * LightParams.y) : float3(0.0, 0.0, 0.0);

    uint passMode = LightCounts.x;
    uint numDir   = min(LightCounts.y, MAX_DIR_LIGHTS);
    uint numPoint = min(LightCounts.z, MAX_POINT_LIGHTS);
    uint numSpot  = min(LightCounts.w, MAX_SPOT_LIGHTS);

    float4 lightColor = BaseLightColor;

    if (passMode == 0) // Diffuse
    {
        [loop]
        for (uint i = 0; i < numDir; ++i)
        {
            float nDotL = max(dot(N, DirLights[i].InvDir.xyz), 0.0);
            lightColor.rgb += DirLights[i].Color.rgb * nDotL;
        }

        [loop]
        for (uint j = 0; j < numPoint; ++j)
        {
            float3 vecToLight = PointLights[j].Pos.xyz - posView.xyz;
            float  distSq     = dot(vecToLight, vecToLight);
            if (distSq > 1e-20)
            {
                float  dist  = sqrt(distSq);
                float3 L     = vecToLight / dist;
                float  nDotL = max(dot(N, L), 0.0);
                float4 ar    = PointLights[j].AttenAndRange;
                float  atten = 1.0 / max(ar.x + ar.y * dist + ar.z * distSq, 1.0);
                lightColor.rgb += PointLights[j].Color.rgb * nDotL * atten * step(dist, ar.w);
            }
        }

        [loop]
        for (uint k = 0; k < numSpot; ++k)
        {
            float3 vecToLight = SpotLights[k].Pos.xyz - posView.xyz;
            float  distSq     = dot(vecToLight, vecToLight);
            if (distSq > 1e-20)
            {
                float  dist    = sqrt(distSq);
                float3 L       = vecToLight / dist;
                float  nDotL   = max(dot(N, L), 0.0);
                float4 ar      = SpotLights[k].AttenAndRange;
                float  atten   = 1.0 / max(ar.x + ar.y * dist + ar.z * distSq, 1.0);
                float  rho     = max(dot(SpotLights[k].InvDir.xyz, L), 0.0);
                float  cosPhi  = SpotLights[k].CosHalfPhiAndCosDiff.x;
                float  cosDiff = SpotLights[k].CosHalfPhiAndCosDiff.y;
                float  spot    = (abs(cosDiff) > 1e-7)
                                    ? saturate((rho - cosPhi) / cosDiff)
                                    : step(cosPhi, rho);
                lightColor.rgb += SpotLights[k].Color.rgb * nDotL * atten * spot * step(dist, ar.w);
            }
        }

        lightColor.rgb = saturate(lightColor.rgb);
    }
    else if (passMode == 1) // Specular
    {
        float  specPower = LightParams.x;
        float  vLenSq    = dot(posView.xyz, posView.xyz);
        float3 V         = (vLenSq > 1e-20) ? (-posView.xyz * rsqrt(vLenSq)) : float3(0.0, 0.0, 1.0);

        [loop]
        for (uint i = 0; i < numDir; ++i)
        {
            float3 L = DirLights[i].InvDir.xyz;
            if (dot(L, N) > 0.0)
            {
                float3 Hraw  = V + L;
                float  hLenSq = dot(Hraw, Hraw);
                if (hLenSq > 1e-20)
                {
                    float3 H = Hraw * rsqrt(hLenSq);
                    float  nDotH = max(dot(N, H), 0.0);
                    lightColor.rgb += DirLights[i].Color.rgb * SafePowSpecular(nDotH, specPower);
                }
            }
        }

        [loop]
        for (uint j = 0; j < numPoint; ++j)
        {
            float3 vecToLight = PointLights[j].Pos.xyz - posView.xyz;
            if (dot(vecToLight, N) > 0.0)
            {
                float distSq = dot(vecToLight, vecToLight);
                if (distSq > 1e-20)
                {
                    float  dist   = sqrt(distSq);
                    float3 L      = vecToLight / dist;
                    float3 Hraw   = V + L;
                    float  hLenSq = dot(Hraw, Hraw);
                    if (hLenSq > 1e-20)
                    {
                        float3 H     = Hraw * rsqrt(hLenSq);
                        float  nDotH = max(dot(N, H), 0.0);
                        float4 ar    = PointLights[j].AttenAndRange;
                        float  atten = 1.0 / max(ar.x + ar.y * dist + ar.z * distSq, 1.0);
                        lightColor.rgb += PointLights[j].Color.rgb
                                        * SafePowSpecular(nDotH, specPower)
                                        * atten
                                        * step(dist, ar.w);
                    }
                }
            }
        }

        [loop]
        for (uint k = 0; k < numSpot; ++k)
        {
            float3 vecToLight = SpotLights[k].Pos.xyz - posView.xyz;
            if (dot(vecToLight, N) > 0.0)
            {
                float distSq = dot(vecToLight, vecToLight);
                if (distSq > 1e-20)
                {
                    float  dist   = sqrt(distSq);
                    float3 L      = vecToLight / dist;
                    float3 Hraw   = V + L;
                    float  hLenSq = dot(Hraw, Hraw);
                    if (hLenSq > 1e-20)
                    {
                        float3 H       = Hraw * rsqrt(hLenSq);
                        float  nDotH   = max(dot(N, H), 0.0);
                        float4 ar      = SpotLights[k].AttenAndRange;
                        float  atten   = 1.0 / max(ar.x + ar.y * dist + ar.z * distSq, 1.0);
                        float  rho     = max(dot(SpotLights[k].InvDir.xyz, L), 0.0);
                        float  cosPhi  = SpotLights[k].CosHalfPhiAndCosDiff.x;
                        float  cosDiff = SpotLights[k].CosHalfPhiAndCosDiff.y;
                        float  spot    = (abs(cosDiff) > 1e-7)
                                            ? saturate((rho - cosPhi) / cosDiff)
                                            : step(cosPhi, rho);
                        lightColor.rgb += SpotLights[k].Color.rgb
                                        * SafePowSpecular(nDotH, specPower)
                                        * atten
                                        * spot
                                        * step(dist, ar.w);
                    }
                }
            }
        }

        lightColor.rgb = saturate(lightColor.rgb);
        lightColor.a   = 0.0;
    }
    else // Emissive
    {
        lightColor.rgb = saturate(BaseLightColor.rgb);
        lightColor.a   = 0.0;
    }

    output.LightColor = lightColor;
    output.UV = float2(
        input.UV.x * UvTransformRow0.x + input.UV.y * UvTransformRow0.y + UvTransformRow0.z,
        input.UV.x * UvTransformRow1.x + input.UV.y * UvTransformRow1.y + UvTransformRow1.z);

    return output;
}

float4 Mesh3DPS(VSOutput input) : SV_TARGET
{
    float4 brush = SolidColor;
    if (BrushParams.x > 0.5)
    {
        brush = BrushTex.Sample(BrushSampler, input.UV) * BrushParams.y;
        if (BrushParams.z > 0.5)
        {
            if (input.UV.x < SourceClipRect.x || input.UV.y < SourceClipRect.y ||
                input.UV.x > SourceClipRect.z || input.UV.y > SourceClipRect.w)
            {
                brush = float4(0.0, 0.0, 0.0, 0.0);
            }
        }
    }

    return brush * input.LightColor;
}
