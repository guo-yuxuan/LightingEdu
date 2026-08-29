using UnityEngine;

namespace SpatialGuidance.Models
{
    public enum PlacementDepthMode
    {
        Surface,
        FreeSpace,
        SurfaceOffset,
    }

    public enum PlacementGuidanceDisplayMode
    {
        DetailedLight,
        CompactPlacement,
    }

    /// <summary>Validated parameters received from show_light_placement.</summary>
    public sealed class LightPlacementSuggestion
    {
        public string CaptureId;
        public float ImageX;
        public float ImageY;
        public PlacementDepthMode DepthMode;
        public bool HasDistance;
        public float DistanceMeters;
        public float SurfaceOffsetMeters;
        public string LampType;
        public int ColorTemperatureKelvin;
        public float BrightnessPercent;
        public string ColorHex;
        public string Instruction;
        public float Confidence;
        public PlacementGuidanceDisplayMode DisplayMode;
        public string PlacementDescription;
        public string GuidanceSlot;

        public Color ResolveDisplayColor(out bool estimatedFromKelvin)
        {
            if (!string.IsNullOrWhiteSpace(ColorHex) &&
                ColorUtility.TryParseHtmlString(ColorHex, out Color parsed))
            {
                estimatedFromKelvin = false;
                return parsed;
            }

            estimatedFromKelvin = true;
            return KelvinToRgb(ColorTemperatureKelvin);
        }

        /// <summary>Approximation for UI only; it is not a lamp color calibration.</summary>
        public static Color KelvinToRgb(int kelvin)
        {
            float temperature = Mathf.Clamp(kelvin, 1000, 20000) / 100f;
            float red;
            float green;
            float blue;

            if (temperature <= 66f)
            {
                red = 255f;
                green = 99.4708026f * Mathf.Log(temperature) - 161.119568f;
                blue = temperature <= 19f
                    ? 0f
                    : 138.517731f * Mathf.Log(temperature - 10f) - 305.044793f;
            }
            else
            {
                red = 329.698727f * Mathf.Pow(temperature - 60f, -0.1332047592f);
                green = 288.12217f * Mathf.Pow(temperature - 60f, -0.0755148492f);
                blue = 255f;
            }

            return new Color(
                Mathf.Clamp01(red / 255f),
                Mathf.Clamp01(green / 255f),
                Mathf.Clamp01(blue / 255f),
                1f);
        }
    }
}
