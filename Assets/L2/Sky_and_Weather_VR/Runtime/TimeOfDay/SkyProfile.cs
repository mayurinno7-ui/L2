using System;
using UnityEngine;

namespace L2.SkyWeatherVR
{
    /// <summary>
    /// Look of the sky and scene lighting over a day.
    ///
    /// Every Gradient / AnimationCurve here is keyed by SUN ELEVATION, not clock time:
    /// left edge (0) = sun at nadir (-90°), centre (0.5) = sun on the horizon, right edge (1) = sun at zenith (+90°).
    /// Sunrise and sunset therefore share the same keys, and changing the sun path
    /// (latitude / max elevation) keeps colours consistent. Use <see cref="ElevationToKey"/> to place keys.
    ///   -18° = 0.400 (end of night)   -6° = 0.467 (civil twilight)   0° = 0.500 (horizon)
    ///    +6° = 0.533 (golden hour)    30° = 0.667 (day)              90° = 1.000
    /// </summary>
    [CreateAssetMenu(fileName = "SkyProfile", menuName = "L2/Sky & Weather VR/Sky Profile", order = 0)]
    public class SkyProfile : ScriptableObject
    {
        [Header("Sky gradient (keyed by sun elevation)")]
        [GradientUsage(true)] public Gradient zenithColor;
        [GradientUsage(true)] public Gradient horizonColor;
        [GradientUsage(true)] public Gradient groundColor;
        [Tooltip("Lower = horizon colour climbs higher up the sky.")]
        [Range(0.1f, 2f)] public float zenithExponent = 0.45f;
        [Tooltip("How quickly the sky fades into the ground colour below the horizon.")]
        [Range(1f, 40f)] public float groundBlend = 10f;
        [Tooltip("Moves the visual horizon up/down (useful when the play area sits on a hill).")]
        [Range(-0.2f, 0.2f)] public float horizonOffset = 0f;

        [Header("Sun")]
        [GradientUsage(true)] public Gradient sunDiscColor;
        [Tooltip("Angular diameter of the sun disc in degrees (the real sun is ~0.53°, VR reads better larger).")]
        [Range(0.2f, 10f)] public float sunSize = 0.8f;
        [Range(0.01f, 1f)] public float sunSoftness = 0.25f;
        [Tooltip("Halo and horizon glow around the sun (sunset band).")]
        [GradientUsage(true)] public Gradient sunGlowColor;
        [Range(2f, 256f)] public float sunGlowPower = 24f;
        [Range(0f, 3f)] public float horizonGlowStrength = 1f;
        [Tooltip("Glare around a bright sun: bloom core plus diffraction rays (as the eye or a camera sees it). " +
                 "Strongest for a high sun, small for a low reddened sun, hidden by clouds over the disc.")]
        [Range(0f, 2f)] public float sunGlare = 1f;
        [Tooltip("Number of fine glare needles around the sun (the eye's ciliary corona).")]
        [Range(16, 160)] public int sunRayCount = 72;
        [Tooltip("Length of the longest needles, in degrees.")]
        [Range(1f, 30f)] public float sunRayLength = 8f;
        [Tooltip("Radius of the blown-out core around the sun, in degrees.")]
        [Range(0.1f, 5f)] public float sunGlowSize = 0.55f;

        [Header("Moon & stars")]
        [ColorUsage(false, true)] public Color moonColor = new Color(1.35f, 1.38f, 1.45f);
        [Range(0.2f, 10f)] public float moonSize = 2.2f;
        [Tooltip("Equirectangular moon albedo map (selenographic longitude 0 in the middle, east to the right), e.g. " +
                 "the generated L2_MoonAlbedo or NASA's CGI Moon Kit colour map. Empty = plain disc.")]
        public Texture2D moonTexture;
        [Tooltip("Bright rim and soft aureole around the moon (scaled by the lit fraction).")]
        [Range(0f, 1f)] public float moonHalo = 0.35f;
        [Tooltip("Faint light on the dark side of a crescent moon (sunlight reflected by the Earth).")]
        [Range(0f, 0.2f)] public float earthshine = 0.04f;
        [Tooltip("Moon disc visibility (0-1).")]
        public AnimationCurve moonVisibility;
        [Tooltip("Star brightness (0-1).")]
        public AnimationCurve starsIntensity;
        [Range(40f, 500f)] public float starDensity = 200f;
        [Range(0.02f, 0.4f)] public float starSize = 0.12f;
        [Range(0f, 10f)] public float starTwinkleSpeed = 2f;
        [Tooltip("How many stars show. 1 = every star the map (or the limiting magnitude) allows; lower hides the faintest " +
                 "first, leaving the bright, recognisable stars. A dense field of faint stars can look busy in a headset.")]
        [Range(0f, 1f)] public float starAmount = 0.5f;
        [Tooltip("How strongly stars twinkle (0 = steady). Twinkling is always strongest near the horizon, as in reality.")]
        [Range(0f, 1f)] public float twinkleStrength = 0.4f;
        [Tooltip("Fraction of the (brighter) stars that twinkle at all. The rest shine steadily.")]
        [Range(0f, 1f)] public float twinklingStars = 0.3f;
        [Tooltip("Faintest star magnitude visible in a fully dark sky (naked eye: ~6 at a dark site, ~4 near a town).")]
        [Range(2f, 8f)] public float limitingMagnitude = 6.2f;
        [Tooltip("Overall star brightness.")]
        [Range(0f, 3f)] public float starBrightness = 1f;
        [Tooltip("Equirectangular Milky Way in galactic coordinates (Tools > L2 > Sky & Weather VR > Regenerate Milky Way Texture).")]
        public Texture2D milkyWay;
        [Range(0f, 3f)] public float milkyWayIntensity = 1f;
        [Tooltip("How much moonlight washes out faint stars and the Milky Way (1 = a real full moon, 0 = moon never dims them).")]
        [Range(0f, 1f)] public float moonWashout = 0.35f;

        [Header("Photographic star map (optional)")]
        [Tooltip("Equirectangular all-sky photo in GALACTIC coordinates (galactic centre in the middle, longitude increasing " +
                 "to the left), e.g. NASA SVS 'Deep Star Maps 2020'. When set, it replaces the procedural stars and Milky Way.")]
        public Texture2D starMap;
        [Tooltip("Brightness of the star map.")]
        [Range(0f, 4f)] public float starMapIntensity = 1.2f;
        [Tooltip("Right ascension (hours) that is highest in the sky at midnight. Changes the season: ~6 h = Orion " +
                 "(December), ~12 h = spring, ~18 h = galactic centre high (June-July), ~0 h = autumn.")]
        [Range(0f, 24f)] public float midnightRightAscension = 18f;

        [Header("Directional light")]
        public Gradient sunLightColor;
        public AnimationCurve sunLightIntensity;
        public Gradient moonLightColor;
        public AnimationCurve moonLightIntensity;
        [Tooltip("Shadow strength of the main light (0-1).")]
        public AnimationCurve shadowStrength;

        [Header("Ambient (Trilight) & fog")]
        public Gradient ambientSkyColor;
        public Gradient ambientEquatorColor;
        public Gradient ambientGroundColor;
        public bool controlFog = true;
        public Gradient fogColor;
        [Tooltip("Multiplier for environment reflections.")]
        public AnimationCurve reflectionIntensity;

        [Header("Output")]
        [Range(0f, 4f)] public float skyExposure = 1f;

        /// <summary>Raised when the profile is edited in the Inspector.</summary>
        public event Action Changed;

        public static float ElevationToKey(float elevationDegrees) =>
            Mathf.Clamp01((elevationDegrees + 90f) / 180f);

        void OnValidate() => Changed?.Invoke();

        void Reset() => ApplyDefaults();

        /// <summary>Fill every field with the default "clear day" look.</summary>
        public void ApplyDefaults()
        {
            zenithColor = G((-90, C(0.006f, 0.010f, 0.030f)), (-18, C(0.010f, 0.016f, 0.045f)), (-6, C(0.07f, 0.09f, 0.24f)),
                            (0, C(0.20f, 0.30f, 0.55f)), (6, C(0.24f, 0.42f, 0.74f)), (30, C(0.20f, 0.46f, 0.86f)), (90, C(0.16f, 0.42f, 0.86f)));
            horizonColor = G((-90, C(0.015f, 0.022f, 0.050f)), (-18, C(0.030f, 0.040f, 0.090f)), (-6, C(0.36f, 0.26f, 0.38f)),
                             (0, C(0.98f, 0.55f, 0.30f)), (6, C(0.96f, 0.76f, 0.56f)), (15, C(0.76f, 0.85f, 0.95f)), (90, C(0.66f, 0.80f, 0.95f)));
            groundColor = G((-90, C(0.006f, 0.008f, 0.012f)), (-6, C(0.06f, 0.05f, 0.07f)), (0, C(0.24f, 0.19f, 0.18f)),
                            (30, C(0.33f, 0.35f, 0.38f)));
            zenithExponent = 0.45f;
            groundBlend = 10f;
            horizonOffset = 0f;

            sunDiscColor = G((-2, C(3.0f, 1.0f, 0.4f)), (2, C(4.0f, 1.6f, 0.6f)), (12, C(6.0f, 4.2f, 2.6f)), (90, C(8.0f, 7.4f, 6.6f)));
            sunSize = 0.8f;
            sunSoftness = 0.25f;
            sunGlowColor = G((-12, C(0f, 0f, 0f)), (-5, C(0.35f, 0.12f, 0.10f)), (0, C(1.20f, 0.48f, 0.18f)),
                             (6, C(1.00f, 0.60f, 0.30f)), (20, C(0.55f, 0.52f, 0.45f)), (90, C(0.40f, 0.40f, 0.38f)));
            sunGlowPower = 24f;
            horizonGlowStrength = 1f;
            sunGlare = 1f;
            sunRayCount = 72;
            sunRayLength = 8f;
            sunGlowSize = 0.55f;

            moonColor = new Color(1.35f, 1.38f, 1.45f);
            moonSize = 2.2f;
            moonHalo = 0.35f;
            earthshine = 0.04f;
            moonVisibility = K((-90, 1f), (-8, 1f), (4, 0.15f), (90, 0.15f));
            starsIntensity = K((-90, 1f), (-14, 1f), (-4, 0f), (90, 0f));
            starDensity = 200f;
            starSize = 0.12f;
            starTwinkleSpeed = 2f;
            starAmount = 0.5f;
            twinkleStrength = 0.4f;
            twinklingStars = 0.3f;

            sunLightColor = G((0, C(1.00f, 0.45f, 0.20f)), (5, C(1.00f, 0.70f, 0.45f)), (20, C(1.00f, 0.92f, 0.82f)), (90, C(1.00f, 0.97f, 0.94f)));
            sunLightIntensity = K((-90, 0f), (-3, 0f), (0, 0.12f), (10, 0.75f), (30, 1.05f), (90, 1.25f));
            moonLightColor = G((-90, C(0.55f, 0.65f, 0.92f)), (90, C(0.55f, 0.65f, 0.92f)));
            moonLightIntensity = K((-90, 0.18f), (-8, 0.15f), (-3, 0f), (90, 0f));
            shadowStrength = K((-90, 0.6f), (-3, 0f), (3, 0.3f), (15, 0.9f), (90, 1f));

            ambientSkyColor = G((-90, C(0.020f, 0.028f, 0.060f)), (-6, C(0.12f, 0.12f, 0.20f)), (0, C(0.36f, 0.33f, 0.40f)),
                                (15, C(0.45f, 0.55f, 0.70f)), (90, C(0.50f, 0.60f, 0.76f)));
            ambientEquatorColor = G((-90, C(0.020f, 0.020f, 0.040f)), (-6, C(0.12f, 0.10f, 0.13f)), (0, C(0.46f, 0.35f, 0.30f)),
                                    (15, C(0.46f, 0.48f, 0.50f)), (90, C(0.48f, 0.50f, 0.52f)));
            ambientGroundColor = G((-90, C(0.010f, 0.010f, 0.012f)), (0, C(0.15f, 0.12f, 0.10f)), (20, C(0.25f, 0.23f, 0.20f)));
            controlFog = true;
            fogColor = G((-90, C(0.030f, 0.036f, 0.060f)), (-6, C(0.22f, 0.20f, 0.28f)), (0, C(0.62f, 0.46f, 0.38f)),
                         (15, C(0.64f, 0.71f, 0.80f)), (90, C(0.62f, 0.72f, 0.86f)));
            reflectionIntensity = K((-90, 0.15f), (-6, 0.25f), (6, 0.9f), (90, 1f));

            skyExposure = 1f;
        }

        static Color C(float r, float g, float b) => new Color(r, g, b, 1f);

        static Gradient G(params (float elevation, Color color)[] keys)
        {
            if (keys.Length > 8) throw new ArgumentException("Unity gradients support at most 8 keys.");
            var colorKeys = new GradientColorKey[keys.Length];
            for (int i = 0; i < keys.Length; i++)
                colorKeys[i] = new GradientColorKey(keys[i].color, ElevationToKey(keys[i].elevation));
            var g = new Gradient { mode = GradientMode.Blend };
            g.SetKeys(colorKeys, new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return g;
        }

        static float Slope(Keyframe a, Keyframe b) => (b.value - a.value) / Mathf.Max(b.time - a.time, 1e-5f);

        static AnimationCurve K(params (float elevation, float value)[] keys)
        {
            var frames = new Keyframe[keys.Length];
            for (int i = 0; i < keys.Length; i++)
                frames[i] = new Keyframe(ElevationToKey(keys[i].elevation), keys[i].value);
            // Monotone tangents: smooth, but never overshoot between keys (no negative light, no "bump" at night).
            for (int i = 0; i < frames.Length; i++)
            {
                float sPrev = i > 0 ? Slope(frames[i - 1], frames[i]) : 0f;
                float sNext = i < frames.Length - 1 ? Slope(frames[i], frames[i + 1]) : 0f;
                float t = 0f;
                if (i > 0 && i < frames.Length - 1 && sPrev * sNext > 0f)
                    t = Mathf.Sign(sPrev) * Mathf.Min(Mathf.Abs(sPrev + sNext) * 0.5f, 3f * Mathf.Min(Mathf.Abs(sPrev), Mathf.Abs(sNext)));
                frames[i].inTangent = t;
                frames[i].outTangent = t;
            }
            return new AnimationCurve(frames);
        }
    }
}
