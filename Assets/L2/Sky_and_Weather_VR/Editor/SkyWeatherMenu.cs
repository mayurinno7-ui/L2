using System.IO;
using UnityEditor;
using UnityEngine;

namespace L2.SkyWeatherVR.Editor
{
    public static class SkyWeatherMenu
    {
        const string ShaderName = "L2/Sky & Weather VR/Time Of Day Sky";
        const string ProfileName = "L2_DefaultSkyProfile";
        const string MaterialName = "L2_TimeOfDaySky";

        /// <summary>Root folder of the asset (parent of this Editor folder), wherever the user imported it.</summary>
        static string RootFolder
        {
            get
            {
                string[] guids = AssetDatabase.FindAssets("L2.SkyWeatherVR t:AssemblyDefinitionAsset");
                foreach (string guid in guids)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (Path.GetFileNameWithoutExtension(path) == "L2.SkyWeatherVR")
                        return Path.GetDirectoryName(Path.GetDirectoryName(path)).Replace('\\', '/');
                }
                return "Assets/L2/Sky_and_Weather_VR";
            }
        }

        public static string RootFolderPath => RootFolder;
        public static void EnsureFolderPath(string folder) => EnsureFolder(folder);

        [MenuItem("GameObject/L2/Sky & Weather VR/Time Of Day Sky", false, 10)]
        static void CreateTimeOfDaySky(MenuCommand command)
        {
            var existing = Object.FindFirstObjectByType<TimeOfDayController>();
            if (existing != null)
            {
                Selection.activeObject = existing;
                EditorGUIUtility.PingObject(existing);
                Debug.Log("[L2 Sky] The scene already has a Time Of Day Controller.", existing);
                return;
            }

            var go = new GameObject("L2 Time Of Day Sky");
            Undo.RegisterCreatedObjectUndo(go, "Create Time Of Day Sky");
            GameObjectUtility.SetParentAndAlign(go, command.context as GameObject);
            var controller = go.AddComponent<TimeOfDayController>();
            controller.profile = GetOrCreateDefaultProfile();
            controller.skyMaterial = GetOrCreateSkyMaterial();
            controller.mainLight = FindOrCreateDirectionalLight();

            RenderSettings.skybox = controller.skyMaterial;
            controller.Apply();
            Selection.activeObject = go;
        }

        public static SkyProfile GetOrCreateDefaultProfile()
        {
            string path = $"{RootFolder}/Profiles/{ProfileName}.asset";
            var profile = AssetDatabase.LoadAssetAtPath<SkyProfile>(path);
            if (profile != null) return profile;

            EnsureFolder($"{RootFolder}/Profiles");
            profile = ScriptableObject.CreateInstance<SkyProfile>();
            profile.ApplyDefaults();
            profile.milkyWay = MilkyWayGenerator.GetOrCreate();
            // Prefer NASA's photographic moon map when it is in the package; otherwise the generated one.
            profile.moonTexture = AssetDatabase.LoadAssetAtPath<Texture2D>($"{RootFolder}/Textures/NASA_lroc_color_poles_1k.jpg");
            if (profile.moonTexture == null) profile.moonTexture = MoonTextureGenerator.GetOrCreate();
            AssetDatabase.CreateAsset(profile, path);
            AssetDatabase.SaveAssets();
            return profile;
        }

        public static Material GetOrCreateSkyMaterial()
        {
            string path = $"{RootFolder}/Materials/{MaterialName}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat != null) return mat;

            var shader = Shader.Find(ShaderName);
            if (shader == null)
            {
                Debug.LogError($"[L2 Sky] Shader '{ShaderName}' not found.");
                return null;
            }
            EnsureFolder($"{RootFolder}/Materials");
            mat = new Material(shader) { name = MaterialName };
            mat.EnableKeyword("_L2SKY_STARS");
            mat.EnableKeyword("_L2SKY_MOON");
            mat.EnableKeyword("_L2SKY_DITHER");
            mat.EnableKeyword("_L2SKY_CLOUDS");
            AssetDatabase.CreateAsset(mat, path);
            AssetDatabase.SaveAssets();
            return mat;
        }

        [MenuItem("GameObject/L2/Sky & Weather VR/Cloud Layer", false, 11)]
        static void CreateCloudLayer(MenuCommand command)
        {
            var existing = Object.FindFirstObjectByType<CloudLayer>();
            if (existing != null)
            {
                Selection.activeObject = existing;
                Debug.Log("[L2 Sky] The scene already has a Cloud Layer.", existing);
                return;
            }

            // Put it next to the Time Of Day Controller when there is one.
            var tod = Object.FindFirstObjectByType<TimeOfDayController>();
            GameObject go;
            if (tod != null) go = tod.gameObject;
            else
            {
                go = new GameObject("L2 Cloud Layer");
                Undo.RegisterCreatedObjectUndo(go, "Create Cloud Layer");
                GameObjectUtility.SetParentAndAlign(go, command.context as GameObject);
            }

            var layer = Undo.AddComponent<CloudLayer>(go);
            SetupCloudLayer(layer);

            var sky = GetOrCreateSkyMaterial();
            if (sky != null && !sky.IsKeywordEnabled("_L2SKY_CLOUDS"))
            {
                Undo.RecordObject(sky, "Enable sky clouds");
                sky.SetFloat("_L2SkyClouds", 1f);
                sky.EnableKeyword("_L2SKY_CLOUDS");
            }
            Selection.activeObject = go;
        }

        public static void SetupCloudLayer(CloudLayer layer)
        {
            layer.profile = GetOrCreateDefaultCloudProfile();
            layer.noise = GetOrCreateCloudNoise();
            var so = new SerializedObject(layer);
            so.FindProperty("mapShader").objectReferenceValue = Shader.Find("Hidden/L2/Sky & Weather VR/Cloud Map");
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        public static CloudProfile GetOrCreateDefaultCloudProfile()
        {
            string path = $"{RootFolder}/Profiles/L2_CloudProfile_FairWeather.asset";
            var profile = AssetDatabase.LoadAssetAtPath<CloudProfile>(path);
            if (profile != null) return profile;
            EnsureFolder($"{RootFolder}/Profiles");
            profile = ScriptableObject.CreateInstance<CloudProfile>();
            AssetDatabase.CreateAsset(profile, path);
            AssetDatabase.SaveAssets();
            return profile;
        }

        static string NoisePath => $"{RootFolder}/Textures/L2_CloudNoise3D.asset";

        public static Texture3D GetOrCreateCloudNoise()
        {
            var tex = AssetDatabase.LoadAssetAtPath<Texture3D>(NoisePath);
            return tex != null ? tex : RegenerateCloudNoise();
        }

        [MenuItem("Tools/L2/Sky & Weather VR/Regenerate Cloud Noise")]
        public static Texture3D RegenerateCloudNoise()
        {
            EditorUtility.DisplayProgressBar("L2 Sky & Weather VR", "Generating 3D cloud noise...", 0.5f);
            try
            {
                var generated = CloudNoiseGenerator.Generate();
                var existing = AssetDatabase.LoadAssetAtPath<Texture3D>(NoisePath);
                if (existing != null)
                {
                    // Keep the asset (and its GUID / references), replace the contents.
                    EditorUtility.CopySerialized(generated, existing);
                    Object.DestroyImmediate(generated);
                    EditorUtility.SetDirty(existing);
                    AssetDatabase.SaveAssets();
                    return existing;
                }
                EnsureFolder($"{RootFolder}/Textures");
                AssetDatabase.CreateAsset(generated, NoisePath);
                AssetDatabase.SaveAssets();
                return generated;
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        static Light FindOrCreateDirectionalLight()
        {
            if (RenderSettings.sun != null) return RenderSettings.sun;
            foreach (var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l.type == LightType.Directional) return l;

            var go = new GameObject("Sun / Moon Light");
            Undo.RegisterCreatedObjectUndo(go, "Create Directional Light");
            var light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Soft;
            return light;
        }

        static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
