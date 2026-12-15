using UnityEngine;
using UnityEngine.Rendering;

namespace L2.SkyWeatherVR
{
    /// <summary>
    /// Falling snow around the viewer, drawn as one mesh in one draw call (no particle system, no CPU per-flake work).
    /// Like <see cref="RainEffect"/>, the snow field is fixed in the world and only a box around <see cref="target"/>
    /// (the XR head) is drawn. Flakes fall slowly, drift with the wind and flutter from side to side.
    /// Set <see cref="intensity"/> from code, or let a <see cref="WeatherController"/> drive it.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("L2/Sky & Weather VR/Snow Effect")]
    public class SnowEffect : MonoBehaviour
    {
        [Tooltip("0 = no snow, 1 = heavy snowfall (all flakes).")]
        [Range(0f, 1f)] public float intensity = 0f;
        [Tooltip("Material using 'L2/Sky & Weather VR/Snow'.")]
        public Material material;
        [Tooltip("The snow box follows this (XR head / main camera). Empty = Camera.main.")]
        public Transform target;

        [Header("Flakes")]
        [Tooltip("Flakes at intensity 1. Quest 3: 5000-10000 (flakes are small, so they cost less than rain).")]
        [Range(500, 20000)] public int maxFlakes = 10000;
        [Tooltip("Half width of the snow box around the head (metres). Snow falls slowly, so a smaller box than rain reads as dense.")]
        [Min(2f)] public float radius = 8f;
        [Tooltip("Height of the snow box (metres).")]
        [Min(2f)] public float height = 9f;
        [Tooltip("Fall speed in m/s (real snowflakes: 0.5-1.5).")]
        [Range(0.2f, 4f)] public float fallSpeed = 1.1f;
        [Tooltip("Flake diameter in metres (real flakes: 2-15 mm; slightly larger reads better in VR).")]
        [Range(0.005f, 0.08f)] public float flakeSize = 0.03f;
        [Tooltip("How far flakes flutter from side to side (metres).")]
        [Range(0f, 1f)] public float flutter = 0.3f;

        [Header("Wind")]
        [Tooltip("Takes the wind from the cloud layer's current weather. Found automatically.")]
        public CloudLayer cloudLayer;
        [Tooltip("Fraction of the cloud-level wind felt by the snow near the ground. Light snow drifts far more than rain.")]
        [Range(0f, 1f)] public float windInfluence = 0.25f;

        [Header("Audio (optional)")]
        [Tooltip("Looping soft wind sound; its volume follows the intensity.")]
        public AudioSource snowAudio;
        [Range(0f, 1f)] public float maxVolume = 0.5f;

        Mesh mesh;
        int builtFlakes;

        static readonly int CenterID = Shader.PropertyToID("_L2Snow_Center");
        static readonly int BoxID = Shader.PropertyToID("_L2Snow_Box");
        static readonly int WindID = Shader.PropertyToID("_L2Snow_Wind");

        void OnEnable()
        {
            if (cloudLayer == null) cloudLayer = GetComponent<CloudLayer>();
            if (cloudLayer == null) cloudLayer = FindFirstObjectByType<CloudLayer>();
        }

        void OnDisable()
        {
            if (mesh != null) DestroyImmediate(mesh);
            mesh = null;
            if (snowAudio != null && snowAudio.isPlaying) snowAudio.Stop();
        }

        Transform ResolveTarget()
        {
            if (target != null) return target;
            if (Camera.main != null) return Camera.main.transform;
#if UNITY_EDITOR
            var sv = UnityEditor.SceneView.lastActiveSceneView;
            if (!Application.isPlaying && sv != null && sv.camera != null) return sv.camera.transform;
#endif
            return null;
        }

        void Update()
        {
            UpdateAudio();
            if (intensity <= 0.001f || material == null) return;
            var head = ResolveTarget();
            if (head == null) return;
            if (mesh == null || builtFlakes != maxFlakes) BuildMesh();

            Vector3 centre = head.position + Vector3.up * (height * 0.2f);
            Shader.SetGlobalVector(CenterID, new Vector4(centre.x, centre.y, centre.z, intensity));
            Shader.SetGlobalVector(BoxID, new Vector4(radius, height, fallSpeed, flakeSize));

            Vector2 wind = Vector2.zero;
            var weather = cloudLayer != null ? cloudLayer.Active : null;
            if (weather != null)
            {
                float rad = weather.windDirection * Mathf.Deg2Rad;
                wind = new Vector2(Mathf.Sin(rad), Mathf.Cos(rad)) * (weather.windSpeed * windInfluence);
            }
            Shader.SetGlobalVector(WindID, new Vector4(wind.x, 0f, wind.y, flutter));

            var rp = new RenderParams(material)
            {
                worldBounds = new Bounds(centre, new Vector3(radius * 2f + 2f, height + 2f, radius * 2f + 2f)),
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false,
                layer = gameObject.layer,
            };
            Graphics.RenderMesh(rp, mesh, 0, Matrix4x4.identity);
        }

        void UpdateAudio()
        {
            if (snowAudio == null) return;
            float volume = intensity * maxVolume;
            snowAudio.volume = volume;
            if (!Application.isPlaying) return;
            if (volume > 0.001f && !snowAudio.isPlaying) { snowAudio.loop = true; snowAudio.Play(); }
            else if (volume <= 0.001f && snowAudio.isPlaying) snowAudio.Stop();
        }

        void BuildMesh()
        {
            if (mesh != null) DestroyImmediate(mesh);
            int n = maxFlakes;
            var verts = new Vector3[n * 4];
            var corners = new Vector2[n * 4];
            var seeds = new Vector4[n * 4];
            var tris = new int[n * 6];
            var rng = new System.Random(48271);
            for (int i = 0; i < n; i++)
            {
                var seed = new Vector4((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble(), (i + 0.5f) / n);
                for (int c = 0; c < 4; c++)
                {
                    int v = i * 4 + c;
                    corners[v] = new Vector2(c & 1, c >> 1);
                    seeds[v] = seed;
                }
                int t = i * 6, b = i * 4;
                tris[t] = b; tris[t + 1] = b + 2; tris[t + 2] = b + 1;
                tris[t + 3] = b + 1; tris[t + 4] = b + 2; tris[t + 5] = b + 3;
            }
            mesh = new Mesh
            {
                name = "L2 Snow Flakes",
                hideFlags = HideFlags.HideAndDontSave,
                indexFormat = n * 4 > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            mesh.vertices = verts;
            mesh.uv = corners;
            mesh.SetUVs(1, seeds);
            mesh.triangles = tris;
            // Positions come from the shader; never let the mesh be culled.
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
            builtFlakes = n;
        }
    }
}
