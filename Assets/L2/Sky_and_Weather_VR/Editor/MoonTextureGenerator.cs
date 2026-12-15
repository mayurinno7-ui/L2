using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace L2.SkyWeatherVR.Editor
{
    /// <summary>
    /// Bakes an equirectangular moon albedo map (u = selenographic longitude, 0.5 = centre of the near side, east to
    /// the right; v = latitude, north up). The near side is laid out from the real maria, the bright ray craters
    /// (Tycho, Copernicus, Kepler, Aristarchus ...) and a cratered highland texture, so the familiar "face" of the
    /// full moon is recognisable. For a photographic map, assign NASA's CGI Moon Kit colour map to the profile instead.
    /// </summary>
    public static class MoonTextureGenerator
    {
        const int Width = 1024, Height = 512;
        const string AssetName = "L2_MoonAlbedo";

        // latitude, longitude (deg, east +), radius (deg), darkness (0-1), tint
        static readonly (float lat, float lon, float rad, float dark, Color tint)[] Maria =
        {
            // Oceanus Procellarum (large and irregular, several lobes)
            (20f, -57f, 17f, 0.85f, Blue), (35f, -48f, 11f, 0.8f, Blue), (5f, -55f, 13f, 0.85f, Blue),
            (-8f, -45f, 9f, 0.8f, Blue), (12f, -42f, 11f, 0.8f, Blue), (42f, -38f, 7f, 0.7f, Blue), (25f, -66f, 11f, 0.8f, Blue),
            (33f, -16f, 18f, 1.0f, Blue),     // Mare Imbrium
            (44f, -32f, 4f, 0.9f, Blue),      // Sinus Iridum
            (28f, 17.5f, 11.5f, 1.0f, Brown), (20f, 25f, 6f, 0.9f, Brown),  // Mare Serenitatis
            (8.5f, 31f, 12.5f, 1.0f, Blue), (14f, 22f, 7f, 0.95f, Blue), (0f, 40f, 7f, 0.9f, Blue), (4f, 24f, 6f, 0.9f, Blue), // Tranquillitatis
            (17f, 59f, 8.5f, 1.0f, Grey),       // Mare Crisium
            (-8f, 51f, 10f, 0.85f, Brown), (-2f, 56f, 6f, 0.8f, Brown), (-14f, 48f, 6f, 0.75f, Brown), // Mare Fecunditatis
            (-15f, 35f, 6f, 0.85f, Grey),   // Mare Nectaris
            (-21f, -17f, 11f, 0.7f, Grey),    // Mare Nubium
            (-10f, -23f, 7f, 0.7f, Grey),     // Mare Cognitum
            (-24f, -39f, 6.5f, 0.85f, Grey),    // Mare Humorum
            (7f, -31f, 8f, 0.7f, Grey),       // Mare Insularum
            (13f, 4f, 5f, 0.8f, Grey),        // Mare Vaporum
            (2f, 1f, 2.5f, 0.6f, Grey),       // Sinus Medii
            (11f, -9f, 3f, 0.7f, Grey),       // Sinus Aestuum
            (38f, 29f, 4f, 0.6f, Brown),      // Lacus Somniorum
            // Mare Frigoris: a long thin band in the north
            (55f, -50f, 5f, 0.65f, Grey), (56f, -35f, 5.5f, 0.7f, Grey), (57f, -20f, 5.5f, 0.72f, Grey), (57f, -5f, 5.5f, 0.72f, Grey),
            (56f, 10f, 5.5f, 0.7f, Grey), (55f, 25f, 5f, 0.65f, Grey), (54f, 40f, 4f, 0.55f, Grey),
            (1f, 87f, 5f, 0.7f, Grey),        // Mare Smythii
            (13f, 86f, 4f, 0.6f, Grey),       // Mare Marginis
            (7f, 69f, 3f, 0.6f, Grey),        // Mare Undarum
            (-38f, 93f, 7f, 0.4f, Grey),      // Mare Australe
            (-19f, -95f, 4f, 0.5f, Grey),     // Mare Orientale (limb)
        };

        // latitude, longitude, crater radius (deg), ray length (deg), brightness
        static readonly (float lat, float lon, float rad, float rays, float bright)[] RayCraters =
        {
            (-43.3f, -11.2f, 1.9f, 38f, 1.0f),  // Tycho
            (9.6f, -20.1f, 1.5f, 16f, 0.75f),   // Copernicus
            (8.1f, -38f, 0.6f, 9f, 0.6f),       // Kepler
            (23.7f, -47.4f, 0.7f, 6f, 0.9f),    // Aristarchus (brightest spot on the Moon)
            (16.1f, 46.8f, 0.5f, 7f, 0.5f),     // Proclus
            (-24.5f, -63.7f, 0.4f, 8f, 0.4f),   // Byrgius A
            (-32f, 51f, 0.4f, 7f, 0.4f),        // Stevinus A
            (73.4f, -10f, 0.8f, 10f, 0.4f),     // Anaxagoras
            (16.3f, 16f, 0.5f, 0f, 0.5f),       // Menelaus
            (-8.9f, 15.5f, 0.6f, 4f, 0.35f),    // Dollond / central highlands spot
        };

        static Color Blue => new Color(0.975f, 0.985f, 1.01f);
        static Color Brown => new Color(1.02f, 1.0f, 0.97f);
        static Color Grey => new Color(1f, 1f, 1f);

        [MenuItem("Tools/L2/Sky & Weather VR/Regenerate Moon Texture")]
        public static Texture2D Regenerate()
        {
            string path = SkyWeatherMenu.RootFolderPath + "/Textures/" + AssetName + ".asset";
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
            var t = AssetDatabase.LoadAssetAtPath<Texture2D>(SkyWeatherMenu.RootFolderPath + "/Textures/" + AssetName + ".asset");
            return t != null ? t : Regenerate();
        }

        static Vector3 Dir(float latDeg, float lonDeg)
        {
            float lat = latDeg * Mathf.Deg2Rad, lon = lonDeg * Mathf.Deg2Rad;
            return new Vector3(Mathf.Cos(lat) * Mathf.Sin(lon), Mathf.Sin(lat), Mathf.Cos(lat) * Mathf.Cos(lon));
        }

        static float AngleDeg(Vector3 a, Vector3 b) => Mathf.Acos(Mathf.Clamp(Vector3.Dot(a, b), -1f, 1f)) * Mathf.Rad2Deg;

        static Texture2D Generate()
        {
            var mariaDir = new Vector3[Maria.Length];
            for (int i = 0; i < Maria.Length; i++) mariaDir[i] = Dir(Maria[i].lat, Maria[i].lon);
            var rayDir = new Vector3[RayCraters.Length];
            for (int i = 0; i < RayCraters.Length; i++) rayDir[i] = Dir(RayCraters[i].lat, RayCraters[i].lon);

            var px = new Color[Width * Height];
            Parallel.For(0, Height, y =>
            {
                float lat = ((y + 0.5f) / Height - 0.5f) * 180f;
                for (int x = 0; x < Width; x++)
                {
                    float lon = ((x + 0.5f) / Width - 0.5f) * 360f;
                    Vector3 s = Dir(lat, lon);

                    // Maria: dark basalt plains with ragged edges; overlapping lobes merge into one plain.
                    float edgeNoise = (MilkyWayGenerator.Fbm(s * 3.5f, 5, 101) - 0.5f) * 2f;
                    float clear = 1f, best = 0f;
                    Color tint = Color.white;
                    for (int i = 0; i < Maria.Length; i++)
                    {
                        float d = AngleDeg(s, mariaDir[i]) / (Maria[i].rad * (1f + 0.5f * edgeNoise));
                        float m = Smooth(1.2f, 0.5f, d) * Maria[i].dark;
                        clear *= 1f - m;
                        if (m > best) { best = m; tint = Maria[i].tint; }
                    }
                    float mare = Mathf.Clamp01(1f - clear);

                    // Albedo in display (sRGB) terms, like a well-exposed photo of the full moon.
                    float highland = 0.78f + 0.08f * (MilkyWayGenerator.Fbm(s * 5f, 5, 103) - 0.5f) * 2f;
                    float basalt = 0.62f + 0.06f * (MilkyWayGenerator.Fbm(s * 9f, 4, 107) - 0.5f) * 2f;
                    float a = Mathf.Lerp(highland, basalt, mare);

                    // Craters at three scales; the old highlands are saturated with them, the maria much less.
                    float crater = Craters(s, 12f, 0.55f, 211) + Craters(s, 26f, 0.6f, 223) + Craters(s, 52f, 0.6f, 227);
                    a += crater * (1f - 0.65f * mare);

                    // Young bright craters with ray systems.
                    for (int i = 0; i < RayCraters.Length; i++)
                    {
                        var rc = RayCraters[i];
                        float dist = AngleDeg(s, rayDir[i]);
                        if (dist > Mathf.Max(rc.rays, rc.rad * 4f) * 1.5f) continue;
                        float halo = Mathf.Exp(-(dist / (2.5f * rc.rad)) * (dist / (2.5f * rc.rad)));
                        float bright = 0.24f * halo;
                        if (rc.rays > 0f)
                        {
                            Vector3 c = rayDir[i];
                            Vector3 east = Vector3.Cross(Vector3.up, c);
                            if (east.sqrMagnitude < 1e-6f) east = Vector3.right;
                            east.Normalize();
                            Vector3 north = Vector3.Cross(c, east);
                            Vector3 v = s - c * Vector3.Dot(s, c);
                            float b = Mathf.Atan2(Vector3.Dot(v, north), Vector3.Dot(v, east));
                            float n = MilkyWayGenerator.Fbm(new Vector3(Mathf.Cos(b) * 6f, Mathf.Sin(b) * 6f, i * 7.3f), 4, 300 + i);
                            // Rays are patchy along their length too.
                            float patch = 0.6f + 0.4f * MilkyWayGenerator.Fbm(s * 18f, 3, 400 + i);
                            float ray = Smooth(0.52f, 0.78f, n) * patch * Mathf.Exp(-dist / (rc.rays * 0.45f)) * Smooth(rc.rad * 1.2f, rc.rad * 4f, dist);
                            bright += 0.2f * ray;
                        }
                        a += bright * rc.bright;
                    }

                    a = Mathf.Clamp01(a);
                    // Highlands slightly warm grey, maria take their own tint.
                    Color col = Color.Lerp(new Color(1.0f, 0.985f, 0.96f), tint, mare);
                    px[x + y * Width] = new Color(Mathf.Clamp01(a * col.r), Mathf.Clamp01(a * col.g), Mathf.Clamp01(a * col.b), 1f);
                }
            });

            var tex = new Texture2D(Width, Height, TextureFormat.RGBA32, true, false)
            {
                name = AssetName,
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 1,
            };
            tex.SetPixels(px);
            tex.Apply(true, false);
            return tex;
        }

        // One random crater per grid cell (some cells empty): dark floor, bright rim, occasional bright fresh ejecta.
        static float Craters(Vector3 s, float freq, float probability, int seed)
        {
            Vector3 p = s * freq;
            int cx = Mathf.FloorToInt(p.x), cy = Mathf.FloorToInt(p.y), cz = Mathf.FloorToInt(p.z);
            float sum = 0f;
            for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int x = cx + dx, y = cy + dy, z = cz + dz;
                if (MilkyWayGenerator.Hash(x, y, z, seed) > probability) continue;
                var c = new Vector3(x + MilkyWayGenerator.Hash(x, y, z, seed + 1),
                                    y + MilkyWayGenerator.Hash(x, y, z, seed + 2),
                                    z + MilkyWayGenerator.Hash(x, y, z, seed + 3));
                float r = 0.12f + 0.33f * MilkyWayGenerator.Hash(x, y, z, seed + 4);
                float d = (p - c).magnitude / r;
                if (d > 2.2f) continue;
                float fresh = MilkyWayGenerator.Hash(x, y, z, seed + 5);
                // Under a full moon there are no shadows: craters show only as faint albedo rings and, for young
                // ones, small bright ejecta spots.
                float floorDark = d < 1f ? -0.025f * (1f - d * d) : 0f;
                float rim = 0.025f * Mathf.Exp(-((d - 1f) / 0.2f) * ((d - 1f) / 0.2f));
                float ejecta = fresh > 0.93f ? 0.12f * Mathf.Exp(-(d / 1.4f) * (d / 1.4f)) : 0f;
                sum += floorDark + rim + ejecta;
            }
            return sum;
        }

        static float Smooth(float a, float b, float x)
        {
            float t = Mathf.Clamp01((x - a) / (b - a));
            return t * t * (3f - 2f * t);
        }
    }
}
