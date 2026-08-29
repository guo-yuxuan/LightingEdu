using UnityEngine;
using UnityEngine.UI;

namespace LightingUI
{
    /// <summary>
    /// Turns a regular UGUI Image into a scalable rounded rectangle without
    /// requiring an imported sprite. Add this component beside an Image and set
    /// Corner Radius in Canvas units. The original Image settings are restored
    /// when the component is disabled or removed.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Image))]
    [AddComponentMenu("Lighting UI/Rounded Panel Image")]
    public sealed class RoundedPanelImage : MonoBehaviour
    {
        private const int TextureSize = 64;
        private const float TextureCornerRadius = 30f;

        [Header("Rounded Corners")]
        [Tooltip("Corner radius in Canvas units. The effective value is automatically limited to half of the panel's shortest side.")]
        [Min(0f)]
        [SerializeField] private float _cornerRadius = 24f;

        [Tooltip("Keep a one-pixel soft edge on the generated corner for smoother antialiasing.")]
        [SerializeField] private bool _softEdge = true;

        private Image _image;
        private Sprite _originalSprite;
        private Image.Type _originalType;
        private bool _originalPreserveAspect;
        private bool _originalFillCenter;
        private float _originalPixelsPerUnitMultiplier;
        private Texture2D _generatedTexture;
        private Sprite _generatedSprite;
        private float _appliedRadius = -1f;
        private bool _originalCaptured;

        /// <summary>Corner radius in Canvas units.</summary>
        public float CornerRadius
        {
            get => _cornerRadius;
            set
            {
                _cornerRadius = Mathf.Max(0f, value);
                ApplyRoundedCorners(force: true);
            }
        }

        private void OnEnable()
        {
            ResolveImage();
            CaptureOriginalSettings();
            ApplyRoundedCorners(force: true);
        }

        private void OnValidate()
        {
            _cornerRadius = Mathf.Max(0f, _cornerRadius);
            if (isActiveAndEnabled)
                ApplyRoundedCorners(force: true);
        }

        private void OnRectTransformDimensionsChange()
        {
            if (isActiveAndEnabled)
                ApplyRoundedCorners(force: false);
        }

        [ContextMenu("刷新圆角")]
        public void RefreshRoundedCorners()
        {
            ApplyRoundedCorners(force: true);
        }

        private void ApplyRoundedCorners(bool force)
        {
            ResolveImage();
            if (_image == null) return;

            CaptureOriginalSettings();
            float radius = EffectiveRadius();
            if (radius <= 0.01f)
            {
                RestoreOriginalSettings();
                ReleaseGeneratedAssets();
                return;
            }

            if (!force && _generatedSprite != null && Mathf.Approximately(radius, _appliedRadius))
                return;

            ReleaseGeneratedAssets();
            CreateRoundedSprite(radius);

            _image.sprite = _generatedSprite;
            _image.type = Image.Type.Sliced;
            _image.preserveAspect = false;
            _image.fillCenter = true;
            _image.pixelsPerUnitMultiplier = 1f;
            _appliedRadius = radius;
            _image.SetVerticesDirty();
        }

        private float EffectiveRadius()
        {
            if (!(_image.transform is RectTransform rectTransform))
                return _cornerRadius;

            Rect rect = rectTransform.rect;
            float maximum = Mathf.Max(0f, Mathf.Min(Mathf.Abs(rect.width), Mathf.Abs(rect.height)) * 0.5f);
            return Mathf.Min(_cornerRadius, maximum);
        }

        private void CreateRoundedSprite(float canvasRadius)
        {
            var pixels = new Color32[TextureSize * TextureSize];
            float feather = _softEdge ? 0.75f : 0f;

            for (int y = 0; y < TextureSize; y++)
            {
                for (int x = 0; x < TextureSize; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;
                    float closestX = Mathf.Clamp(px, TextureCornerRadius, TextureSize - TextureCornerRadius);
                    float closestY = Mathf.Clamp(py, TextureCornerRadius, TextureSize - TextureCornerRadius);
                    float dx = px - closestX;
                    float dy = py - closestY;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = feather > 0f
                        ? Mathf.Clamp01((TextureCornerRadius + feather - distance) / (feather * 2f))
                        : (distance <= TextureCornerRadius ? 1f : 0f);
                    pixels[y * TextureSize + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            _generatedTexture = new Texture2D(TextureSize, TextureSize, TextureFormat.RGBA32, false, true)
            {
                name = $"Rounded Panel r={canvasRadius:0.##}",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            _generatedTexture.SetPixels32(pixels);
            _generatedTexture.Apply(false, true);

            // Border / pixels-per-unit = the requested radius in Canvas units.
            float pixelsPerUnit = TextureCornerRadius / Mathf.Max(0.01f, canvasRadius);
            _generatedSprite = Sprite.Create(
                _generatedTexture,
                new Rect(0f, 0f, TextureSize, TextureSize),
                new Vector2(0.5f, 0.5f),
                pixelsPerUnit,
                0,
                SpriteMeshType.FullRect,
                new Vector4(TextureCornerRadius, TextureCornerRadius, TextureCornerRadius, TextureCornerRadius));
            _generatedSprite.name = _generatedTexture.name;
            _generatedSprite.hideFlags = HideFlags.HideAndDontSave;
        }

        private void ResolveImage()
        {
            if (_image == null)
                _image = GetComponent<Image>();
        }

        private void CaptureOriginalSettings()
        {
            if (_originalCaptured || _image == null) return;

            _originalSprite = _image.sprite;
            _originalType = _image.type;
            _originalPreserveAspect = _image.preserveAspect;
            _originalFillCenter = _image.fillCenter;
            _originalPixelsPerUnitMultiplier = _image.pixelsPerUnitMultiplier;
            _originalCaptured = true;
        }

        private void RestoreOriginalSettings()
        {
            if (!_originalCaptured || _image == null) return;

            _image.sprite = _originalSprite;
            _image.type = _originalType;
            _image.preserveAspect = _originalPreserveAspect;
            _image.fillCenter = _originalFillCenter;
            _image.pixelsPerUnitMultiplier = _originalPixelsPerUnitMultiplier;
            _image.SetVerticesDirty();
        }

        private void OnDisable()
        {
            RestoreOriginalSettings();
            ReleaseGeneratedAssets();
        }

        private void OnDestroy()
        {
            RestoreOriginalSettings();
            ReleaseGeneratedAssets();
        }

        private void ReleaseGeneratedAssets()
        {
            if (_generatedSprite != null)
                DestroyGeneratedObject(_generatedSprite);
            if (_generatedTexture != null)
                DestroyGeneratedObject(_generatedTexture);

            _generatedSprite = null;
            _generatedTexture = null;
            _appliedRadius = -1f;
        }

        private static void DestroyGeneratedObject(Object value)
        {
            if (value == null) return;

#if UNITY_EDITOR
            if (!Application.isPlaying)
                DestroyImmediate(value);
            else
#endif
                Destroy(value);
        }
    }
}
