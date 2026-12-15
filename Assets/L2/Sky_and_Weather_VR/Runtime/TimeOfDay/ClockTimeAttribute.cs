using UnityEngine;

namespace L2.SkyWeatherVR
{
    /// <summary>Shows a float of hours (0-24) in the Inspector as a slider plus an editable "HH:mm" clock field.</summary>
    public class ClockTimeAttribute : PropertyAttribute
    {
        /// <summary>Formats hours (0-24) as "HH:mm", e.g. 12.5 -> "12:30".</summary>
        public static string Format(float hours)
        {
            int totalMinutes = Mathf.RoundToInt(Mathf.Repeat(hours, 24f) * 60f) % (24 * 60);
            return $"{totalMinutes / 60:00}:{totalMinutes % 60:00}";
        }

        /// <summary>Parses "12:30", "12.30", "1230" or "12" into hours. Returns false if the text is not a valid time.</summary>
        public static bool TryParse(string text, out float hours)
        {
            hours = 0f;
            if (string.IsNullOrWhiteSpace(text)) return false;
            text = text.Trim().Replace('.', ':');

            int h, m = 0;
            string[] parts = text.Split(':');
            if (parts.Length == 2)
            {
                if (!int.TryParse(parts[0], out h) || !int.TryParse(parts[1], out m)) return false;
            }
            else if (parts.Length == 1 && int.TryParse(parts[0], out int raw))
            {
                if (parts[0].Length >= 3) { h = raw / 100; m = raw % 100; } // "1230"
                else h = raw;                                              // "12"
            }
            else return false;

            if (h < 0 || h > 24 || m < 0 || m > 59 || (h == 24 && m > 0)) return false;
            hours = h + m / 60f;
            return true;
        }
    }
}
