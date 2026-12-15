using UnityEngine;

namespace L2.SkyWeatherVR
{
    /// <summary>Global shader property IDs shared by the sky (and later the cloud) shaders. Mirrors L2_SkyCommon.hlsl.</summary>
    public static class SkyShaderIDs
    {
        public static readonly int ZenithColor = Shader.PropertyToID("_L2Sky_ZenithColor");
        public static readonly int HorizonColor = Shader.PropertyToID("_L2Sky_HorizonColor");
        public static readonly int GroundColor = Shader.PropertyToID("_L2Sky_GroundColor");
        public static readonly int SunGlowColor = Shader.PropertyToID("_L2Sky_SunGlowColor");
        public static readonly int SunDiscColor = Shader.PropertyToID("_L2Sky_SunDiscColor");
        public static readonly int MoonColor = Shader.PropertyToID("_L2Sky_MoonColor");
        public static readonly int SunDir = Shader.PropertyToID("_L2Sky_SunDir");
        public static readonly int MoonDir = Shader.PropertyToID("_L2Sky_MoonDir");
        public static readonly int Shape = Shader.PropertyToID("_L2Sky_Shape");
        public static readonly int Glow = Shader.PropertyToID("_L2Sky_Glow");
        public static readonly int SunMoon = Shader.PropertyToID("_L2Sky_SunMoon");
        public static readonly int SunGlare = Shader.PropertyToID("_L2Sky_SunGlare");
        public static readonly int MoonRight = Shader.PropertyToID("_L2Sky_MoonRight");
        public static readonly int MoonUp = Shader.PropertyToID("_L2Sky_MoonUp");
        public static readonly int MoonParams = Shader.PropertyToID("_L2Sky_MoonParams");
        public static readonly int MoonTex = Shader.PropertyToID("_L2Sky_MoonTex");
        public static readonly int Stars = Shader.PropertyToID("_L2Sky_Stars");
        public static readonly int StarMatrix = Shader.PropertyToID("_L2Sky_StarMatrix");
        public static readonly int Stars2 = Shader.PropertyToID("_L2Sky_Stars2");
        public static readonly int MilkyWay = Shader.PropertyToID("_L2Sky_MilkyWay");
        public static readonly int Stars3 = Shader.PropertyToID("_L2Sky_Stars3");
        public static readonly int Stars4 = Shader.PropertyToID("_L2Sky_Stars4");
        public static readonly int StarMap = Shader.PropertyToID("_L2Sky_StarMap");
        public static readonly int LightDir = Shader.PropertyToID("_L2Sky_LightDir");
        public static readonly int LightColor = Shader.PropertyToID("_L2Sky_LightColor");

        // Clouds
        public static readonly int CloudMap = Shader.PropertyToID("_L2Sky_CloudMap");
        public static readonly int CloudParams = Shader.PropertyToID("_L2Sky_CloudParams");

        // Weather effects
        public static readonly int Lightning = Shader.PropertyToID("_L2Sky_Lightning");
    }
}
