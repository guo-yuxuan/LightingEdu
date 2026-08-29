using SpatialGuidance.Models;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace SpatialGuidance.UI
{
    /// <summary>
    /// World-space view for one placement suggestion. When no authored prefab is
    /// supplied, it creates the target, leader and card at runtime. The arrow can
    /// be restored later with the serialized appearance toggle.
    /// </summary>
    public sealed class LightPlacementGuidanceView : MonoBehaviour
    {
        private static readonly Color AutomaticColor = new Color(0.22f, 0.74f, 0.98f, 1f);
        private static readonly Color PanelBaseColor = new Color(0.018f, 0.065f, 0.12f, 0.94f);
        private static TMP_FontAsset s_runtimeUiFont;

        [SerializeField] private TMP_FontAsset _uiFont;
        [SerializeField] private Font _uiFontSource;
        [SerializeField] private bool _showArrow;

        private string _fallbackTitle = "灯光放置建议";
        private string _colorTemperatureLabel = "色温";
        private string _brightnessLabel = "亮度";
        private string _estimatedColorText = "示意色";
        private string _fallbackInstruction = "按当前步骤完成灯具朝向与高度调整";
        private string _confirmationText = "AI 推荐位置 · B / X 键取消";
        private string _compactFallbackText = "请按标记位置摆放设备";
        private float _panelDistance = 0.40f;
        private float _panelHeight = 0.20f;
        private Vector2 _panelScreenOffset;

        private Transform _targetPoint;
        private Transform _pulseRing;
        private Transform _arrowPivot;
        private Transform _arrowShaft;
        private Transform _arrowHead;
        private Transform _panel;
        private LineRenderer _leaderLine;
        private Renderer _coreRenderer;
        private Renderer _arrowShaftRenderer;
        private Renderer _arrowHeadRenderer;
        private Image _panelBackground;
        private Outline _panelOutline;
        private Image _colorSwatch;
        private TMP_Text _titleText;
        private TMP_Text _colorTemperatureText;
        private TMP_Text _brightnessText;
        private TMP_Text _instructionText;
        private TMP_Text _confirmationHint;
        private Material _guidanceMaterial;
        private Material _lineMaterial;
        private UnityEngine.Camera _viewerCamera;
        private float _pulseAmount = 0.1f;
        private bool _built;

        public void Initialize(
            LightPlacementSuggestion suggestion,
            Vector3 worldPosition)
        {
            EnsureBuilt();
            _viewerCamera = UnityEngine.Camera.main;
            _panel.GetComponent<WorldSpaceBillboard>()?.SetViewer(_viewerCamera);

            Color guidanceColor = AutomaticColor;
            if (suggestion.DisplayMode == PlacementGuidanceDisplayMode.CompactPlacement)
            {
                guidanceColor = suggestion.ResolveDisplayColor(out _);
                ConfigureCompactPlacement(suggestion);
            }
            else
            {
                ConfigureDetailedLight(suggestion);
            }

            SetTargetPosition(worldPosition);
            _pulseAmount = 0.1f;
            ApplyGuidanceColor(guidanceColor);
        }

        /// <summary>Uses English copy for the runtime-built guidance card.</summary>
        public void UseEnglishLocalization()
        {
            _fallbackTitle = "Light Placement Guidance";
            _colorTemperatureLabel = "Color temperature";
            _brightnessLabel = "Output";
            _estimatedColorText = "illustrative color";
            _fallbackInstruction = "Adjust the fixture direction and height for the current step.";
            _confirmationText = "Offline placement guide";
            _compactFallbackText = "Place the equipment at the marked position.";
        }

        private void ConfigureDetailedLight(LightPlacementSuggestion suggestion)
        {
            SetVisible(_titleText, true);
            SetVisible(_colorTemperatureText, true);
            SetVisible(_brightnessText, true);
            SetVisible(_instructionText, true);
            SetVisible(_confirmationHint, true);
            SetVisible(_colorSwatch, true);

            if (_panel is RectTransform panelRect)
                panelRect.sizeDelta = new Vector2(700f, 430f);

            _titleText.text = string.IsNullOrWhiteSpace(suggestion.LampType)
                ? _fallbackTitle
                : suggestion.LampType;
            bool estimated;
            Color lampColor = suggestion.ResolveDisplayColor(out estimated);
            _colorTemperatureText.text = $"{_colorTemperatureLabel}: {suggestion.ColorTemperatureKelvin} K" +
                                         (estimated ? $"  <size=70%>({_estimatedColorText})</size>" : "");
            _brightnessText.text = $"{_brightnessLabel}: {suggestion.BrightnessPercent:0.#}%";
            _instructionText.text = string.IsNullOrWhiteSpace(suggestion.Instruction)
                ? _fallbackInstruction
                : suggestion.Instruction;
            _colorSwatch.color = lampColor;
            _confirmationHint.text = _confirmationText;

            _instructionText.fontSize = 34f;
            _instructionText.fontStyle = FontStyles.Normal;
            _instructionText.alignment = TextAlignmentOptions.MidlineLeft;
            Stretch(
                _instructionText.rectTransform,
                new Vector2(0f, 0.17f),
                new Vector2(1f, 0.42f),
                new Vector2(28f, 0f),
                new Vector2(-28f, 0f));
        }

        private void ConfigureCompactPlacement(LightPlacementSuggestion suggestion)
        {
            SetVisible(_titleText, false);
            SetVisible(_colorTemperatureText, false);
            SetVisible(_brightnessText, false);
            SetVisible(_confirmationHint, false);
            SetVisible(_colorSwatch, false);
            SetVisible(_instructionText, true);

            if (_panel is RectTransform panelRect)
                panelRect.sizeDelta = new Vector2(700f, 190f);

            _instructionText.text = string.IsNullOrWhiteSpace(suggestion.PlacementDescription)
                ? _compactFallbackText
                : suggestion.PlacementDescription.Trim();
            _instructionText.fontSize = 43f;
            _instructionText.fontStyle = FontStyles.Bold;
            _instructionText.alignment = TextAlignmentOptions.MidlineLeft;
            Stretch(
                _instructionText.rectTransform,
                Vector2.zero,
                Vector2.one,
                new Vector2(30f, 18f),
                new Vector2(-30f, -18f));
        }

        public void SetTargetPosition(Vector3 worldPosition)
        {
            EnsureBuilt();
            transform.position = worldPosition;
            RepositionDecorations();
            UpdateLeaderLine();
        }

        /// <summary>Moves the card toward or away from the target and redraws the leader.</summary>
        public void SetPanelDistance(float distanceMeters)
        {
            _panelDistance = Mathf.Clamp(distanceMeters, 0.18f, 1.25f);
            RepositionDecorations();
            UpdateLeaderLine();
        }

        public float PanelDistance => _panelDistance;

        /// <summary>Moves only the information card in viewer-relative right/up axes.</summary>
        public void MovePanelInView(Vector2 deltaMeters)
        {
            _panelScreenOffset += deltaMeters;
            _panelScreenOffset.x = Mathf.Clamp(_panelScreenOffset.x, -1.5f, 1.5f);
            _panelScreenOffset.y = Mathf.Clamp(_panelScreenOffset.y, -1.5f, 1.5f);
            RepositionDecorations();
            UpdateLeaderLine();
        }

        public Vector2 PanelScreenOffset => _panelScreenOffset;

        private void Update()
        {
            if (!_built) return;
            float pulse = 1f + Mathf.Sin(Time.unscaledTime * 2.2f) * _pulseAmount;
            _pulseRing.localScale = Vector3.one * pulse;
            UpdateLeaderLine();
        }

        private void EnsureBuilt()
        {
            if (_built) return;
            _built = true;
            transform.rotation = Quaternion.identity;

            _guidanceMaterial = CreateUnlitMaterial(AutomaticColor);
            _lineMaterial = CreateUnlitMaterial(AutomaticColor);
            BuildTarget();
            if (_showArrow)
                BuildArrow();
            BuildPanel();
            BuildLeader();
        }

        private void BuildTarget()
        {
            _targetPoint = new GameObject("TargetPoint").transform;
            _targetPoint.SetParent(transform, false);

            GameObject core = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            core.name = "CoreSphere";
            core.transform.SetParent(_targetPoint, false);
            core.transform.localScale = Vector3.one * 0.075f;
            Destroy(core.GetComponent<Collider>());
            _coreRenderer = core.GetComponent<Renderer>();
            _coreRenderer.sharedMaterial = _guidanceMaterial;

            GameObject ring = new GameObject("PulseRing");
            ring.transform.SetParent(_targetPoint, false);
            _pulseRing = ring.transform;
            LineRenderer line = ring.AddComponent<LineRenderer>();
            line.useWorldSpace = false;
            line.loop = true;
            line.positionCount = 48;
            line.widthMultiplier = 0.008f;
            line.sharedMaterial = _lineMaterial;
            for (int i = 0; i < line.positionCount; i++)
            {
                float angle = i * Mathf.PI * 2f / line.positionCount;
                line.SetPosition(i, new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f) * 0.065f);
            }
        }

        private void BuildArrow()
        {
            _arrowPivot = new GameObject("ArrowPivot").transform;
            _arrowPivot.SetParent(transform, false);

            GameObject shaft = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            shaft.name = "ArrowShaft";
            shaft.transform.SetParent(_arrowPivot, false);
            Destroy(shaft.GetComponent<Collider>());
            _arrowShaft = shaft.transform;
            _arrowShaftRenderer = shaft.GetComponent<Renderer>();
            _arrowShaftRenderer.sharedMaterial = _guidanceMaterial;

            GameObject head = new GameObject("ArrowHead", typeof(MeshFilter), typeof(MeshRenderer));
            head.transform.SetParent(_arrowPivot, false);
            head.GetComponent<MeshFilter>().sharedMesh = CreateConeMesh(0.035f, 0.07f, 16);
            _arrowHead = head.transform;
            _arrowHeadRenderer = head.GetComponent<Renderer>();
            _arrowHeadRenderer.sharedMaterial = _guidanceMaterial;
        }

        private void BuildPanel()
        {
            GameObject canvasObject = new GameObject("ParameterCanvas", typeof(RectTransform), typeof(Canvas));
            canvasObject.transform.SetParent(transform, false);
            _panel = canvasObject.transform;
            Canvas canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 50;

            RectTransform canvasRect = canvasObject.GetComponent<RectTransform>();
            canvasRect.sizeDelta = new Vector2(700f, 430f);
            canvasRect.localScale = Vector3.one * 0.0005f;
            canvasObject.AddComponent<WorldSpaceBillboard>();

            GameObject background = CreateUiObject("CardBackground", canvasRect);
            RectTransform backgroundRect = (RectTransform)background.transform;
            Stretch(backgroundRect, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            _panelBackground = background.AddComponent<Image>();
            _panelBackground.color = PanelBaseColor;
            _panelOutline = background.AddComponent<Outline>();
            _panelOutline.effectColor = new Color(
                AutomaticColor.r,
                AutomaticColor.g,
                AutomaticColor.b,
                0.82f);
            _panelOutline.effectDistance = new Vector2(3f, -3f);

            _titleText = CreateText(backgroundRect, "TitleText", 48f, FontStyles.Bold,
                new Vector2(0f, 0.78f), new Vector2(1f, 1f), new Vector2(28f, 4f), new Vector2(-28f, -12f));
            _colorTemperatureText = CreateText(backgroundRect, "ColorTemperatureText", 38f, FontStyles.Normal,
                new Vector2(0f, 0.58f), new Vector2(0.82f, 0.78f), new Vector2(28f, 0f), new Vector2(-8f, 0f));
            _brightnessText = CreateText(backgroundRect, "BrightnessText", 38f, FontStyles.Normal,
                new Vector2(0f, 0.41f), new Vector2(1f, 0.59f), new Vector2(28f, 0f), new Vector2(-28f, 0f));
            _instructionText = CreateText(backgroundRect, "InstructionText", 34f, FontStyles.Normal,
                new Vector2(0f, 0.17f), new Vector2(1f, 0.42f), new Vector2(28f, 0f), new Vector2(-28f, 0f));
            _instructionText.color = new Color(0.86f, 0.94f, 1f, 1f);
            _confirmationHint = CreateText(backgroundRect, "ConfirmationHint", 29f, FontStyles.Normal,
                new Vector2(0f, 0f), new Vector2(1f, 0.18f), new Vector2(28f, 6f), new Vector2(-28f, -4f));

            GameObject swatch = CreateUiObject("ColorSwatch", backgroundRect);
            RectTransform swatchRect = (RectTransform)swatch.transform;
            Stretch(swatchRect, new Vector2(0.84f, 0.61f), new Vector2(0.95f, 0.74f), Vector2.zero, Vector2.zero);
            _colorSwatch = swatch.AddComponent<Image>();
            swatch.AddComponent<Outline>().effectColor = Color.white;
        }

        private void BuildLeader()
        {
            GameObject leader = new GameObject("LeaderLine");
            leader.transform.SetParent(transform, false);
            _leaderLine = leader.AddComponent<LineRenderer>();
            _leaderLine.useWorldSpace = true;
            _leaderLine.positionCount = 2;
            _leaderLine.widthMultiplier = 0.004f;
            _leaderLine.sharedMaterial = _lineMaterial;
        }

        private void RepositionDecorations()
        {
            if (_viewerCamera == null)
                _viewerCamera = UnityEngine.Camera.main;

            Vector3 viewerDirection = _viewerCamera != null
                ? (_viewerCamera.transform.position - transform.position).normalized
                : Vector3.back;
            if (viewerDirection.sqrMagnitude < 0.5f)
                viewerDirection = Vector3.back;

            Vector3 viewerRight = _viewerCamera != null ? _viewerCamera.transform.right : Vector3.right;
            Vector3 viewerUp = _viewerCamera != null ? _viewerCamera.transform.up : Vector3.up;

            if (_arrowPivot != null)
            {
                _arrowPivot.localPosition = viewerDirection * 0.25f + Vector3.up * 0.10f;
                Vector3 arrowDirection = -_arrowPivot.localPosition;
                float arrowLength = Mathf.Max(0.12f, arrowDirection.magnitude);
                _arrowPivot.localRotation = Quaternion.LookRotation(arrowDirection.normalized, Vector3.up);

                const float headLength = 0.07f;
                float shaftLength = Mathf.Max(0.04f, arrowLength - headLength);
                _arrowShaft.localPosition = new Vector3(0f, 0f, shaftLength * 0.5f);
                _arrowShaft.localRotation = Quaternion.Euler(90f, 0f, 0f);
                _arrowShaft.localScale = new Vector3(0.012f, shaftLength * 0.5f, 0.012f);
                _arrowHead.localPosition = new Vector3(0f, 0f, shaftLength);
                _arrowHead.localRotation = Quaternion.identity;
            }

            _panel.position = transform.position +
                              viewerDirection * _panelDistance +
                              viewerRight * _panelScreenOffset.x +
                              viewerUp * (_panelHeight + _panelScreenOffset.y);
        }

        private void UpdateLeaderLine()
        {
            if (_leaderLine == null || _panel == null) return;
            _leaderLine.SetPosition(0, transform.position);
            _leaderLine.SetPosition(1, _panel.position);
        }

        private void ApplyGuidanceColor(Color color)
        {
            if (_guidanceMaterial != null)
            {
                _guidanceMaterial.color = color;
                if (_guidanceMaterial.HasProperty("_BaseColor"))
                    _guidanceMaterial.SetColor("_BaseColor", color);
            }
            if (_lineMaterial != null)
            {
                _lineMaterial.color = color;
                if (_lineMaterial.HasProperty("_BaseColor"))
                    _lineMaterial.SetColor("_BaseColor", color);
            }
            if (_leaderLine != null)
            {
                _leaderLine.startColor = color;
                _leaderLine.endColor = color;
            }
            if (_panelBackground != null)
                _panelBackground.color = Color.Lerp(PanelBaseColor, color, 0.13f);
            if (_panelOutline != null)
                _panelOutline.effectColor = new Color(color.r, color.g, color.b, 0.82f);
            if (_confirmationHint != null)
                _confirmationHint.color = color;
        }

        private TMP_Text CreateText(
            RectTransform parent,
            string name,
            float fontSize,
            FontStyles style,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax)
        {
            GameObject go = CreateUiObject(name, parent);
            RectTransform rect = (RectTransform)go.transform;
            Stretch(rect, anchorMin, anchorMax, offsetMin, offsetMax);
            TextMeshProUGUI text = go.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset uiFont = ResolveUiFont();
            if (uiFont != null)
                text.font = uiFont;
            text.fontSize = fontSize;
            text.fontStyle = style;
            text.color = Color.white;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.raycastTarget = false;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return text;
        }

        private TMP_FontAsset ResolveUiFont()
        {
            if (_uiFont != null)
                return _uiFont;
            if (s_runtimeUiFont != null)
                return s_runtimeUiFont;
            if (_uiFontSource == null)
                return null;

            s_runtimeUiFont = TMP_FontAsset.CreateFontAsset(
                _uiFontSource,
                90,
                9,
                GlyphRenderMode.SDFAA,
                1024,
                1024,
                AtlasPopulationMode.Dynamic,
                true);
            if (s_runtimeUiFont == null)
            {
                Debug.LogError($"[SpatialGuidance] 无法从 {_uiFontSource.name} 创建中文 TMP 字体。", this);
                return null;
            }

            s_runtimeUiFont.name = _uiFontSource.name + " Runtime SDF";
            s_runtimeUiFont.TryAddCharacters(
                "灯光放置建议色温示意亮度按当前步骤完成灯具朝向与高度调整推荐位置键取消",
                out _);
            return s_runtimeUiFont;
        }

        private static GameObject CreateUiObject(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            return go;
        }

        private static void SetVisible(Component component, bool visible)
        {
            if (component != null && component.gameObject.activeSelf != visible)
                component.gameObject.SetActive(visible);
        }

        private static void Stretch(
            RectTransform rect,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax)
        {
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
        }

        private static Material CreateUnlitMaterial(Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ??
                            Shader.Find("Unlit/Color") ??
                            Shader.Find("Sprites/Default");
            Material material = new Material(shader) { color = color };
            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", color);
            return material;
        }

        private static Mesh CreateConeMesh(float radius, float length, int segments)
        {
            Vector3[] vertices = new Vector3[segments + 2];
            int[] triangles = new int[segments * 6];
            vertices[0] = new Vector3(0f, 0f, length);
            vertices[1] = Vector3.zero;
            for (int i = 0; i < segments; i++)
            {
                float angle = i * Mathf.PI * 2f / segments;
                vertices[i + 2] = new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius, 0f);
                int next = (i + 1) % segments + 2;
                int t = i * 6;
                triangles[t] = 0;
                triangles[t + 1] = i + 2;
                triangles[t + 2] = next;
                triangles[t + 3] = 1;
                triangles[t + 4] = next;
                triangles[t + 5] = i + 2;
            }

            Mesh mesh = new Mesh { name = "GuidanceArrowCone" };
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private void OnDestroy()
        {
            if (_guidanceMaterial != null) Destroy(_guidanceMaterial);
            if (_lineMaterial != null) Destroy(_lineMaterial);
            if (_arrowHead != null)
            {
                MeshFilter filter = _arrowHead.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null)
                    Destroy(filter.sharedMesh);
            }
        }
    }
}
