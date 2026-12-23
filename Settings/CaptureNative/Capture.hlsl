#define A_GPU 1
#define A_HLSL 1
#include "Fsr/ffx_a.h"

Texture2D<float4> Image : register(t0);
Texture2D<float4> PreviousImage : register(t1);
Texture2D<float4> Motion : register(t2);
RWTexture2D<float4> MotionOutput : register(u0);
SamplerState LinearClamp : register(s0);
cbuffer CaptureConstants : register(b0)
{
    float2 InputSize;
    float2 OutputSize;
    float2 Origin;
    float2 Padding;
};

float4 FsrEasuRF(float2 uv) { return Image.GatherRed(LinearClamp, uv); }
float4 FsrEasuGF(float2 uv) { return Image.GatherGreen(LinearClamp, uv); }
float4 FsrEasuBF(float2 uv) { return Image.GatherBlue(LinearClamp, uv); }
float4 FsrRcasLoadF(int2 pixel)
{
    return Image.Load(int3(clamp(pixel, int2(0, 0), int2(OutputSize) - 1), 0));
}
void FsrRcasInputF(inout float r, inout float g, inout float b) {}

#define FSR_EASU_F 1
#define FSR_RCAS_F 1
#include "Fsr/ffx_fsr1.h"

float4 Triangle(uint vertex : SV_VertexID) : SV_Position
{
    float2 p = float2((vertex << 1) & 2, vertex & 2);
    return float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
}

float4 Bilinear(float4 position : SV_Position) : SV_Target
{
    return float4(Image.SampleLevel(LinearClamp, (position.xy - Origin) / OutputSize, 0).rgb, 1);
}

float4 Upscale(float4 position : SV_Position) : SV_Target
{
    uint4 con0, con1, con2, con3;
    FsrEasuCon(con0, con1, con2, con3, InputSize.x, InputSize.y, InputSize.x, InputSize.y, OutputSize.x, OutputSize.y);
    float3 color;
    FsrEasuF(color, uint2(position.xy), con0, con1, con2, con3);
    return float4(color, 1);
}

float4 Sharpen(float4 position : SV_Position) : SV_Target
{
    uint4 con;
    FsrRcasCon(con, 0.6);
    float3 color;
    FsrRcasF(color.r, color.g, color.b, uint2(position.xy - Origin), con);
    return float4(color, 1);
}

// Estimate the displacement in each direction on a 16-pixel grid. Match luma at a sparse set of
// samples per block, refining the best offset from coarse to fine.
float BlockError(Texture2D<float4> from, Texture2D<float4> to, int2 center, int2 offset)
{
    const float3 luma = float3(0.2126, 0.7152, 0.0722);
    int2 maxPixel = int2(InputSize) - 1;
    float error = 0;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
        {
            int2 p = clamp(center + int2(x, y) * 5, 0, maxPixel);
            int2 q = clamp(p + offset, 0, maxPixel);
            error += abs(dot(from.Load(int3(p, 0)).rgb - to.Load(int3(q, 0)).rgb, luma));
        }
    return error + dot(abs(float2(offset)), float2(0.0015, 0.0015));
}

float2 FindMotion(Texture2D<float4> from, Texture2D<float4> to, int2 center)
{
    int2 best = 0;
    float bestError = BlockError(from, to, center, best);
    if (bestError < 0.009) return 0;
    [unroll] for (int step = 8; step >= 1; step /= 2)
    {
        int2 origin = best;
        [unroll] for (int y = -1; y <= 1; ++y)
            [unroll] for (int x = -1; x <= 1; ++x)
            {
                if (x == 0 && y == 0) continue;
                int2 candidate = origin + int2(x, y) * step;
                float error = BlockError(from, to, center, candidate);
                if (error < bestError)
                {
                    bestError = error;
                    best = candidate;
                }
            }
    }
    return best;
}

[numthreads(8, 8, 1)]
void EstimateMotion(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= uint2(OutputSize))) return;
    int2 center = min(int2(id.xy) * 16 + 8, int2(InputSize) - 1);
    MotionOutput[id.xy] = float4(FindMotion(PreviousImage, Image, center), FindMotion(Image, PreviousImage, center));
}

float4 Interpolate(float4 position : SV_Position) : SV_Target
{
    float2 uv = position.xy / InputSize;
    float2 motionUv = position.xy / (ceil(InputSize / 16) * 16);
    float4 flow = Motion.SampleLevel(LinearClamp, motionUv, 0);
    float3 from = PreviousImage.SampleLevel(LinearClamp, uv - flow.xy / (2 * InputSize), 0).rgb;
    float3 to = Image.SampleLevel(LinearClamp, uv - flow.zw / (2 * InputSize), 0).rgb;
    // At cuts and disocclusions use the current frame to avoid cross-fading unrelated detail.
    float disagreement = dot(abs(from - to), float3(0.25, 0.5, 0.25));
    float3 original = Image.SampleLevel(LinearClamp, uv, 0).rgb;
    return float4(lerp((from + to) * 0.5, original, smoothstep(0.06, 0.22, disagreement)), 1);
}
