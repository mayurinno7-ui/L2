using System;
using UnityEngine;

namespace L2.SkyWeatherVR
{
    /// <summary>
    /// Look and motion of one volumetric cloud layer. Swap or edit profiles to change the weather
    /// (fair-weather cumulus, broken clouds, overcast...).
    /// </summary>
    [CreateAssetMenu(fileName = "CloudProfile", menuName = "L2/Sky & Weather VR/Cloud Profile", order = 1)]
    public class CloudProfile : ScriptableObject
    {
        [Header("Amount")]
        [Tooltip("Fraction of sky covered (0 = clear, 1 = overcast).")]
        [Range(0f, 1f)] public float coverage = 0.42f;
        [Tooltip("How much coverage varies across the sky (large-scale weather patches).")]
        [Range(0f, 1f)] public float coverageVariation = 0.5f;
        [Tooltip("Overall density multiplier.")]
        [Range(0f, 3f)] public float density = 1f;
        [Tooltip("Small-scale erosion: billowy 'cauliflower' tops and wispy bases.")]
        [Range(0f, 1f)] public float erosion = 0.75f;
        [Tooltip("How rounded and uneven the cloud undersides are. Low = flat bases on one level (classic cumulus), high = soft, irregular bottoms.")]
        [Range(0f, 0.6f)] public float baseSoftness = 0.3f;

        [Header("Shape scale (metres)")]
        [Tooltip("Size of one tile of the main cloud shapes (each tile holds ~4 clouds across). Larger = bigger clouds.")]
        [Min(500f)] public float shapeScale = 5500f;
        [Tooltip("Size of one tile of the billow detail.")]
        [Min(100f)] public float detailScale = 420f;
        [Tooltip("Size of large weather patches (where clouds cluster or clear).")]
        [Min(2000f)] public float weatherScale = 30000f;

        [Header("Layer")]
        [Tooltip("Cloud base altitude above the viewer in metres.")]
        [Min(100f)] public float altitude = 1200f;
        [Tooltip("Maximum cloud height above the base in metres (cumulus are tall).")]
        [Min(100f)] public float thickness = 1600f;
        [Tooltip("Clouds fade into the horizon haze at this distance (metres).")]
        [Min(1000f)] public float hazeDistance = 35000f;

        [Header("Visible range (metres from the viewer)")]
        [Tooltip("Clouds start thinning out beyond this distance.")]
        [Min(1000f)] public float fadeStartDistance = 8000f;
        [Tooltip("No clouds beyond this distance. Rays that would reach the layer further away are skipped entirely.")]
        [Min(2000f)] public float maxDistance = 20000f;
        [Tooltip("Cloud amount left at the max distance, relative to nearby (0 = far sky clears, 1 = same as overhead).")]
        [Range(0f, 1f)] public float farCoverage = 0.3f;

        [Header("Motion")]
        [Tooltip("Wind speed at cloud height in m/s.")]
        [Range(0f, 60f)] public float windSpeed = 9f;
        [Tooltip("Direction the wind blows towards, in degrees (0 = +Z, 90 = +X).")]
        [Range(0f, 360f)] public float windDirection = 60f;
        [Tooltip("Real minutes for the cloud shapes to boil through one full noise tile. Smaller = clouds change shape faster.")]
        [Min(0.5f)] public float morphPeriodMinutes = 20f;
        [Tooltip("Relative speed of the weather patches compared with the wind.")]
        [Range(0f, 1f)] public float weatherDrift = 0.35f;

        [Header("Lighting")]
        [Tooltip("Light extinction per km at full density. Higher = more opaque, crisper clouds.")]
        [Range(1f, 120f)] public float opacity = 60f;
        [Tooltip("Forward scattering (bright cloud edges when looking towards the sun).")]
        [Range(0f, 0.9f)] public float forwardScattering = 0.6f;
        [Tooltip("Extra glow of thin edges in front of the sun.")]
        [Range(0f, 3f)] public float silverLining = 1f;
        [Tooltip("Light bouncing inside the cloud. Higher = whiter, softer clouds.")]
        [Range(0f, 1f)] public float multiScattering = 0.6f;
        [Tooltip("Darkens thin sun-facing edges of dense clouds ('powder' effect).")]
        [Range(0f, 1f)] public float powder = 0.5f;
        [Tooltip("Sky light received by the clouds.")]
        [Range(0f, 2f)] public float ambient = 0.8f;
        [Tooltip("Overall brightness of the cloud layer.")]
        [Range(0f, 3f)] public float brightness = 1f;

        [Header("Weather influence")]
        [Tooltip("Greys and darkens the sky around the clouds, and hides sun, moon and stars (0 = clear blue sky, 1 = fully overcast).")]
        [Range(0f, 1f)] public float overcastSky = 0f;
        [Tooltip("Dims the sun/moon light and ambient light in the scene (needs a Time Of Day Controller).")]
        [Range(0f, 1f)] public float lightDimming = 0f;

        /// <summary>
        /// Writes a blend of a and b (t = 0..1) into this profile. Scales and opacity are blended in log space so that
        /// growing/shrinking looks even; wind direction takes the short way round. Does not raise <see cref="Changed"/>.
        /// </summary>
        public void SetLerp(CloudProfile a, CloudProfile b, float t)
        {
            static float L(float x, float y, float k) => x + (y - x) * k;
            static float Log(float x, float y, float k) => Mathf.Exp(Mathf.Lerp(Mathf.Log(Mathf.Max(x, 1e-4f)), Mathf.Log(Mathf.Max(y, 1e-4f)), k));

            coverage = L(a.coverage, b.coverage, t);
            coverageVariation = L(a.coverageVariation, b.coverageVariation, t);
            density = L(a.density, b.density, t);
            erosion = L(a.erosion, b.erosion, t);
            baseSoftness = L(a.baseSoftness, b.baseSoftness, t);

            shapeScale = Log(a.shapeScale, b.shapeScale, t);
            detailScale = Log(a.detailScale, b.detailScale, t);
            weatherScale = Log(a.weatherScale, b.weatherScale, t);

            altitude = L(a.altitude, b.altitude, t);
            thickness = L(a.thickness, b.thickness, t);
            hazeDistance = L(a.hazeDistance, b.hazeDistance, t);
            fadeStartDistance = L(a.fadeStartDistance, b.fadeStartDistance, t);
            maxDistance = L(a.maxDistance, b.maxDistance, t);
            farCoverage = L(a.farCoverage, b.farCoverage, t);

            windSpeed = L(a.windSpeed, b.windSpeed, t);
            windDirection = Mathf.Repeat(Mathf.LerpAngle(a.windDirection, b.windDirection, t), 360f);
            morphPeriodMinutes = Log(a.morphPeriodMinutes, b.morphPeriodMinutes, t);
            weatherDrift = L(a.weatherDrift, b.weatherDrift, t);

            opacity = Log(a.opacity, b.opacity, t);
            forwardScattering = L(a.forwardScattering, b.forwardScattering, t);
            silverLining = L(a.silverLining, b.silverLining, t);
            multiScattering = L(a.multiScattering, b.multiScattering, t);
            powder = L(a.powder, b.powder, t);
            ambient = L(a.ambient, b.ambient, t);
            brightness = L(a.brightness, b.brightness, t);

            overcastSky = L(a.overcastSky, b.overcastSky, t);
            lightDimming = L(a.lightDimming, b.lightDimming, t);
        }

        public event Action Changed;
        void OnValidate() => Changed?.Invoke();
    }
}
