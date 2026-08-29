using OpenAIRealtime.Json;
using OpenAIRealtime.State;
using UnityEngine;

namespace OpenAIRealtime.Extraction.Examples
{
    /// <summary>
    /// Applies the "colorTemperature" (色温, Kelvin) and "brightness" (明度, 0-1) fields
    /// from a <see cref="RealtimeStateStore"/> onto a Unity Light. Lets you SEE the
    /// extraction loop working: speak → extractor updates JSON → the light changes.
    ///
    /// Add it to the GameObject with your Light, assign the store, and it updates
    /// whenever the JSON changes (and once on start).
    /// </summary>
    [RequireComponent(typeof(Light))]
    public class LightStateApplier : MonoBehaviour
    {
        [SerializeField] private RealtimeStateStore _store;

        [Tooltip("Light.intensity used when brightness = 1.0.")]
        [SerializeField] private float _maxIntensity = 2f;

        [Header("JSON field names (match your schema)")]
        [SerializeField] private string _colorTemperatureField = "colorTemperature";
        [SerializeField] private string _brightnessField = "brightness";

        private Light _light;

        private void Awake() => _light = GetComponent<Light>();

        private void OnEnable()
        {
            if (_store != null) _store.OnStateChanged += Apply;
        }

        private void OnDisable()
        {
            if (_store != null) _store.OnStateChanged -= Apply;
        }

        private void Start()
        {
            if (_store != null) Apply(_store.State);   // apply the initial JSON values
        }

        private void Apply(JObject state)
        {
            if (state == null || _light == null) return;

            var temp = state[_colorTemperatureField];
            if (temp != null && !(temp is JValue tv && tv.IsNull))
            {
                _light.useColorTemperature = true;     // URP/HDRP honor this; built-in tints by color temp
                _light.colorTemperature = Mathf.Clamp((float)temp, 1500f, 20000f);
            }

            var bright = state[_brightnessField];
            if (bright != null && !(bright is JValue bv && bv.IsNull))
            {
                _light.intensity = Mathf.Clamp01((float)bright) * _maxIntensity;
            }
        }
    }
}
