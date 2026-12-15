using UnityEditor;
using UnityEngine;

namespace L2.SkyWeatherVR.Editor
{
    [CustomEditor(typeof(WeatherController))]
    public class WeatherControllerEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var wc = (WeatherController)target;

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var layer = wc.cloudLayer;
                string current = wc.Current != null ? wc.Current.name : (layer != null && layer.profile != null ? layer.profile.name : "-");
                EditorGUILayout.LabelField("Weather: " + current, EditorStyles.boldLabel);
                if (layer != null && layer.IsTransitioning)
                {
                    Rect r = GUILayoutUtility.GetRect(18, 18, "TextField");
                    EditorGUI.ProgressBar(r, layer.TransitionProgress, $"Changing... {layer.TransitionProgress * 100f:0}%");
                    Repaint();
                }
                if (Application.isPlaying && wc.autoCycle)
                    EditorGUILayout.LabelField($"Next change in {wc.TimeUntilNextChange / 60f:0.0} min (game time)");

                EditorGUILayout.Space(2);
                EditorGUILayout.LabelField("Change to (blends over Transition Seconds):", EditorStyles.miniLabel);
                for (int i = 0; i < wc.weathers.Count; i += 3)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        for (int j = i; j < Mathf.Min(i + 3, wc.weathers.Count); j++)
                        {
                            var w = wc.weathers[j];
                            using (new EditorGUI.DisabledScope(w.profile == null || layer == null))
                            {
                                var style = j == wc.CurrentIndex ? EditorStyles.miniButtonMid : EditorStyles.miniButton;
                                if (GUILayout.Button(j == wc.CurrentIndex ? $"[{w.name}]" : w.name, style))
                                    wc.SetWeather(j);
                            }
                        }
                    }
                }
                if (wc.cloudLayer == null)
                    EditorGUILayout.HelpBox("Assign a Cloud Layer.", MessageType.Warning);
            }

            EditorGUILayout.Space();
            DrawDefaultInspector();

            EditorGUILayout.Space();
            if (GUILayout.Button("Fill list with the cloud presets"))
            {
                Undo.RecordObject(wc, "Fill weather presets");
                WeatherSetup.FillWithPresets(wc);
                EditorUtility.SetDirty(wc);
            }
        }
    }

    public static class WeatherSetup
    {
        // Ordered calm -> severe. "Aurora" is a clear sky with northern lights (they only show at night).
        static readonly (string file, string name, float weight, Vector2 minutes, float rain, float lightning, float aurora, float snow)[] Defaults =
        {
            ("L2_Clouds_1_Clear", "Aurora", 0.5f, new Vector2(5f, 12f), 0f, 0f, 1f, 0f),
            ("L2_Clouds_1_Clear", "Clear", 1f, new Vector2(5f, 12f), 0f, 0f, 0f, 0f),
            ("L2_Clouds_2_FewThin", "Few", 2f, new Vector2(5f, 12f), 0f, 0f, 0f, 0f),
            ("L2_Clouds_3_Scattered", "Scattered", 3f, new Vector2(5f, 12f), 0f, 0f, 0f, 0f),
            ("L2_Clouds_4_Heavy", "Heavy", 2f, new Vector2(4f, 10f), 0f, 0f, 0f, 0f),
            ("L2_Clouds_5_Rain", "Rain", 1f, new Vector2(3f, 8f), 0.7f, 0f, 0f, 0f),
            ("L2_Clouds_6_Storm", "Storm", 0.5f, new Vector2(2f, 5f), 1f, 4f, 0f, 0f),
            // Last in the list: with Max Steps Per Change = 1 the auto cycle reaches snow only from a storm. Weight 0 keeps
            // it out of the auto cycle entirely (most scenes are not wintry); raise it for a winter scene.
            ("L2_Clouds_7_Snow", "Snow", 0f, new Vector2(4f, 10f), 0f, 0f, 0f, 0.8f),
        };

        public static void FillWithPresets(WeatherController wc)
        {
            string folder = SkyWeatherMenu.RootFolderPath + "/Profiles/CloudPresets";
            if (AssetDatabase.LoadAssetAtPath<CloudProfile>($"{folder}/{Defaults[0].file}.asset") == null)
                CloudPresets.CreateAll();

            wc.weathers.Clear();
            foreach (var d in Defaults)
            {
                wc.weathers.Add(new WeatherController.WeatherState
                {
                    name = d.name,
                    profile = AssetDatabase.LoadAssetAtPath<CloudProfile>($"{folder}/{d.file}.asset"),
                    weight = d.weight,
                    durationMinutes = d.minutes,
                    rainIntensity = d.rain,
                    lightningPerMinute = d.lightning,
                    auroraIntensity = d.aurora,
                    snowIntensity = d.snow,
                });
            }
            wc.startWeather = wc.weathers.FindIndex(w => w.name == "Scattered");
        }

        /// <summary>Recommended rain / lightning for existing weathers, matched by name (keeps everything else).</summary>
        public static void ApplyEffectDefaults(WeatherController wc)
        {
            foreach (var w in wc.weathers)
                foreach (var d in Defaults)
                    if (string.Equals(w.name, d.name, System.StringComparison.OrdinalIgnoreCase))
                    {
                        w.rainIntensity = d.rain;
                        w.lightningPerMinute = d.lightning;
                        w.auroraIntensity = d.aurora;
                        w.snowIntensity = d.snow;
                    }
        }

        static Material GetOrCreateMaterial(string name, string shaderName)
        {
            string folder = SkyWeatherMenu.RootFolderPath + "/Materials";
            string path = $"{folder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;
            var shader = Shader.Find(shaderName);
            if (shader == null) { Debug.LogError($"[L2 Sky] Shader '{shaderName}' not found."); return null; }
            SkyWeatherMenu.EnsureFolderPath(folder);
            mat = new Material(shader) { name = name };
            AssetDatabase.CreateAsset(mat, path);
            AssetDatabase.SaveAssets();
            return mat;
        }

        /// <summary>Adds Rain + Lightning effects next to the Cloud Layer and wires them to the Weather Controller.</summary>
        public static void EnsureRainAndLightning(GameObject go)
        {
            var rain = go.GetComponent<RainEffect>();
            if (rain == null)
            {
                rain = Undo.AddComponent<RainEffect>(go);
                rain.material = GetOrCreateMaterial("L2_Rain", "L2/Sky & Weather VR/Rain");
            }
            var lightning = go.GetComponent<LightningEffect>();
            if (lightning == null)
            {
                lightning = Undo.AddComponent<LightningEffect>(go);
                lightning.boltMaterial = GetOrCreateMaterial("L2_LightningBolt", "L2/Sky & Weather VR/Lightning Bolt");
            }
            var wc = go.GetComponent<WeatherController>();
            if (wc != null)
            {
                Undo.RecordObject(wc, "Wire rain and lightning");
                wc.rain = rain;
                wc.lightning = lightning;
                ApplyEffectDefaults(wc);
                EditorUtility.SetDirty(wc);
            }
        }

        /// <summary>Adds a Snow Effect next to the Cloud Layer and a "Snow" weather to the Weather Controller.</summary>
        public static SnowEffect EnsureSnow(GameObject go)
        {
            var snow = go.GetComponent<SnowEffect>();
            if (snow == null)
            {
                snow = Undo.AddComponent<SnowEffect>(go);
                snow.material = GetOrCreateMaterial("L2_Snow", "L2/Sky & Weather VR/Snow");
                var rain = go.GetComponent<RainEffect>();
                if (rain != null) snow.target = rain.target;
            }
            var wc = go.GetComponent<WeatherController>();
            if (wc == null) return snow;
            Undo.RecordObject(wc, "Add snow weather");
            wc.snow = snow;
            if (!wc.weathers.Exists(w => w.name == "Snow"))
            {
                string path = SkyWeatherMenu.RootFolderPath + "/Profiles/CloudPresets/L2_Clouds_7_Snow.asset";
                if (AssetDatabase.LoadAssetAtPath<CloudProfile>(path) == null) CloudPresets.CreateAll();
                wc.weathers.Add(new WeatherController.WeatherState
                {
                    name = "Snow",
                    profile = AssetDatabase.LoadAssetAtPath<CloudProfile>(path),
                    weight = 0f, // out of the auto cycle unless the scene is wintry
                    durationMinutes = new Vector2(4f, 10f),
                    snowIntensity = 0.8f,
                });
            }
            EditorUtility.SetDirty(wc);
            return snow;
        }

        [MenuItem("GameObject/L2/Sky & Weather VR/Snow", false, 15)]
        static void CreateSnow(MenuCommand command)
        {
            var layer = Object.FindFirstObjectByType<CloudLayer>();
            if (layer == null)
            {
                Debug.LogWarning("[L2 Sky] Add a Cloud Layer first (GameObject > L2 > Sky & Weather VR > Cloud Layer).");
                return;
            }
            EnsureSnow(layer.gameObject);
            Selection.activeObject = layer.gameObject;
        }

        /// <summary>Adds an Aurora Layer next to the Cloud Layer and an "Aurora" weather to the Weather Controller.</summary>
        public static void EnsureAurora(GameObject go)
        {
            var aurora = go.GetComponent<AuroraLayer>();
            if (aurora == null)
            {
                aurora = Undo.AddComponent<AuroraLayer>(go);
                var clouds = go.GetComponent<CloudLayer>();
                aurora.noise = clouds != null && clouds.noise != null ? clouds.noise : SkyWeatherMenu.GetOrCreateCloudNoise();
                var so = new SerializedObject(aurora);
                so.FindProperty("mapShader").objectReferenceValue = Shader.Find("Hidden/L2/Sky & Weather VR/Aurora Map");
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            var wc = go.GetComponent<WeatherController>();
            if (wc == null) return;
            Undo.RecordObject(wc, "Add aurora weather");
            wc.aurora = aurora;
            if (!wc.weathers.Exists(w => w.name == "Aurora"))
            {
                var clear = wc.weathers.Find(w => w.name == "Clear");
                wc.weathers.Insert(0, new WeatherController.WeatherState
                {
                    name = "Aurora",
                    profile = clear != null ? clear.profile
                        : AssetDatabase.LoadAssetAtPath<CloudProfile>(SkyWeatherMenu.RootFolderPath + "/Profiles/CloudPresets/L2_Clouds_1_Clear.asset"),
                    weight = 0.5f,
                    durationMinutes = new Vector2(5f, 12f),
                    auroraIntensity = 1f,
                });
                if (wc.startWeather >= 0) wc.startWeather++;
            }
            EditorUtility.SetDirty(wc);
        }

        [MenuItem("GameObject/L2/Sky & Weather VR/Aurora (Northern Lights)", false, 14)]
        static void CreateAurora(MenuCommand command)
        {
            var layer = Object.FindFirstObjectByType<CloudLayer>();
            GameObject go = layer != null ? layer.gameObject : Object.FindFirstObjectByType<TimeOfDayController>()?.gameObject;
            if (go == null)
            {
                Debug.LogWarning("[L2 Sky] Add a Time Of Day Sky first (GameObject > L2 > Sky & Weather VR).");
                return;
            }
            EnsureAurora(go);
            Selection.activeObject = go;
        }

        [MenuItem("GameObject/L2/Sky & Weather VR/Rain and Lightning", false, 13)]
        static void CreateRainAndLightning(MenuCommand command)
        {
            var layer = Object.FindFirstObjectByType<CloudLayer>();
            if (layer == null)
            {
                Debug.LogWarning("[L2 Sky] Add a Cloud Layer first (GameObject > L2 > Sky & Weather VR > Cloud Layer).");
                return;
            }
            EnsureRainAndLightning(layer.gameObject);
            Selection.activeObject = layer.gameObject;
        }

        [MenuItem("GameObject/L2/Sky & Weather VR/Weather Controller", false, 12)]
        static void CreateWeatherController(MenuCommand command)
        {
            var layer = Object.FindFirstObjectByType<CloudLayer>();
            if (layer == null)
            {
                Debug.LogWarning("[L2 Sky] Add a Cloud Layer first (GameObject > L2 > Sky & Weather VR > Cloud Layer).");
                return;
            }
            var wc = layer.GetComponent<WeatherController>();
            if (wc == null)
            {
                wc = Undo.AddComponent<WeatherController>(layer.gameObject);
                wc.cloudLayer = layer;
                FillWithPresets(wc);
            }
            EnsureRainAndLightning(layer.gameObject);
            EnsureAurora(layer.gameObject);
            EnsureSnow(layer.gameObject);
            Selection.activeObject = wc.gameObject;
        }
    }

    [CustomEditor(typeof(LightningEffect))]
    public class LightningEffectEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                var le = (LightningEffect)target;
                if (GUILayout.Button("Strike (bolt)")) le.Strike(Random.Range(0f, 360f), Mathf.Lerp(le.distance.x, le.distance.y, 0.3f), true);
                if (GUILayout.Button("Flash in clouds")) le.Strike(Random.Range(0f, 360f), Mathf.Lerp(le.distance.x, le.distance.y, 0.3f), false);
            }
            if (!Application.isPlaying)
                EditorGUILayout.HelpBox("Random strikes only run in Play mode; the buttons work in the Scene view too.", MessageType.None);
        }
    }
}
