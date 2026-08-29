using UnityEngine;
using UnityEngine.UI;

namespace LightingGuidelines
{
    /// <summary>One key/value row in the selected step's parameter panel.</summary>
    public class LightingGuidelinesParameterRow : MonoBehaviour
    {
        [SerializeField] private Text _keyText;
        [SerializeField] private Text _valueText;

        public void Bind(string key, string value)
        {
            EnsureReferences();
            if (_keyText != null) _keyText.text = key;
            if (_valueText != null) _valueText.text = value;
        }

        private void EnsureReferences()
        {
            if (_keyText != null && _valueText != null) return;

            var texts = GetComponentsInChildren<Text>(true);
            if (_keyText == null && texts.Length > 0) _keyText = texts[0];
            if (_valueText == null && texts.Length > 1) _valueText = texts[1];
        }
    }
}
