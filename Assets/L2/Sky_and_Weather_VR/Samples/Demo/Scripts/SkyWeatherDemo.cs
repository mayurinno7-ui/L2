using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

namespace L2.SkyWeatherVR.Demo
{
    /// <summary>
    /// Demo controls for testing the whole sky & weather system on Meta Quest (and in the Editor).
    ///
    /// Quest (Touch controllers)                    Keyboard / mouse (Editor)
    ///   Right A / B      next / previous weather     N / B
    ///   Right stick X    scrub time of day           Left / Right arrow
    ///   Right trigger    lightning strike            L
    ///   Left X           pause / run the day         T
    ///   Left Y           auto weather cycle on/off   C
    ///   Left stick Y     day speed                   Up / Down arrow
    ///   Left grip        show / hide this panel      H
    ///                                                Right mouse drag: look around (no headset)
    /// </summary>
    public class SkyWeatherDemo : MonoBehaviour
    {
        [Header("Systems")]
        public TimeOfDayController timeOfDay;
        public CloudLayer cloudLayer;
        public WeatherController weather;
        public RainEffect rain;
        public SnowEffect snow;
        public LightningEffect lightning;
        public AuroraLayer aurora;
        [Tooltip("Optional hands-free test run; its status is shown on the panel.")]
        public SkyWeatherAutoTest autoTest;

        [Header("Viewer")]
        public Transform head;
        public Text hudText;
        public Transform hud;
        [Tooltip("Metres in front of the head where the panel floats.")]
        public float hudDistance = 2.2f;

        [Header("Demo")]
        public float startHour = 6f;
        public float startDayLengthMinutes = 6f;

        InputAction nextWeather, prevWeather, scrubTime, strike, toggleTime, toggleCycle, daySpeed, toggleHud, look, lookButton;
        readonly List<InputAction> actions = new List<InputAction>();
        float fps = 72f;
        // Frame timings (needs Player Settings > Other Settings > Frame Timing Stats). fps on Quest is capped at the
        // display refresh, so it cannot show headroom; GPU / CPU milliseconds against the frame budget can.
        readonly FrameTiming[] frameTimings = new FrameTiming[1];
        float gpuMs, cpuMainMs, cpuRenderMs, budgetMs = 1000f / 72f;
        static readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();
        int pendingAurora = -1; // aurora weather to switch to once the clouds have cleared
        bool hudVisible = true;
        float hudYaw;
        Vector2 mouseLook;

        static readonly List<XRInputSubsystem> inputSubsystems = new List<XRInputSubsystem>();

        InputAction Make(string name, InputActionType type, params string[] bindings)
        {
            var a = new InputAction(name, type);
            foreach (var b in bindings) a.AddBinding(b);
            actions.Add(a);
            return a;
        }

        void Awake()
        {
            nextWeather = Make("Next weather", InputActionType.Button, "<XRController>{RightHand}/{PrimaryButton}", "<Keyboard>/n");
            prevWeather = Make("Previous weather", InputActionType.Button, "<XRController>{RightHand}/{SecondaryButton}", "<Keyboard>/b");
            strike = Make("Lightning", InputActionType.Button, "<XRController>{RightHand}/{TriggerButton}", "<Keyboard>/l");
            toggleTime = Make("Toggle time", InputActionType.Button, "<XRController>{LeftHand}/{PrimaryButton}", "<Keyboard>/t");
            toggleCycle = Make("Toggle cycle", InputActionType.Button, "<XRController>{LeftHand}/{SecondaryButton}", "<Keyboard>/c");
            toggleHud = Make("Toggle HUD", InputActionType.Button, "<XRController>{LeftHand}/{GripButton}", "<Keyboard>/h");

            scrubTime = Make("Scrub time", InputActionType.Value);
            scrubTime.AddBinding("<XRController>{RightHand}/{Primary2DAxis}/x");
            scrubTime.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/leftArrow").With("Positive", "<Keyboard>/rightArrow");

            daySpeed = Make("Day speed", InputActionType.Value);
            daySpeed.AddBinding("<XRController>{LeftHand}/{Primary2DAxis}/y");
            daySpeed.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/downArrow").With("Positive", "<Keyboard>/upArrow");

            look = Make("Mouse look", InputActionType.Value, "<Mouse>/delta");
            lookButton = Make("Mouse look button", InputActionType.Button, "<Mouse>/rightButton");
        }

        void OnEnable() { foreach (var a in actions) a.Enable(); }
        void OnDisable() { foreach (var a in actions) a.Disable(); }
        void OnDestroy() { foreach (var a in actions) a.Dispose(); }

        void Start()
        {
            // Works with any rig (this demo's own, Meta's OVRCameraRig / Building Block, XR Origin...):
            // without an explicit head, follow the main camera, and let the world-space panel know which camera it is for.
            if (head == null && Camera.main != null) head = Camera.main.transform;
            if (hud != null && hud.TryGetComponent(out Canvas canvas) && canvas.worldCamera == null && Camera.main != null)
                canvas.worldCamera = Camera.main;

            // Standing experience: head height comes from the floor, not from where the app started.
            SubsystemManager.GetSubsystems(inputSubsystems);
            foreach (var s in inputSubsystems) s.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor);

            bool autoTestDrivesTime = autoTest != null && autoTest.isActiveAndEnabled && autoTest.runOnStart;
            if (timeOfDay != null && !autoTestDrivesTime)
            {
                timeOfDay.TimeOfDay = startHour;
                timeOfDay.dayLengthMinutes = startDayLengthMinutes;
                timeOfDay.autoAdvance = true;
            }
            if (head != null) hudYaw = head.eulerAngles.y;
        }

        static bool HeadsetActive => XRSettings.isDeviceActive;

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            fps = Mathf.Lerp(fps, 1f / Mathf.Max(dt, 1e-4f), 0.05f);
            UpdateFrameTimings();

            if (weather != null && weather.weathers.Count > 0)
            {
                int n = weather.weathers.Count;
                int cur = Mathf.Max(weather.CurrentIndex, 0);
                int pick = -1;
                if (nextWeather.WasPressedThisFrame()) pick = (cur + 1) % n;
                if (prevWeather.WasPressedThisFrame()) pick = (cur - 1 + n) % n;
                if (pick >= 0)
                {
                    pendingAurora = -1;
                    // Aurora: clear the clouds first (by day), then go to the aurora night.
                    int clear = DemoWeather.ClearStepBefore(weather, pick);
                    if (clear >= 0)
                    {
                        pendingAurora = pick;
                        pick = clear;
                    }
                    weather.SetWeather(pick);
                    // Aurora is invisible in daylight: picking it by hand during the day jumps to night.
                    // (While the auto test runs, it handles this itself.)
                    bool autoTestRunning = autoTest != null && autoTest.Running;
                    if (!autoTestRunning && timeOfDay != null && weather.weathers[pick].auroraIntensity > 0f && timeOfDay.SunElevation > -14f)
                        timeOfDay.TimeOfDay = 21.5f;
                }
                if (pendingAurora >= 0 && cloudLayer != null && !cloudLayer.IsTransitioning)
                {
                    int a = pendingAurora;
                    pendingAurora = -1;
                    weather.SetWeather(a);
                    bool autoTestRunning = autoTest != null && autoTest.Running;
                    if (!autoTestRunning && timeOfDay != null && timeOfDay.SunElevation > -14f)
                        timeOfDay.TimeOfDay = 21.5f;
                }
                if (toggleCycle.WasPressedThisFrame()) weather.autoCycle = !weather.autoCycle;
            }
            if (lightning != null && strike.WasPressedThisFrame()) lightning.Strike();

            if (timeOfDay != null)
            {
                if (toggleTime.WasPressedThisFrame()) timeOfDay.autoAdvance = !timeOfDay.autoAdvance;
                float scrub = Deadzone(scrubTime.ReadValue<float>());
                if (scrub != 0f) timeOfDay.TimeOfDay += scrub * 2f * dt; // up to 2 hours per second
                float speed = Deadzone(daySpeed.ReadValue<float>());
                if (speed != 0f) timeOfDay.dayLengthMinutes = Mathf.Clamp(timeOfDay.dayLengthMinutes * Mathf.Pow(4f, -speed * dt), 0.5f, 120f);
            }

            if (toggleHud.WasPressedThisFrame()) hudVisible = !hudVisible;
            if (!HeadsetActive) MouseLook();
            UpdateHud();
        }

        static float Deadzone(float v) => Mathf.Abs(v) < 0.2f ? 0f : v;

        void MouseLook()
        {
            if (head == null || !lookButton.IsPressed()) return;
            Vector2 d = look.ReadValue<Vector2>() * 0.15f;
            mouseLook.x = Mathf.Clamp(mouseLook.x - d.y, -89f, 89f);
            mouseLook.y += d.x;
            head.localRotation = Quaternion.Euler(mouseLook.x, mouseLook.y, 0f);
        }

        void UpdateFrameTimings()
        {
            float refresh = 0f;
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays) if (d.running && d.TryGetDisplayRefreshRate(out float r)) refresh = r;
            if (refresh < 30f) refresh = (float)Screen.currentResolution.refreshRateRatio.value;
            if (refresh < 30f) refresh = 72f;
            budgetMs = 1000f / refresh;

            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, frameTimings) == 0) return;
            var t = frameTimings[0];
            // Main thread minus the time spent waiting for the frame to be presented = work actually done.
            float main = (float)(t.cpuMainThreadFrameTime - t.cpuMainThreadPresentWaitTime);
            gpuMs = Smooth(gpuMs, (float)t.gpuFrameTime);
            cpuMainMs = Smooth(cpuMainMs, main);
            cpuRenderMs = Smooth(cpuRenderMs, (float)t.cpuRenderThreadFrameTime);
        }

        static float Smooth(float current, float sample)
        {
            // Some platforms (and the Editor) report 0 or near-0 when a timing is not available: keep "n/a".
            if (sample < 0.05f || float.IsNaN(sample)) return current;
            return current <= 0f ? sample : Mathf.Lerp(current, sample, 0.05f);
        }

        string TimingColor(float ms) => ms <= budgetMs * 0.85f ? "#80ff80" : ms <= budgetMs ? "#ffd060" : "#ff6060";

        void UpdateHud()
        {
            if (hud == null || head == null) return;
            hud.gameObject.SetActive(hudVisible);
            if (!hudVisible) return;

            // The panel lazily follows the head's yaw, so it is easy to find but does not stick to the view.
            float yaw = head.eulerAngles.y;
            if (Mathf.Abs(Mathf.DeltaAngle(hudYaw, yaw)) > 35f) hudYaw = Mathf.MoveTowardsAngle(hudYaw, yaw, 120f * Time.unscaledDeltaTime);
            var forward = Quaternion.Euler(0f, hudYaw, 0f) * Vector3.forward;
            hud.position = head.position + forward * hudDistance + Vector3.down * 0.35f;
            hud.rotation = Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(12f, 0f, 0f);

            if (hudText == null) return;
            var sb = new System.Text.StringBuilder(512);
            if (timeOfDay != null)
                sb.Append($"<b>{ClockTimeAttribute.Format(timeOfDay.TimeOfDay)}</b>   sun {timeOfDay.SunElevation:0}°   day = {timeOfDay.dayLengthMinutes:0.#} min   {(timeOfDay.autoAdvance ? "running" : "<color=#ffb060>paused</color>")}\n");
            if (weather != null)
            {
                string w = weather.Current != null ? weather.Current.name : "-";
                string change = cloudLayer != null && cloudLayer.IsTransitioning ? $"  (changing {cloudLayer.TransitionProgress * 100f:0}%)" : "";
                sb.Append($"Weather: <b>{w}</b>{change}   auto cycle {(weather.autoCycle ? "ON" : "off")}\n");
            }
            sb.Append($"rain {(rain != null ? rain.intensity : 0f):0.00}   snow {(snow != null ? snow.intensity : 0f):0.00}   lightning {(lightning != null ? lightning.strikesPerMinute : 0f):0.0}/min   aurora {(aurora != null ? aurora.EffectiveIntensity : 0f):0.00}\n");
            sb.Append($"<color={(fps >= 70f ? "#80ff80" : fps >= 60f ? "#ffd060" : "#ff6060")}>{fps:0} fps</color>");
            if (cloudLayer != null) sb.Append($"   clouds {(int)cloudLayer.resolution}² / {cloudLayer.CurrentSlices} slices / {cloudLayer.raySteps} steps");
            sb.Append('\n');
            if (gpuMs >= 0.05f)
                sb.Append($"<color={TimingColor(gpuMs)}>GPU {gpuMs:0.0} ms ({gpuMs / budgetMs * 100f:0}%)</color>");
            else
                sb.Append(FrameTimingManager.IsFeatureEnabled()
                    ? "<color=#a0a0a0>GPU n/a</color>"
                    : "<color=#ffb060>GPU/CPU ms: enable Player Settings > Frame Timing Stats</color>");
            sb.Append($"   CPU main <color={TimingColor(cpuMainMs)}>{cpuMainMs:0.0}</color> / render <color={TimingColor(cpuRenderMs)}>{cpuRenderMs:0.0}</color> ms");
            sb.Append($"   budget {budgetMs:0.0} ms");
            if (autoTest != null && !string.IsNullOrEmpty(autoTest.StatusLine)) sb.Append('\n').Append(autoTest.StatusLine);
            sb.Append("\n\n<size=22>");
            sb.Append(HeadsetActive
                ? "R: A/B weather · stick time · trigger lightning · stick click auto test     L: X pause day · Y auto weather · stick day speed · grip hide"
                : "N/B weather · ←/→ time · L lightning · T pause · C auto weather · A auto test · ↑/↓ day speed · H hide · right-drag look");
            sb.Append("</size>");
            hudText.text = sb.ToString();
        }
    }

    /// <summary>Weather helpers shared by the demo controls and the auto test.</summary>
    static class DemoWeather
    {
        /// <summary>
        /// Going to an aurora weather goes through Clear first: the clouds clear by day, and only then the demo jumps to
        /// the aurora night (no jump straight from a storm sky to a starry night). Returns the Clear weather to switch
        /// to first, or -1 when the target has no aurora or the clouds are already clear.
        /// </summary>
        public static int ClearStepBefore(WeatherController weather, int target)
        {
            if (weather == null || target < 0 || target >= weather.weathers.Count) return -1;
            var aurora = weather.weathers[target];
            if (aurora.auroraIntensity <= 0f) return -1;
            // "Clear" = the weather without aurora that uses the same clouds as the aurora weather (or named Clear).
            int clear = weather.weathers.FindIndex(w => w.auroraIntensity <= 0f && w.profile == aurora.profile);
            if (clear < 0) clear = weather.weathers.FindIndex(w => string.Equals(w.name, "Clear", System.StringComparison.OrdinalIgnoreCase));
            if (clear < 0) return -1;
            var current = weather.Current;
            bool alreadyClear = current != null && current.profile == weather.weathers[clear].profile
                                && (weather.cloudLayer == null || !weather.cloudLayer.IsTransitioning);
            return alreadyClear ? -1 : clear;
        }
    }
}
