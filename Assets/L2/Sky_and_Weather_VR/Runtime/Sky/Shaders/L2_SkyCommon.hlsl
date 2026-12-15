#ifndef L2_SKY_COMMON_INCLUDED
#define L2_SKY_COMMON_INCLUDED

// Globals written every update by L2.SkyWeatherVR.TimeOfDayController (see SkyShaderIDs.cs).
// Shared with other sky-related shaders (e.g. clouds) so they light themselves from the same time of day.
float4 _L2Sky_ZenithColor;
float4 _L2Sky_HorizonColor;
float4 _L2Sky_GroundColor;
float4 _L2Sky_SunGlowColor;
float4 _L2Sky_SunDiscColor;
float4 _L2Sky_MoonColor;
float4 _L2Sky_SunDir;      // xyz = direction towards the sun (world), w = sun elevation sin
float4 _L2Sky_MoonDir;     // xyz = direction towards the moon (world), w = illuminated fraction (0 new - 1 full)
float4 _L2Sky_Shape;       // x zenith exponent, y ground blend, z horizon offset, w exposure
float4 _L2Sky_Glow;        // x sun halo power, y horizon glow strength
float4 _L2Sky_SunMoon;     // x sun inner cos, y sun outer cos, z moon inner cos, w moon outer cos
float4 _L2Sky_SunGlare;    // x glare strength, y ray count, z ray length (rad), w glow radius (rad)
float4 _L2Sky_MoonRight;   // xyz moon-disc right axis (world, lunar east), w = moon texture lod bias (log2 texels per rad)
float4 _L2Sky_MoonUp;      // xyz moon-disc up axis (world, lunar north), w = sun softness (fraction of radius)
float4 _L2Sky_MoonParams;  // x halo strength, y earthshine, z sun radius (rad), w moon radius (rad)
float4 _L2Sky_Stars;       // x night amount 0-1 (drives the limiting magnitude), y density, z size, w twinkle speed
float4 _L2Sky_Stars3;      // x star map intensity (0 = procedural stars), y RA offset (rad), zw star map size (texels)
float4 _L2Sky_Stars4;      // x star amount (1 = all), y twinkle strength, z fraction of stars that twinkle
float4 _L2Sky_Stars2;      // x Milky Way intensity, y star brightness, z limiting magnitude (darkest sky), w moon washout
float4x4 _L2Sky_StarMatrix; // world dir -> rotating star sphere
float4 _L2Sky_LightDir;    // xyz = direction towards the main light (sun by day, moon by night)
float4 _L2Sky_LightColor;  // rgb = main light colour * intensity (linear)
float4 _L2Sky_AuroraParams; // x = aurora intensity after the night fade (0 = off, the map is not sampled)
float4 _L2Sky_Lightning;   // xyz = direction towards the current lightning flash, w = flash strength (0 = none)
float4 _L2Sky_CloudParams; // x = 1 when a CloudLayer is publishing _L2Sky_CloudMap, y = overcast amount (0-1),
                           // z = crossfade weight of _L2Sky_CloudMap over _L2Sky_CloudMapPrev

// Sky colour without sun disc / moon / stars. Cheap enough to call from other shaders (fog, clouds).
half3 L2Sky_EvaluateBackground(float3 dir)
{
    float y = dir.y - _L2Sky_Shape.z;
    half up = saturate(y);
    half3 sky = lerp(_L2Sky_HorizonColor.rgb, _L2Sky_ZenithColor.rgb, pow(up, _L2Sky_Shape.x));

    // 1 - exp(-k * depthBelowHorizon)
    half groundT = 1.0 - exp2(-max(-y, 0.0) * _L2Sky_Shape.y * 1.4427);
    half3 col = lerp(sky, _L2Sky_GroundColor.rgb, groundT);

    float sunDot = dot(dir, _L2Sky_SunDir.xyz);
    half halo = pow(saturate(sunDot), _L2Sky_Glow.x);
    half towardSun = sunDot * 0.5 + 0.5;
    half horizonBand = pow(1.0 - up, 4.0) * towardSun * towardSun * (1.0 - groundT);
    col += _L2Sky_SunGlowColor.rgb * (halo + horizonBand * _L2Sky_Glow.y);

    // Overcast weather: the sky behind and between clouds turns grey and darker.
    half overcast = _L2Sky_CloudParams.y;
    half lum = dot(col, half3(0.2126, 0.7152, 0.0722));
    col = lerp(col, lum.xxx * 0.9, saturate(overcast * 1.25)) * (1.0 - 0.45 * overcast);
    return col;
}

// Hemispherical cloud map: azimuthal-equidistant projection, centre = zenith, unit circle = horizon.
// Uniform texels per degree, which matches how the headset samples the sky.
float2 L2Sky_DirToCloudUV(float3 dir)
{
    float zenithAngle = acos(clamp(dir.y, -1.0, 1.0));
    float r = zenithAngle * (2.0 / PI);
    float2 h = dir.xz * rsqrt(max(dot(dir.xz, dir.xz), 1e-8));
    return 0.5 + 0.5 * r * h;
}

float3 L2Sky_CloudUVToDir(float2 uv, out float r)
{
    float2 p = uv * 2.0 - 1.0;
    r = length(p);
    float zenithAngle = r * (PI * 0.5);
    float s = sin(zenithAngle);
    float2 h = p / max(r, 1e-6);
    return float3(h.x * s, cos(zenithAngle), h.y * s);
}

#endif
