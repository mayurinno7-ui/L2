using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

namespace L2.SkyWeatherVR.Demo
{
    /// <summary>
    /// Hands-free test run for the headset: loops the 24 h day and steps through every weather in the
    /// Weather Controller, one after another. Each lap through the weathers starts one weather later, so after a few
    /// laps every weather has been seen at dawn, day, dusk and night.
    ///
    /// It also measures performance per weather (average / worst fps, % of slow frames) and prints a line to the
    /// Console / logcat when each weather ends, plus a summary table after every full lap:
    ///   adb logcat -s Unity | findstr "L2 AutoTest"
    ///
    /// Toggle: right thumbstick click (Quest) or the 'A' key (Editor). Manual weather changes from the demo
    /// controls are fine: the test simply continues from the weather you picked.
    /// </summary>
    public class SkyWeatherAutoTest : MonoBehaviour
    {
        [Header("Systems (found automatically)")]
        public TimeOfDayController timeOfDay;
        public WeatherController weather;

        [Header("Test run")]
        public bool runOnStart = true;
        [Tooltip("Real minutes for one full 24 h day.")]
        [Min(0.5f)] public float dayLengthMinutes = 8f;
        [Tooltip("Seconds each weather is held after its transition has finished.")]
        [Min(5f)] public float holdSeconds = 45f;
        [Tooltip("Seconds each weather change takes (overrides the Weather Controller while testing).")]
        [Min(0f)] public float transitionSeconds = 20f;
        [Tooltip("Start of the test (hour of day).")]
        [Range(0f, 24f)] public float startHour = 6f;

        [Header("Aurora")]
        [Tooltip("Aurora only shows after dark: when a weather with aurora starts during the day, jump to this hour.")]
        public bool jumpToNightForAurora = true;
        [Range(18f, 24f)] public float auroraNightHour = 21.5f;

        [Header("Performance")]
        [Tooltip("Frames slower than this count as slow (Quest 3 default refresh is 72 Hz).")]
        public float targetFps = 72f;

        /// <summary>One line for the demo HUD.</summary>
        public string StatusLine { get; private set; } = "";
        public bool Running { get; private set; }

        class Stats
        {
            public int frames, slowFrames;
            public double timeSum;
            public float worstFrame;
            public void Add(float dt, float slowThreshold)
            {
                frames++;
                timeSum += dt;
                if (dt > worstFrame) worstFrame = dt;
                if (dt > slowThreshold) slowFrames++;
            }
            public float AvgFps => frames > 0 ? (float)(frames / timeSum) : 0f;
            public float MinFps => worstFrame > 0f ? 1f / worstFrame : 0f;
            public float SlowPercent => frames > 0 ? 100f * slowFrames / frames : 0f;
        }

        readonly Dictionary<int, Stats> lapStats = new Dictionary<int, Stats>();
        Stats segment = new Stats();
        int segmentWeather = -1;
        int pendingAurora = -1; // aurora weather that follows the current Clear step
        float segmentStartHour;
        float timer;
        int lap = 1, visitedThisLap, lapStartOffset;
        InputAction toggle;

        void Awake()
        {
            if (timeOfDay == null) timeOfDay = FindFirstObjectByType<TimeOfDayController>();
            if (weather == null) weather = FindFirstObjectByType<WeatherController>();
            toggle = new InputAction("Toggle auto test", InputActionType.Button);
            toggle.AddBinding("<XRController>{RightHand}/{Primary2DAxisClick}");
            toggle.AddBinding("<Keyboard>/a");
        }

        void OnEnable() => toggle.Enable();
        void OnDisable() => toggle.Disable();
        void OnDestroy() => toggle.Dispose();

        void Start()
        {
            if (runOnStart) StartTest();
        }

        public void StartTest()
        {
            if (timeOfDay == null || weather == null || weather.weathers.Count == 0)
            {
                Debug.LogWarning("[L2 AutoTest] Needs a Time Of Day Controller and a Weather Controller with weathers.");
                return;
            }
            Running = true;
            pendingAurora = -1;
            weather.autoCycle = false; // this script drives the weather
            weather.transitionSeconds = transitionSeconds;
            timeOfDay.autoAdvance = true;
            timeOfDay.dayLengthMinutes = dayLengthMinutes;
            timeOfDay.TimeOfDay = startHour;
            lap = 1;
            visitedThisLap = 0;
            // Start from the Weather Controller's start weather (e.g. Clear), then go round the whole list.
            int first = weather.startWeather >= 0 && weather.startWeather < weather.weathers.Count ? weather.startWeather : 0;
            lapStartOffset = first;
            lapStats.Clear();
            GoTo(first);
            Debug.Log($"[L2 AutoTest] Started: {weather.weathers.Count} weathers, {holdSeconds + transitionSeconds:0} s each, day = {dayLengthMinutes} min.");
        }

        public void StopTest()
        {
            if (!Running) return;
            EndSegment();
            Running = false;
            StatusLine = "Auto test stopped (right stick click / A to restart)";
            Debug.Log("[L2 AutoTest] Stopped.");
        }

        void GoTo(int index, bool clearStepAllowed = true)
        {
            // Aurora: first a Clear step (clouds clear by day), then the aurora night on the next step.
            int clear = clearStepAllowed ? DemoWeather.ClearStepBefore(weather, index) : -1;
            if (clear >= 0)
            {
                EndSegment();
                pendingAurora = index;
                weather.SetWeather(clear, transitionSeconds);
                segmentWeather = clear;
                segmentStartHour = timeOfDay.TimeOfDay;
                segment = new Stats();
                timer = transitionSeconds;
                return;
            }
            EndSegment();
            weather.SetWeather(index, transitionSeconds);
            JumpToNightIfAurora(index);
            segmentWeather = index;
            segmentStartHour = timeOfDay.TimeOfDay;
            segment = new Stats();
            timer = transitionSeconds + holdSeconds;
        }

        /// <summary>
        /// Aurora is only visible once the sun is well below the horizon. If this weather has aurora and the whole
        /// segment would not be in darkness, jump to <see cref="auroraNightHour"/>.
        /// </summary>
        void JumpToNightIfAurora(int index)
        {
            if (!jumpToNightForAurora || index < 0 || index >= weather.weathers.Count) return;
            if (weather.weathers[index].auroraIntensity <= 0f) return;

            // Hours the segment covers (time keeps running while the weather is held).
            float segmentHours = (transitionSeconds + holdSeconds) / (dayLengthMinutes * 60f) * 24f;
            float h = timeOfDay.TimeOfDay;
            float dark = auroraNightHour;          // aurora fully visible from here...
            float darkEnd = 24f - auroraNightHour; // ...until the mirror hour before dawn (21:30 -> 02:30)
            bool inDark(float x) => x >= dark || x < darkEnd;
            if (inDark(h) && inDark(Mathf.Repeat(h + segmentHours, 24f))) return;

            timeOfDay.TimeOfDay = dark;
            segmentStartHour = dark;
            Debug.Log($"[L2 AutoTest] {weather.weathers[index].name}: aurora needs darkness, jumped to {ClockTimeAttribute.Format(dark)}.");
        }

        void Update()
        {
            if (toggle.WasPressedThisFrame())
            {
                if (Running) StopTest(); else StartTest();
            }
            if (!Running) return;

            // Keep the day running even if someone paused it with the demo controls.
            timeOfDay.autoAdvance = true;

            // Someone changed the weather by hand: continue the test from there.
            if (weather.CurrentIndex != segmentWeather && weather.CurrentIndex >= 0)
            {
                pendingAurora = -1;
                EndSegment();
                segmentWeather = weather.CurrentIndex;
                segmentStartHour = timeOfDay.TimeOfDay;
                segment = new Stats();
                timer = transitionSeconds + holdSeconds;
                JumpToNightIfAurora(segmentWeather);
            }

            float dt = Time.unscaledDeltaTime;
            if (Time.frameCount > 10) segment.Add(dt, 1.05f / targetFps); // 5% grace for refresh jitter

            timer -= Time.deltaTime;
            if (timer <= 0f) Next();

            var w = weather.Current;
            int n = weather.weathers.Count;
            StatusLine = $"<color=#9fd0ff>AUTO TEST</color> lap {lap} · {visitedThisLap + 1}/{n} {(w != null ? w.name : "-")} · next in {Mathf.Max(timer, 0f):0}s"
                       + $" · avg {segment.AvgFps:0} / min {segment.MinFps:0} fps";
        }

        void Next()
        {
            if (pendingAurora >= 0)
            {
                int a = pendingAurora; // the Clear step is done: now the aurora (not counted as a new weather)
                pendingAurora = -1;
                GoTo(a, false);
                return;
            }
            int n = weather.weathers.Count;
            visitedThisLap++;
            if (visitedThisLap >= n)
            {
                EndSegment();
                LogLapSummary();
                lap++;
                visitedThisLap = 0;
                lapStats.Clear();
                // Start the next lap one weather later, so each weather lands on a different part of the day.
                lapStartOffset = (lapStartOffset + 1) % n;
                GoTo(lapStartOffset);
                return;
            }
            GoTo((lapStartOffset + visitedThisLap) % n);
        }

        void EndSegment()
        {
            if (segmentWeather < 0 || segment.frames == 0) return;
            string name = segmentWeather < weather.weathers.Count ? weather.weathers[segmentWeather].name : "?";
            Debug.Log($"[L2 AutoTest] {name,-10} {ClockTimeAttribute.Format(segmentStartHour)}-{ClockTimeAttribute.Format(timeOfDay.TimeOfDay)}  " +
                      $"avg {segment.AvgFps:0.0} fps  min {segment.MinFps:0.0} fps  slow frames {segment.SlowPercent:0.0}%");

            if (!lapStats.TryGetValue(segmentWeather, out var total)) lapStats[segmentWeather] = total = new Stats();
            total.frames += segment.frames;
            total.slowFrames += segment.slowFrames;
            total.timeSum += segment.timeSum;
            total.worstFrame = Mathf.Max(total.worstFrame, segment.worstFrame);
            segment = new Stats();
        }

        void LogLapSummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[L2 AutoTest] ===== Lap {lap} summary (target {targetFps:0} fps) =====");
            for (int i = 0; i < weather.weathers.Count; i++)
            {
                if (!lapStats.TryGetValue(i, out var s)) continue;
                string flag = s.SlowPercent > 5f ? "  <-- check" : "";
                sb.AppendLine($"  {weather.weathers[i].name,-10} avg {s.AvgFps,5:0.0}  min {s.MinFps,5:0.0}  slow {s.SlowPercent,5:0.0}%{flag}");
            }
            Debug.Log(sb.ToString());
        }
    }
}
