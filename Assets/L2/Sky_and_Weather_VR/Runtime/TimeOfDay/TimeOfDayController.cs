using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace L2.SkyWeatherVR
{
    /// <summary>
    /// Drives the sky, the main directional light, ambient light, fog and reflections from a clock time.
    /// One directional light is used for both sun and moon (cheapest on Quest: one main light, one shadow map).
    /// Nothing here touches GI baking, reflection-probe rendering or DynamicGI, so it is safe to run every frame.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("L2/Sky & Weather VR/Time Of Day Controller")]
    public class TimeOfDayController : MonoBehaviour
    {
        [Tooltip("Colours and light over the day.")]
        public SkyProfile profile;
        [Tooltip("Material using 'L2/Sky & Weather VR/Time Of Day Sky'. Assigned to RenderSettings.skybox when enabled.")]
        public Material skyMaterial;
        [Tooltip("Directional light used as sun by day and moon by night.")]
        public Light mainLight;
        [Tooltip("Optional. Its cloud profile can dim the light and ambient (rain, storm). Found automatically on this GameObject.")]
        public CloudLayer cloudLayer;

        [Header("Time")]
        [Tooltip("Clock time. Type it as HH:mm (e.g. 12:00, 18:30) or drag the slider.")]
        [ClockTime]
        [SerializeField] float timeOfDay = 9f;
        [Tooltip("Advance time automatically in Play Mode.")]
        public bool autoAdvance = true;
        [Tooltip("Real-time minutes for a full 24 h cycle.")]
        [Min(0.1f)] public float dayLengthMinutes = 24f;

        [Header("Sun path")]
        [Tooltip("Sun elevation at noon in degrees (90 = directly overhead; tropics ~70-90, temperate ~30-60).")]
        [Range(1f, 90f)] public float noonElevation = 65f;
        [Tooltip("Rotates the whole sun/moon/star path around the vertical axis (0 = rises at +X).")]
        [Range(0f, 360f)] public float pathRotation = 0f;

        [Header("Moon")]
        [Tooltip("Days since new moon: 0 new, 7.4 first quarter, 14.8 full, 22.1 last quarter. Sets where the moon is " +
                 "relative to the sun, so the phase, moonrise time and moonlight all follow.")]
        [Range(0f, 29.53f)] public float moonAge = 14.77f;
        [Tooltip("Advance the moon age by one day per simulated day (Play Mode, with Auto Advance).")]
        public bool advanceMoonPhase = false;

        [Header("Apply to scene")]
        public bool controlLight = true;
        public bool controlAmbient = true;
        public bool controlFog = true;
        public bool controlReflections = true;
        [Tooltip("Assign skyMaterial to RenderSettings.skybox on enable.")]
        public bool assignSkybox = true;

        /// <summary>Extra ambient light from a lightning flash (set by LightningEffect, 0 = none).</summary>
        public static float LightningFlash;
        public static Color LightningFlashColor = new Color(0.75f, 0.82f, 1f);
        /// <summary>Extra ambient light from the aurora (set by AuroraLayer).</summary>
        public static Color AuroraAmbient = Color.black;

        /// <summary>Raised after every apply with the current time in hours.</summary>
        public event Action<float> TimeChanged;

        /// <summary>Current time in hours, 0-24.</summary>
        public float TimeOfDay
        {
            get => timeOfDay;
            set { timeOfDay = Mathf.Repeat(value, 24f); Apply(); }
        }

        public Vector3 SunDirection { get; private set; } = Vector3.up;
        public Vector3 MoonDirection { get; private set; } = Vector3.down;
        /// <summary>Sun elevation in degrees (-90..90).</summary>
        public float SunElevation { get; private set; }
        public bool IsNight => SunElevation < -6f;
        /// <summary>Lit fraction of the moon's disc (0 new moon - 1 full moon).</summary>
        public float MoonIllumination { get; private set; } = 1f;

        const float SynodicMonth = 29.530589f;

        SkyProfile subscribedProfile;

        void OnEnable()
        {
            if (cloudLayer == null) cloudLayer = GetComponent<CloudLayer>();
            CloudLayer.WeatherChanged += RequestApply;
            Subscribe();
            if (assignSkybox && skyMaterial != null) RenderSettings.skybox = skyMaterial;
            Apply();
        }

        void OnDisable()
        {
            CloudLayer.WeatherChanged -= RequestApply;
            Unsubscribe();
        }

        float WeatherDimming => cloudLayer != null ? cloudLayer.LightDimming : 0f;
        float WeatherOvercast => cloudLayer != null ? cloudLayer.Overcast : 0f;

        void OnValidate()
        {
            timeOfDay = Mathf.Repeat(timeOfDay, 24f);
            if (!isActiveAndEnabled) return;
            Subscribe();
            RequestApply();
        }

        // Changing transforms / lights inside OnValidate triggers Unity warnings, so defer to the next editor tick.
        void RequestApply()
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                UnityEditor.EditorApplication.delayCall -= DelayedApply;
                UnityEditor.EditorApplication.delayCall += DelayedApply;
                return;
            }
#endif
            Apply();
        }

        void DelayedApply()
        {
            if (this != null && isActiveAndEnabled) Apply();
        }

        void Update()
        {
            if (Application.isPlaying && autoAdvance)
            {
                float hours = Time.deltaTime * 24f / (dayLengthMinutes * 60f);
                timeOfDay = Mathf.Repeat(timeOfDay + hours, 24f);
                if (advanceMoonPhase) moonAge = Mathf.Repeat(moonAge + hours / 24f, SynodicMonth);
                Apply();
            }
        }

        void Subscribe()
        {
            if (subscribedProfile == profile) return;
            Unsubscribe();
            subscribedProfile = profile;
            if (subscribedProfile != null) subscribedProfile.Changed += RequestApply;
        }

        void Unsubscribe()
        {
            if (subscribedProfile != null) subscribedProfile.Changed -= RequestApply;
            subscribedProfile = null;
        }

        /// <summary>Rotation whose +X is the sun direction and whose +Z is the axis the sky turns around.</summary>
        Quaternion CelestialRotation(float hours)
        {
            float hourAngle = hours / 24f * 360f - 90f; // 06:00 -> rising, 12:00 -> highest, 18:00 -> setting
            return Quaternion.Euler(0f, pathRotation, 0f)
                 * Quaternion.AngleAxis(90f - noonElevation, Vector3.right)
                 * Quaternion.AngleAxis(hourAngle, Vector3.forward);
        }

        /// <summary>Recompute everything for the current time. Called automatically; call it after changing fields from code.</summary>
        public void Apply()
        {
            Quaternion celestial = CelestialRotation(timeOfDay);
            SunDirection = celestial * Vector3.right;
            // The moon lags the sun by its age (one synodic month = one full lap); 14.77 days = opposite the sun.
            Quaternion lunar = CelestialRotation(timeOfDay - moonAge / SynodicMonth * 24f);
            MoonDirection = lunar * Vector3.right;
            MoonIllumination = 0.5f * (1f - Vector3.Dot(SunDirection, MoonDirection));
            SunElevation = Mathf.Asin(Mathf.Clamp(SunDirection.y, -1f, 1f)) * Mathf.Rad2Deg;

            if (profile == null) return;
            float key = SkyProfile.ElevationToKey(SunElevation);

            ApplySkyGlobals(celestial, key);
            ApplyLight(celestial, key);
            if (controlAmbient) ApplyAmbient(key);
            if (controlFog && profile.controlFog) RenderSettings.fogColor = profile.fogColor.Evaluate(key);
            if (controlReflections) RenderSettings.reflectionIntensity = Mathf.Clamp01(profile.reflectionIntensity.Evaluate(key));

            TimeChanged?.Invoke(timeOfDay);
        }

        void ApplySkyGlobals(Quaternion celestial, float key)
        {
            var p = profile;
            SetColor(SkyShaderIDs.ZenithColor, p.zenithColor.Evaluate(key));
            SetColor(SkyShaderIDs.HorizonColor, p.horizonColor.Evaluate(key));
            SetColor(SkyShaderIDs.GroundColor, p.groundColor.Evaluate(key));
            SetColor(SkyShaderIDs.SunGlowColor, p.sunGlowColor.Evaluate(key));
            SetColor(SkyShaderIDs.SunDiscColor, p.sunDiscColor.Evaluate(key));
            SetColor(SkyShaderIDs.MoonColor, p.moonColor * Mathf.Clamp01(p.moonVisibility.Evaluate(key)));

            Shader.SetGlobalVector(SkyShaderIDs.SunDir, new Vector4(SunDirection.x, SunDirection.y, SunDirection.z, SunDirection.y));
            Shader.SetGlobalVector(SkyShaderIDs.MoonDir, new Vector4(MoonDirection.x, MoonDirection.y, MoonDirection.z, MoonIllumination));

            // Moon disc frame: lunar north points to the elevated celestial pole (as seen from Earth), east to the right.
            Vector3 pole = celestial * Vector3.forward;
            if (pole.y < 0f) pole = -pole;
            Vector3 moonUp = Vector3.ProjectOnPlane(pole, MoonDirection).normalized;
            Vector3 moonRight = Vector3.Cross(moonUp, MoonDirection).normalized;
            float moonRadius = p.moonSize * 0.5f * Mathf.Deg2Rad;
            Texture moonTex = p.moonTexture != null ? p.moonTexture : Texture2D.whiteTexture;
            // log2(texels per radian of sky): the shader adds log2(pixel angle) to pick the mip.
            float moonLod = Mathf.Log(moonTex.width / (2f * Mathf.PI) / moonRadius, 2f);
            Shader.SetGlobalVector(SkyShaderIDs.MoonRight, new Vector4(moonRight.x, moonRight.y, moonRight.z, moonLod));
            Shader.SetGlobalVector(SkyShaderIDs.MoonUp, new Vector4(moonUp.x, moonUp.y, moonUp.z, Mathf.Max(p.sunSoftness, 0.01f)));
            Shader.SetGlobalVector(SkyShaderIDs.MoonParams, new Vector4(p.moonHalo, p.earthshine, p.sunSize * 0.5f * Mathf.Deg2Rad, moonRadius));
            Shader.SetGlobalTexture(SkyShaderIDs.MoonTex, moonTex);
            Shader.SetGlobalVector(SkyShaderIDs.SunGlare, new Vector4(p.sunGlare, p.sunRayCount,
                p.sunRayLength * Mathf.Deg2Rad, p.sunGlowSize * Mathf.Deg2Rad));
            Shader.SetGlobalVector(SkyShaderIDs.Shape, new Vector4(p.zenithExponent, p.groundBlend, p.horizonOffset, p.skyExposure));
            Shader.SetGlobalVector(SkyShaderIDs.Glow, new Vector4(p.sunGlowPower, p.horizonGlowStrength, 0f, 0f));

            float sunR = p.sunSize * 0.5f * Mathf.Deg2Rad;
            float moonR = p.moonSize * 0.5f * Mathf.Deg2Rad;
            Shader.SetGlobalVector(SkyShaderIDs.SunMoon, new Vector4(
                Mathf.Cos(sunR * (1f - p.sunSoftness)), Mathf.Cos(sunR),
                Mathf.Cos(moonR * 0.85f), Mathf.Cos(moonR)));

            Shader.SetGlobalVector(SkyShaderIDs.Stars, new Vector4(
                Mathf.Clamp01(p.starsIntensity.Evaluate(key)), p.starDensity, p.starSize, p.starTwinkleSpeed));
            Shader.SetGlobalVector(SkyShaderIDs.Stars4, new Vector4(p.starAmount, p.twinkleStrength, p.twinklingStars, 0f));
            Shader.SetGlobalMatrix(SkyShaderIDs.StarMatrix, Matrix4x4.Rotate(Quaternion.Inverse(celestial)));
            Shader.SetGlobalVector(SkyShaderIDs.Stars2, new Vector4(p.milkyWay != null ? p.milkyWayIntensity : 0f, p.starBrightness, p.limitingMagnitude, p.moonWashout));
            Shader.SetGlobalTexture(SkyShaderIDs.MilkyWay, p.milkyWay != null ? p.milkyWay : Texture2D.blackTexture);
            // The sun sits at RA 0 of the star frame; at midnight the meridian is 12 h away from it. Offset so that
            // 'midnightRightAscension' is on the meridian at midnight.
            float raOffset = (p.midnightRightAscension - 12f) / 24f * 2f * Mathf.PI;
            Shader.SetGlobalVector(SkyShaderIDs.Stars3, p.starMap != null
                ? new Vector4(p.starMapIntensity, raOffset, p.starMap.width, p.starMap.height)
                : new Vector4(0f, raOffset, 1f, 1f));
            Shader.SetGlobalTexture(SkyShaderIDs.StarMap, p.starMap != null ? p.starMap : Texture2D.blackTexture);
        }

        /// <summary>Picks sun or moon as the main light. Also publishes it as shader globals (used by clouds).</summary>
        void ApplyLight(Quaternion celestial, float key)
        {
            var p = profile;
            float sunI = Mathf.Max(0f, p.sunLightIntensity.Evaluate(key));
            // Moonlight follows the phase (a half moon gives only ~1/10 of full-moon light because of the opposition
            // surge) and is gone while the moon is below the horizon.
            float moonI = Mathf.Max(0f, p.moonLightIntensity.Evaluate(key))
                        * Mathf.Pow(MoonIllumination, 3f) * Mathf.Clamp01(MoonDirection.y * 10f + 0.3f);
            bool useSun = sunI >= moonI;
            Vector3 towardLight = useSun ? SunDirection : MoonDirection;
            Color color = useSun ? p.sunLightColor.Evaluate(key) : p.moonLightColor.Evaluate(key);
            float intensity = (useSun ? sunI : moonI) * (1f - WeatherDimming);

            Shader.SetGlobalVector(SkyShaderIDs.LightDir, towardLight);
            Color linear = QualitySettings.activeColorSpace == ColorSpace.Linear ? color.linear : color;
            Shader.SetGlobalVector(SkyShaderIDs.LightColor, (Vector4)(linear * intensity));

            if (!controlLight || mainLight == null) return;
            // Axis of the sky rotation is always perpendicular to the light direction -> a valid "up".
            mainLight.transform.rotation = Quaternion.LookRotation(-towardLight, celestial * Vector3.forward);
            // Under a thick cloud deck there is no direct sun, only light diffused through the clouds: it loses its
            // dawn/dusk colour and casts soft or no shadows (no orange-lit stones under a grey storm sky).
            float overcast = WeatherOvercast;
            float grey = color.grayscale;
            mainLight.color = Color.Lerp(color, new Color(grey, grey, grey, color.a), overcast);
            mainLight.intensity = intensity;
            mainLight.shadowStrength = Mathf.Clamp01(p.shadowStrength.Evaluate(key)) * (1f - 0.7f * overcast);
            RenderSettings.sun = mainLight;
        }

        void ApplyAmbient(float key)
        {
            float ambientScale = 1f - 0.5f * WeatherDimming; // overcast: flatter, darker ambient
            RenderSettings.ambientMode = AmbientMode.Trilight;
            Color flash = LightningFlashColor * LightningFlash + AuroraAmbient;
            RenderSettings.ambientSkyColor = profile.ambientSkyColor.Evaluate(key) * ambientScale + flash;
            RenderSettings.ambientEquatorColor = profile.ambientEquatorColor.Evaluate(key) * ambientScale + flash * 0.8f;
            RenderSettings.ambientGroundColor = profile.ambientGroundColor.Evaluate(key) * ambientScale + flash * 0.3f;
        }

        static void SetColor(int id, Color c)
        {
            // Profile colours are authored in sRGB; shaders work in linear when the project is linear.
            Shader.SetGlobalVector(id, QualitySettings.activeColorSpace == ColorSpace.Linear ? (Vector4)c.linear : (Vector4)c);
        }

        void OnDrawGizmosSelected()
        {
            Vector3 o = transform.position;
            Gizmos.color = new Color(1f, 0.85f, 0.3f);
            Gizmos.DrawLine(o, o + SunDirection * 5f);
            Gizmos.DrawWireSphere(o + SunDirection * 5f, 0.3f);
            Gizmos.color = new Color(0.6f, 0.7f, 1f);
            Gizmos.DrawLine(o, o + MoonDirection * 5f);
            Gizmos.DrawWireSphere(o + MoonDirection * 5f, 0.2f);
        }
    }
}
