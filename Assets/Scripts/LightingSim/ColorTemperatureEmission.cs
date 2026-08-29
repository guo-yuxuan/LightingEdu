using System;
using System.Collections.Generic;
using UnityEngine;

namespace LightingSim
{
    /// <summary>
    /// Makes "simulated light source" meshes (bulb, tube, lamp shade) glow like a real
    /// light of a given correlated color temperature. Converts a Kelvin value to the
    /// blackbody color — the same mapping Unity applies to Light.colorTemperature — and
    /// drives the material's HDR emission with it, updating live as the value changes.
    ///
    /// Usage: add to the lamp model root, leave the renderer list empty to affect all
    /// child renderers, and use the material name filter to restrict the glow to the
    /// bulb material (e.g. "Bulb"). Call <see cref="SetColorTemperature"/> from UI or code.
    ///
    /// In play mode the affected material slots are instanced per renderer, so each lamp
    /// can show its own temperature (and stay SRP Batcher compatible). In edit mode the
    /// emission is previewed non-destructively with MaterialPropertyBlocks; tick the
    /// material's Emission checkbox to see the preview (at runtime the emission keyword
    /// is enabled automatically).
    /// </summary>
    [ExecuteAlways]
    public class ColorTemperatureEmission : MonoBehaviour
    {
        public const float MinKelvin = 1000f;
        public const float MaxKelvin = 20000f;

        [Header("Color Temperature")]
        [Tooltip("Correlated color temperature in Kelvin: ~1850 candle, 2700 warm bulb, 4000 cool white, 5600 daylight, 6500 overcast sky, 10000+ clear blue sky.")]
        [SerializeField, Range(MinKelvin, MaxKelvin)] private float _colorTemperature = 2700f;

        [Tooltip("HDR emission multiplier. With HDR + Bloom enabled, values above 1 produce a glow halo; without HDR they wash toward white like an overexposed bulb.")]
        [SerializeField, Min(0f)] private float _emissionIntensity = 2f;

        [Tooltip("Relative brightness over Kelvin (x = Kelvin, y = multiplier). Keep flat at 1 for constant brightness, or shape it (e.g. dim the warm end) for realism.")]
        [SerializeField] private AnimationCurve _intensityOverTemperature = AnimationCurve.Constant(MinKelvin, MaxKelvin, 1f);

        [Header("Glowing Surfaces")]
        [Tooltip("Renderers containing the glowing material. Leave empty to use every renderer on this object and its children.")]
        [SerializeField] private List<Renderer> _renderers = new List<Renderer>();

        [Tooltip("Only material slots whose material name contains this text (case-insensitive) glow, e.g. \"Bulb\". Empty affects every slot that has the emission property.")]
        [SerializeField] private string _materialNameFilter = "";

        [Header("Shader Bindings (URP Lit defaults)")]
        [SerializeField] private string _emissionColorProperty = "_EmissionColor";
        [SerializeField] private string _emissionKeyword = "_EMISSION";

        [Header("Optional Linked Lights")]
        [Tooltip("Real Lights kept at the same color temperature so the lamp actually illuminates the scene to match its glow. Intensity is left untouched.")]
        [SerializeField] private List<Light> _linkedLights = new List<Light>();

        private readonly List<Material> _runtimeMaterials = new List<Material>();
        private readonly List<(Renderer renderer, Material[] originals)> _restore = new List<(Renderer, Material[])>();
        private MaterialPropertyBlock _previewBlock;
        private bool _runtimeMaterialsReady;
        private bool _warnedMissingKeyword;
        private int _emissionColorId = -1;

        /// <summary>Current color temperature in Kelvin. Setting it updates the materials immediately.</summary>
        public float ColorTemperature
        {
            get => _colorTemperature;
            set => SetColorTemperature(value);
        }

        /// <summary>HDR emission multiplier. Setting it updates the materials immediately.</summary>
        public float EmissionIntensity
        {
            get => _emissionIntensity;
            set
            {
                _emissionIntensity = Mathf.Max(0f, value);
                Apply();
            }
        }

        /// <summary>Linear-space blackbody color for the current temperature, without intensity.</summary>
        public Color EmissionColor => KelvinToColor(_colorTemperature);

        /// <summary>sRGB version of the current color, suitable for tinting UI graphics.</summary>
        public Color DisplayColor => EmissionColor.gamma;

        /// <summary>
        /// Linear RGB of an ideal blackbody radiator at the given temperature, normalized so
        /// the brightest channel is 1. Identical to Unity's Light.colorTemperature mapping.
        /// </summary>
        public static Color KelvinToColor(float kelvin) =>
            Mathf.CorrelatedColorTemperatureToRGB(Mathf.Clamp(kelvin, MinKelvin, MaxKelvin));

        /// <summary>Sets the color temperature in Kelvin and refreshes emission and linked lights.</summary>
        public void SetColorTemperature(float kelvin)
        {
            _colorTemperature = Mathf.Clamp(kelvin, MinKelvin, MaxKelvin);
            Apply();
        }

        /// <summary>Re-scans renderers and material slots. Call after spawning or swapping lamp models at runtime.</summary>
        public void RefreshTargets()
        {
            if (Application.isPlaying)
            {
                TearDownRuntimeMaterials();
                EnsureRuntimeMaterials();
            }
            Apply();
        }

        private void OnEnable()
        {
            _emissionColorId = Shader.PropertyToID(_emissionColorProperty);
            _warnedMissingKeyword = false;
            if (Application.isPlaying)
                EnsureRuntimeMaterials();
            Apply();
        }

        private void OnDisable()
        {
            if (!Application.isPlaying)
                ClearEditorPreview();
        }

        private void OnDestroy()
        {
            if (Application.isPlaying)
                TearDownRuntimeMaterials();
        }

        private void OnValidate()
        {
            _emissionColorId = Shader.PropertyToID(_emissionColorProperty);
            if (isActiveAndEnabled)
                Apply();
        }

        private void Apply()
        {
            Color emission = EmissionColor * CurrentIntensity();
            emission.a = 1f;

            if (Application.isPlaying)
            {
                if (_runtimeMaterialsReady)
                {
                    foreach (var material in _runtimeMaterials)
                    {
                        if (material != null)
                            material.SetColor(_emissionColorId, emission);
                    }
                }
            }
            else
            {
                ApplyEditorPreview(emission);
            }

            foreach (var light in _linkedLights)
            {
                if (light == null) continue;
                light.useColorTemperature = true;
                light.colorTemperature = _colorTemperature;
            }
        }

        private float CurrentIntensity()
        {
            float curve = _intensityOverTemperature != null && _intensityOverTemperature.length > 0
                ? Mathf.Max(0f, _intensityOverTemperature.Evaluate(_colorTemperature))
                : 1f;
            return _emissionIntensity * curve;
        }

        private void EnsureRuntimeMaterials()
        {
            if (_runtimeMaterialsReady) return;
            _runtimeMaterialsReady = true;

            // Editor-only property blocks would override the runtime instances when
            // "Enter Play Mode Options" skips the scene reload, so drop them first.
            ClearEditorPreview();

            foreach (var renderer in TargetRenderers())
            {
                if (renderer == null) continue;

                var materials = renderer.sharedMaterials;
                Material[] originals = null;

                for (int i = 0; i < materials.Length; i++)
                {
                    if (!IsEmissiveSlot(materials[i])) continue;

                    originals ??= (Material[])materials.Clone();
                    var instance = new Material(materials[i]) { name = materials[i].name + " (ColorTemp)" };
                    instance.EnableKeyword(_emissionKeyword);
                    instance.globalIlluminationFlags &= ~MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                    materials[i] = instance;
                    _runtimeMaterials.Add(instance);
                }

                if (originals != null)
                {
                    renderer.sharedMaterials = materials;
                    _restore.Add((renderer, originals));
                }
            }

            if (_runtimeMaterials.Count == 0)
                Debug.LogWarning($"[{nameof(ColorTemperatureEmission)}] No material slot under '{name}' matches " +
                                 $"filter '{_materialNameFilter}' with property '{_emissionColorProperty}'.", this);
        }

        private void TearDownRuntimeMaterials()
        {
            foreach (var (renderer, originals) in _restore)
            {
                if (renderer != null)
                    renderer.sharedMaterials = originals;
            }
            foreach (var material in _runtimeMaterials)
            {
                if (material != null)
                    Destroy(material);
            }
            _restore.Clear();
            _runtimeMaterials.Clear();
            _runtimeMaterialsReady = false;
        }

        private void ApplyEditorPreview(Color emission)
        {
            _previewBlock ??= new MaterialPropertyBlock();
            _previewBlock.Clear();
            _previewBlock.SetColor(_emissionColorId, emission);

            foreach (var renderer in TargetRenderers())
            {
                if (renderer == null) continue;

                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    if (!IsEmissiveSlot(materials[i])) continue;

                    renderer.SetPropertyBlock(_previewBlock, i);
                    WarnIfKeywordDisabled(materials[i]);
                }
            }
        }

        private void ClearEditorPreview()
        {
            foreach (var renderer in TargetRenderers())
            {
                if (renderer == null) continue;

                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    if (IsEmissiveSlot(materials[i]))
                        renderer.SetPropertyBlock(null, i);
                }
            }
        }

        private void WarnIfKeywordDisabled(Material material)
        {
            if (_warnedMissingKeyword || string.IsNullOrEmpty(_emissionKeyword) || material.IsKeywordEnabled(_emissionKeyword))
                return;

            _warnedMissingKeyword = true;
            Debug.LogWarning($"[{nameof(ColorTemperatureEmission)}] Material '{material.name}' has emission disabled, " +
                             "so the edit-mode preview stays dark. Tick its Emission checkbox to preview; " +
                             "at runtime the keyword is enabled automatically.", material);
        }

        private IEnumerable<Renderer> TargetRenderers()
        {
            if (_renderers != null && _renderers.Count > 0)
                return _renderers;
            return GetComponentsInChildren<Renderer>(true);
        }

        private bool IsEmissiveSlot(Material material)
        {
            if (material == null || !material.HasProperty(_emissionColorId))
                return false;
            return string.IsNullOrEmpty(_materialNameFilter) ||
                   material.name.IndexOf(_materialNameFilter, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
