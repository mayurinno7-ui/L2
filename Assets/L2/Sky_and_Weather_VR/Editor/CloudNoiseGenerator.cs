using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace L2.SkyWeatherVR.Editor
{
    /// <summary>
    /// Bakes the tileable 3D cloud noise used by CloudLayer. All channels tile in X, Y and Z;
    /// Z is used as "time", so sliding through it makes clouds morph and loop seamlessly.
    ///   R = Perlin-Worley (main billowy shapes)   G = Worley fbm (mid detail)
    ///   B = Worley fbm, higher frequency (fine detail)   A = Perlin fbm, low frequency (weather / coverage)
    /// </summary>
    public static class CloudNoiseGenerator
    {
        public static Texture3D Generate(int size = 128, uint seed = 1337)
        {
            int count = size * size * size;
            var r = new float[count];
            var g = new float[count];
            var b = new float[count];
            var a = new float[count];

            Parallel.For(0, size, z =>
            {
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    var p = new Vector3((x + 0.5f) / size, (y + 0.5f) / size, (z + 0.5f) / size);
                    int i = x + size * (y + size * z);

                    float perlin = PerlinFbm(p, 4, 4, seed);
                    float worley4 = WorleyFbm(p, 4, seed + 11);
                    r[i] = Remap(perlin, 0f, 1f, worley4, 1f);
                    g[i] = WorleyFbm(p, 8, seed + 23);
                    b[i] = WorleyFbm(p, 16, seed + 37);
                    a[i] = PerlinFbm(p, 2, 3, seed + 51);
                }
            });

            // Shape and weather are equalised to a uniform distribution, so "coverage" in the profile
            // is literally the fraction of sky that gets clouds.
            Equalize(r); Equalize(a);
            Normalize(g); Normalize(b);

            var colors = new Color32[count];
            for (int i = 0; i < count; i++)
                colors[i] = new Color32(ToByte(r[i]), ToByte(g[i]), ToByte(b[i]), ToByte(a[i]));

            var tex = new Texture3D(size, size, size, TextureFormat.RGBA32, true)
            {
                name = "L2_CloudNoise3D",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 0,
            };
            tex.SetPixels32(colors);
            tex.Apply(true, false);
            return tex;
        }

        // ---------- helpers ----------

        static byte ToByte(float v) => (byte)Mathf.Clamp(Mathf.RoundToInt(v * 255f), 0, 255);

        static float Remap(float v, float l0, float h0, float l1, float h1) =>
            l1 + (v - l0) * (h1 - l1) / (h0 - l0);

        static void Normalize(float[] v)
        {
            float min = float.MaxValue, max = float.MinValue;
            foreach (float f in v) { if (f < min) min = f; if (f > max) max = f; }
            float inv = max > min ? 1f / (max - min) : 1f;
            for (int i = 0; i < v.Length; i++) v[i] = (v[i] - min) * inv;
        }

        static void Equalize(float[] v)
        {
            var order = new int[v.Length];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            var keys = (float[])v.Clone();
            System.Array.Sort(keys, order);
            float inv = 1f / (v.Length - 1);
            for (int rank = 0; rank < order.Length; rank++) v[order[rank]] = rank * inv;
        }

        static uint Hash(int x, int y, int z, uint seed)
        {
            uint h = seed;
            h ^= (uint)x * 0x8da6b343u;
            h ^= (uint)y * 0xd8163841u;
            h ^= (uint)z * 0xcb1ab31fu;
            h ^= h >> 16; h *= 0x7feb352du;
            h ^= h >> 15; h *= 0x846ca68bu;
            h ^= h >> 16;
            return h;
        }

        static float Hash01(int x, int y, int z, uint seed) => (Hash(x, y, z, seed) & 0xffffff) / 16777216f;

        static int Wrap(int v, int period) => ((v % period) + period) % period;

        /// <summary>Inverted Worley (1 at feature points), 3 octaves, tileable with 'cells' cells per axis.</summary>
        static float WorleyFbm(Vector3 p, int cells, uint seed) =>
            Worley(p, cells, seed) * 0.625f + Worley(p, cells * 2, seed + 1) * 0.25f + Worley(p, cells * 4, seed + 2) * 0.125f;

        static float Worley(Vector3 p, int cells, uint seed)
        {
            Vector3 q = p * cells;
            int cx = Mathf.FloorToInt(q.x), cy = Mathf.FloorToInt(q.y), cz = Mathf.FloorToInt(q.z);
            float best = float.MaxValue;
            for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int nx = cx + dx, ny = cy + dy, nz = cz + dz;
                int wx = Wrap(nx, cells), wy = Wrap(ny, cells), wz = Wrap(nz, cells);
                var feature = new Vector3(
                    nx + Hash01(wx, wy, wz, seed),
                    ny + Hash01(wx, wy, wz, seed + 101),
                    nz + Hash01(wx, wy, wz, seed + 202));
                float d = (feature - q).sqrMagnitude;
                if (d < best) best = d;
            }
            return 1f - Mathf.Clamp01(Mathf.Sqrt(best));
        }

        /// <summary>Gradient noise fbm in [0,1], tileable with base period 'freq'.</summary>
        static float PerlinFbm(Vector3 p, int freq, int octaves, uint seed)
        {
            float sum = 0f, amp = 0.5f, norm = 0f;
            for (int o = 0; o < octaves; o++)
            {
                sum += Perlin(p * freq, freq, seed + (uint)o * 7u) * amp;
                norm += amp;
                amp *= 0.5f;
                freq *= 2;
            }
            return Mathf.Clamp01(sum / norm * 0.75f + 0.5f);
        }

        static float Perlin(Vector3 q, int period, uint seed)
        {
            int x0 = Mathf.FloorToInt(q.x), y0 = Mathf.FloorToInt(q.y), z0 = Mathf.FloorToInt(q.z);
            float fx = q.x - x0, fy = q.y - y0, fz = q.z - z0;
            float ux = Fade(fx), uy = Fade(fy), uz = Fade(fz);

            float n000 = Grad(x0, y0, z0, fx, fy, fz, period, seed);
            float n100 = Grad(x0 + 1, y0, z0, fx - 1, fy, fz, period, seed);
            float n010 = Grad(x0, y0 + 1, z0, fx, fy - 1, fz, period, seed);
            float n110 = Grad(x0 + 1, y0 + 1, z0, fx - 1, fy - 1, fz, period, seed);
            float n001 = Grad(x0, y0, z0 + 1, fx, fy, fz - 1, period, seed);
            float n101 = Grad(x0 + 1, y0, z0 + 1, fx - 1, fy, fz - 1, period, seed);
            float n011 = Grad(x0, y0 + 1, z0 + 1, fx, fy - 1, fz - 1, period, seed);
            float n111 = Grad(x0 + 1, y0 + 1, z0 + 1, fx - 1, fy - 1, fz - 1, period, seed);

            float nx00 = Mathf.Lerp(n000, n100, ux), nx10 = Mathf.Lerp(n010, n110, ux);
            float nx01 = Mathf.Lerp(n001, n101, ux), nx11 = Mathf.Lerp(n011, n111, ux);
            return Mathf.Lerp(Mathf.Lerp(nx00, nx10, uy), Mathf.Lerp(nx01, nx11, uy), uz);
        }

        static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);

        static float Grad(int x, int y, int z, float fx, float fy, float fz, int period, uint seed)
        {
            uint h = Hash(Wrap(x, period), Wrap(y, period), Wrap(z, period), seed) % 12u;
            switch (h)
            {
                case 0: return fx + fy;
                case 1: return -fx + fy;
                case 2: return fx - fy;
                case 3: return -fx - fy;
                case 4: return fx + fz;
                case 5: return -fx + fz;
                case 6: return fx - fz;
                case 7: return -fx - fz;
                case 8: return fy + fz;
                case 9: return -fy + fz;
                case 10: return fy - fz;
                default: return -fy - fz;
            }
        }
    }
}
