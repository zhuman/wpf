// Legacy ps_3_0 WPF ShaderEffect test shader: wave UV distortion + chromatic aberration
sampler2D input : register(s0);
float Phase : register(c0);
float Amplitude : register(c1);
float Frequency : register(c2);
float ChromaticShift : register(c3);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float waveX = sin(uv.y * Frequency + Phase) * Amplitude;
    float waveY = cos(uv.x * Frequency * 0.75 + Phase * 1.3) * Amplitude;
    float2 displaced = uv + float2(waveX, waveY);

    float4 rSample = tex2D(input, displaced + float2(ChromaticShift, 0));
    float4 gSample = tex2D(input, displaced);
    float4 bSample = tex2D(input, displaced - float2(ChromaticShift, 0));

    float vignette = 1.0 - 0.25 * dot(uv - 0.5, uv - 0.5);
    float alpha = max(gSample.a, max(rSample.a, bSample.a));
    return float4(rSample.r * vignette, gSample.g * vignette, bSample.b * vignette, alpha);
}
