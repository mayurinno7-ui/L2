using UnityEditor;
using UnityEngine;

namespace L2.SkyWeatherVR.Editor
{
    [CustomEditor(typeof(TimeOfDayController))]
    public class TimeOfDayControllerEditor : UnityEditor.Editor
    {
        static readonly (string label, float hour)[] Presets =
        {
            ("Night", 0f), ("Dawn", 5.6f), ("Sunrise", 6.3f), ("Morning", 9f),
            ("Noon", 12f), ("Golden", 17.2f), ("Sunset", 17.9f), ("Dusk", 18.6f),
        };

        public override void OnInspectorGUI()
        {
            var controller = (TimeOfDayController)target;
            var timeProp = serializedObject.FindProperty("timeOfDay");

            serializedObject.Update();
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(
                    $"{ClockTimeAttribute.Format(timeProp.floatValue)}   (sun {controller.SunElevation:0.0}°)",
                    EditorStyles.boldLabel);
                EditorGUILayout.PropertyField(timeProp);

                for (int row = 0; row < 2; row++)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        for (int i = row * 4; i < row * 4 + 4; i++)
                            if (GUILayout.Button(Presets[i].label, EditorStyles.miniButton))
                                timeProp.floatValue = Presets[i].hour;
                    }
                }
            }
            EditorGUILayout.Space();
            // Time is drawn in the box above, so leave it out here.
            DrawPropertiesExcluding(serializedObject, "m_Script", "timeOfDay");
            serializedObject.ApplyModifiedProperties();

            if (controller.profile == null)
                EditorGUILayout.HelpBox("Assign a Sky Profile (Create > L2 > Sky & Weather VR > Sky Profile).", MessageType.Warning);
            if (controller.mainLight == null)
                EditorGUILayout.HelpBox("Assign a Directional Light to drive the sun and moon.", MessageType.Info);
            else if (controller.mainLight.type != LightType.Directional)
                EditorGUILayout.HelpBox("Main Light should be a Directional light.", MessageType.Warning);
            if (controller.skyMaterial != null && RenderSettings.skybox != controller.skyMaterial)
                EditorGUILayout.HelpBox("The scene skybox (Lighting window) is not this controller's Sky Material.", MessageType.Info);
        }
    }
}
