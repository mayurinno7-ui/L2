using System;
using System.Collections.Generic;
using UnityEngine;

namespace L2.SkyWeatherVR
{
    /// <summary>
    /// Changes the weather gradually by blending a <see cref="CloudLayer"/> from one cloud profile to another.
    /// Call <see cref="SetWeather(int)"/> / <see cref="SetWeather(string)"/> from game code, use the Inspector buttons,
    /// or turn on <see cref="autoCycle"/> for a natural-looking random weather sequence.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("L2/Sky & Weather VR/Weather Controller")]
    public class WeatherController : MonoBehaviour
    {
        [Serializable]
        public class WeatherState
        {
            public string name = "Weather";
            public CloudProfile profile;
            [Tooltip("Relative chance of this weather being picked by the auto cycle.")]
            [Min(0f)] public float weight = 1f;
            [Tooltip("How long this weather lasts in the auto cycle (minutes of game time, random between x and y).")]
            public Vector2 durationMinutes = new Vector2(4f, 10f);
            [Tooltip("Rain amount during this weather (0 = dry, 1 = downpour). Needs a Rain Effect.")]
            [Range(0f, 1f)] public float rainIntensity = 0f;
            [Tooltip("Snowfall amount during this weather (0 = none, 1 = heavy snow). Needs a Snow Effect.")]
            [Range(0f, 1f)] public float snowIntensity = 0f;
            [Tooltip("Average lightning strikes per minute (0 = none). Needs a Lightning Effect.")]
            [Min(0f)] public float lightningPerMinute = 0f;
            [Tooltip("Aurora (northern lights) strength during this weather, shown only at night. Needs an Aurora Layer.")]
            [Range(0f, 2f)] public float auroraIntensity = 0f;
        }

        [Tooltip("Cloud layer to drive. Found automatically on this GameObject.")]
        public CloudLayer cloudLayer;
        [Tooltip("Optional. Its intensity follows each weather's Rain Intensity. Found automatically on this GameObject.")]
        public RainEffect rain;
        [Tooltip("Optional. Its intensity follows each weather's Snow Intensity. Found automatically on this GameObject.")]
        public SnowEffect snow;
        [Tooltip("Optional. Its strike rate follows each weather's Lightning Per Minute. Found automatically on this GameObject.")]
        public LightningEffect lightning;
        [Tooltip("Optional. Its intensity follows each weather's Aurora Intensity. Found automatically on this GameObject.")]
        public AuroraLayer aurora;

        [Tooltip("Weathers ordered from calm to severe. The order matters for 'Max Steps Per Change'.")]
        public List<WeatherState> weathers = new List<WeatherState>();

        [Tooltip("Seconds of game time a change takes. Real weather fronts take minutes; 30-120 s reads well in VR.")]
        [Min(0f)] public float transitionSeconds = 60f;

        [Header("Start")]
        [Tooltip("Weather applied instantly when Play starts (index in the list, -1 = keep the Cloud Layer's profile).")]
        public int startWeather = 2;

        [Header("Auto cycle")]
        [Tooltip("Pick a new weather automatically when the current one has lasted its duration.")]
        public bool autoCycle = false;
        [Tooltip("Only move this many places along the list per change (1 = scattered -> heavy -> rain, never clear -> storm).")]
        [Range(1, 5)] public int maxStepsPerChange = 1;
        [Tooltip("Speeds up the auto cycle timer (e.g. 10 = durations pass 10x faster). Transitions are not affected.")]
        [Min(0.01f)] public float cycleSpeed = 1f;

        /// <summary>Index of the weather currently shown or being blended to (-1 if none from the list).</summary>
        public int CurrentIndex { get; private set; } = -1;
        public WeatherState Current => CurrentIndex >= 0 && CurrentIndex < weathers.Count ? weathers[CurrentIndex] : null;
        /// <summary>Seconds left before the auto cycle picks the next weather.</summary>
        public float TimeUntilNextChange { get; private set; }

        /// <summary>Raised when a change starts: (new weather, transition seconds).</summary>
        public event Action<WeatherState, float> WeatherChanging;

        float rainFrom, rainTo, snowFrom, snowTo, lightningFrom, lightningTo, auroraFrom, auroraTo;

        void OnEnable()
        {
            if (cloudLayer == null) cloudLayer = GetComponent<CloudLayer>();
            if (rain == null) rain = GetComponent<RainEffect>();
            if (snow == null) snow = GetComponent<SnowEffect>();
            if (lightning == null) lightning = GetComponent<LightningEffect>();
            if (aurora == null) aurora = GetComponent<AuroraLayer>();
            auroraFrom = auroraTo = aurora != null ? aurora.intensity : 0f;
            rainFrom = rainTo = rain != null ? rain.intensity : 0f;
            snowFrom = snowTo = snow != null ? snow.intensity : 0f;
            lightningFrom = lightningTo = lightning != null ? lightning.strikesPerMinute : 0f;
            CurrentIndex = cloudLayer != null ? weathers.FindIndex(w => w.profile == cloudLayer.profile) : -1;
        }

        void Start()
        {
            if (!Application.isPlaying) return;
            if (startWeather >= 0 && startWeather < weathers.Count) SetWeather(startWeather, 0f);
            else ScheduleNext();
        }

        void Update()
        {
            UpdateEffects();
            if (!Application.isPlaying || !autoCycle || weathers.Count < 2) return;
            TimeUntilNextChange -= Time.deltaTime * cycleSpeed;
            if (TimeUntilNextChange <= 0f) SetWeather(PickNext());
        }

        // Rain, snow and lightning follow the cloud blend, but lag it: they start only once the clouds have mostly built up,
        // and stop while the clouds are still breaking up.
        void UpdateEffects()
        {
            float p = cloudLayer != null ? cloudLayer.TransitionProgress : 1f;
            float SmoothRange(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }
            float rainT = rainTo > rainFrom ? SmoothRange(0.5f, 1f, p) : SmoothRange(0f, 0.5f, p);
            float lightningT = lightningTo > lightningFrom ? SmoothRange(0.7f, 1f, p) : SmoothRange(0f, 0.3f, p);
            if (rain != null) rain.intensity = Mathf.Lerp(rainFrom, rainTo, rainT);
            float snowT = snowTo > snowFrom ? SmoothRange(0.5f, 1f, p) : SmoothRange(0f, 0.5f, p);
            if (snow != null) snow.intensity = Mathf.Lerp(snowFrom, snowTo, snowT);
            if (lightning != null) lightning.strikesPerMinute = Mathf.Lerp(lightningFrom, lightningTo, lightningT);
            // Aurora needs a clear sky: appear once the clouds have cleared, fade out early when they come in.
            float auroraT = auroraTo > auroraFrom ? SmoothRange(0.4f, 1f, p) : SmoothRange(0f, 0.4f, p);
            if (aurora != null) aurora.intensity = Mathf.Lerp(auroraFrom, auroraTo, auroraT);
        }

        /// <summary>Blend to the weather at <paramref name="index"/> using <see cref="transitionSeconds"/>.</summary>
        public void SetWeather(int index) => SetWeather(index, transitionSeconds);

        /// <summary>Blend to the weather named <paramref name="weatherName"/> (case-insensitive).</summary>
        public void SetWeather(string weatherName)
        {
            int i = weathers.FindIndex(w => string.Equals(w.name, weatherName, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) SetWeather(i);
            else Debug.LogWarning($"[L2 Sky] No weather named '{weatherName}'.", this);
        }

        /// <summary>Blend to the weather at <paramref name="index"/> over <paramref name="seconds"/> (0 = instant).</summary>
        public void SetWeather(int index, float seconds)
        {
            if (cloudLayer == null || index < 0 || index >= weathers.Count || weathers[index].profile == null) return;
            CurrentIndex = index;
            rainFrom = rain != null ? rain.intensity : 0f;
            lightningFrom = lightning != null ? lightning.strikesPerMinute : 0f;
            rainTo = weathers[index].rainIntensity;
            snowFrom = snow != null ? snow.intensity : 0f;
            snowTo = weathers[index].snowIntensity;
            lightningTo = weathers[index].lightningPerMinute;
            auroraFrom = aurora != null ? aurora.intensity : 0f;
            auroraTo = weathers[index].auroraIntensity;
            cloudLayer.TransitionTo(weathers[index].profile, seconds);
            UpdateEffects();
            ScheduleNext();
            WeatherChanging?.Invoke(weathers[index], seconds);
        }

        void ScheduleNext()
        {
            var w = Current;
            Vector2 range = w != null ? w.durationMinutes : new Vector2(4f, 10f);
            TimeUntilNextChange = UnityEngine.Random.Range(Mathf.Min(range.x, range.y), Mathf.Max(range.x, range.y)) * 60f
                                  + transitionSeconds; // the duration starts once the change has finished
        }

        /// <summary>Weighted random pick among weathers within <see cref="maxStepsPerChange"/> of the current one.</summary>
        int PickNext()
        {
            int from = Mathf.Max(CurrentIndex, 0);
            float total = 0f;
            for (int i = 0; i < weathers.Count; i++)
                if (IsCandidate(i, from)) total += weathers[i].weight;
            if (total <= 0f) return (from + 1) % weathers.Count;

            float r = UnityEngine.Random.value * total;
            for (int i = 0; i < weathers.Count; i++)
            {
                if (!IsCandidate(i, from)) continue;
                r -= weathers[i].weight;
                if (r <= 0f) return i;
            }
            return from;
        }

        bool IsCandidate(int i, int from) =>
            i != from && Mathf.Abs(i - from) <= maxStepsPerChange && weathers[i].profile != null && weathers[i].weight > 0f;
    }
}
