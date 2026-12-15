// Aurora (northern lights) raymarched into a small hemispherical map (same projection as the cloud map),
// refreshed every Nth row per frame (AuroraLayer.updateSlices). The sky adds it with one fetch, behind the clouds.
//   pass 0 "March":   raymarch those rows into a scratch map (R2 low-discrepancy jitter, new offset every refresh);
//   pass 1 "Resolve": 3x3 smoothing of those rows, blended into the aurora map by hardware blending
//                     (alpha = blend weight), so successive refreshes accumulate and the jitter noise averages out.
Shader "Hidden/L2/Sky & Weather VR/Aurora Map"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        ZTest Always
        Cull Off

        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "../../Sky/Shaders/L2_SkyCommon.hlsl"

            #define L2_EARTH_RADIUS 6371000.0

            TEXTURE3D(_L2Aurora_Noise);
            SAMPLER(sampler_L2Aurora_Noise);
            TEXTURE2D(_L2Aurora_Scratch);

            CBUFFER_START(UnityPerMaterial)
            float4 _L2Aurora_Layer;   // x lower edge altitude (m), y curtain height (m), z 1/band scale (1/m), w steps
            float4 _L2Aurora_Shape;   // x sharpness, y coverage, z rays, w warp
            float4 _L2Aurora_Motion;  // xy drift offset (tiles), z ripple phase (0-1), w coverage phase (0-1)
            float4 _L2Aurora_ColorLow;
            float4 _L2Aurora_ColorMid;
            float4 _L2Aurora_ColorHigh;
            float4 _L2Aurora_Frame;   // x weight of this refresh (1 = replace), y jitter seed
            float4 _L2Aurora_Strip;   // x first row (phase), y row stride, z 1/map size
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
            };

            // Thin quads covering every {stride}-th row of the map, starting at row {phase}: rows phase, phase+stride, ...
            // (same uv convention as GetFullScreenTriangleTexCoord). Interleaved rows instead of one contiguous band:
            // while the weather changes, neighbouring rows were refreshed at most a few frames apart and the 3x3 filter
            // mixes them, so no band edge (seen as a curved line on the dome) can form.
            Varyings VertRows(uint vertexID : SV_VertexID)
            {
                uint quad = vertexID / 6u;
                uint v = vertexID - quad * 6u;
                float x = (v == 1u || v == 3u || v == 4u) ? 1.0 : 0.0;
                float y = (v == 2u || v == 4u || v == 5u) ? 1.0 : 0.0;
                // Rows in even-aligned pairs: pixel shaders run in 2x2 blocks, a 1-pixel-tall row would waste half of each.
                float row = _L2Aurora_Strip.x + _L2Aurora_Strip.y * (float)quad + 2.0 * y;
                float2 raw = float2(x, row * _L2Aurora_Strip.z);
                Varyings o;
                o.positionCS = float4(raw * 2.0 - 1.0, UNITY_NEAR_CLIP_VALUE, 1.0);
                #if UNITY_UV_STARTS_AT_TOP
                o.uv = float2(raw.x, 1.0 - raw.y);
                #else
                o.uv = raw;
                #endif
                return o;
            }

            float ShellDistance(float dirY, float H)
            {
                float b = L2_EARTH_RADIUS * dirY;
                float c = 2.0 * L2_EARTH_RADIUS * H + H * H;
                return c / (b + sqrt(b * b + c));
            }

            float4 Noise(float2 xzTiles, float slice, float lod)
            {
                return SAMPLE_TEXTURE3D_LOD(_L2Aurora_Noise, sampler_L2Aurora_Noise, float3(xzTiles.x, slice, xzTiles.y), lod);
            }

            // Curtain strength at a ground position (independent of height: curtains are vertical sheets).
            float Curtain(float2 xz)
            {
                float2 uv = xz * _L2Aurora_Layer.z - _L2Aurora_Motion.xy;

                // Slow large-scale domain warp bends the ribbons into arcs and folds.
                float4 w = Noise(uv * 0.35, _L2Aurora_Motion.z * 0.5, 1.0);
                uv += (w.gb - 0.5) * _L2Aurora_Shape.w * 0.6;

                // Ridged noise: bright thin lines where the smooth noise crosses its middle value.
                float a = Noise(uv, _L2Aurora_Motion.z, 0.0).a;
                float ridge = pow(saturate(1.0 - abs(a * 2.0 - 1.0)), _L2Aurora_Shape.x);

                // Large patches where aurora is active at all.
                float m = Noise(uv * 0.25 + 0.37, _L2Aurora_Motion.w, 1.0).a;
                float c = _L2Aurora_Shape.y;
                float mask = smoothstep(1.0 - c - 0.15, 1.0 - c + 0.15, m);

                // Fine vertical rays along each curtain.
                float b = Noise(uv * 9.0, _L2Aurora_Motion.z * 3.0, 1.5).b; // pre-filtered: no shimmering rays
                float rays = lerp(1.0, 0.25 + 1.5 * smoothstep(0.35, 1.0, b), _L2Aurora_Shape.z);

                return ridge * mask * rays;
            }

            float3 HeightColor(float h)
            {
                float3 lowMid = lerp(_L2Aurora_ColorLow.rgb, _L2Aurora_ColorMid.rgb, saturate(h / 0.35));
                return lerp(lowMid, _L2Aurora_ColorHigh.rgb, saturate((h - 0.35) / 0.65));
            }

            float4 FragMarch(Varyings input) : SV_Target
            {
                float r;
                float3 dir = L2Sky_CloudUVToDir(input.uv, r);
                if (r > 1.0 || dir.y <= 0.0) return 0;

                float Hb = _L2Aurora_Layer.x;
                float T = _L2Aurora_Layer.y;
                float tEnter = ShellDistance(dir.y, Hb);
                float tExit = ShellDistance(dir.y, Hb + T);
                float marchLength = min(tExit - tEnter, 1500000.0);
                int steps = (int)_L2Aurora_Layer.w;
                float stepLen = marchLength / steps;

                // R2 low-discrepancy offsets across texels (fine-grained leftover noise that the resolve pass removes),
                // advanced by the golden ratio every refresh so accumulation converges.
                float jitter = frac(dot(floor(input.positionCS.xy), float2(0.7548776662, 0.5698402910)) + _L2Aurora_Frame.y * 0.61803399);
                float t = tEnter + stepLen * jitter;

                float3 emission = 0;
                UNITY_LOOP
                for (int i = 0; i < steps; i++)
                {
                    float3 p = dir * t;
                    float heightM = length(float3(p.x, p.y + L2_EARTH_RADIUS, p.z)) - L2_EARTH_RADIUS;
                    float h = saturate((heightM - Hb) / T);
                    // Sharp, bright lower edge; glow fading upwards.
                    float vertical = smoothstep(0.0, 0.04, h) * exp(-h * 3.2);
                    UNITY_BRANCH
                    if (vertical > 0.01)
                        emission += HeightColor(h) * (Curtain(p.xz) * vertical);
                    t += stepLen;
                }
                // Normalise by the path through the layer (relative to looking straight up), so near-horizon
                // aurora is brighter, as seen through more of the glowing sheet, but not unbounded.
                emission *= min(marchLength / T, 4.0) / steps;
                // Atmospheric extinction near the horizon.
                emission *= saturate(dir.y * 8.0 + 0.1);
                return float4(emission, 1.0);
            }

            // 3x3 binomial smoothing of the freshly marched rows; alpha carries the accumulation weight.
            float4 FragResolve(Varyings input) : SV_Target
            {
                int2 p = int2(input.positionCS.xy);
                int size = (int)round(1.0 / _L2Aurora_Strip.z);
                float3 sum = 0;
                float wsum = 0;
                UNITY_UNROLL
                for (int dy = -1; dy <= 1; dy++)
                {
                    UNITY_UNROLL
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int2 q = clamp(p + int2(dx, dy), 0, size - 1);
                        float w = (dx == 0 ? 2.0 : 1.0) * (dy == 0 ? 2.0 : 1.0);
                        sum += LOAD_TEXTURE2D(_L2Aurora_Scratch, q).rgb * w;
                        wsum += w;
                    }
                }
                return float4(sum / wsum, _L2Aurora_Frame.x);
            }
        ENDHLSL

        Pass
        {
            Name "March"
            Blend Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertRows
            #pragma fragment FragMarch
            ENDHLSL
        }

        Pass
        {
            Name "Resolve"
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertRows
            #pragma fragment FragResolve
            ENDHLSL
        }
    }
    Fallback Off
}
