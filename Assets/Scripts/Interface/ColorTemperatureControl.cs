using System.Globalization;
using LightingSim;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LightingUI
{
    /// <summary>
    /// Binds UGUI controls to a <see cref="ColorTemperatureEmission"/>: a slider for
    /// scrubbing Kelvin in real time, an optional input field for typing an exact value,
    /// a readout label ("2700 K") and a color swatch previewing the current hue.
    /// Assign only the controls you use; the rest can stay empty. Works on the same
    /// world-space canvases the rest of the app uses with XRI ray interaction.
    /// </summary>
    public class ColorTemperatureControl : MonoBehaviour
    {
        [SerializeField] private ColorTemperatureEmission _target;

        [Header("UI References (all optional)")]
        [SerializeField] private Slider _slider;
        [SerializeField] private TMP_InputField _inputField;
        [SerializeField] private TMP_Text _valueLabel;
        [SerializeField] private Graphic _colorSwatch;

        [Header("Slider Range (applied when the slider still has its default 0-1 range)")]
        [SerializeField] private float _minKelvin = 1500f;
        [SerializeField] private float _maxKelvin = 10000f;

        private void Awake()
        {
            if (_slider != null)
            {
                if (_slider.maxValue < ColorTemperatureEmission.MinKelvin)
                {
                    _slider.minValue = _minKelvin;
                    _slider.maxValue = _maxKelvin;
                    _slider.wholeNumbers = true;
                }
                _slider.onValueChanged.AddListener(SetKelvin);
            }

            if (_inputField != null)
                _inputField.onEndEdit.AddListener(OnInputSubmitted);
        }

        private void Start()
        {
            if (_target != null)
                SyncUI(_target.ColorTemperature);
        }

        private void OnDestroy()
        {
            if (_slider != null) _slider.onValueChanged.RemoveListener(SetKelvin);
            if (_inputField != null) _inputField.onEndEdit.RemoveListener(OnInputSubmitted);
        }

        /// <summary>Applies a Kelvin value to the target and refreshes all widgets.</summary>
        public void SetKelvin(float kelvin)
        {
            if (_target == null) return;
            _target.SetColorTemperature(kelvin);
            SyncUI(_target.ColorTemperature);
        }

        private void OnInputSubmitted(string text)
        {
            if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float kelvin))
                SetKelvin(kelvin);
            else if (_target != null)
                SyncUI(_target.ColorTemperature);   // restore a valid readout after bad input
        }

        private void SyncUI(float kelvin)
        {
            if (_slider != null) _slider.SetValueWithoutNotify(kelvin);
            if (_inputField != null) _inputField.SetTextWithoutNotify(Mathf.RoundToInt(kelvin).ToString());
            if (_valueLabel != null) _valueLabel.text = $"{Mathf.RoundToInt(kelvin)} K";

            if (_colorSwatch != null && _target != null)
            {
                Color color = _target.DisplayColor;
                color.a = _colorSwatch.color.a;
                _colorSwatch.color = color;
            }
        }
    }
}
