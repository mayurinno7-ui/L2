using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace L2.SkyWeatherVR.Editor
{
    /// <summary>
    /// Bakes an equirectangular Milky Way texture in galactic coordinates (u = galactic longitude, 0.5 = galactic
    /// centre; v = galactic latitude). RGB = diffuse glow (premultiplied), A = relative star density, used by the sky
    /// shader to put more stars along the band. Seamless: all noise is sampled on the unit sphere.
    /// </summary>
    public static class MilkyWayGenerator
    {
        const int Width = 2048, Height = 1024;

        [MenuItem("Tools/L2/Sky & Weather VR/Regenerate Milky Way Texture")]
        public static Texture2D Regenerate()
        {
            string path = SkyWeatherMenu.RootFolderPath + "/Textures/L2_MilkyWay.asset";
            var tex = Generate();
            var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (existing != null)
            {
                EditorUtility.CopySerialized(tex, existing);
                Object.DestroyImmediate(tex);
                EditorUtility.SetDirty(existing);
                AssetDatabase.SaveAssets();
                return existing;
            }
            SkyWeatherMenu.EnsureFolderPath(SkyWeatherMenu.RootFolderPath + "/Textures");
            AssetDatabase.CreateAsset(tex, path);
            AssetDatabase.SaveAssets();
            return tex;
        }

        public static Texture2D GetOrCreate()
        {
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(SkyWeatherMenu.RootFolderPath + "/Textures/L2_MilkyWay.asset");
            return t != null ? t : Regenerate();
        }

        static Texture2D Generate()
        {
            var px = new Color[Width * Height];
            Parallel.For(0, Height, y =>
            {
                float lat = ((y + 0.5f) / Height - 0.5f) * Mathf.PI;
                for (int x = 0; x < Width; x++)
                {
                    float lon = ((x + 0.5f) / Width - 0.5f) * 2f * Mathf.PI; // 0 = galactic centre
                    var s = new Vector3(Mathf.Cos(lat) * Mathf.Cos(lon), Mathf.Sin(lat), Mathf.Cos(lat) * Mathf.Sin(lon));

                    float towardCentre = 0.5f + 0.5f * Mathf.Cos(lon);                  // 1 at the core, 0 at the anticentre
                    float width = 0.11f + 0.10f * towardCentre * towardCentre;           // ~13-25 deg wide, thicker towards the core
                    float disc = Mathf.Exp(-(lat * lat) / (width * width));
                    // Star clouds: large soft clumps plus a fine grainy texture (unresolved stars).
                    float clumps = 0.55f + 0.9f * Fbm(Mul(s, 6f, 10f, 6f), 5, 11);
                    float grain = 0.8f + 0.4f * Fbm(s * 48f, 3, 17);
                    float glow = disc * (0.3f + 0.7f * towardCentre) * clumps * grain;

                    // Galactic bulge around the centre.
                    float bulge = Mathf.Exp(-(lon * lon) / 0.12f - (lat * lat) / 0.03f);
                    glow += bulge * 0.8f * (0.75f + 0.5f * Fbm(s * 14f, 4, 23));

                    // Dust lanes: filaments stretched along the galactic plane (noise is ~3x finer across it),
                    // hugging the mid-plane; plus the broad Great Rift splitting the band towards the core.
                    float laneNoise = Fbm(Mul(s, 4f, 14f, 4f) + new Vector3(3.1f, 0f, 1.7f), 5, 37);
                    float lanes = Smooth(0.5f, 0.72f, laneNoise) * Mathf.Exp(-(lat - 0.01f) * (lat - 0.01f) / (width * width * 0.45f));
                    float riftShape = Fbm(Mul(s, 3f, 9f, 3f), 4, 41);
                    float rift = Mathf.Exp(-(lat - 0.025f) * (lat - 0.025f) / 0.0025f) * Smooth(1.6f, 0.3f, Mathf.Abs(lon)) * Smooth(0.35f, 0.6f, riftShape);
                    float dust = Mathf.Clamp01(lanes * (0.45f + 0.55f * towardCentre) + rift * 0.8f);
                    glow *= 1f - 0.6f * dust;

                    // Colour: warm core, cooler blue-white arms, reddened at the dust edges.
                    float warm = Mathf.Clamp01(bulge * 1.5f + towardCentre * 0.35f);
                    var col = Color.Lerp(new Color(0.72f, 0.80f, 1.0f), new Color(1.0f, 0.86f, 0.68f), warm);
                    col = Color.Lerp(col, new Color(0.9f, 0.7f, 0.55f), dust * 0.5f);

                    float density = Mathf.Clamp01((disc * (0.5f + 0.5f * towardCentre) + bulge) * (1f - 0.7f * dust));
                    float g = Mathf.Clamp01(glow * 0.85f);
                    px[x + y * Width] = new Color(col.r * g, col.g * g, col.b * g, density);
                }
            });

            var tex = new Texture2D(Width, Height, TextureFormat.RGBA32, true, false)
            {
                name = "L2_MilkyWay",
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 2,
            };
            tex.SetPixels(px);
            tex.Apply(true, false);
            return tex;
        }

        static Vector3 Mul(Vector3 v, float x, float y, float z) => new Vector3(v.x * x, v.y * y, v.z * z);

        static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }

        // ---- value noise on the sphere ----
        internal static float Hash(int x, int y, int z, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791 ^ seed * 2654435761u);
                h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
                return (h & 0xffffff) / 16777216f;
            }
        }

        static float Value(Vector3 p, int seed)
        {
            int x0 = Mathf.FloorToInt(p.x), y0 = Mathf.FloorToInt(p.y), z0 = Mathf.FloorToInt(p.z);
            float fx = p.x - x0, fy = p.y - y0, fz = p.z - z0;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
            float L(int dx, int dy, int dz) => Hash(x0 + dx, y0 + dy, z0 + dz, seed);
            float a = Mathf.Lerp(L(0, 0, 0), L(1, 0, 0), fx), b = Mathf.Lerp(L(0, 1, 0), L(1, 1, 0), fx);
            float c = Mathf.Lerp(L(0, 0, 1), L(1, 0, 1), fx), d = Mathf.Lerp(L(0, 1, 1), L(1, 1, 1), fx);
            return Mathf.Lerp(Mathf.Lerp(a, b, fy), Mathf.Lerp(c, d, fy), fz);
        }

        internal static float Fbm(Vector3 p, int octaves, int seed)
        {
            float sum = 0f, amp = 0.5f, norm = 0f;
            for (int i = 0; i < octaves; i++)
            {
                sum += Value(p, seed + i) * amp;
                norm += amp;
                amp *= 0.5f;
                p *= 2.03f;
            }
            return sum / norm;
        }
    }
}
