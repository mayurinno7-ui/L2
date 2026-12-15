using System;
using UnityEditor;
using UnityEngine;

namespace L2.SkyWeatherVR.Editor
{
    /// <summary>
    /// Builds the weather presets in Profiles/CloudPresets from a reference profile
    /// (Profiles/L2_CloudProfile_FairWeather = the "scattered clouds" look).
    /// Every preset starts as a copy of the reference and then scales it, so re-tuning the reference and running
    /// Tools > L2 > Sky & Weather VR > Create Cloud Presets again moves all the other weathers along with it.
    /// </summary>
    public static class CloudPresets
    {
        public const string ReferenceName = "L2_CloudProfile_FairWeather";

        public static readonly (string file, Action<CloudProfile, CloudProfile> setup)[] All =
        {
            ("L2_Clouds_1_Clear", Clear),
            ("L2_Clouds_2_FewThin", FewThin),
            ("L2_Clouds_3_Scattered", Scattered),
            ("L2_Clouds_4_Heavy", Heavy),
            ("L2_Clouds_5_Rain", Rain),
            ("L2_Clouds_6_Storm", Storm),
            ("L2_Clouds_7_Snow", Snow),
        };

        [MenuItem("Tools/L2/Sky & Weather VR/Create Cloud Presets (from FairWeather)")]
        public static void CreateAll()
        {
            string root = SkyWeatherMenu.RootFolderPath;
            var reference = AssetDatabase.LoadAssetAtPath<CloudProfile>($"{root}/Profiles/{ReferenceName}.asset");
            if (reference == null)
            {
                Debug.LogWarning($"[L2 Sky] Reference profile {ReferenceName} not found; using CloudProfile defaults.");
                reference = ScriptableObject.CreateInstance<CloudProfile>();
            }

            string folder = root + "/Profiles/CloudPresets";
            SkyWeatherMenu.EnsureFolderPath(folder);
            foreach (var (file, setup) in All)
            {
                string path = $"{folder}/{file}.asset";
                var fresh = UnityEngine.Object.Instantiate(reference);
                setup(fresh, reference);
                var existing = AssetDatabase.LoadAssetAtPath<CloudProfile>(path);
                if (existing != null)
                {
                    EditorUtility.CopySerialized(fresh, existing);
                    existing.name = file;
                    EditorUtility.SetDirty(existing);
                    UnityEngine.Object.DestroyImmediate(fresh);
                }
                else
                {
                    fresh.name = file;
                    AssetDatabase.CreateAsset(fresh, path);
                }
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[L2 Sky] Cloud presets written to {folder} (based on {reference.name})");
        }

        // p starts as an exact copy of the reference r; each preset only changes what differs.

        // 1. Clear sky: no clouds. CloudLayer skips rendering completely (zero GPU cost).
        static void Clear(CloudProfile p, CloudProfile r)
        {
            p.coverage = 0f;
            p.coverageVariation = 0f;
        }

        // 2. A few thin clouds: less, smaller, more transparent, slightly brighter.
        static void FewThin(CloudProfile p, CloudProfile r)
        {
            p.coverage = r.coverage * 0.6f;
            p.coverageVariation = Mathf.Clamp01(r.coverageVariation * 1.2f);
            p.density = r.density * 0.7f;
            p.erosion = Mathf.Clamp01(r.erosion + 0.1f);
            p.shapeScale = r.shapeScale * 0.8f;
            p.detailScale = r.detailScale * 0.85f;
            p.thickness = r.thickness * 0.8f;
            p.altitude = r.altitude * 1.2f;
            p.opacity = Mathf.Max(1f, r.opacity * 0.8f);
            p.windSpeed = r.windSpeed * 0.7f;
            p.morphPeriodMinutes = r.morphPeriodMinutes * 1.25f;
            p.brightness = r.brightness * 1.05f;
        }

        // 3. Scattered clouds: the reference itself.
        static void Scattered(CloudProfile p, CloudProfile r) { }

        // 4. Heavy: more and bigger clouds, thicker and denser, grey bases, slightly dimmer day.
        static void Heavy(CloudProfile p, CloudProfile r)
        {
            p.coverage = Mathf.Min(1f, r.coverage + 0.15f);
            p.coverageVariation = r.coverageVariation * 0.8f;
            p.density = r.density * 1.6f;
            p.erosion = r.erosion * 0.8f;
            p.shapeScale = r.shapeScale * 1.2f;
            p.thickness = r.thickness * 2.5f;
            p.altitude = r.altitude * 0.9f;
            p.farCoverage = Mathf.Max(r.farCoverage, 0.3f);
            p.opacity = r.opacity * 2.5f;
            p.multiScattering = r.multiScattering * 0.85f;
            p.powder = Mathf.Clamp01(r.powder + 0.1f);
            p.brightness = r.brightness * 0.9f;
            p.windSpeed = r.windSpeed * 1.1f;
            p.overcastSky = 0.25f;
            p.lightDimming = 0.25f;
        }

        // 5. Rain: low, unbroken grey deck that reaches the horizon; dark, hazy, windy.
        static void Rain(CloudProfile p, CloudProfile r)
        {
            p.coverage = 1f;
            p.coverageVariation = 0.15f;
            p.density = r.density * 3f;
            p.erosion = r.erosion * 0.45f;
            p.shapeScale = r.shapeScale * 1.2f;
            p.thickness = r.thickness * 4f;
            p.altitude = r.altitude * 0.5f;
            p.hazeDistance = r.hazeDistance * 0.8f;
            // An overcast deck has to continue to the horizon, otherwise a bright band shows below it.
            p.fadeStartDistance = r.maxDistance;
            p.maxDistance = Mathf.Max(r.maxDistance * 2.5f, 40000f);
            p.farCoverage = 1f;
            p.opacity = r.opacity * 6f;
            p.forwardScattering = 0.4f;
            p.silverLining = 0.2f;
            p.multiScattering = r.multiScattering * 0.6f;
            p.powder = 0.3f;
            p.ambient = r.ambient * 1.5f;
            p.brightness = r.brightness * 0.6f;
            p.windSpeed = r.windSpeed * 1.5f;
            p.morphPeriodMinutes = r.morphPeriodMinutes * 0.75f;
            p.overcastSky = 0.85f;
            p.lightDimming = 0.7f;
            p.baseSoftness = Mathf.Max(r.baseSoftness, 0.4f);
        }

        // 6. Storm: separate towering cells with very dark bases, fast wind and fast boiling.
        static void Storm(CloudProfile p, CloudProfile r)
        {
            p.coverage = r.coverage * 0.75f;
            p.coverageVariation = 0.8f;
            p.density = r.density * 4f;
            p.erosion = r.erosion * 0.7f;
            p.shapeScale = r.shapeScale * 0.9f;
            p.detailScale = r.detailScale * 0.8f;
            p.thickness = r.thickness * 9f;
            p.altitude = r.altitude * 0.6f;
            p.fadeStartDistance = r.maxDistance;
            p.maxDistance = Mathf.Max(r.maxDistance * 2.5f, 40000f);
            p.farCoverage = 1f;
            p.opacity = r.opacity * 8f;
            p.forwardScattering = 0.35f;
            p.silverLining = 0.3f;
            p.multiScattering = r.multiScattering * 0.45f;
            p.powder = 0.7f;
            p.ambient = r.ambient * 1.5f;
            p.brightness = r.brightness * 0.5f;
            p.windSpeed = r.windSpeed * 2.4f;
            p.morphPeriodMinutes = r.morphPeriodMinutes * 0.4f;
            p.weatherDrift = 0.6f;
            p.overcastSky = 0.7f;
            p.lightDimming = 0.6f;
            p.baseSoftness = Mathf.Max(r.baseSoftness, 0.45f); // storm undersides: ragged, never one flat plane
        }

        // 7. Snow: a low, smooth, unbroken stratus deck like rain, but paler and softer (snow clouds are bright grey,
        //    lit from inside by the snow below), with light wind and slow changes.
        static void Snow(CloudProfile p, CloudProfile r)
        {
            p.coverage = 1f;
            p.coverageVariation = 0.1f;
            p.density = r.density * 2.2f;
            p.erosion = r.erosion * 0.35f;
            p.shapeScale = r.shapeScale * 1.5f;
            p.detailScale = r.detailScale * 1.3f;
            p.thickness = r.thickness * 3f;
            p.altitude = r.altitude * 0.45f;
            p.hazeDistance = r.hazeDistance * 0.5f; // falling snow hides the distance
            p.fadeStartDistance = r.maxDistance;
            p.maxDistance = Mathf.Max(r.maxDistance * 2.5f, 40000f);
            p.farCoverage = 1f;
            p.opacity = r.opacity * 4f;
            p.forwardScattering = 0.35f;
            p.silverLining = 0.15f;
            p.multiScattering = Mathf.Clamp01(r.multiScattering * 1.1f);
            p.powder = 0.2f;
            p.ambient = r.ambient * 1.9f;
            p.brightness = r.brightness * 0.85f;
            p.windSpeed = r.windSpeed * 0.6f;
            p.morphPeriodMinutes = r.morphPeriodMinutes * 1.3f;
            p.weatherDrift = 0.2f;
            p.overcastSky = 0.9f;
            p.lightDimming = 0.55f;
            p.baseSoftness = Mathf.Max(r.baseSoftness, 0.5f);
        }
    }
}
