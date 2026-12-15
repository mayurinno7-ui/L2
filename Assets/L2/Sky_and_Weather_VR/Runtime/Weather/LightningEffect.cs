using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace L2.SkyWeatherVR
{
    /// <summary>
    /// Lightning: random strikes at a distance. Each strike flickers in 2-4 pulses and
    ///  - lights the clouds around the strike in the sky shader (global _L2Sky_Lightning),
    ///  - flashes the scene's ambient light (through <see cref="TimeOfDayController"/>),
    ///  - optionally draws a branching bolt (LineRenderers) from the cloud base to the ground,
    ///  - plays thunder after the sound travel time (distance / 343 m/s).
    /// Set <see cref="strikesPerMinute"/> from code, call <see cref="Strike"/>, or let a <see cref="WeatherController"/> drive it.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("L2/Sky & Weather VR/Lightning Effect")]
    public class LightningEffect : MonoBehaviour
    {
        [Tooltip("Average strikes per minute (0 = off). Strikes come at random intervals.")]
        [Min(0f)] public float strikesPerMinute = 0f;
        [Tooltip("Fraction of strikes that show a visible bolt; the rest are flashes inside the clouds.")]
        [Range(0f, 1f)] public float boltChance = 0.5f;
        [Tooltip("Distance range of strikes from the viewer (metres).")]
        public Vector2 distance = new Vector2(1500f, 7000f);

        [Header("Look")]
        [Tooltip("Material using 'L2/Sky & Weather VR/Lightning Bolt'.")]
        public Material boltMaterial;
        [Tooltip("Bolt width as an angle (degrees) so it reads the same at any distance.")]
        [Range(0.02f, 1f)] public float boltAngularWidth = 0.3f;
        [Tooltip("How strongly the flash lights the clouds.")]
        [Range(0f, 5f)] public float cloudFlash = 1f;
        [Tooltip("How strongly the flash lights the scene (ambient).")]
        [Range(0f, 3f)] public float ambientFlash = 0.35f;
        public Color flashColor = new Color(0.75f, 0.82f, 1f);

        [Header("References (found automatically)")]
        [Tooltip("Viewer (XR head / main camera). Empty = Camera.main.")]
        public Transform target;
        public CloudLayer cloudLayer;
        public TimeOfDayController timeOfDay;

        [Header("Thunder (optional)")]
        public AudioSource thunderSource;
        public AudioClip[] thunderClips;
        [Range(0f, 1f)] public float thunderVolume = 1f;

        /// <summary>Raised when a strike happens: (direction from the viewer, distance in metres, has visible bolt).</summary>
        public event System.Action<Vector3, float, bool> Struck;

        const int MaxLines = 4;            // main bolt + 3 branches
        const float MaxBoltRenderDistance = 800f;

        readonly List<LineRenderer> lines = new List<LineRenderer>();
        readonly float[] pulseTimes = new float[4];
        readonly float[] pulseAmps = new float[4];
        int pulseCount;
        float strikeClock = -1f;     // time since the current strike, -1 = none
        float nextStrikeIn = -1f;
        Vector3 flashDir = Vector3.up;
        readonly List<(float time, float volume)> pendingThunder = new List<(float, float)>();

        void OnEnable()
        {
            if (cloudLayer == null) cloudLayer = GetComponent<CloudLayer>();
            if (cloudLayer == null) cloudLayer = FindFirstObjectByType<CloudLayer>();
            if (timeOfDay == null) timeOfDay = GetComponent<TimeOfDayController>();
            if (timeOfDay == null) timeOfDay = FindFirstObjectByType<TimeOfDayController>();
        }

        void OnDisable()
        {
            EndFlash();
            foreach (var l in lines) if (l != null) DestroyImmediate(l.gameObject);
            lines.Clear();
        }

        Transform ResolveTarget()
        {
            if (target != null) return target;
            if (Camera.main != null) return Camera.main.transform;
#if UNITY_EDITOR
            var sv = UnityEditor.SceneView.lastActiveSceneView;
            if (sv != null && sv.camera != null) return sv.camera.transform;
#endif
            return null;
        }

        void Update()
        {
            float dt = Application.isPlaying ? Time.deltaTime : Mathf.Min(Time.unscaledDeltaTime, 0.05f);

            if (Application.isPlaying && strikesPerMinute > 0.001f)
            {
                if (nextStrikeIn < 0f) nextStrikeIn = NextInterval();
                nextStrikeIn -= dt;
                if (nextStrikeIn <= 0f)
                {
                    Strike();
                    nextStrikeIn = NextInterval();
                }
            }
            else nextStrikeIn = -1f;

            UpdateFlash(dt);
            UpdateThunder();
        }

        // Random (Poisson) intervals: strikes cluster and pause like real storms.
        float NextInterval() => -Mathf.Log(Mathf.Max(Random.value, 1e-4f)) * 60f / Mathf.Max(strikesPerMinute, 0.001f);

        /// <summary>Trigger one strike now (random direction and distance).</summary>
        public void Strike() => Strike(Random.Range(0f, 360f), Random.Range(Mathf.Min(distance.x, distance.y), Mathf.Max(distance.x, distance.y)), Random.value < boltChance);

        /// <summary>Trigger a strike at a compass angle (degrees, 0 = +Z) and distance (metres).</summary>
        public void Strike(float azimuthDegrees, float distanceMetres, bool withBolt)
        {
            var head = ResolveTarget();
            if (head == null) return;

            float rad = azimuthDegrees * Mathf.Deg2Rad;
            var horizontal = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
            float cloudBase = cloudLayer != null && cloudLayer.Active != null ? cloudLayer.Active.altitude : 1200f;
            Vector3 ground = head.position + horizontal * distanceMetres;
            Vector3 top = ground + Vector3.up * cloudBase;
            flashDir = (top - head.position).normalized;
            // In-cloud flashes light the cloud a bit higher up.
            if (!withBolt) flashDir = (top + Vector3.up * cloudBase * 0.5f - head.position).normalized;

            pulseCount = Random.Range(2, 5);
            float t = 0f;
            for (int i = 0; i < pulseCount; i++)
            {
                pulseTimes[i] = t;
                pulseAmps[i] = i == 0 ? 1f : Random.Range(0.4f, 1f);
                t += Random.Range(0.05f, 0.14f);
            }
            strikeClock = 0f;

            if (withBolt) BuildBolt(head.position, top, ground);
            else SetLinesVisible(false);

            float delay = Mathf.Min(distanceMetres / 343f, 25f);
            float far = Mathf.Max(distance.x, distance.y);
            float volume = thunderVolume * Mathf.Lerp(1f, 0.35f, Mathf.InverseLerp(Mathf.Min(distance.x, distance.y), far, distanceMetres));
            pendingThunder.Add(((Application.isPlaying ? Time.time : Time.realtimeSinceStartup) + delay, volume));

            Struck?.Invoke(horizontal, distanceMetres, withBolt);
        }

        float FlashAt(float t)
        {
            float f = 0f;
            for (int i = 0; i < pulseCount; i++)
                if (t >= pulseTimes[i]) f = Mathf.Max(f, pulseAmps[i] * Mathf.Exp(-(t - pulseTimes[i]) / 0.06f));
            return f;
        }

        void UpdateFlash(float dt)
        {
            if (strikeClock < 0f) return;
            strikeClock += dt;
            float f = FlashAt(strikeClock);
            bool finished = strikeClock > pulseTimes[Mathf.Max(pulseCount - 1, 0)] + 0.4f;
            if (finished) { EndFlash(); return; }

            Shader.SetGlobalVector(SkyShaderIDs.Lightning, new Vector4(flashDir.x, flashDir.y, flashDir.z, f * cloudFlash));
            TimeOfDayController.LightningFlash = f * ambientFlash;
            TimeOfDayController.LightningFlashColor = flashColor;
            if (timeOfDay != null) timeOfDay.Apply();

            var c = flashColor;
            c.a = Mathf.Clamp01(f * 1.5f);
            foreach (var l in lines)
                if (l != null && l.enabled) { l.startColor = c; l.endColor = c; }
        }

        void EndFlash()
        {
            if (strikeClock < 0f && TimeOfDayController.LightningFlash == 0f) return;
            strikeClock = -1f;
            Shader.SetGlobalVector(SkyShaderIDs.Lightning, Vector4.zero);
            TimeOfDayController.LightningFlash = 0f;
            if (timeOfDay != null) timeOfDay.Apply();
            SetLinesVisible(false);
        }

        void UpdateThunder()
        {
            if (pendingThunder.Count == 0) return;
            float now = Application.isPlaying ? Time.time : Time.realtimeSinceStartup;
            for (int i = pendingThunder.Count - 1; i >= 0; i--)
            {
                if (now < pendingThunder[i].time) continue;
                if (Application.isPlaying && thunderSource != null && thunderClips != null && thunderClips.Length > 0)
                {
                    var clip = thunderClips[Random.Range(0, thunderClips.Length)];
                    if (clip != null) thunderSource.PlayOneShot(clip, pendingThunder[i].volume);
                }
                pendingThunder.RemoveAt(i);
            }
        }

        // ---------- bolt geometry ----------

        LineRenderer GetLine(int i)
        {
            while (lines.Count <= i)
            {
                var go = new GameObject("L2 Lightning Bolt " + lines.Count) { hideFlags = HideFlags.HideAndDontSave };
                go.transform.SetParent(transform, false);
                go.layer = gameObject.layer;
                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = true;
                lr.alignment = LineAlignment.View;
                lr.textureMode = LineTextureMode.Stretch;
                lr.numCapVertices = 0;
                lr.numCornerVertices = 0;
                lr.shadowCastingMode = ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.lightProbeUsage = LightProbeUsage.Off;
                lr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                lr.enabled = false;
                lines.Add(lr);
            }
            var line = lines[i];
            line.sharedMaterial = boltMaterial;
            return line;
        }

        void SetLinesVisible(bool visible)
        {
            foreach (var l in lines) if (l != null) l.enabled = visible;
        }

        void BuildBolt(Vector3 viewer, Vector3 top, Vector3 ground)
        {
            if (boltMaterial == null) { SetLinesVisible(false); return; }

            // Far strikes are drawn on a scaled-down proxy (same angular size) so they are never cut by the camera's
            // far clip plane. At kilometres away the missing parallax is invisible.
            float realDist = Vector3.Distance(viewer, Vector3.Lerp(top, ground, 0.5f));
            var cam = Camera.main;
            float maxDist = cam != null ? Mathf.Min(MaxBoltRenderDistance, cam.farClipPlane * 0.8f) : MaxBoltRenderDistance;
            float scale = realDist > maxDist ? maxDist / realDist : 1f;
            Vector3 Proxy(Vector3 p) => viewer + (p - viewer) * scale;

            float width = realDist * Mathf.Tan(boltAngularWidth * Mathf.Deg2Rad) * scale;

            var main = Jagged(top, ground, 6, 0.22f);
            var lr = GetLine(0);
            Apply(lr, main, width, Proxy, 1f);

            int branches = Random.Range(1, MaxLines);
            for (int b = 1; b < MaxLines; b++)
            {
                var line = GetLine(b);
                if (b > branches) { line.enabled = false; continue; }
                int from = Random.Range(main.Count / 8, main.Count / 2);
                Vector3 start = main[from];
                float len = (top.y - ground.y) * Random.Range(0.2f, 0.4f);
                Vector2 o = Random.insideUnitCircle.normalized;
                Vector3 end = start + new Vector3(o.x, 0f, o.y) * len * 0.7f + Vector3.down * len;
                Apply(line, Jagged(start, end, 5, 0.25f), width * 0.55f, Proxy, 0.6f);
            }
        }

        static void Apply(LineRenderer lr, List<Vector3> pts, float width, System.Func<Vector3, Vector3> proxy, float endWidth)
        {
            lr.positionCount = pts.Count;
            for (int i = 0; i < pts.Count; i++) lr.SetPosition(i, proxy(pts[i]));
            lr.widthMultiplier = width;
            lr.widthCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, endWidth * 0.5f));
            lr.enabled = true;
        }

        /// <summary>Midpoint displacement: each level splits every segment and kicks the midpoint sideways.</summary>
        static List<Vector3> Jagged(Vector3 a, Vector3 b, int levels, float roughness)
        {
            var pts = new List<Vector3> { a, b };
            for (int level = 0; level < levels; level++)
            {
                var next = new List<Vector3>(pts.Count * 2);
                for (int i = 0; i < pts.Count - 1; i++)
                {
                    Vector3 p0 = pts[i], p1 = pts[i + 1];
                    float segLen = Vector3.Distance(p0, p1);
                    Vector2 kick = Random.insideUnitCircle * segLen * roughness;
                    next.Add(p0);
                    next.Add((p0 + p1) * 0.5f + new Vector3(kick.x, Random.Range(-0.1f, 0.1f) * segLen, kick.y));
                }
                next.Add(pts[pts.Count - 1]);
                pts = next;
            }
            return pts;
        }
    }
}
