// Volumetric cloud layer, raymarched into a hemispherical cloud map (see L2Sky_DirToCloudUV).
// Output: rgb = in-scattered light (premultiplied), a = cloud opacity.
//
// Why a map and not the screen: Quest 3 renders ~9 M pixels per frame for both eyes. The map is ~1 M texels and
// CloudLayer refreshes only every Nth row of it per frame (time slicing, interleaved rows), so a full raymarch costs
// about as much as a cheap full-screen pass. The sky shader then crossfades the two newest finished maps.
// CloudLayer builds each new map in a back buffer, one horizontal band per frame, with the weather, light and wind
// frozen for the whole build, so a finished map never mixes rows of different moments (no band edges during a fast
// weather or day/night change). Two passes per frame:
//   0 "March"   raymarch a band into a scratch map, blended with the newest finished map (temporal accumulation);
//   1 "Denoise" edge-aware 3x3 smoothing of the previous band (whose neighbours are all marched by then) into the
//               back buffer.
// Jitter uses the R2 low-discrepancy sequence: evenly spread offsets whose leftover noise is fine-grained, so the
// accumulation and the 3x3 smoothing remove it instead of leaving soft "dots" that the headset magnifies.
// Driven by L2.SkyWeatherVR.CloudLayer; never used on a scene object.
Shader "Hidden/L2/Sky & Weather VR/Cloud Map"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        ZTest Always
        Cull Off
        Blend Off

        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "../../Sky/Shaders/L2_SkyCommon.hlsl"

            #define L2_EARTH_RADIUS 6371000.0

            TEXTURE3D(_L2Cloud_Noise);
            SAMPLER(sampler_L2Cloud_Noise);
            TEXTURE2D(_L2Cloud_History);  // newest finished map (read by March)
            TEXTURE2D(_L2Cloud_Scratch);  // freshly marched bands (read by Denoise)

            CBUFFER_START(UnityPerMaterial)
            float4 _L2Cloud_Shape;   // x coverage, y coverage variation, z density, w erosion
            float4 _L2Cloud_Scale;   // x 1/shapeScale, y 1/detailScale, z 1/weatherScale, w noise resolution
            float4 _L2Cloud_Offset0; // xy shape wind offset, zw detail wind offset (tiles)
            float4 _L2Cloud_Offset1; // xy weather offset, z shape boil, w detail boil (tiles)
            float4 _L2Cloud_Layer;   // x base altitude, y thickness, z haze distance, w max distance (metres)
            float4 _L2Cloud_Light;   // x extinction per km, y forward g, z silver lining, w multi-scattering
            float4 _L2Cloud_Light2;  // x powder, y ambient, z brightness, w weather evolution
            float4 _L2Cloud_March;   // x ray steps, y light steps, z map texel angle (rad), w jitter seed
            float4 _L2Cloud_Strip;   // x first row, y row count, z blend weight of new result, w 1/map size
            float4 _L2Cloud_Range;   // x fade start, y max distance (metres), z coverage multiplier at max distance, w far step scale
            float4 _L2Cloud_Shape2;  // x base softness (fraction of layer height)
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
            };

            // One quad covering rows [Strip.x, Strip.x + Strip.y) of the map (same uv convention as
            // GetFullScreenTriangleTexCoord). Bands have an even height, so 2x2 pixel blocks are never half empty.
            Varyings VertBand(uint vertexID : SV_VertexID)
            {
                float x = (vertexID == 1u || vertexID == 3u || vertexID == 4u) ? 1.0 : 0.0;
                float y = (vertexID == 2u || vertexID == 4u || vertexID == 5u) ? 1.0 : 0.0;
                float2 raw = float2(x, (_L2Cloud_Strip.x + y * _L2Cloud_Strip.y) * _L2Cloud_Strip.w);
                Varyings o;
                o.positionCS = float4(raw * 2.0 - 1.0, UNITY_NEAR_CLIP_VALUE, 1.0);
                #if UNITY_UV_STARTS_AT_TOP
                o.uv = float2(raw.x, 1.0 - raw.y);
                #else
                o.uv = raw;
                #endif
                return o;
            }

            // Distance from a viewer on the ground to the shell at height H (curved earth, numerically stable).
            float ShellDistance(float dirY, float H)
            {
                float b = L2_EARTH_RADIUS * dirY;
                float c = 2.0 * L2_EARTH_RADIUS * H + H * H;
                return c / (b + sqrt(b * b + c));
            }

            float HeightAboveGround(float3 p)
            {
                return length(float3(p.x, p.y + L2_EARTH_RADIUS, p.z)) - L2_EARTH_RADIUS;
            }

            float4 Noise(float3 uvw, float lod)
            {
                return SAMPLE_TEXTURE3D_LOD(_L2Cloud_Noise, sampler_L2Cloud_Noise, uvw, lod);
            }

            // 0 inside the fade start distance, 1 at the max distance.
            float RangeFade(float distance)
            {
                return saturate((distance - _L2Cloud_Range.x) / max(_L2Cloud_Range.y - _L2Cloud_Range.x, 1.0));
            }

            float CoverageAt(float2 xz)
            {
                float w = Noise(float3(xz.x * _L2Cloud_Scale.z - _L2Cloud_Offset1.x, _L2Cloud_Light2.w,
                                       xz.y * _L2Cloud_Scale.z - _L2Cloud_Offset1.y), 1.0).a;
                float coverage = saturate(_L2Cloud_Shape.x + (w - 0.5) * 1.4 * _L2Cloud_Shape.y);
                // Thin the cloud field out with distance: fewer far clouds, not just fainter ones.
                return coverage * lerp(1.0, _L2Cloud_Range.z, RangeFade(length(xz)));
            }

            // Cumulus vertical profile: rounded top that reaches higher where coverage is denser.
            // The base is not one flat plane: the dense core of each cloud (noise n high) reaches the layer base, while
            // its thinner outer parts start higher up, by up to 'base softness' of the layer height. Seen from the
            // ground this gives domed, uneven undersides, without shrinking the clouds.
            float HeightProfile(float h, float coverage, float n)
            {
                float baseH = _L2Cloud_Shape2.x * saturate(1.3 - 1.5 * n);
                float bottom = smoothstep(baseH, baseH + 0.08, h);
                float topH = lerp(0.5, 1.0, coverage);
                float top = saturate((topH - h) / (topH * 0.55));
                return bottom * top * (2.0 - top); // ease-out: round crowns
            }

            float BaseShape(float3 p, float heightM, float h, float coverage, float lod)
            {
                float3 uvw = float3(p.x * _L2Cloud_Scale.x - _L2Cloud_Offset0.x,
                                    heightM * _L2Cloud_Scale.x - _L2Cloud_Offset1.z,
                                    p.z * _L2Cloud_Scale.x - _L2Cloud_Offset0.y);
                float raw = Noise(uvw, lod).r;
                float n = raw * HeightProfile(h, coverage, raw);
                return saturate((n - (1.0 - coverage)) / max(coverage, 0.05));
            }

            // Worley erosion: billowy cauliflower tops, wispy bases.
            float Erode(float base, float3 p, float heightM, float h, float lod)
            {
                float3 uvw = float3(p.x * _L2Cloud_Scale.y - _L2Cloud_Offset0.z,
                                    heightM * _L2Cloud_Scale.y - _L2Cloud_Offset1.w,
                                    p.z * _L2Cloud_Scale.y - _L2Cloud_Offset0.w);
                float4 dn = Noise(uvw, lod);
                float detail = dn.g * 0.625 + dn.b * 0.375;       // high at puff centres
                float mask = lerp(detail, 1.0 - detail, saturate(h * 3.0)); // bottom: wisps, top: round puffs
                float e = mask * _L2Cloud_Shape.w;
                return saturate((base - e) / max(1.0 - e, 1e-3));
            }

            // Henyey-Greenstein scaled so an isotropic medium = 1.
            float HG(float cosTheta, float g)
            {
                float g2 = g * g;
                return (1.0 - g2) / pow(max(1.0 + g2 - 2.0 * g * cosTheta, 1e-4), 1.5);
            }

            float4 March(float2 uv, float2 pixel)
            {
                float r;
                float3 dir = L2Sky_CloudUVToDir(uv, r);
                if (r > 1.0 || dir.y <= 0.0) return 0;

                float Hb = _L2Cloud_Layer.x;
                float T = _L2Cloud_Layer.y;
                float tEnter = ShellDistance(dir.y, Hb);
                // Rays that reach the layer beyond the max distance cost nothing.
                float maxDistance = _L2Cloud_Range.y;
                if (tEnter > maxDistance) return 0;
                float tExit = min(ShellDistance(dir.y, Hb + T), maxDistance);
                // Grazing rays near the horizon are capped: beyond this they are mostly haze, and long steps would alias.
                float marchLength = min(tExit - tEnter, T * 3.5);

                // Far rays are hazy and small on screen: march them with fewer steps.
                float rangeT = RangeFade(tEnter);
                int steps = max(6, (int)(_L2Cloud_March.x * lerp(1.0, _L2Cloud_Range.w, rangeT) + 0.5));
                int lightSteps = (int)_L2Cloud_March.y;
                float extinction = _L2Cloud_Light.x * 0.001 * _L2Cloud_Shape.z;

                // Adaptive stepping. A coarse step through a dense cloud can go from clear to opaque in one jump, so the
                // visible cloud surface snaps to a few step positions -> stripes (worst in thick, dense storm clouds).
                // Empty air is crossed with coarse steps; on entering a cloud the ray backs up and re-enters with finer
                // steps. Only the cloud's visible surface needs them: once the ray is half absorbed it goes coarse again
                // (see below). Capped at 2x: 4x made rain and storm ~40% more expensive for no visible difference once
                // the map is accumulated and denoised. Thin, soft clouds need no refinement and cost nothing extra.
                float coarseStep = marchLength / steps;
                float refine = clamp(extinction * coarseStep, 1.0, 2.0);
                float fineStep = coarseStep / refine;
                int emptyLimit = (int)refine + 2;      // fine samples outside a cloud before going coarse again
                int maxIter = steps * 2;               // hard cap on cost
                float tEnd = tEnter + marchLength;

                // Mip level from how much world one map texel covers at this distance (no derivatives inside loops).
                float footprint = tEnter * _L2Cloud_March.z;
                float lodBase = max(0.0, log2(footprint * _L2Cloud_Scale.x * _L2Cloud_Scale.w));
                float lodDetail = max(0.0, log2(footprint * _L2Cloud_Scale.y * _L2Cloud_Scale.w));

                float3 L = _L2Sky_LightDir.xyz;
                float cosA = dot(dir, L);
                float g = _L2Cloud_Light.y;
                // Multiple-scattering octaves (Hillaire 2016): each octave weaker, less extinct, more isotropic.
                float phase0 = lerp(HG(cosA, -0.25), HG(cosA, g), 0.7) + _L2Cloud_Light.z * 0.12 * HG(cosA, 0.9);
                float phase1 = lerp(HG(cosA, -0.12), HG(cosA, g * 0.5), 0.7);
                float phase2 = 1.0;
                float ms = _L2Cloud_Light.w;

                float3 lightCol = _L2Sky_LightColor.rgb;
                float3 ambTop = lerp(_L2Sky_HorizonColor.rgb, _L2Sky_ZenithColor.rgb, 0.5) * 1.1;
                float3 ambBottom = _L2Sky_HorizonColor.rgb * 0.45 + lightCol * 0.04;
                float lightStepBase = T * 0.06 / max(L.y, 0.25);

                // Jitter the start to trade banding for noise. R2 low-discrepancy sequence across texels (neighbours
                // get evenly spread offsets: the leftover noise is fine-grained, which the 3x3 denoise removes) and the
                // golden ratio over time (each texel walks through evenly spread offsets, so accumulation converges).
                float jitter = frac(dot(floor(pixel), float2(0.7548776662, 0.5698402910)) + _L2Cloud_March.w * 0.61803399);
                float t = tEnter + coarseStep * jitter;
                float stepLen = coarseStep;
                bool refined = false;
                int emptyRun = 0;

                float3 scattered = 0;
                float transmittance = 1.0;
                float depthSum = 0.0, weightSum = 0.0;

                UNITY_LOOP
                for (int i = 0; i < maxIter && t < tEnd; i++)
                {
                    float3 p = dir * t;
                    float heightM = HeightAboveGround(p);
                    float h = (heightM - Hb) / T;
                    float coverage = CoverageAt(p.xz);
                    float base = BaseShape(p, heightM, h, coverage, lodBase);

                    if (base > 0.002 && !refined && refine > 1.01)
                    {
                        // Just hit a cloud with a coarse step: back up and enter it again with fine steps.
                        refined = true;
                        emptyRun = 0;
                        stepLen = fineStep;
                        t = max(t - coarseStep + fineStep * jitter, tEnter);
                        continue;
                    }

                    UNITY_BRANCH
                    if (base > 0.002)
                    {
                        emptyRun = 0;
                        float dens = Erode(base, p, heightM, h, lodDetail);
                        if (dens > 0.002)
                        {
                            // Optical depth towards the light, steps growing geometrically (cone-ish).
                            float od = 0.0;
                            float lt = 0.0;
                            float seg = lightStepBase * (0.6 + 0.8 * jitter); // jittered too: no shadow banding at few light steps
                            UNITY_LOOP
                            for (int k = 0; k < lightSteps; k++)
                            {
                                lt += seg;
                                float3 lp = p + L * lt;
                                float lhM = HeightAboveGround(lp);
                                float lh = (lhM - Hb) / T;
                                // Coarser mips for the longer, further steps (a cone): fewer texture-cache misses in
                                // thick storm clouds, whose light steps reach kilometres away.
                                float ld = BaseShape(lp, lhM, lh, coverage, lodBase + 1.0 + 0.5 * k);
                                // First (short) step sees the billow detail: each puff shadows its neighbours,
                                // which is what makes cumulus read as crisp cauliflower.
                                if (k == 0 && ld > 0.002) ld = Erode(ld, lp, lhM, lh, lodDetail);
                                od += ld * seg;
                                seg *= 1.8;
                            }
                            od *= extinction;

                            float sun = exp(-od) * phase0
                                      + ms * exp(-od * 0.25) * phase1
                                      + ms * ms * exp(-od * 0.0625) * phase2;
                            float powder = lerp(1.0, 1.0 - exp(-dens * 4.0), _L2Cloud_Light2.x * saturate(0.5 - 0.5 * cosA));
                            float3 ambient = lerp(ambBottom, ambTop, saturate(h)) * _L2Cloud_Light2.y;
                            float3 S = lightCol * (sun * powder) + ambient;

                            float sampleT = exp(-dens * extinction * stepLen);
                            float absorbed = transmittance * (1.0 - sampleT);
                            scattered += S * absorbed;
                            depthSum += t * absorbed;
                            weightSum += absorbed;
                            transmittance *= sampleT;
                            if (transmittance < 0.02) break;
                            // The surface is resolved: what lies deeper barely shows, so cross it with coarse steps.
                            if (refined && transmittance < 0.5) { stepLen = coarseStep; refine = 1.0; }
                        }
                    }
                    else if (refined && ++emptyRun >= emptyLimit)
                    {
                        refined = false;          // left the cloud: cross the gap with coarse steps again
                        stepLen = coarseStep;
                    }
                    t += stepLen;
                }

                float alpha = saturate((1.0 - transmittance) / 0.98);
                scattered *= _L2Cloud_Light2.z;
                // Overcast weather: clouds lit by a grey sky, not a blue one.
                float cloudLum = dot(scattered, float3(0.2126, 0.7152, 0.0722));
                scattered = lerp(scattered, cloudLum.xxx, saturate(_L2Sky_CloudParams.y * 1.25));

                // Aerial perspective at the cloud's average depth.
                float depth = weightSum > 0.0 ? depthSum / weightSum : tEnter;
                float haze = 1.0 - exp(-depth / _L2Cloud_Layer.z);
                scattered = lerp(scattered, L2Sky_EvaluateBackground(dir) * alpha, haze);

                // Soft edge over the last third of the fade range, so the cloud field never ends in a hard line.
                // Haze only tints the cloud towards the sky colour (above); it must not make the cloud see-through,
                // or the sun, moon and stars behind a thick far cloud would shine through it.
                float edge = 1.0 - smoothstep(0.66, 1.0, RangeFade(depth));
                float fade = edge * saturate(dir.y * 25.0);
                return float4(scattered * fade, alpha * fade);
            }

            // Pass 0: raymarch this band and blend it with the newest finished map (temporal accumulation).
            float4 FragMarch(Varyings input) : SV_Target
            {
                float4 current = March(input.uv, input.positionCS.xy);
                float blend = _L2Cloud_Strip.z;
                UNITY_BRANCH
                if (blend >= 0.999) return current;
                float4 history = LOAD_TEXTURE2D(_L2Cloud_History, uint2(input.positionCS.xy));
                return lerp(history, current, blend);
            }

            // Pass 1: edge-aware 3x3 (binomial) smoothing of a marched band. Neighbours across a cloud edge (very different
            // opacity) get little weight, so edges stay crisp while the leftover jitter noise is averaged away.
            float4 FragDenoise(Varyings input) : SV_Target
            {
                int2 p = int2(input.positionCS.xy);
                int size = (int)round(1.0 / _L2Cloud_Strip.w);
                float4 c = LOAD_TEXTURE2D(_L2Cloud_Scratch, p);
                float4 sum = c * 4.0;
                float wsum = 4.0;
                UNITY_UNROLL
                for (int dy = -1; dy <= 1; dy++)
                {
                    UNITY_UNROLL
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int2 q = clamp(p + int2(dx, dy), 0, size - 1);
                        float4 n = LOAD_TEXTURE2D(_L2Cloud_Scratch, q);
                        float k = (dx == 0 || dy == 0) ? 2.0 : 1.0;
                        float w = k * saturate(1.0 - abs(n.a - c.a) * 4.0);
                        sum += n * w;
                        wsum += w;
                    }
                }
                return sum / wsum;
            }
        ENDHLSL

        Pass
        {
            Name "March"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertBand
            #pragma fragment FragMarch
            ENDHLSL
        }

        Pass
        {
            Name "Denoise"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertBand
            #pragma fragment FragDenoise
            ENDHLSL
        }
    }
    Fallback Off
}
