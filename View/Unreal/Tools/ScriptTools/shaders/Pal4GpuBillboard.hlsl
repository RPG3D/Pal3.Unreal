// Inputs are immutable EFT parameters, per-primitive clock/origin and static UV data.
// This code is embedded in the generated material asset; no runtime shader/file IO.
Tint = CpuTint;
if (GpuMode < 0.5) return float3(0, 0, 0);

float age = Clock.z > 0.5 ? Clock.y : max(0.0, WorldTime - Clock.x);
if (Clock.w > 0.5 && Info.x > 0.0) age = fmod(age, Info.x);
float3 scale = BaseScale.xyz;
float4 color = BaseColor;
float4 meta[8] = { Meta0,Meta1,Meta2,Meta3,Meta4,Meta5,Meta6,Meta7 };
float4 value[8] = { Value0,Value1,Value2,Value3,Value4,Value5,Value6,Value7 };
float4 endColor[8] = { End0,End1,End2,End3,End4,End5,End6,End7 };
float4 startColor[8] = { Start0,Start1,Start2,Start3,Start4,Start5,Start6,Start7 };
[unroll] for (int i=0; i<8; ++i)
{
    if (meta[i].x < 0.5 || age < meta[i].y) continue;
    float f = meta[i].z > 0.0 ? saturate((age-meta[i].y)/meta[i].z) : 1.0;
    if (meta[i].x == 3.0)
        scale = lerp(scale, meta[i].w > 0.5 ? scale+value[i].xyz : value[i].xyz, f);
    else if (meta[i].x == 4.0)
        color = lerp(meta[i].w > 0.5 ? startColor[i] : color, endColor[i], f);
}
float3 lo = color.rgb/12.92;
float3 hi = pow(max((color.rgb+0.055)/1.055,0),2.4);
float3 linearColor = float3(color.r<=0.04045?lo.r:hi.r, color.g<=0.04045?lo.g:hi.g, color.b<=0.04045?lo.b:hi.b);
// Match the procedural mesh's existing FLinearColor -> FColor conversion.
Tint = floor(saturate(float4(linearColor,color.a))*255.0+0.5)/255.0;

float3 right = ResolvedView.ViewRight;
float3 up = Info.z > 0.5 ? float3(0,0,1) : ResolvedView.ViewUp;
float s,c; sincos(radians(Info.w),s,c);
float3 axisX = right*c + up*s;
float3 axisY = up*c - right*s;
float2 extent = Shape.xy * scale.xy * Shape.z * Origin.w;
// The CPU uses top-left UV (0,0), with the lower-left geometric corner first.
float3 center = float3(UV1.xy,UV2.x);
center += float3(UV3.xy,UV2.y);
float3 target = Origin.xyz + center
    + axisX*((UV0.x*2.0-1.0)*extent.x)
    + axisY*((UV0.y*2.0-1.0)*extent.y);
return target - WorldPosition;
