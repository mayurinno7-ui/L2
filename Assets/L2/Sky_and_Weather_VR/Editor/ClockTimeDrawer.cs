using UnityEditor;
using UnityEngine;

namespace L2.SkyWeatherVR.Editor
{
    [CustomPropertyDrawer(typeof(ClockTimeAttribute))]
    public class ClockTimeDrawer : PropertyDrawer
    {
        const float FieldWidth = 52f;
        const float Gap = 4f;

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            if (property.propertyType != SerializedPropertyType.Float)
            {
                EditorGUI.LabelField(position, label.text, "Use [ClockTime] with float.");
                return;
            }

            using (new EditorGUI.PropertyScope(position, label, property))
            {
                Rect content = EditorGUI.PrefixLabel(position, label);
                var sliderRect = new Rect(content.x, content.y, content.width - FieldWidth - Gap, content.height);
                var fieldRect = new Rect(sliderRect.xMax + Gap, content.y, FieldWidth, content.height);

                int indent = EditorGUI.indentLevel;
                EditorGUI.indentLevel = 0;

                float hours = property.floatValue;

                EditorGUI.BeginChangeCheck();
                float slid = GUI.HorizontalSlider(sliderRect, hours, 0f, 24f);
                if (EditorGUI.EndChangeCheck())
                    property.floatValue = Mathf.Round(slid * 60f) / 60f; // snap to whole minutes

                EditorGUI.BeginChangeCheck();
                string text = EditorGUI.DelayedTextField(fieldRect, ClockTimeAttribute.Format(property.floatValue));
                if (EditorGUI.EndChangeCheck() && ClockTimeAttribute.TryParse(text, out float parsed))
                    property.floatValue = parsed;

                EditorGUI.indentLevel = indent;
            }
        }
    }
}
