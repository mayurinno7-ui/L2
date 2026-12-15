using UnityEngine;
using UnityEngine.Rendering;

namespace L2.SkyWeatherVR
{
    /// <summary>
    /// Rain streaks around the viewer, drawn as one mesh in one draw call (no particle system, no CPU per-drop work).
    /// The rain field is fixed in the world; only a box around <see cref="target"/> (the XR head) is drawn.
    /// Set <see cref="intensity"/> from code, or let a <see cref="WeatherController"/> drive it.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("L2/Sky & Weather VR/Rain Effect")]
    public class RainEffect : MonoBehaviour
    {
        [Tooltip("0 = no rain, 1 = heaviest rain (all drops).")]
        [Range(0f, 1f)] public float intensity = 0f;
        [Tooltip("Material using 'L2/Sky & Weather VR/Rain'.")]
        public Material material;
        [Tooltip("The rain box follows this (XR head / main camera). Empty = Camera.main.")]
        public Transform target;

        [Header("Drops")]
        [Tooltip("Drops at intensity 1. Quest 3: 4000-8000.")]
        [Range(500, 20000)] public int maxDrops = 6000;
        [Tooltip("Half width of the rain box around the head (metres).")]
        [Min(2f)] public float radius = 12f;
        [Tooltip("Height of the rain box (metres).")]
        [Min(2f)] public float height = 14f;
        [Range(2f, 20f)] public float fallSpeed = 9f;
        [Range(0.05f, 2f)] public float dropLength = 0.55f;
        [Range(0.002f, 0.05f)] public float dropWidth = 0.01f;

        [Header("Wind")]
        [Tooltip("Takes the wind from the cloud layer's current weather. Found automatically.")]
        public CloudLayer cloudLayer;
        [Tooltip("Fraction of the cloud-level wind felt by the rain near the ground (slants the streaks).")]
        [Range(0f, 1f)] public float windInfluence = 0.3f;

        [Header("Audio (optional)")]
        [Tooltip("Looping rain sound; its volume follows the intensity.")]
        public AudioSource rainAudio;
        [Range(0f, 1f)] public float maxVolume = 0.8f;

        Mesh mesh;
        int builtDrops;

        static readonly int CenterID = Shader.PropertyToID("_L2Rain_Center");
        static readonly int BoxID = Shader.PropertyToID("_L2Rain_Box");
        static readonly int WindID = Shader.PropertyToID("_L2Rain_Wind");

        void OnEnable()
        {
            if (cloudLayer == null) cloudLayer = GetComponent<CloudLayer>();
            if (cloudLayer == null) cloudLayer = FindFirstObjectByType<CloudLayer>();
        }

        void OnDisable()
        {
            if (mesh != null) DestroyImmediate(mesh);
            mesh = null;
            if (rainAudio != null && rainAudio.isPlaying) rainAudio.Stop();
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
            if (mesh == null || builtDrops != maxDrops) BuildMesh();

            // A bit more rain above the head than below it.
            Vector3 centre = head.position + Vector3.up * (height * 0.25f);
            Shader.SetGlobalVector(CenterID, new Vector4(centre.x, centre.y, centre.z, intensity));
            Shader.SetGlobalVector(BoxID, new Vector4(radius, height, fallSpeed, dropLength));

            Vector2 wind = Vector2.zero;
            var weather = cloudLayer != null ? cloudLayer.Active : null;
            if (weather != null)
            {
                float rad = weather.windDirection * Mathf.Deg2Rad;
                wind = new Vector2(Mathf.Sin(rad), Mathf.Cos(rad)) * (weather.windSpeed * windInfluence);
            }
            Shader.SetGlobalVector(WindID, new Vector4(wind.x, 0f, wind.y, dropWidth));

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
            if (rainAudio == null) return;
            float volume = intensity * maxVolume;
            rainAudio.volume = volume;
            if (!Application.isPlaying) return;
            if (volume > 0.001f && !rainAudio.isPlaying) { rainAudio.loop = true; rainAudio.Play(); }
            else if (volume <= 0.001f && rainAudio.isPlaying) rainAudio.Stop();
        }

        void BuildMesh()
        {
            if (mesh != null) DestroyImmediate(mesh);
            int n = maxDrops;
            var verts = new Vector3[n * 4];
            var corners = new Vector2[n * 4];
            var seeds = new Vector4[n * 4];
            var tris = new int[n * 6];
            var rng = new System.Random(7919);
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
                name = "L2 Rain Drops",
                hideFlags = HideFlags.HideAndDontSave,
                indexFormat = n * 4 > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            mesh.vertices = verts;
            mesh.uv = corners;
            mesh.SetUVs(1, seeds);
            mesh.triangles = tris;
            // Positions come from the shader; never let the mesh be culled.
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
            builtDrops = n;
        }
    }
}
