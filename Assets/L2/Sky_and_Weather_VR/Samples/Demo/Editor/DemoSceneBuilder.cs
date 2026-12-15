using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using L2.SkyWeatherVR.Editor;

namespace L2.SkyWeatherVR.Demo.Editor
{
    /// <summary>Builds Samples/Demo/L2_SkyWeather_QuestDemo.unity: every sky & weather system plus a VR rig and controls.</summary>
    public static class DemoSceneBuilder
    {
        public static string ScenePath => SkyWeatherMenu.RootFolderPath + "/Samples/Demo/L2_SkyWeather_QuestDemo.unity";
        static string MaterialFolder => SkyWeatherMenu.RootFolderPath + "/Samples/Demo/Materials";

        [MenuItem("Tools/L2/Sky & Weather VR/Build Quest Demo Scene")]
        static void BuildFromMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Build();
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }

        /// <summary>Builds and saves the demo scene without touching the scenes that are open (it is built additively).</summary>
        public static string Build()
        {
            var previous = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(scene);
            try
            {
                Populate();
                SkyWeatherMenu.EnsureFolderPath(System.IO.Path.GetDirectoryName(ScenePath).Replace('\\', '/'));
                EditorSceneManager.SaveScene(scene, ScenePath);
                AddToBuildSettings(ScenePath);
            }
            finally
            {
                if (previous.IsValid()) SceneManager.SetActiveScene(previous);
                EditorSceneManager.CloseScene(scene, true);
            }
            return ScenePath;
        }

        static void Populate()
        {
            // ---------- sky & weather ----------
            var skyMaterial = SkyWeatherMenu.GetOrCreateSkyMaterial();
            RenderSettings.skybox = skyMaterial;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = 0.0015f;

            var sunGo = new GameObject("Sun - Moon Light");
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.8f;
            RenderSettings.sun = sun;

            var sky = new GameObject("L2 Sky & Weather");
            var tod = sky.AddComponent<TimeOfDayController>();
            tod.profile = SkyWeatherMenu.GetOrCreateDefaultProfile();
            tod.skyMaterial = skyMaterial;
            tod.mainLight = sun;
            tod.noonElevation = 60f;

            var clouds = sky.AddComponent<CloudLayer>();
            SkyWeatherMenu.SetupCloudLayer(clouds);
            tod.cloudLayer = clouds;

            var weather = sky.AddComponent<WeatherController>();
            weather.cloudLayer = clouds;
            WeatherSetup.FillWithPresets(weather);
            // The demo starts on a clear morning (06:00, see SkyWeatherDemo.startHour / SkyWeatherAutoTest.startHour).
            int clear = weather.weathers.FindIndex(w => w.name == "Clear");
            if (clear >= 0) weather.startWeather = clear;
            weather.transitionSeconds = 30f; // faster than the default so changes are easy to see in a demo
            WeatherSetup.EnsureRainAndLightning(sky);
            WeatherSetup.EnsureAurora(sky);
            var snow = WeatherSetup.EnsureSnow(sky);
            var rain = sky.GetComponent<RainEffect>();
            var lightning = sky.GetComponent<LightningEffect>();
            var aurora = sky.GetComponent<AuroraLayer>();
            lightning.timeOfDay = tod;
            lightning.cloudLayer = clouds;
            aurora.timeOfDay = tod;

            // ---------- VR rig (works with any OpenXR headset; no XR Interaction Toolkit needed) ----------
            var rig = new GameObject("XR Rig");
            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            camGo.transform.SetParent(rig.transform, false);
            camGo.transform.localPosition = new Vector3(0f, 1.6f, 0f); // eye height for the Editor; the headset overrides it
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 1000f;
            cam.clearFlags = CameraClearFlags.Skybox;
            camGo.AddComponent<AudioListener>();
            var tpd = camGo.AddComponent<TrackedPoseDriver>();
            tpd.positionInput = new InputActionProperty(new InputAction("Head Position", InputActionType.Value, "<XRHMD>/centerEyePosition", expectedControlType: "Vector3"));
            tpd.rotationInput = new InputActionProperty(new InputAction("Head Rotation", InputActionType.Value, "<XRHMD>/centerEyeRotation", expectedControlType: "Quaternion"));
            tpd.trackingType = TrackedPoseDriver.TrackingType.RotationAndPosition;

            rain.target = camGo.transform;
            snow.target = camGo.transform;
            lightning.target = camGo.transform;

            // ---------- HUD ----------
            var hudGo = new GameObject("Demo HUD", typeof(RectTransform));
            var canvas = hudGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = cam;
            var rt = (RectTransform)hudGo.transform;
            rt.sizeDelta = new Vector2(1100f, 300f);
            rt.localScale = Vector3.one * 0.0014f;
            var bg = new GameObject("Background", typeof(RectTransform)).AddComponent<Image>();
            bg.transform.SetParent(hudGo.transform, false);
            bg.color = new Color(0f, 0f, 0f, 0.55f);
            Stretch((RectTransform)bg.transform, 0f);
            var text = new GameObject("Text", typeof(RectTransform)).AddComponent<Text>();
            text.transform.SetParent(hudGo.transform, false);
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 30;
            text.supportRichText = true;
            text.color = Color.white;
            text.alignment = TextAnchor.UpperLeft;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.text = "L2 Sky & Weather VR";
            Stretch((RectTransform)text.transform, 18f);

            var demo = new GameObject("Demo Controls").AddComponent<SkyWeatherDemo>();
            demo.timeOfDay = tod;
            demo.cloudLayer = clouds;
            demo.weather = weather;
            demo.rain = rain;
            demo.snow = snow;
            demo.lightning = lightning;
            demo.aurora = aurora;
            demo.head = camGo.transform;
            demo.hud = hudGo.transform;
            demo.hudText = text;
            var autoTest = demo.gameObject.AddComponent<SkyWeatherAutoTest>();
            autoTest.timeOfDay = tod;
            autoTest.weather = weather;
            demo.autoTest = autoTest;

            // ---------- simple landscape for judging light, rain and lightning ----------
            var env = new GameObject("Environment");
            // Ground from 9x9 tiles of 40 m (4 m triangles). URP fog is per-vertex; one huge plane would interpolate
            // far-away fog across its 40 m triangles right up to the viewer's feet. Static batching merges the tiles.
            var groundMat = Mat("L2Demo_Ground", new Color(0.16f, 0.2f, 0.13f), 0f, 0.15f);
            var groundRoot = new GameObject("Ground");
            groundRoot.transform.SetParent(env.transform, false);
            for (int gx = -4; gx <= 4; gx++)
            for (int gz = -4; gz <= 4; gz++)
            {
                var tile = Prim(PrimitiveType.Plane, $"Ground {gx},{gz}", groundRoot, new Vector3(gx * 40f, 0f, gz * 40f), new Vector3(4f, 1f, 4f), groundMat);
                tile.isStatic = true;
            }

            var stone = Mat("L2Demo_Stone", new Color(0.42f, 0.42f, 0.4f), 0f, 0.25f);
            for (int i = 0; i < 9; i++)
            {
                float a = i / 9f * Mathf.PI * 2f;
                var p = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * 9f;
                float h = 2.2f + (i % 3) * 0.6f;
                var s = Prim(PrimitiveType.Cube, "Standing Stone " + (i + 1), env, p + Vector3.up * h * 0.5f, new Vector3(1.1f, h, 0.7f), stone);
                s.transform.rotation = Quaternion.LookRotation(-p.normalized) * Quaternion.Euler(0f, 0f, (i % 2 == 0 ? 3f : -4f));
            }
            Prim(PrimitiveType.Sphere, "Chrome Sphere (sky reflection)", env, new Vector3(0f, 0.8f, 3.5f), Vector3.one * 1.2f, Mat("L2Demo_Chrome", new Color(0.9f, 0.9f, 0.9f), 1f, 0.95f));
            Prim(PrimitiveType.Sphere, "White Sphere (light colour)", env, new Vector3(2.2f, 0.6f, 3.2f), Vector3.one * 1.0f, Mat("L2Demo_White", new Color(0.85f, 0.85f, 0.85f), 0f, 0.3f));

            var hill = Mat("L2Demo_Hills", new Color(0.12f, 0.15f, 0.12f), 0f, 0.1f);
            var rng = new System.Random(42);
            for (int i = 0; i < 10; i++)
            {
                float a = (i / 10f + (float)rng.NextDouble() * 0.05f) * Mathf.PI * 2f;
                float d = 420f + (float)rng.NextDouble() * 380f;
                float w = 220f + (float)rng.NextDouble() * 220f;
                float h = 50f + (float)rng.NextDouble() * 90f;
                var pos = new Vector3(Mathf.Sin(a) * d, -h * 0.25f, Mathf.Cos(a) * d);
                var hl = Prim(PrimitiveType.Sphere, "Distant Hill " + (i + 1), env, pos, new Vector3(w, h, w * 0.7f), hill);
                hl.transform.rotation = Quaternion.Euler(0f, a * Mathf.Rad2Deg, 0f);
                hl.isStatic = true;
            }

            tod.Apply();
        }

        static void Stretch(RectTransform rt, float inset)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(inset, inset);
            rt.offsetMax = new Vector2(-inset, -inset);
        }

        static GameObject Prim(PrimitiveType type, string name, GameObject parent, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent.transform, false);
            go.transform.position = pos;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            if (type == PrimitiveType.Sphere && scale.x > 50f)
            {
                Object.DestroyImmediate(go.GetComponent<Collider>()); // distant scenery needs no collider
                r.shadowCastingMode = ShadowCastingMode.Off;
            }
            return go;
        }

        static Material Mat(string name, Color color, float metallic, float smoothness)
        {
            SkyWeatherMenu.EnsureFolderPath(MaterialFolder);
            string path = $"{MaterialFolder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        static void AddToBuildSettings(string path)
        {
            var scenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            if (scenes.Exists(s => s.path == path)) return;
            scenes.Insert(0, new EditorBuildSettingsScene(path, true)); // first = the scene a Quest build starts with
            EditorBuildSettings.scenes = scenes.ToArray();
        }
    }
}
