using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace L2.SkyWeatherVR
{
    /// <summary>
    /// Aurora (northern lights). Curtains are raymarched into a small hemispherical map, every Nth row per frame
    /// (<see cref="updateSlices"/>), with accumulation and 3x3 smoothing so the raymarch noise does not show as dots;
    /// the sky shader adds that map behind the clouds with one texture fetch. Visible only at night (optional) and
    /// hidden by overcast weather. Set <see cref="intensity"/> from code or let a <see cref="WeatherController"/> drive it.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("L2/Sky & Weather VR/Aurora Layer")]
    public class AuroraLayer : MonoBehaviour
    {
        public enum MapResolution { Low256 = 256, Medium512 = 512, High1024 = 1024 }

        [Tooltip("0 = off (no cost), 1 = strong aurora.")]
        [Range(0f, 2f)] public float intensity = 0f;
        [Tooltip("Fade the aurora in only after sunset (uses the Time Of Day Controller).")]
        public bool onlyAtNight = true;

        [Header("Look")]
        [ColorUsage(false, true)] public Color lowerColor = new Color(0.1f, 1.0f, 0.45f);
        [ColorUsage(false, true)] public Color middleColor = new Color(0.15f, 0.75f, 0.6f);
        [ColorUsage(false, true)] public Color upperColor = new Color(0.55f, 0.15f, 0.75f);
        [Tooltip("Height of the sharp lower edge (km). Real aurora: ~100 km.")]
        [Range(60f, 200f)] public float altitudeKm = 100f;
        [Tooltip("Vertical extent of the curtains (km).")]
        [Range(30f, 400f)] public float heightKm = 180f;
        [Tooltip("Size of the ribbon pattern (km). Smaller = more, tighter ribbons.")]
        [Range(50f, 2000f)] public float bandScaleKm = 450f;
        [Tooltip("Thinner, more defined curtains.")]
        [Range(1f, 24f)] public float sharpness = 7f;
        [Tooltip("How much of the sky has active aurora.")]
        [Range(0f, 1f)] public float coverage = 0.6f;
        [Tooltip("Strength of the fine vertical rays along each curtain.")]
        [Range(0f, 1f)] public float rays = 0.6f;
        [Tooltip("How much the ribbons fold and curl.")]
        [Range(0f, 1f)] public float warp = 0.5f;

        [Header("Motion")]
        [Tooltip("Drift of the whole pattern (km per minute).")]
        [Range(0f, 300f)] public float driftKmPerMinute = 40f;
        [Range(0f, 360f)] public float driftDirection = 100f;
        [Tooltip("Seconds for the curtains to ripple through one full noise cycle. Smaller = faster, more active aurora.")]
        [Range(10f, 600f)] public float ripplePeriodSeconds = 90f;

        [Header("Scene light")]
        [Tooltip("Faint coloured ambient light the aurora casts on the scene.")]
        [Range(0f, 1f)] public float ambientGlow = 0.12f;

        [Header("Performance")]
        [Tooltip("Aurora is soft; 512 is plenty for Quest.")]
        public MapResolution resolution = MapResolution.Medium512;
        [Range(6, 32)] public int steps = 14;
        [Tooltip("Blends each frame with the previous ones to hide raymarch noise. Higher = smoother, slightly more trailing.")]
        [Range(0f, 0.97f)] public float temporalSmoothing = 0.92f;
        [Tooltip("The map is refreshed over this many frames (every Nth row per frame). The aurora moves slowly, so 4 is invisible and costs a quarter.")]
        [Range(1, 8)] public int updateSlices = 4;

        [Header("References (found automatically)")]
        public Texture3D noise;
        public TimeOfDayController timeOfDay;
        [SerializeField, Tooltip("Hidden/L2/Sky & Weather VR/Aurora Map")]
        Shader mapShader;

        RenderTexture map, scratch;
        int sliceIndex;
        MaterialPropertyBlock marchBlock, resolveBlock;
        Material material;
        CommandBuffer cmd;
        int lastFrame = -1;
        Vector2 drift;
        float ripple, coverPhase;
        double lastClock = -1;
        float lastAmbient = -1f;
        bool mapFresh = true;
        int seed;

        static readonly int AuroraMapID = Shader.PropertyToID("_L2Sky_AuroraMap");
        static readonly int AuroraParamsID = Shader.PropertyToID("_L2Sky_AuroraParams");
        static readonly int NoiseID = Shader.PropertyToID("_L2Aurora_Noise");
        static readonly int LayerID = Shader.PropertyToID("_L2Aurora_Layer");
        static readonly int ShapeID = Shader.PropertyToID("_L2Aurora_Shape");
        static readonly int MotionID = Shader.PropertyToID("_L2Aurora_Motion");
        static readonly int LowID = Shader.PropertyToID("_L2Aurora_ColorLow");
        static readonly int MidID = Shader.PropertyToID("_L2Aurora_ColorMid");
        static readonly int HighID = Shader.PropertyToID("_L2Aurora_ColorHigh");
        static readonly int FrameID = Shader.PropertyToID("_L2Aurora_Frame");
        static readonly int StripID = Shader.PropertyToID("_L2Aurora_Strip");
        static readonly int ScratchID = Shader.PropertyToID("_L2Aurora_Scratch");

        /// <summary>Intensity after the night fade (what is actually shown).</summary>
        public float EffectiveIntensity
        {
            get
            {
                if (!onlyAtNight || timeOfDay == null) return intensity;
                // 0 above -4° sun elevation, 1 below -14° (after nautical dusk).
                float n = Mathf.InverseLerp(-4f, -14f, timeOfDay.SunElevation);
                return intensity * n * n * (3f - 2f * n);
            }
        }

        void OnEnable()
        {
            if (timeOfDay == null) timeOfDay = GetComponent<TimeOfDayController>();
            if (timeOfDay == null) timeOfDay = FindFirstObjectByType<TimeOfDayController>();
            if (noise == null)
            {
                var clouds = GetComponent<CloudLayer>();
                if (clouds == null) clouds = FindFirstObjectByType<CloudLayer>();
                if (clouds != null) noise = clouds.noise;
            }
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
        }

        void OnDisable()
        {
            RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
            Shader.SetGlobalVector(AuroraParamsID, Vector4.zero);
            SetAmbient(0f);
            if (map != null) { map.Release(); DestroyImmediate(map); map = null; }
            if (scratch != null) { scratch.Release(); DestroyImmediate(scratch); scratch = null; }
            if (material != null) { DestroyImmediate(material); material = null; }
            cmd?.Release();
            cmd = null;
        }

        void Update()
        {
            double now = Application.isPlaying ? Time.timeAsDouble : Time.realtimeSinceStartupAsDouble;
            float dt = lastClock < 0 ? 0f : Mathf.Clamp((float)(now - lastClock), 0f, 0.25f);
            lastClock = now;

            float rad = driftDirection * Mathf.Deg2Rad;
            float tileM = bandScaleKm * 1000f;
            drift += new Vector2(Mathf.Sin(rad), Mathf.Cos(rad)) * (driftKmPerMinute * 1000f / 60f * dt / tileM);
            drift = new Vector2(Mathf.Repeat(drift.x, 1f), Mathf.Repeat(drift.y, 1f));
            ripple = Mathf.Repeat(ripple + dt / ripplePeriodSeconds, 1f);
            coverPhase = Mathf.Repeat(coverPhase + dt / (ripplePeriodSeconds * 6f), 1f);

            SetAmbient(EffectiveIntensity * ambientGlow);
#if UNITY_EDITOR
            if (!Application.isPlaying && EffectiveIntensity > 0.001f)
            {
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
                UnityEditor.SceneView.RepaintAll();
            }
#endif
        }

        void SetAmbient(float amount)
        {
            if (Mathf.Abs(amount - lastAmbient) < 0.002f) return;
            lastAmbient = amount;
            TimeOfDayController.AuroraAmbient = Color.Lerp(lowerColor, middleColor, 0.3f) * amount;
            if (timeOfDay != null && timeOfDay.isActiveAndEnabled) timeOfDay.Apply();
        }

        bool EnsureResources()
        {
            if (noise == null) return false;
            if (mapShader == null) mapShader = Shader.Find("Hidden/L2/Sky & Weather VR/Aurora Map");
            if (mapShader == null) return false;
            if (material == null || material.shader != mapShader)
            {
                if (material != null) DestroyImmediate(material);
                material = new Material(mapShader) { hideFlags = HideFlags.HideAndDontSave };
            }
            int size = (int)resolution;
            if (map == null || map.width != size || !map.IsCreated() || scratch == null || !scratch.IsCreated())
            {
                if (map != null) { map.Release(); DestroyImmediate(map); }
                if (scratch != null) { scratch.Release(); DestroyImmediate(scratch); }
                var format = SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Render)
                    ? GraphicsFormat.R16G16B16A16_SFloat : GraphicsFormat.R8G8B8A8_UNorm;
                RenderTexture Make(string n) => new RenderTexture(size, size, GraphicsFormat.None, GraphicsFormat.None)
                {
                    graphicsFormat = format,
                    depthStencilFormat = GraphicsFormat.None,
                    useMipMap = false,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    name = n,
                    hideFlags = HideFlags.HideAndDontSave,
                };
                map = Make("L2 Aurora Map");
                scratch = Make("L2 Aurora Scratch");
                map.Create();
                scratch.Create();
                mapFresh = true;
            }
            cmd ??= new CommandBuffer { name = "L2 Aurora Map" };
            return true;
        }

        void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            float shown = EffectiveIntensity;
            if (shown <= 0.001f || !EnsureResources())
            {
                Shader.SetGlobalVector(AuroraParamsID, Vector4.zero); // the sky skips the fetch entirely
                mapFresh = true; // start clean when it comes back
                return;
            }

            if (Time.frameCount != lastFrame || !Application.isPlaying)
            {
                lastFrame = Time.frameCount;
                material.SetTexture(NoiseID, noise);
                material.SetVector(LayerID, new Vector4(altitudeKm * 1000f, heightKm * 1000f, 1f / (bandScaleKm * 1000f), steps));
                material.SetVector(ShapeID, new Vector4(sharpness, coverage, rays, warp));
                material.SetVector(MotionID, new Vector4(drift.x, drift.y, ripple, coverPhase));
                material.SetColor(LowID, lowerColor);
                material.SetColor(MidID, middleColor);
                material.SetColor(HighID, upperColor);
                seed = (seed + 1) % 64;
                // A fresh map is built whole in one go; after that every Nth row per frame (interleaved, so no band
                // edge can show as a line on the dome while the curtains move).
                int phase = 0, stride = 2;
                int slices = Mathf.Max(1, updateSlices);
                if (!mapFresh && slices > 1)
                {
                    sliceIndex = (sliceIndex + 1) % slices;
                    phase = 2 * sliceIndex;
                    stride = 2 * slices;
                }
                var strip = new Vector4(phase, stride, 1f / map.width, 0f);
                int vertices = 6 * ((map.height - phase + stride - 1) / stride);
                var frame = new Vector4(mapFresh ? 1f : 1f - temporalSmoothing, seed, 0f, 0f);
                mapFresh = false;

                marchBlock ??= new MaterialPropertyBlock();
                resolveBlock ??= new MaterialPropertyBlock();
                marchBlock.Clear();
                marchBlock.SetVector(StripID, strip);
                marchBlock.SetVector(FrameID, frame);
                resolveBlock.Clear();
                resolveBlock.SetVector(StripID, strip);
                resolveBlock.SetVector(FrameID, frame);
                resolveBlock.SetTexture(ScratchID, scratch);

                cmd.Clear();
                cmd.SetRenderTarget(scratch);
                cmd.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, vertices, 1, marchBlock);
                cmd.SetRenderTarget(map);
                cmd.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, vertices, 1, resolveBlock);
                context.ExecuteCommandBuffer(cmd);
                context.Submit();
            }

            Shader.SetGlobalTexture(AuroraMapID, map);
            Shader.SetGlobalVector(AuroraParamsID, new Vector4(shown, 0f, 0f, 0f));
        }
    }
}
