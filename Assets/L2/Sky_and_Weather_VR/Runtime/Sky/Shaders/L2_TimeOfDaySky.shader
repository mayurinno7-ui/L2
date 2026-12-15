// L2 Sky & Weather VR - time-of-day procedural sky for URP (Meta Quest friendly).
// All time-varying values are global shader properties written by TimeOfDayController,
// so the material asset itself never changes at runtime.
// Cost: ~1 normalize, 3 pow, a few lerps per pixel (+ optional star hash). Only uncovered pixels are shaded.
Shader "L2/Sky & Weather VR/Time Of Day Sky"
{
    Properties
    {
        [Toggle(_L2SKY_STARS)] _L2SkyStars ("Stars", Float) = 1
        [Toggle(_L2SKY_MOON)]  _L2SkyMoon  ("Moon", Float) = 1
        [Toggle(_L2SKY_CLOUDS)] _L2SkyClouds ("Clouds (from Cloud Layer)", Float) = 1
        [Toggle(_L2SKY_DITHER)] _L2SkyDither ("Dither (hide gradient banding)", Float) = 1
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Background"
            "RenderType" = "Background"
            "RenderPipeline" = "UniversalPipeline"
            "PreviewType" = "Skybox"
        }
        Cull Off
        ZWrite Off

        Pass
        {
            Name "Sky"

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma shader_feature_local_fragment _L2SKY_STARS
            #pragma shader_feature_local_fragment _L2SKY_MOON
            #pragma shader_feature_local_fragment _L2SKY_DITHER
            #pragma shader_feature_local_fragment _L2SKY_CLOUDS

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "L2_SkyCommon.hlsl"

            TEXTURE2D(_L2Sky_CloudMap);     // newest finished cloud map
            TEXTURE2D(_L2Sky_CloudMapPrev); // the one before it (CloudLayer builds the next map in the background)
            TEXTURE2D(_L2Sky_AuroraMap);
            TEXTURE2D(_L2Sky_MilkyWay);
            TEXTURE2D(_L2Sky_StarMap);
            TEXTURE2D(_L2Sky_MoonTex);
            SAMPLER(sampler_L2Sky_linear_clamp);  // inline sampler state (name contains "linear" + "clamp")
            SAMPLER(sampler_L2Sky_linear_repeat); // for the Milky Way's galactic longitude wrap
            SAMPLER(sampler_L2Sky_trilinear_clamp); // moon albedo (explicit lod)

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 viewDirWS  : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                // The skybox mesh is centred on the camera with no rotation, so object position == view direction.
                output.viewDirWS = input.positionOS.xyz;
                return output;
            }

            // Dave Hoskins "hash without sine" - stable on mobile GPUs.
            float3 Hash33(float3 p)
            {
                p = frac(p * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yxz + 33.33);
                return frac((p.xxy + p.yxx) * p.zyx);
            }

            // Star colour from its temperature (spectral class): blue-white O/B/A ... yellow G ... orange-red K/M.
            half3 StarColor(half t)
            {
                half3 c = lerp(half3(0.66, 0.77, 1.00), half3(0.93, 0.95, 1.00), saturate(t * 4.0));
                c = lerp(c, half3(1.00, 0.95, 0.86), saturate(t * 4.0 - 1.0));
                c = lerp(c, half3(1.00, 0.84, 0.64), saturate(t * 4.0 - 2.0));
                return lerp(c, half3(1.00, 0.68, 0.48), saturate(t * 4.0 - 3.0));
            }

            // Realistic star field in the rotating star frame.
            //  - Magnitudes follow the real count law (about 3x more stars per fainter magnitude), so a few bright
            //    stars stand out among many faint ones; only stars brighter than limitMag are drawn, which makes the
            //    brightest stars appear first at dusk and the faint ones only in full darkness.
            //  - Brightness is perceptual (10^(-0.2 m)) rather than physical so faint stars stay visible on an LDR panel.
            //  - Airmass adds extinction (dimmer near the horizon) and scintillation (stronger and coloured low down).
            half3 Stars(float3 starDir, float airmass, half limitMag, half band)
            {
                float3 p = starDir * _L2Sky_Stars.y;
                float3 cell = floor(p);
                float3 h = Hash33(cell);
                float3 h2 = Hash33(cell + 17.31);

                // More stars along the Milky Way.
                if (h.x > 0.42 + 0.4 * band) return 0;

                // N(<m) proportional to 10^(m/2): m = mFaintest + 2 log10(u). Brightest naked-eye stars ~ -1.5.
                // At the default density this gives ~1000 naked-eye stars in a 90-degree view of a dark, moonless sky.
                float mag = max(8.8 + 2.0 * log10(max(h2.x, 1e-7)), -1.5);
                float apparent = mag + 0.22 * airmass; // V-band extinction ~0.22 mag per airmass
                half fade = saturate((limitMag - apparent) / 0.7);
                if (fade <= 0.0) return 0;

                half L = exp2(-0.6644 * (apparent - 1.5)); // 10^(-0.2 (m - 1.5)): mag 6 -> 0.13, mag 1 -> 1.3, Sirius -> 4
                float3 starPos = cell + 0.5 + (h - 0.5) * 0.6;
                float d = length(p - starPos);
                // Anti-aliased with the pixel footprint so tiny stars do not shimmer in the headset.
                float w = max(fwidth(d), 1e-4);
                float r = _L2Sky_Stars.z * (0.75 + 0.5 * saturate(L));
                half core = saturate((r + w - d) / (2.0 * w)) * saturate(r / w);
                // Bright stars bloom a little in the eye.
                half glow = saturate(L - 1.0) * 0.3 * exp2(-d * d / (r * r * 8.0));

                // Scintillation: faint overhead, strong (and colour-shifting) near the horizon.
                float t = _Time.y * _L2Sky_Stars.w;
                float amp = lerp(0.06, 0.6, saturate((airmass - 1.0) / 8.0)) * _L2Sky_Stars4.y * 2.5
                          * step(frac(h.y * 7.31 + h2.z * 3.17), _L2Sky_Stars4.z); // only some stars twinkle
                float3 ph = h2.yzx * 6.2832;
                half3 tw = 1.0 + amp * (0.6 * sin(t * (2.0 + 2.0 * h2.y) + ph) + 0.4 * sin(t * (3.7 + 3.0 * h2.z) + ph.zxy));
                tw = lerp(tw.ggg, tw, saturate((airmass - 2.5) / 6.0));

                return StarColor(pow(h.z, 0.85)) * (L * fade * (core + glow)) * max(tw, 0.0);
            }

            // Star-frame direction -> real equatorial direction (right-handed: x = RA 0h, y = RA 6h, z = north pole).
            // The star frame's +Z is the north celestial pole; right ascension grows towards -Y (east), because the
            // sky turns the other way. raOffset sets which RA is due south/north at a given clock time (the season).
            float3 StarToEquatorial(float3 s, float raOffset)
            {
                float c = cos(raOffset), sn = sin(raOffset);
                float x = s.x, y = -s.y;
                return float3(x * c - y * sn, x * sn + y * c, s.z);
            }

            // Equatorial -> galactic (IAU J2000) -> uv of an equirectangular galactic map such as NASA SVS
            // "Deep Star Maps" (galactic centre in the middle, longitude increasing to the left, north at the top).
            float2 EquatorialToGalacticMapUV(float3 e)
            {
                float3 g;
                g.x = dot(float3(-0.0548755604, -0.8734370902, -0.4838350155), e);
                g.y = dot(float3( 0.4941094279, -0.4448296300,  0.7469822445), e);
                g.z = dot(float3(-0.8676661490, -0.1980763734,  0.4559837762), e);
                float l = atan2(g.y, g.x);
                float b = asin(clamp(g.z, -1.0, 1.0));
                return float2(0.5 - l * (0.5 / PI), 0.5 + b / PI);
            }

            // Star-frame direction -> Milky Way texture uv (galactic longitude / latitude).
            // The galactic north pole is 62.9 degrees from the celestial pole (the star frame's +Z).
            float2 GalacticUV(float3 s)
            {
                const float3 n  = float3(0.8899, 0.0, 0.4561);  // galactic north pole
                const float3 e1 = float3(0.0, 1.0, 0.0);        // towards the galactic centre
                const float3 e2 = float3(-0.4561, 0.0, 0.8899);
                float lon = atan2(dot(s, e2), dot(s, e1));
                float lat = asin(clamp(dot(s, n), -1.0, 1.0));
                return float2(lon * (0.5 / PI) + 0.5, lat / PI + 0.5);
            }

            // Cloud map at uv: crossfade from the previous to the newest finished map while the next one is being built,
            // so a map is only ever shown whole (no band edges) and changes stay smooth.
            half4 SampleClouds(float2 uv)
            {
                half4 prev = SAMPLE_TEXTURE2D_LOD(_L2Sky_CloudMapPrev, sampler_L2Sky_linear_clamp, uv, 0);
                half4 next = SAMPLE_TEXTURE2D_LOD(_L2Sky_CloudMap, sampler_L2Sky_linear_clamp, uv, 0);
                return lerp(prev, next, (half)_L2Sky_CloudParams.z);
            }

            // Atmospheric refraction lifts the lower limb more than the upper one, so near the horizon the sun and moon
            // look flattened: ~5' of a ~32' disc (about 16%) right at the horizon, fading out within a few degrees.
            // Stretches dir's vertical offset from 'centre', so a round-disc test then yields the flattened shape.
            float3 RefractionFlatten(float3 dir, float3 centre)
            {
                float squash = 0.16 * exp(-max(centre.y, 0.0) * 38.0); // e-folds every ~1.5 degrees of elevation
                float3 v = float3(0.0, 1.0, 0.0) - centre * centre.y;   // vertical direction on the sky at 'centre'
                float vl = dot(v, v);
                if (vl < 1e-6) return dir;
                v *= rsqrt(vl);
                return dir + v * (dot(dir - centre, v) * squash / (1.0 - squash));
            }

            // Glare that the eye adds around a bright sun (after Spencer et al. 1995, "Physically-based glare effects"):
            //  - a small blown-out core, only a little larger than the disc;
            //  - veiling glare: light scattered in the eye, falling off roughly as 1/angle^2;
            //  - the ciliary corona: many very fine radial needles of random length and strength (not a neat
            //    star of a few thick spikes), which flicker slowly. They come from the viewer's own eye, so they are
            //    fixed to the head and turn with head roll. theta = angle from the sun centre.
            half SunGlare(float3 dir, float3 sunDir, float theta, float pixelAngle, float limit)
            {
                float r0 = _L2Sky_SunGlare.w;
                float q = theta / r0;
                half fade = saturate(1.0 - theta / limit);
                fade *= fade;
                half veil = r0 / (theta + r0);
                half glow = 1.5 * exp(-q * q) + 1.1 * veil * veil + 0.12 * veil;

                float3 camUp = UNITY_MATRIX_V[1].xyz;
                float3 up = camUp - sunDir * dot(camUp, sunDir);
                up *= rsqrt(max(dot(up, up), 1e-6));
                float3 right = cross(sunDir, up);
                float3 off = dir - sunDir;
                float a = atan2(dot(off, right), dot(off, up));

                // One needle per angular bin, at a random position inside it.
                float n = _L2Sky_SunGlare.y;
                float k = a * (n / TWO_PI) + n;
                float bin = floor(k);
                float id = fmod(bin, n);
                float3 h = frac(sin(id * float3(12.9898, 78.233, 37.719) + float3(4.1, 1.7, 9.3)) * 43758.5453);
                float da = (k - (bin + 0.15 + 0.7 * h.x)) * (TWO_PI / n);
                float len = _L2Sky_SunGlare.z * (0.25 + 0.75 * sqrt(h.y));
                half strength = 0.15 + 0.85 * h.z * h.z * h.z;
                strength *= 0.75 + 0.25 * sin(_Time.y * (0.5 + 1.5 * h.x) + h.y * 6.2832);
                float t = saturate(theta / len);
                // About a pixel wide (no shimmering in the headset), only starting at the edge of the core.
                float width = pixelAngle * 0.7 + theta * 0.006;
                float perp = theta * abs(sin(da));
                half needle = strength * exp(-(perp * perp) / (width * width)) * (1.0 - t) * (1.0 - t)
                            * saturate(q - 0.6) * sqrt(veil);

                return glow * fade + needle;
            }

            // Moon disc. The albedo map is equirectangular (selenographic longitude 0 in the middle, east to the right,
            // north up, e.g. the bundled L2_MoonAlbedo or NASA's CGI Moon Kit colour map). It is lit by the real sun
            // direction, so the phase, the tilt of the terminator and earthshine all follow from the geometry.
            // Lommel-Seeliger reflectance (mu0 / (mu0 + mu)): a full moon looks evenly bright out to the limb, like the
            // real one (no limb darkening). coverage = anti-aliased disc mask (used to hide the stars behind the moon).
            half3 MoonDisc(float3 dir, float pixelAngle, out half coverage)
            {
                coverage = 0;
                half3 result = 0;
                float3 c = _L2Sky_MoonDir.xyz;
                float3 d = RefractionFlatten(dir, c);
                float R = _L2Sky_MoonParams.w;
                float2 p = float2(dot(d, _L2Sky_MoonRight.xyz), dot(d, _L2Sky_MoonUp.xyz)) / R;
                float r2 = dot(p, p);
                UNITY_BRANCH
                if (r2 < 1.1 && dot(d, c) > 0.0)
                {
                float r = sqrt(r2);
                coverage = saturate((1.0 - r) * R / max(pixelAngle, 1e-5) + 0.5);
                float mz = sqrt(saturate(1.0 - r2));
                float3 n = p.x * _L2Sky_MoonRight.xyz + p.y * _L2Sky_MoonUp.xyz - mz * c; // surface normal, facing us
                float mu0 = dot(n, _L2Sky_SunDir.xyz);
                half lit = min(2.0 * max(mu0, 0.0) / max(mu0 + mz, 0.05), 1.5);

                float2 uv = float2(atan2(p.x, mz) * (0.5 / PI) + 0.5, asin(clamp(p.y, -1.0, 1.0)) * (1.0 / PI) + 0.5);
                float lod = _L2Sky_MoonRight.w + log2(max(pixelAngle, 1e-6));
                half3 albedo = SAMPLE_TEXTURE2D_LOD(_L2Sky_MoonTex, sampler_L2Sky_trilinear_clamp, uv, lod).rgb;

                // Earthshine: sunlight reflected by the Earth faintly lights the dark side, most around a thin
                // crescent (seen from the Moon the Earth is then nearly full).
                half dark = 1.0 - _L2Sky_MoonDir.w;
                half earth = _L2Sky_MoonParams.y * dark * dark * dark;
                result = albedo * ((lit + earth) * coverage);
                }
                return result;
            }

            // Glow around the moon: a tight bright rim (as in photos and to the dark-adapted eye) plus a wide aureole
            // of forward scattering in the air. Scaled by the lit fraction: a crescent barely glows.
            // The rim glow only hugs the lit limb: at a quarter moon it follows the bright half, not the dark one.
            half MoonHalo(float3 dir, float theta, half cover, float limit)
            {
                float R = _L2Sky_MoonParams.w;
                float3 c = _L2Sky_MoonDir.xyz;
                float o = max(theta - R, 0.0);
                half k = _L2Sky_MoonDir.w;
                float3 toSun = _L2Sky_SunDir.xyz - c * dot(_L2Sky_SunDir.xyz, c);
                float3 off = dir - c;
                half facing = dot(off, toSun) * rsqrt(max(dot(off, off) * dot(toSun, toSun), 1e-12));
                half rimSide = saturate(facing + 2.0 * k - 0.5);
                half fade = saturate(1.0 - theta / limit);
                return _L2Sky_MoonParams.x * k * sqrt(k) * fade * fade
                     * (0.6 * exp(-o / (0.15 * R)) * (1.0 - cover) * rimSide + 0.25 * exp(-theta / (2.5 * R)));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                float3 dir = normalize(input.viewDirWS);
                float pixelAngle = length(fwidth(dir)); // angular size of this pixel (outside any branch)
                half3 col = L2Sky_EvaluateBackground(dir);

                // Cloud map, fetched first: it is needed to hide the moon and stars as well as to composite.
                half4 cloud = 0;
                #if defined(_L2SKY_CLOUDS)
                UNITY_BRANCH
                if (_L2Sky_CloudParams.x > 0.5 && dir.y > 0.0)
                    cloud = SampleClouds(L2Sky_DirToCloudUV(dir));
                #endif
                // Point lights (stars, the moon) vanish behind clouds much faster than the diffuse sky glow does:
                // even a thin cloud scatters away nearly all of a star's light. On top of the (1 - alpha) of the
                // composite below, they are cut by (1 - alpha)^3, so 50% cloud leaves ~6% of a star instead of 50%.
                half behindCloud = 1.0 - cloud.a;
                half pointLightPass = behindCloud * behindCloud * behindCloud;
                // The sun disc is so bright that even the few percent the composite lets through would still show a
                // white disc through a thick cloud. Its direct light is cut by (1 - alpha)^2 on top of the composite
                // (total (1 - alpha)^3): through thin cloud it stays visible but dimmed, behind dense cloud it is gone.
                half sunPass = behindCloud * behindCloud;

                half aboveHorizon = saturate((dir.y - _L2Sky_Shape.z) * 60.0 + 0.5);
                half clearSky = 1.0 - _L2Sky_CloudParams.y; // overcast hides sun, moon and stars

                // ---- Sun disc ----
                float3 sunDir = _L2Sky_SunDir.xyz;
                float sunR = _L2Sky_MoonParams.z;
                float sunTheta = length(RefractionFlatten(dir, sunDir) - sunDir);
                half sunDisc = 0;
                UNITY_BRANCH
                if (sunTheta < sunR * 1.1 && dot(dir, sunDir) > 0.0)
                {
                    float sr = sunTheta / sunR;
                    half edge = saturate((1.0 - sr) / max(_L2Sky_MoonUp.w, pixelAngle / sunR));
                    float mu = sqrt(saturate(1.0 - sr * sr));
                    // Limb darkening (visible light): the real sun's edge is about half as bright as its centre.
                    // Only shows when the disc is not saturated, i.e. a low, reddened sun you can look at.
                    sunDisc = edge * (1.0 - 0.47 * (1.0 - mu) - 0.23 * (1.0 - mu) * (1.0 - mu));
                }
                col += _L2Sky_SunDiscColor.rgb * (sunDisc * aboveHorizon * clearSky * sunPass);

                // ---- Moon ----
                half moonCover = 0;
                #if defined(_L2SKY_MOON)
                float3 moonDir = _L2Sky_MoonDir.xyz;
                // Extinction: the low moon turns yellow-orange and dims (more air, blue scattered away).
                float moonY = max(moonDir.y, 0.0);
                float moonAir = 1.0 / (moonY + 0.025 * exp(-11.0 * moonY));
                half3 moonTint = _L2Sky_MoonColor.rgb * exp(-(min(moonAir, 15.0) - 1.0) * half3(0.025, 0.06, 0.14));
                half3 moon = MoonDisc(dir, pixelAngle, moonCover);
                col += moon * moonTint * (aboveHorizon * clearSky * pointLightPass);
                #endif

                #if defined(_L2SKY_STARS)
                UNITY_BRANCH
                if (_L2Sky_Stars.x > 0.001 && dir.y > -0.02 && clearSky > 0.001)
                {
                    float y = max(dir.y, 0.0);
                    float airmass = 1.0 / (y + 0.025 * exp(-11.0 * y));        // 1 overhead, ~40 at the horizon
                    half3 atmosphere = exp(-airmass * half3(0.08, 0.13, 0.24)); // dimmer and redder towards the horizon
                    half horizonFade = saturate(dir.y * 30.0 + 0.3);
                    float3 starDir = mul((float3x3)_L2Sky_StarMatrix, dir);

                    // A bright moon above the horizon washes out faint stars and the Milky Way.
                    half moonLight = saturate(_L2Sky_MoonDir.y * 4.0) * saturate(dot(_L2Sky_MoonColor.rgb, half3(0.4, 0.4, 0.4)))
                                   * _L2Sky_MoonDir.w * _L2Sky_Stars2.w; // a crescent hardly washes out the stars
                    // Twilight -> darkness: the limiting magnitude rises, so stars appear brightest-first.
                    half limitMag = lerp(-1.5, _L2Sky_Stars2.z, _L2Sky_Stars.x) - 2.0 * moonLight;
                    // Star amount: each magnitude brighter cuts the count ~2.5x (0.5 -> ~1.5 mag -> ~4x fewer stars).
                    limitMag -= (1.0 - _L2Sky_Stars4.x) * 3.0;

                    half band = 0;
                    half3 milkyWay = 0;
                    UNITY_BRANCH
                    if (_L2Sky_Stars2.x > 0.001 && _L2Sky_Stars3.x <= 0.0)
                    {
                        half4 mw = SAMPLE_TEXTURE2D_LOD(_L2Sky_MilkyWay, sampler_L2Sky_linear_repeat, GalacticUV(starDir), 0);
                        band = mw.a;
                        // Only visible in real darkness and without a bright moon.
                        half dark = smoothstep(0.7, 1.0, _L2Sky_Stars.x) * (1.0 - 0.85 * moonLight);
                        milkyWay = mw.rgb * (_L2Sky_Stars2.x * 0.12 * dark);
                    }

                    UNITY_BRANCH
                    if (_L2Sky_Stars3.x > 0.0)
                    {
                        // ---- Photographic star map (e.g. NASA SVS Deep Star Maps, galactic equirectangular) ----
                        float2 uv = EquatorialToGalacticMapUV(StarToEquatorial(starDir, _L2Sky_Stars3.y));
                        // Level 0 for the stars: the map is ~1 texel per headset pixel. Explicit LODs, so no seam at the wrap.
                        half3 map = SAMPLE_TEXTURE2D_LOD(_L2Sky_StarMap, sampler_L2Sky_linear_repeat, uv, 0).rgb;
                        // Point stars = what rises above the local diffuse glow (Milky Way, Magellanic Clouds, faint
                        // unresolved stars; an 8x8-texel average from mip 3). Star Amount and twinkling act on that part
                        // only, and only what they take away is subtracted from the photo, so the glow (and, at Star
                        // Amount 1 without twinkling, the whole photo) stays exactly as it was.
                        half3 glow = SAMPLE_TEXTURE2D_LOD(_L2Sky_StarMap, sampler_L2Sky_linear_repeat, uv, 3).rgb;
                        half3 starsRaw = max(map - glow, 0.0);
                        half3 stars = starsRaw;
                        // Star Amount: drop the faintest point stars first (perceptual space, renormalised so the
                        // brightest stars keep their brightness).
                        half cut = (1.0 - _L2Sky_Stars4.x) * 0.45;
                        half3 gs = sqrt(stars);
                        gs = max(gs - cut, 0.0) / (1.0 - cut);
                        stars = gs * gs;

                        // Scintillation, strongest near the horizon. One random phase per 4x4-texel block, so a star
                        // (2-3 texels across) flickers as a whole instead of shimmering texel by texel. Only a fraction
                        // of the brighter stars twinkle; faint stars and the glow stay steady.
                        float2 texel = floor(uv * _L2Sky_Stars3.zw * 0.25);
                        float2 rnd = frac(sin(float2(dot(texel, float2(12.9898, 78.233)), dot(texel, float2(39.3468, 11.135)))) * 43758.5453);
                        half bright = smoothstep(0.08, 0.3, max(stars.r, max(stars.g, stars.b)));
                        float amp = lerp(0.03, 0.5, saturate((airmass - 1.0) / 8.0)) * _L2Sky_Stars4.y * 2.5
                                  * bright * step(rnd.y, _L2Sky_Stars4.z);
                        // The faint stars taken away are what makes up much of the Milky Way's glow, so their light is
                        // given back smoothly (from the local average): fewer points, the same glowing band.
                        // The glow is also mostly desaturated: the photo's reddish dust and nebulae read as rusty
                        // blotches in a headset, while the eye sees the Milky Way as a pale, nearly colourless band.
                        half3 glowGrey = lerp(glow, dot(glow, half3(0.2126, 0.7152, 0.0722)).xxx, 0.75);
                        map = max(map - glow + glowGrey, 0.0) - (starsRaw - stars) + glowGrey * ((1.0 - _L2Sky_Stars4.x) * 0.8)
                            + stars * (amp * sin(_Time.y * _L2Sky_Stars.w * 2.5 + rnd.x * 6.2832));

                        // Twilight and moonlight raise the sky's "black level": faint stars and the faint Milky Way glow
                        // sink below it first. Done in perceptual (gamma ~2) space: in linear space even a tiny offset
                        // would erase the Milky Way, whose glow is only ~1% of a bright star.
                        half blackLevel = saturate((_L2Sky_Stars2.z - limitMag) / 7.5) * 0.45;
                        half3 g = sqrt(map);
                        g = max(g - blackLevel, 0.0) / (1.0 - blackLevel);
                        map = g * g;
                        // Point stars and the diffuse Milky Way share the map: clouds hide it in between the two rules.
                        half cloudPass = behindCloud * behindCloud;
                        col += map * (_L2Sky_Stars3.x * cloudPass * (1.0 - moonCover)) * atmosphere * (clearSky * horizonFade);
                    }
                    else
                    {
                        half3 stars = 0;
                        UNITY_BRANCH
                        if (pointLightPass > 0.001)
                            stars = Stars(starDir, airmass, limitMag, band) * (_L2Sky_Stars2.y * pointLightPass);

                        // Stars are point lights (cut hard by clouds); the Milky Way is diffuse (only the composite hides it).
                        col += (stars + milkyWay) * atmosphere * (clearSky * horizonFade * (1.0 - moonCover));
                    }
                }
                #endif

                // Aurora: in front of the stars, behind the clouds, hidden by overcast.
                UNITY_BRANCH
                if (_L2Sky_AuroraParams.x > 0.001 && dir.y > 0.0)
                {
                    half3 aurora = SAMPLE_TEXTURE2D_LOD(_L2Sky_AuroraMap, sampler_L2Sky_linear_clamp, L2Sky_DirToCloudUV(dir), 0).rgb;
                    col += aurora * (_L2Sky_AuroraParams.x * (1.0 - _L2Sky_CloudParams.y));
                }

                #if defined(_L2SKY_CLOUDS)
                // Composite the clouds (fetched above) over sun, moon, stars and aurora.
                UNITY_BRANCH
                if (cloud.a > 0.0001)
                {
                    col = col * (1.0 - cloud.a) + cloud.rgb;

                    // Lightning lights the clouds from inside: strongest around the strike, a glow everywhere else.
                    // Done here (full rate) rather than in the time-sliced cloud map, so flashes are instant.
                    half flash = _L2Sky_Lightning.w;
                    col += cloud.a * flash * half3(0.75, 0.82, 1.0)
                         * (0.05 + 1.1 * pow(saturate(dot(dir, _L2Sky_Lightning.xyz)), 24.0));
                }
                #endif

                // ---- Glare and halos: added on top of the clouds (they happen in the eye and in the air in front of
                // the clouds), but only as strongly as the disc itself is visible through the cloud map. ----
                float sunThetaRaw = length(dir - sunDir);
                float glareLimit = max(1.3 * _L2Sky_SunGlare.z, 6.0 * _L2Sky_SunGlare.w); // rays are at most 1.3x long
                UNITY_BRANCH
                if (_L2Sky_SunGlare.x > 0.001 && clearSky > 0.001 && sunDir.y > -0.05 && sunThetaRaw < glareLimit)
                {
                    half vis = 1.0;
                    #if defined(_L2SKY_CLOUDS)
                    if (_L2Sky_CloudParams.x > 0.5 && sunDir.y > 0.0)
                    {
                        half b = 1.0 - SampleClouds(L2Sky_DirToCloudUV(sunDir)).a;
                        vis = b * b * b;
                    }
                    #endif
                    half sunUp = saturate((sunDir.y - _L2Sky_Shape.z) * 60.0 + 0.5);
                    // Full glare for a high sun; a low, reddened sun is dim enough to look at (small glow, short rays).
                    half strength = _L2Sky_SunGlare.x * saturate(sunDir.y * 4.0 + 0.15) * vis * sunUp * clearSky;
                    half3 c = _L2Sky_SunDiscColor.rgb;
                    half3 tint = c / max(max(c.r, c.g), max(c.b, 1e-4));
                    col += tint * (SunGlare(dir, sunDir, sunThetaRaw, pixelAngle, glareLimit) * strength);
                }

                #if defined(_L2SKY_MOON)
                float moonThetaRaw = length(dir - moonDir);
                UNITY_BRANCH
                if (_L2Sky_MoonParams.x > 0.001 && clearSky > 0.001 && moonDir.y > -0.05
                    && moonThetaRaw < 12.0 * _L2Sky_MoonParams.w)
                {
                    half vis = 1.0;
                    #if defined(_L2SKY_CLOUDS)
                    if (_L2Sky_CloudParams.x > 0.5 && moonDir.y > 0.0)
                    {
                        half b = 1.0 - SampleClouds(L2Sky_DirToCloudUV(moonDir)).a;
                        vis = b * b;
                    }
                    #endif
                    half moonUp = saturate((moonDir.y - _L2Sky_Shape.z) * 60.0 + 0.5);
                    col += moonTint * (MoonHalo(dir, moonThetaRaw, moonCover, 12.0 * _L2Sky_MoonParams.w) * vis * moonUp * clearSky);
                }
                #endif

                col *= _L2Sky_Shape.w;

                #if defined(_L2SKY_DITHER)
                // Interleaved gradient noise, applied in ~gamma space (sqrt) so it matches 8-bit quantisation steps.
                half noise = frac(52.9829189 * frac(dot(input.positionCS.xy, float2(0.06711056, 0.00583715)))) - 0.5;
                half3 g = sqrt(max(col, 0.0)) + noise * (1.0 / 255.0);
                col = g * g;
                #endif

                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
