using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace L2.SkyWeatherVR
{
    /// <summary>
    /// Volumetric cloud layer for a viewer standing on the ground.
    ///
    /// Clouds are raymarched into a small hemispherical "cloud map" (one texel per sky direction) and the sky shader
    /// samples it. Each new map is built in a back buffer, one horizontal band per frame over
    /// <see cref="updateSlices"/> frames, with the weather, light and wind frozen for the whole build. The sky crossfades
    /// the two newest finished maps, so it never shows a map that mixes rows from different moments: no band edges,
    /// however fast the weather or the time of day changes. The cost depends on <see cref="resolution"/>,
    /// <see cref="updateSlices"/> and the step counts - not on the headset resolution (Quest 3 renders ~2 x 4.5 M pixels
    /// per frame; a 1024² map built over 8 frames raymarches ~130 k texels per frame). The shown clouds trail the
    /// simulation by about 1-2 builds (8-16 frames at the default), which is not visible.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("L2/Sky & Weather VR/Cloud Layer")]
    public class CloudLayer : MonoBehaviour
    {
        /// <summary>
        /// Cloud map size. Memory (four RGBA16F maps: two shown, one being built, one scratch):
        /// 512 = 8 MB, 1024 = 32 MB, 2048 = 128 MB, 4096 = 512 MB.
        /// Ultra4096 is meant for PC / capture; it is far too heavy for Quest.
        /// </summary>
        public enum MapResolution { Low512 = 512, Medium1024 = 1024, High2048 = 2048, Ultra4096 = 4096 }

        [Tooltip("Look and motion of the clouds.")]
        public CloudProfile profile;
        [Tooltip("Tileable 3D noise (RGBA): R shape, G/B detail, A weather. Generate via Tools > L2 > Sky & Weather VR.")]
        public Texture3D noise;
        [SerializeField, Tooltip("Hidden/L2/Sky & Weather VR/Cloud Map")]
        Shader mapShader;

        [Header("Performance (Quest)")]
        [Tooltip("Resolution of the hemispherical cloud map. 1024 is a good default for Quest 3/3S. " +
                 "Ultra 4096 uses 512 MB of GPU memory and 16x the raymarch work of 1024: PC / screenshots only, not Quest.")]
        public MapResolution resolution = MapResolution.Medium1024;
        [Tooltip("Each new map is built over this many frames (one band per frame) and then crossfaded in. " +
                 "More = cheaper per frame but the clouds trail a little more (8 frames = 0.11 s at 72 Hz).")]
        [Range(1, 16)] public int updateSlices = 8;
        [Tooltip("On the device (not in the Editor): when frames take longer than the display refresh allows, build each map " +
                 "over more frames (up to Max Slices), so the raymarch costs less per frame; return to Update Slices once there " +
                 "is headroom again. Heavy weather then trails a little more (16 frames = 0.22 s at 72 Hz) instead of the " +
                 "whole app dropping frames.")]
        public bool adaptiveSlices = true;
        [Tooltip("Upper limit for Adaptive Slices.")]
        [Range(1, 16)] public int maxSlices = 16;
        [Tooltip("Raymarch steps through the cloud layer. More = smoother, crisper detail.")]
        [Range(8, 64)] public int raySteps = 28;
        [Tooltip("Self-shadowing steps towards the sun. More = deeper, more 3D shading.")]
        [Range(1, 6)] public int lightSteps = 4;
        [Tooltip("Blends each refresh with the previous map to average out raymarch noise. Higher = smoother but slower to react.")]
        [Range(0f, 0.9f)] public float temporalSmoothing = 0.7f;
        [Tooltip("Ray steps used at the max distance, relative to Ray Steps. Far clouds are hazy and small, so fewer steps are enough.")]
        [Range(0.25f, 1f)] public float farStepScale = 0.75f;

        [Header("Simulation")]
        [Tooltip("Multiplies wind and morphing speed (1 = real time). Raise it when the day cycle is accelerated.")]
        [Range(0f, 200f)] public float simulationSpeed = 1f;
        [Tooltip("Animate the clouds in the Scene view while not playing.")]
        public bool animateInEditMode = false;

        // Simulation state, in tile units (wrapped to [0,1) to keep precision forever).
        Vector2 shapeOffset, detailOffset, weatherOffset;
        float shapeBoil, detailBoil, weatherEvolution;
        double lastSimTime = -1;

        // Four maps: 'older' and 'newer' are finished and crossfaded by the sky, 'building' is the back buffer being
        // built band by band, Scratch holds the marched (not yet denoised) bands.
        const int MapCount = 4, Scratch = 3;
        readonly RenderTexture[] maps = new RenderTexture[MapCount];
        int older = 0, newer = 1, building = 2;
        int cycleFrame, cycleSlices, cycleBandRows;
        bool cycleStarted;
        float crossfade = 1f;
        Material material;
        CommandBuffer cmd;
        MaterialPropertyBlock block, denoiseBlock;
        int jitterSeed;
        int lastRenderedFrame = -1;
        bool forceRender = true;
        CloudProfile subscribedProfile;

        // Weather transition: 'profile' already holds the target; rendering uses 'blended' until the blend ends.
        CloudProfile blendFrom, blended;
        float blendTime, blendDuration;
        double lastBlendClock = -1;

        static readonly int ShapeID = Shader.PropertyToID("_L2Cloud_Shape");
        static readonly int ScaleID = Shader.PropertyToID("_L2Cloud_Scale");
        static readonly int Offset0ID = Shader.PropertyToID("_L2Cloud_Offset0");
        static readonly int Offset1ID = Shader.PropertyToID("_L2Cloud_Offset1");
        static readonly int LayerID = Shader.PropertyToID("_L2Cloud_Layer");
        static readonly int LightID = Shader.PropertyToID("_L2Cloud_Light");
        static readonly int Light2ID = Shader.PropertyToID("_L2Cloud_Light2");
        static readonly int MarchID = Shader.PropertyToID("_L2Cloud_March");
        static readonly int StripID = Shader.PropertyToID("_L2Cloud_Strip");
        static readonly int NoiseID = Shader.PropertyToID("_L2Cloud_Noise");
        static readonly int HistoryID = Shader.PropertyToID("_L2Cloud_History");
        static readonly int ScratchID = Shader.PropertyToID("_L2Cloud_Scratch");
        static readonly int RangeID = Shader.PropertyToID("_L2Cloud_Range");
        static readonly int Shape2ID = Shader.PropertyToID("_L2Cloud_Shape2");
        static readonly int CloudMapPrevID = Shader.PropertyToID("_L2Sky_CloudMapPrev");

        // Sky globals read by the cloud-map shader (light, sky colours, overcast). Snapshot at the start of each build
        // and set around every march of that build, so all bands of one map see the same moment.
        static readonly int[] FrozenGlobals =
        {
            SkyShaderIDs.LightDir, SkyShaderIDs.LightColor, SkyShaderIDs.ZenithColor, SkyShaderIDs.HorizonColor,
            SkyShaderIDs.GroundColor, SkyShaderIDs.SunGlowColor, SkyShaderIDs.SunDir, SkyShaderIDs.Glow, SkyShaderIDs.Shape,
            SkyShaderIDs.CloudParams,
        };
        readonly Vector4[] frozen = new Vector4[FrozenGlobals.Length];

        /// <summary>Full-map passes averaged when the whole map must be rebuilt (start, profile edit, time skip).</summary>
        const int ConvergePasses = 8;

        /// <summary>Slices actually used for the next map build (Update Slices, raised by Adaptive Slices when frames are slow).</summary>
        public int CurrentSlices => Mathf.Clamp(updateSlices + adaptiveExtra, 1, 16);
        int adaptiveExtra;
        float smoothedFrame = -1f, slowTime, fastTime, holdUntil, lastLower = -100f;
        static readonly List<UnityEngine.XR.XRDisplaySubsystem> displays = new List<UnityEngine.XR.XRDisplaySubsystem>();

        /// <summary>The current cloud map (premultiplied RGB + alpha). Null until first render.</summary>
        public RenderTexture CloudMap => maps[newer];

        void OnEnable()
        {
            Subscribe();
            forceRender = true;
            lastSimTime = -1;
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
        }

        void OnDisable()
        {
            RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
            Unsubscribe();
            EndBlend(false);
            Shader.SetGlobalVector(SkyShaderIDs.CloudParams, Vector4.zero);
            ReleaseMaps();
            if (material != null) { DestroyImmediate(material); material = null; }
            cmd?.Release();
            cmd = null;
        }

        void OnValidate()
        {
            forceRender = true;
            if (isActiveAndEnabled) Subscribe();
        }

        void Subscribe()
        {
            if (subscribedProfile == profile) return;
            Unsubscribe();
            subscribedProfile = profile;
            if (subscribedProfile != null) subscribedProfile.Changed += MarkDirty;
        }

        void Unsubscribe()
        {
            if (subscribedProfile != null) subscribedProfile.Changed -= MarkDirty;
            subscribedProfile = null;
        }

        void MarkDirty()
        {
            forceRender = true;
            WeatherChanged?.Invoke();
        }

        /// <summary>Raised when the cloud profile is swapped or edited (TimeOfDayController re-applies light dimming).</summary>
        public static event System.Action WeatherChanged;

        /// <summary>How much the current weather dims the scene light (0-1).</summary>
        public float LightDimming => isActiveAndEnabled && Active != null ? Active.lightDimming : 0f;

        /// <summary>How overcast the current weather is (0 = clear, 1 = fully overcast); greys the scene light.</summary>
        public float Overcast => isActiveAndEnabled && Active != null ? Active.overcastSky : 0f;

        /// <summary>The values actually rendered: the blend while a transition runs, otherwise <see cref="profile"/>.</summary>
        public CloudProfile Active => blended != null ? blended : profile;

        public bool IsTransitioning => blended != null;
        /// <summary>0-1 progress of the running transition (1 when none is running).</summary>
        public float TransitionProgress => blended != null ? Mathf.Clamp01(blendTime / blendDuration) : 1f;
        /// <summary>Raised when a transition has fully reached its target profile.</summary>
        public event System.Action<CloudProfile> TransitionCompleted;

        /// <summary>
        /// Smoothly changes the weather to <paramref name="target"/> over <paramref name="seconds"/> (game time; real time
        /// in Edit mode). Every cloud, sky and light value is blended; clouds grow, thicken and darken in place. Calling it
        /// again mid-transition starts the new blend from whatever is on screen now. seconds &lt;= 0 switches instantly.
        /// </summary>
        public void TransitionTo(CloudProfile target, float seconds)
        {
            if (target == null) return;
            if (seconds <= 0f || !isActiveAndEnabled)
            {
                EndBlend(false);
                profile = target;
                Subscribe();
                MarkDirty();
                return;
            }

            var start = Instantiate(Active != null ? Active : target);
            start.hideFlags = HideFlags.HideAndDontSave;
            EndBlend(false);
            blendFrom = start;
            blended = Instantiate(start);
            blended.hideFlags = HideFlags.HideAndDontSave;
            blended.name = "L2 Cloud Blend";
            blendTime = 0f;
            blendDuration = seconds;
            lastBlendClock = -1;

            profile = target;
            Subscribe(); // so the swap is not treated as an instant change (no full-map rebuild)
            WeatherChanged?.Invoke();
        }

        void EndBlend(bool completed)
        {
            if (blendFrom != null) DestroyImmediate(blendFrom);
            if (blended != null) DestroyImmediate(blended);
            blendFrom = null;
            blended = null;
            if (completed)
            {
                WeatherChanged?.Invoke();
                TransitionCompleted?.Invoke(profile);
            }
        }

        void UpdateBlend()
        {
            if (blended == null) return;
            if (profile == null) { EndBlend(false); return; }

            float dt;
            if (Application.isPlaying) dt = Time.deltaTime;
            else
            {
                double now = Time.realtimeSinceStartupAsDouble;
                dt = lastBlendClock < 0 ? 0f : Mathf.Min((float)(now - lastBlendClock), 0.1f);
                lastBlendClock = now;
            }

            blendTime += dt;
            float t = Mathf.Clamp01(blendTime / blendDuration);
            blended.SetLerp(blendFrom, profile, t * t * (3f - 2f * t));
            WeatherChanged?.Invoke(); // light dimming follows the blend
            if (t >= 1f) EndBlend(true);
        }

        void Update()
        {
            UpdateBlend();
            UpdateAdaptiveSlices();
#if UNITY_EDITOR
            if (!Application.isPlaying && (animateInEditMode || IsTransitioning))
            {
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
                UnityEditor.SceneView.RepaintAll();
            }
#endif
        }

        // Frame-rate guard for the headset. Raises the slice count quickly when frames run late, lowers it slowly when there
        // is headroom, and stops lowering for a minute if lowering it made frames late again (no see-sawing).
        void UpdateAdaptiveSlices()
        {
            bool active = adaptiveSlices && Application.isPlaying && !Application.isEditor && !IsClearSky;
            if (!active) { adaptiveExtra = 0; smoothedFrame = -1f; return; }

            float refresh = 0f;
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays) if (d.running && d.TryGetDisplayRefreshRate(out float r)) refresh = r;
            if (refresh < 30f) refresh = (float)Screen.currentResolution.refreshRateRatio.value;
            if (refresh < 30f) refresh = 72f;
            float budget = 1f / refresh;
            float dt = Time.unscaledDeltaTime;
            smoothedFrame = smoothedFrame < 0f ? dt : Mathf.Lerp(smoothedFrame, dt, 0.1f);
            float now = Time.unscaledTime;
            int limit = Mathf.Max(maxSlices, updateSlices) - updateSlices;

            if (smoothedFrame > budget * 1.1f) { slowTime += dt; fastTime = 0f; }
            else if (smoothedFrame < budget * 1.03f) { fastTime += dt; slowTime = 0f; }
            else { slowTime = 0f; fastTime = 0f; }

            if (slowTime > 0.3f && adaptiveExtra < limit)
            {
                if (now - lastLower < 3f) holdUntil = now + 60f; // lowering caused this: stay here for a while
                adaptiveExtra = Mathf.Min(adaptiveExtra + 2, limit);
                slowTime = 0f;
            }
            else if (fastTime > 5f && adaptiveExtra > 0 && now > holdUntil)
            {
                adaptiveExtra--;
                lastLower = now;
                fastTime = 0f;
            }
        }

        /// <summary>Jump the simulation forward (e.g. after skipping time in game). Re-renders the whole map.</summary>
        public void Advance(float seconds)
        {
            Simulate(seconds);
            forceRender = true;
        }

        void Simulate(float seconds)
        {
            var p = Active;
            if (p == null || seconds <= 0f) return;
            float rad = p.windDirection * Mathf.Deg2Rad;
            Vector2 wind = new Vector2(Mathf.Sin(rad), Mathf.Cos(rad)) * (p.windSpeed * seconds);

            shapeOffset = Wrap(shapeOffset + wind / p.shapeScale);
            detailOffset = Wrap(detailOffset + wind / p.detailScale);
            weatherOffset = Wrap(weatherOffset + wind * p.weatherDrift / p.weatherScale);
            // Noise scrolls upwards through the clouds: they boil and reshape like rising convection.
            shapeBoil = Mathf.Repeat(shapeBoil + seconds / (p.morphPeriodMinutes * 60f), 1f);
            detailBoil = Mathf.Repeat(detailBoil + seconds * 3f / (p.morphPeriodMinutes * 60f), 1f);
            weatherEvolution = Mathf.Repeat(weatherEvolution + seconds / (p.morphPeriodMinutes * 180f), 1f);
        }

        static Vector2 Wrap(Vector2 v) => new Vector2(Mathf.Repeat(v.x, 1f), Mathf.Repeat(v.y, 1f));

        void StepSimulation()
        {
            double now;
            if (Application.isPlaying) now = Time.timeAsDouble;
            else if (animateInEditMode) now = Time.realtimeSinceStartupAsDouble;
            else { lastSimTime = -1; return; }

            if (lastSimTime >= 0)
            {
                float dt = Mathf.Clamp((float)(now - lastSimTime), 0f, 0.5f);
                if (dt > 0f) Simulate(dt * simulationSpeed);
            }
            lastSimTime = now;
        }

        bool EnsureResources()
        {
            if (profile == null || noise == null) return false;
            if (mapShader == null) mapShader = Shader.Find("Hidden/L2/Sky & Weather VR/Cloud Map");
            if (mapShader == null) return false;

            if (material == null || material.shader != mapShader)
            {
                if (material != null) DestroyImmediate(material);
                material = new Material(mapShader) { hideFlags = HideFlags.HideAndDontSave };
            }

            int size = (int)resolution;
            bool ok = true;
            for (int i = 0; i < MapCount; i++) ok &= maps[i] != null && maps[i].width == size && maps[i].IsCreated();
            if (!ok)
            {
                ReleaseMaps();
                if (size >= 4096 && Application.platform == RuntimePlatform.Android)
                    Debug.LogWarning("[L2 Sky] Cloud map 4096 on a mobile/Quest device: ~512 MB GPU memory and very high cost. Use 1024.", this);
                var format =SystemInfo.IsFormatSupported(GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormatUsage.Render)
                    ? GraphicsFormat.R16G16B16A16_SFloat
                    : GraphicsFormat.R8G8B8A8_UNorm;
                for (int i = 0; i < MapCount; i++)
                {
                    maps[i] = new RenderTexture(size, size, GraphicsFormat.None, GraphicsFormat.None)
                    {
                        graphicsFormat = format,
                        depthStencilFormat = GraphicsFormat.None,
                        useMipMap = false,
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear,
                        name = "L2 Cloud Map " + i,
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                    maps[i].Create();
                }
                older = 0; newer = 1; building = 2;
                forceRender = true;
            }

            cmd ??= new CommandBuffer { name = "L2 Cloud Map" };
            block ??= new MaterialPropertyBlock();
            return true;
        }

        void ReleaseMaps()
        {
            for (int i = 0; i < MapCount; i++)
            {
                if (maps[i] == null) continue;
                maps[i].Release();
                DestroyImmediate(maps[i]);
                maps[i] = null;
            }
        }

        /// <summary>Raymarch rows [row0, row0 + rows) into the scratch map, blended with the newest finished map.</summary>
        void QueueMarch(int row0, int rows, float blend, bool useFrozen)
        {
            var size = maps[Scratch].height;
            if (rows <= 0) return;
            if (useFrozen)
                for (int i = 0; i < FrozenGlobals.Length; i++) cmd.SetGlobalVector(FrozenGlobals[i], frozen[i]);
            block.Clear();
            block.SetTexture(HistoryID, maps[newer]);
            block.SetVector(StripID, new Vector4(row0, rows, blend, 1f / size));
            block.SetVector(MarchID, new Vector4(raySteps, lightSteps, Mathf.PI / size, jitterSeed));
            cmd.SetRenderTarget(maps[Scratch]);
            cmd.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 6, 1, block);
            if (useFrozen) // back to this frame's values for everything else that renders
                for (int i = 0; i < FrozenGlobals.Length; i++) cmd.SetGlobalVector(FrozenGlobals[i], Shader.GetGlobalVector(FrozenGlobals[i]));
        }

        /// <summary>Denoise rows [row0, row0 + rows) of the scratch map into <paramref name="target"/>.</summary>
        void QueueDenoise(int row0, int rows, int target)
        {
            if (rows <= 0) return;
            denoiseBlock ??= new MaterialPropertyBlock();
            denoiseBlock.Clear();
            denoiseBlock.SetTexture(ScratchID, maps[Scratch]);
            denoiseBlock.SetVector(StripID, new Vector4(row0, rows, 1f, 1f / maps[Scratch].height));
            cmd.SetRenderTarget(maps[target]);
            cmd.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, 6, 1, denoiseBlock);
        }

        int BandRow(int band) => band * cycleBandRows;
        int BandRows(int band) => Mathf.Min(cycleBandRows, maps[Scratch].height - band * cycleBandRows);

        /// <summary>Freeze everything one map build uses: material values (weather, wind), sky globals and jitter.</summary>
        void StartCycle()
        {
            UpdateMaterial();
            for (int i = 0; i < FrozenGlobals.Length; i++) frozen[i] = Shader.GetGlobalVector(FrozenGlobals[i]);
            jitterSeed = (jitterSeed + 1) % 64; // one jitter pattern per map: bands must not differ in their noise
            cycleSlices = CurrentSlices;
            int h = maps[Scratch].height;
            cycleBandRows = (((h + cycleSlices - 1) / cycleSlices) + 1) & ~1; // even, so 2x2 pixel blocks stay full
            cycleFrame = 0;
            cycleStarted = true;
        }

        /// <summary>
        /// One frame of the build. Frame k marches band k, then denoises band k-1 (its neighbours k-2 and k are both
        /// marched by then). When all bands are marched, the next frame denoises the last band, swaps the finished back
        /// buffer in as the newest map and starts the next build.
        /// </summary>
        void QueueBuildStep()
        {
            float blend = 1f - temporalSmoothing;
            if (!cycleStarted)
            {
                StartCycle();
            }
            else if (cycleFrame >= cycleSlices)
            {
                QueueDenoise(BandRow(cycleSlices - 1), BandRows(cycleSlices - 1), building);
                (older, newer, building) = (newer, building, older);
                StartCycle();
            }
            else
            {
                QueueMarch(BandRow(cycleFrame), BandRows(cycleFrame), blend, true);
                QueueDenoise(BandRow(cycleFrame - 1), BandRows(cycleFrame - 1), building);
                cycleFrame++;
                crossfade = (float)cycleFrame / cycleSlices;
                return;
            }
            QueueMarch(BandRow(0), BandRows(0), blend, true);
            cycleFrame = 1;
            crossfade = 1f / cycleSlices;
        }

        /// <summary>True when the profile cannot produce any cloud (highest local coverage = coverage + 0.7 * variation).</summary>
        public bool IsClearSky => Active != null && (Active.coverage + 0.7f * Active.coverageVariation <= 0.001f || Active.density <= 0.001f);

        void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (!EnsureResources())
            {
                Shader.SetGlobalVector(SkyShaderIDs.CloudParams, Vector4.zero);
                return;
            }

            // Profile swapped from code (clouds.profile = rainProfile): rebuild and tell the light.
            if (profile != subscribedProfile)
            {
                Subscribe();
                MarkDirty();
            }

            // Clear sky: no cloud can exist anywhere, so skip the raymarch and the sky's map fetch entirely.
            if (IsClearSky)
            {
                Shader.SetGlobalVector(SkyShaderIDs.CloudParams, Vector4.zero);
                forceRender = true; // rebuild the full map as soon as clouds return
                return;
            }

            // Several cameras/views may render per frame; refresh the map once per frame.
            if (!forceRender && Time.frameCount == lastRenderedFrame)
            {
                Publish();
                return;
            }
            lastRenderedFrame = Time.frameCount;
            StepSimulation();

            // The map pass reads the overcast amount too, so publish this frame's weather before drawing it.
            Shader.SetGlobalVector(SkyShaderIDs.CloudParams, new Vector4(1f, Active.overcastSky, crossfade, 0f));
            cmd.Clear();
            if (forceRender)
            {
                // Rebuild the whole map now and converge it (running average of several jittered passes), show it
                // alone (both shown maps identical), and start building the next one from the following frame.
                UpdateMaterial();
                int h = maps[Scratch].height;
                for (int i = 0; i < ConvergePasses; i++)
                {
                    jitterSeed = (jitterSeed + 1) % 64;
                    QueueMarch(0, h, 1f / (i + 1), false);
                    QueueDenoise(0, h, newer);
                }
                cmd.CopyTexture(maps[newer], maps[older]);
                cycleStarted = false;
                crossfade = 1f;
                forceRender = false;
            }
            else
            {
                QueueBuildStep();
            }
            context.ExecuteCommandBuffer(cmd);
            context.Submit();
            Publish();
        }

        void Publish()
        {
            Shader.SetGlobalTexture(SkyShaderIDs.CloudMap, maps[newer]);
            Shader.SetGlobalTexture(CloudMapPrevID, maps[older]);
            // z = crossfade weight of the newer map: the sky blends older -> newer while the next one is being built.
            Shader.SetGlobalVector(SkyShaderIDs.CloudParams, new Vector4(1f, Active.overcastSky, crossfade, 0f));
        }

        void UpdateMaterial()
        {
            var p = Active;
            material.SetTexture(NoiseID, noise);
            material.SetVector(ShapeID, new Vector4(p.coverage, p.coverageVariation, p.density, p.erosion));
            material.SetVector(ScaleID, new Vector4(1f / p.shapeScale, 1f / p.detailScale, 1f / p.weatherScale, noise.width));
            material.SetVector(Offset0ID, new Vector4(shapeOffset.x, shapeOffset.y, detailOffset.x, detailOffset.y));
            material.SetVector(Offset1ID, new Vector4(weatherOffset.x, weatherOffset.y, shapeBoil, detailBoil));
            material.SetVector(LayerID, new Vector4(p.altitude, p.thickness, p.hazeDistance, p.maxDistance));
            float maxDistance = Mathf.Max(p.maxDistance, p.fadeStartDistance + 100f);
            material.SetVector(RangeID, new Vector4(p.fadeStartDistance, maxDistance, p.farCoverage, farStepScale));
            material.SetVector(Shape2ID, new Vector4(p.baseSoftness, 0f, 0f, 0f));
            material.SetVector(LightID, new Vector4(p.opacity, p.forwardScattering, p.silverLining, p.multiScattering));
            material.SetVector(Light2ID, new Vector4(p.powder, p.ambient, p.brightness, weatherEvolution));
        }

#if UNITY_EDITOR
        // Shows the visible cloud range at cloud-base height: yellow = fade start, red = max distance.
        void OnDrawGizmosSelected()
        {
            var profile = Active;
            if (profile == null) return;
            Vector3 centre = transform.position + Vector3.up * profile.altitude;
            UnityEditor.Handles.color = new Color(1f, 0.85f, 0.2f, 0.9f);
            UnityEditor.Handles.DrawWireDisc(centre, Vector3.up, profile.fadeStartDistance);
            UnityEditor.Handles.Label(centre + Vector3.forward * profile.fadeStartDistance, $"Cloud fade start {profile.fadeStartDistance / 1000f:0.#} km");
            UnityEditor.Handles.color = new Color(1f, 0.3f, 0.2f, 0.9f);
            UnityEditor.Handles.DrawWireDisc(centre, Vector3.up, profile.maxDistance);
            UnityEditor.Handles.Label(centre + Vector3.forward * profile.maxDistance, $"Cloud max distance {profile.maxDistance / 1000f:0.#} km");
        }
#endif
    }
}
