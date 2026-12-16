// Legacy ps_2_0 WPF ShaderEffect test shader: color invert + tint blend
sampler2D input : register(s0);
float4 TintColor : register(c0);
float Strength : register(c1);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 c = tex2D(input, uv);
    float3 unpremul = c.a > 0.0001 ? (c.rgb / c.a) : float3(0, 0, 0);
    float3 inverted = (1.0 - unpremul) * TintColor.rgb;
    float3 blended = lerp(unpremul, inverted, saturate(Strength));
    return float4(blended * c.a, c.a);
}
