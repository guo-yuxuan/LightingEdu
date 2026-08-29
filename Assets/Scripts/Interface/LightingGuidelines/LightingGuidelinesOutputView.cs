using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LightingDesign.Config;
using LightingTutor;
using OpenAIRealtime.Json;
using UnityEngine;
using UnityEngine.UI;

namespace LightingGuidelines
{
    /// <summary>
    /// Maps LightingDesign output files into a UGUI view:
    ///   - output image -> Image
    ///   - overview JSON -> Text
    ///   - steps[] -> left menu with completed checkboxes
    ///   - selected step.parameters -> detail rows
    ///
    /// The component is file-driven and independent from the generation pipeline.
    /// It watches the output folder and refreshes whenever the JSON/image timestamp changes.
    /// </summary>
    public class LightingGuidelinesOutputView : MonoBehaviour
    {
        [Header("Output Source")]
        [Tooltip("Optional. If assigned, empty Output Directory resolves to Config output/input/output.")]
        [SerializeField] private LightingDesignConfig _lightingDesignConfig;
        [Tooltip("Runtime source of truth. When assigned, the menu follows the active Session plan and updates immediately.")]
        [SerializeField] private LightingPlanTracker _planTracker;
        [Tooltip("Output folder containing lighting_plan.json and lit_render.png. Relative paths resolve from the Unity project root.")]
        [SerializeField] private string _outputDirectory = "";
        [SerializeField] private string _planFileName = "lighting_plan.json";
        [SerializeField] private string _renderFileName = "lit_render.png";
        [SerializeField] private float _pollIntervalSeconds = 0.5f;

        [Header("Image")]
        [SerializeField] private Image _renderImage;
        [SerializeField] private bool _preserveImageAspect = true;

        [Header("Overview")]
        [SerializeField] private Text _overviewText;

        [Header("Step Menu")]
        [SerializeField] private Transform _stepListContent;
        [SerializeField] private LightingGuidelinesStepItem _stepItemPrefab;
        [SerializeField] private bool _autoSelectFirstStep = true;
        [Tooltip("After a completion update, automatically show the first incomplete step's detailed parameters.")]
        [SerializeField] private bool _autoSelectCurrentIncompleteStep = true;
        [Tooltip("Off by default: checkboxes mirror JSON only. Enable to let user clicks write completed back to JSON.")]
        [SerializeField] private bool _allowCompletionWriteBack = false;

        [Header("Step Details")]
        [SerializeField] private Text _stepTitleText;
        [SerializeField] private Transform _parameterContent;
        [SerializeField] private LightingGuidelinesParameterRow _parameterRowPrefab;

        [Header("Localization")]
        [SerializeField] private string _overviewHeading = "概览";
        [SerializeField] private string _missingOverviewText = "（灯光方案中没有概览内容）";
        [SerializeField] private string _emptyOverviewText = "（概览为空）";
        [SerializeField] private string _unselectedStepText = "未选择步骤";
        [SerializeField] private string _fallbackStepText = "步骤";
        [SerializeField] private string _parameterLabel = "参数";
        [SerializeField] private string _valueLabel = "值";
        [SerializeField] private string _emptyValueText = "（无）";
        [SerializeField] private string _nullValueText = "空值";

        [Header("Debug")]
        [SerializeField] private bool _verboseLogging = true;

        private readonly List<JObject> _steps = new List<JObject>();
        private readonly List<LightingGuidelinesStepItem> _stepItems = new List<LightingGuidelinesStepItem>();
        private readonly List<LightingGuidelinesParameterRow> _parameterRows = new List<LightingGuidelinesParameterRow>();

        private JObject _root;
        private string _resolvedOutputDirectory;
        private string _planPath;
        private string _renderPath;
        private DateTime _lastPlanWriteUtc;
        private DateTime _lastRenderWriteUtc;
        private float _pollTimer;
        private int _selectedStepIndex = -1;
        private Sprite _currentSprite;
        private Texture2D _currentTexture;
        private bool _warnedMissingOutput;

        private void Awake()
        {
            ResolvePlanTracker();
        }

        private void OnEnable()
        {
            ResolvePlanTracker();
            if (_planTracker != null)
                _planTracker.OnPlanChanged += HandleTrackedPlanChanged;
        }

        private void OnDisable()
        {
            if (_planTracker != null)
                _planTracker.OnPlanChanged -= HandleTrackedPlanChanged;
        }

        private void Start()
        {
            ResolvePaths();
            if (_verboseLogging)
                Debug.Log($"[LightingGuidelinesUI] Watching output directory: {_resolvedOutputDirectory}");
            RefreshNow();
        }

        private void Update()
        {
            _pollTimer += Time.unscaledDeltaTime;
            if (_pollTimer < Mathf.Max(0.05f, _pollIntervalSeconds)) return;
            _pollTimer = 0f;

            ResolvePaths();
            if (!RefreshTrackedInMemoryPlan())
                RefreshPlanIfChanged(force: false);
            RefreshImageIfChanged(force: false);
        }

        [ContextMenu("立即刷新")]
        public void RefreshNow()
        {
            ResolvePaths();
            if (!RefreshTrackedInMemoryPlan())
                RefreshPlanIfChanged(force: true);
            RefreshImageIfChanged(force: true);
        }

        /// <summary>Applies English copy for a scene-specific offline presentation.</summary>
        public void UseEnglishLocalization()
        {
            _overviewHeading = "Overview";
            _missingOverviewText = "No overview is available.";
            _emptyOverviewText = "The overview is empty.";
            _unselectedStepText = "No stage selected";
            _fallbackStepText = "Stage";
            _parameterLabel = "Parameter";
            _valueLabel = "Value";
            _emptyValueText = "None";
            _nullValueText = "No value";
        }

        /// <summary>
        /// Clears the copied plan presentation during a scene-specific introduction.
        /// The next plan change rebuilds the normal overview and stage UI.
        /// </summary>
        public void ClearDisplayedPlanForIntro()
        {
            if (_overviewText != null)
                _overviewText.text = string.Empty;
            if (_stepTitleText != null)
                _stepTitleText.text = string.Empty;
            ClearStepItems();
            ClearParameterRows();
            _selectedStepIndex = -1;
        }

        private bool RefreshTrackedInMemoryPlan()
        {
            if (_planTracker == null || !_planTracker.UsesInMemoryPlan)
                return false;

            if (!ReferenceEquals(_root, _planTracker.Root))
            {
                _root = _planTracker.Root;
                RebuildFromPlan();
            }

            return true;
        }

        private void ResolvePaths()
        {
            _resolvedOutputDirectory = ResolveOutputDirectory();
            if (string.IsNullOrEmpty(_resolvedOutputDirectory)) return;

            string planName = !string.IsNullOrEmpty(_planFileName)
                ? _planFileName
                : (_lightingDesignConfig != null ? _lightingDesignConfig.planFileName : "lighting_plan.json");
            string renderName = !string.IsNullOrEmpty(_renderFileName)
                ? _renderFileName
                : (_lightingDesignConfig != null ? _lightingDesignConfig.renderFileName : "lit_render.png");

            _planPath = _planTracker != null && !string.IsNullOrEmpty(_planTracker.PlanPath)
                ? _planTracker.PlanPath
                : Path.Combine(_resolvedOutputDirectory, planName);
            _renderPath = Path.Combine(_resolvedOutputDirectory, renderName);
        }

        private void ResolvePlanTracker()
        {
            if (_planTracker == null)
                _planTracker = FindFirstObjectByType<LightingPlanTracker>();
        }

        private void HandleTrackedPlanChanged()
        {
            ResolvePaths();
            if (_planTracker == null || _planTracker.Root == null)
            {
                RefreshPlanIfChanged(force: true);
                return;
            }

            _root = _planTracker.Root;
            if (!string.IsNullOrEmpty(_planPath) && File.Exists(_planPath))
                _lastPlanWriteUtc = File.GetLastWriteTimeUtc(_planPath);
            RebuildFromPlan();
        }

        private string ResolveOutputDirectory()
        {
            string configured = ConfiguredOutputDirectory();

#if UNITY_EDITOR
            return configured;
#else
            // Editor-machine paths (e.g. C:\...) never exist on device. When the
            // configured directory is unusable, the runtime pipeline writes to
            // persistentDataPath/output, so watch that folder instead.
            if (!string.IsNullOrEmpty(configured) && Directory.Exists(configured))
                return configured;

            return Path.Combine(Application.persistentDataPath, "output");
#endif
        }

        private string ConfiguredOutputDirectory()
        {
            if (!string.IsNullOrWhiteSpace(_outputDirectory))
                return ResolveProjectRelativePath(_outputDirectory);

            if (_lightingDesignConfig == null) return "";

            if (!string.IsNullOrWhiteSpace(_lightingDesignConfig.outputDirectory))
                return ResolveProjectRelativePath(_lightingDesignConfig.outputDirectory);

            if (!string.IsNullOrWhiteSpace(_lightingDesignConfig.inputDirectory))
            {
                string inputDirectory = ResolveProjectRelativePath(_lightingDesignConfig.inputDirectory);
                return string.IsNullOrEmpty(inputDirectory) ? "" : Path.Combine(inputDirectory, "output");
            }

            return "";
        }

        private static string ResolveProjectRelativePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            if (Path.IsPathRooted(path)) return path;

#if UNITY_EDITOR
            string baseDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
#else
            if (LooksLikeWindowsAbsolutePath(path))
                return "";

            // No project root exists in a device build; resolve against app storage.
            string baseDirectory = Application.persistentDataPath;
#endif
            return Path.GetFullPath(Path.Combine(baseDirectory, path));
        }

        private static bool LooksLikeWindowsAbsolutePath(string path)
        {
            return path.Length >= 3 &&
                   char.IsLetter(path[0]) &&
                   path[1] == ':' &&
                   (path[2] == '\\' || path[2] == '/');
        }

        private void RefreshPlanIfChanged(bool force)
        {
            if (string.IsNullOrEmpty(_planPath)) return;
            if (!File.Exists(_planPath))
            {
                WarnMissingOutputOnce();
                return;
            }

            var writeTime = File.GetLastWriteTimeUtc(_planPath);
            if (!force && writeTime == _lastPlanWriteUtc) return;
            _lastPlanWriteUtc = writeTime;

            try
            {
                _root = JObject.Parse(File.ReadAllText(_planPath));
                RebuildFromPlan();
                if (_verboseLogging) Debug.Log($"[LightingGuidelinesUI] Loaded plan: {_planPath}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[LightingGuidelinesUI] Failed to load plan '{_planPath}': {e.Message}");
            }
        }

        private void RefreshImageIfChanged(bool force)
        {
            if (_renderImage == null) return;
            if (_planTracker != null && _planTracker.UsesInMemoryPlan)
            {
                SetRenderImageVisible(_renderImage.sprite != null);
                return;
            }
            if (string.IsNullOrEmpty(_renderPath)) return;
            if (IsTargetPlan())
            {
                SetRenderImageVisible(false);
                return;
            }

            SetRenderImageVisible(true);
            if (!File.Exists(_renderPath))
            {
                WarnMissingOutputOnce();
                return;
            }

            var writeTime = File.GetLastWriteTimeUtc(_renderPath);
            if (!force && writeTime == _lastRenderWriteUtc) return;
            _lastRenderWriteUtc = writeTime;

            try
            {
                var bytes = File.ReadAllBytes(_renderPath);
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(tex, bytes))
                {
                    Destroy(tex);
                    Debug.LogWarning($"[LightingGuidelinesUI] Could not decode image: {_renderPath}");
                    return;
                }

                ReplaceImageTexture(tex);
                if (_verboseLogging) Debug.Log($"[LightingGuidelinesUI] Loaded render: {_renderPath}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[LightingGuidelinesUI] Failed to load image '{_renderPath}': {e.Message}");
            }
        }

        private void WarnMissingOutputOnce()
        {
            if (_warnedMissingOutput || !_verboseLogging) return;
            _warnedMissingOutput = true;
            Debug.LogWarning($"[LightingGuidelinesUI] Waiting for output files in '{_resolvedOutputDirectory}'.");
        }

        private void ReplaceImageTexture(Texture2D tex)
        {
            if (_currentSprite != null) Destroy(_currentSprite);
            if (_currentTexture != null) Destroy(_currentTexture);

            _currentTexture = tex;
            _currentSprite = Sprite.Create(
                tex,
                new Rect(0, 0, tex.width, tex.height),
                new Vector2(0.5f, 0.5f),
                pixelsPerUnit: 100f);

            _renderImage.sprite = _currentSprite;
            _renderImage.preserveAspect = _preserveImageAspect;
        }

        private void RebuildFromPlan()
        {
            string previousSelectedId = GetSelectedStepId();

            SetRenderImageVisible(!IsTargetPlan());

            RefreshOverview();
            ReadSteps();
            RebuildStepMenu();

            int nextIndex = _autoSelectCurrentIncompleteStep
                ? FindFirstIncompleteStepIndex()
                : -1;
            if (nextIndex < 0) nextIndex = FindStepIndex(previousSelectedId);
            if (nextIndex < 0 && _autoSelectFirstStep && _steps.Count > 0) nextIndex = 0;
            SelectStep(nextIndex);
        }

        private bool IsTargetPlan()
        {
            return string.Equals(
                (string)_root?["exercise"]?["mode"],
                "target",
                StringComparison.OrdinalIgnoreCase);
        }

        private void SetRenderImageVisible(bool visible)
        {
            if (_renderImage != null && _renderImage.gameObject.activeSelf != visible)
                _renderImage.gameObject.SetActive(visible);
        }

        private int FindFirstIncompleteStepIndex()
        {
            for (int i = 0; i < _steps.Count; i++)
                if (!(bool)_steps[i]["completed"])
                    return i;
            return -1;
        }

        private void RefreshOverview()
        {
            if (_overviewText == null) return;

            var overview = _root?["overview"];
            _overviewText.text = overview == null
                ? $"{_overviewHeading}\n{_missingOverviewText}"
                : FormatOverview(overview);
        }

        private void ReadSteps()
        {
            _steps.Clear();
            if (_root?["steps"] is JArray arr)
            {
                foreach (var token in arr)
                    if (token is JObject obj)
                        _steps.Add(obj);
            }
        }

        private void RebuildStepMenu()
        {
            ClearStepItems();
            if (_stepListContent == null) return;

            for (int i = 0; i < _steps.Count; i++)
            {
                var step = _steps[i];
                var item = CreateStepItem(_stepListContent);
                item.Bind(
                    i,
                    StepTitle(step, i),
                    (bool)step["completed"],
                    HandleStepSelected,
                    _allowCompletionWriteBack
                        ? (System.Action<int, bool>)HandleCompletionChanged
                        : null,
                    _allowCompletionWriteBack);
                _stepItems.Add(item);
            }
        }

        private LightingGuidelinesStepItem CreateStepItem(Transform parent)
        {
            if (_stepItemPrefab != null)
                return Instantiate(_stepItemPrefab, parent);

            var go = new GameObject("StepMenuItem",
                typeof(RectTransform),
                typeof(Image),
                typeof(Button),
                typeof(HorizontalLayoutGroup),
                typeof(LayoutElement),
                typeof(LightingGuidelinesStepItem));
            go.transform.SetParent(parent, worldPositionStays: false);

            var bg = go.GetComponent<Image>();
            bg.color = new Color(1f, 1f, 1f, 0.06f);
            go.GetComponent<Button>().targetGraphic = bg;

            var layout = go.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 8f;
            layout.padding = new RectOffset(8, 8, 4, 4);
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            var element = go.GetComponent<LayoutElement>();
            element.minHeight = 32f;
            element.preferredHeight = 36f;

            CreateToggle(go.transform);
            CreateText(go.transform, "Title", _fallbackStepText, TextAnchor.MiddleLeft, flexibleWidth: 1f);

            return go.GetComponent<LightingGuidelinesStepItem>();
        }

        private void CreateToggle(Transform parent)
        {
            var toggleGo = new GameObject("CompletedToggle", typeof(RectTransform), typeof(Toggle), typeof(LayoutElement));
            toggleGo.transform.SetParent(parent, false);
            var toggleLayout = toggleGo.GetComponent<LayoutElement>();
            toggleLayout.preferredWidth = 22f;
            toggleLayout.preferredHeight = 22f;

            var bgGo = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bgGo.transform.SetParent(toggleGo.transform, false);
            var bgRect = (RectTransform)bgGo.transform;
            bgRect.anchorMin = Vector2.zero;
            bgRect.anchorMax = Vector2.one;
            bgRect.offsetMin = Vector2.zero;
            bgRect.offsetMax = Vector2.zero;
            var bg = bgGo.GetComponent<Image>();
            bg.color = new Color(1f, 1f, 1f, 0.8f);

            var checkGo = new GameObject("Checkmark", typeof(RectTransform), typeof(Image));
            checkGo.transform.SetParent(bgGo.transform, false);
            var checkRect = (RectTransform)checkGo.transform;
            checkRect.anchorMin = new Vector2(0.2f, 0.2f);
            checkRect.anchorMax = new Vector2(0.8f, 0.8f);
            checkRect.offsetMin = Vector2.zero;
            checkRect.offsetMax = Vector2.zero;
            var check = checkGo.GetComponent<Image>();
            check.color = new Color(0.15f, 0.65f, 0.25f, 1f);

            var toggle = toggleGo.GetComponent<Toggle>();
            toggle.targetGraphic = bg;
            toggle.graphic = check;
        }

        private Text CreateText(Transform parent, string name, string text, TextAnchor alignment, float flexibleWidth)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var label = go.GetComponent<Text>();
            label.font = BuiltinFont();
            label.text = text;
            label.alignment = alignment;
            label.color = Color.white;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;

            var element = go.GetComponent<LayoutElement>();
            element.flexibleWidth = flexibleWidth;
            return label;
        }

        private void HandleStepSelected(int index)
        {
            SelectStep(index);
        }

        private void SelectStep(int index)
        {
            _selectedStepIndex = index >= 0 && index < _steps.Count ? index : -1;

            for (int i = 0; i < _stepItems.Count; i++)
                _stepItems[i].SetSelected(i == _selectedStepIndex);

            RefreshSelectedStepDetails();
        }

        private void RefreshSelectedStepDetails()
        {
            ClearParameterRows();

            if (_selectedStepIndex < 0 || _selectedStepIndex >= _steps.Count)
            {
                if (_stepTitleText != null) _stepTitleText.text = _unselectedStepText;
                return;
            }

            var step = _steps[_selectedStepIndex];
            if (_stepTitleText != null)
                _stepTitleText.text = StepTitle(step, _selectedStepIndex);

            var parameters = step["parameters"] as JObject;
            if (parameters == null || parameters.Count == 0)
            {
                AddParameterRow(_parameterLabel, _emptyValueText);
                return;
            }

            foreach (var key in parameters.Keys)
                AddParameterRow(NicifyKey(key), FormatToken(parameters[key], indent: 0));
        }

        private void AddParameterRow(string key, string value)
        {
            if (_parameterContent == null) return;
            var row = CreateParameterRow(_parameterContent);
            row.Bind(key, value);
            _parameterRows.Add(row);
        }

        private LightingGuidelinesParameterRow CreateParameterRow(Transform parent)
        {
            if (_parameterRowPrefab != null)
                return Instantiate(_parameterRowPrefab, parent);

            var go = new GameObject("ParameterRow",
                typeof(RectTransform),
                typeof(HorizontalLayoutGroup),
                typeof(LayoutElement),
                typeof(LightingGuidelinesParameterRow));
            go.transform.SetParent(parent, false);

            var layout = go.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 10f;
            layout.padding = new RectOffset(4, 4, 3, 3);
            layout.childAlignment = TextAnchor.UpperLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            var element = go.GetComponent<LayoutElement>();
            element.minHeight = 24f;

            var key = CreateText(go.transform, "Key", _parameterLabel, TextAnchor.UpperLeft, flexibleWidth: 0f);
            key.color = new Color(0.75f, 0.85f, 1f, 1f);
            key.GetComponent<LayoutElement>().preferredWidth = 160f;

            CreateText(go.transform, "Value", _valueLabel, TextAnchor.UpperLeft, flexibleWidth: 1f);
            return go.GetComponent<LightingGuidelinesParameterRow>();
        }

        private void HandleCompletionChanged(int index, bool completed)
        {
            if (!_allowCompletionWriteBack || index < 0 || index >= _steps.Count || _root == null) return;

            _steps[index]["completed"] = completed;
            try
            {
                File.WriteAllText(_planPath, _root.ToString(Formatting.None), Encoding.UTF8);
                _lastPlanWriteUtc = File.GetLastWriteTimeUtc(_planPath);
                if (_verboseLogging) Debug.Log($"[LightingGuidelinesUI] Wrote completed={completed} to step {index}.");
            }
            catch (Exception e)
            {
                Debug.LogError($"[LightingGuidelinesUI] Failed to write completion state: {e.Message}");
            }
        }

        private string GetSelectedStepId()
        {
            if (_selectedStepIndex < 0 || _selectedStepIndex >= _steps.Count) return null;
            return (string)_steps[_selectedStepIndex]["id"];
        }

        private int FindStepIndex(string id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            for (int i = 0; i < _steps.Count; i++)
                if ((string)_steps[i]["id"] == id)
                    return i;
            return -1;
        }

        private string StepTitle(JObject step, int index)
        {
            string title = (string)step["title"];
            if (!string.IsNullOrEmpty(title)) return title;
            string id = (string)step["id"];
            return !string.IsNullOrEmpty(id) ? id : $"{_fallbackStepText} {index + 1}";
        }

        private string FormatOverview(JToken overview)
        {
            var sb = new StringBuilder();
            sb.AppendLine(_overviewHeading);

            if (overview is JObject obj)
            {
                if (obj.Count == 0)
                {
                    sb.AppendLine(_emptyOverviewText);
                    return sb.ToString().TrimEnd();
                }

                foreach (var key in obj.Keys)
                {
                    sb.Append(NicifyKey(key)).Append(":");
                    string formatted = FormatToken(obj[key], indent: 1);
                    if (formatted.Contains("\n"))
                        sb.AppendLine().AppendLine(Indent(formatted, 1));
                    else
                        sb.Append(' ').AppendLine(formatted);
                }
            }
            else
            {
                sb.AppendLine(FormatToken(overview, 0));
            }

            return sb.ToString().TrimEnd();
        }

        private string FormatToken(JToken token, int indent)
        {
            if (token == null) return "";
            if (token is JValue value)
                return value.IsNull ? _nullValueText : value.ToString();

            if (token is JArray arr)
            {
                var sb = new StringBuilder();
                foreach (var item in arr)
                {
                    string itemText = FormatToken(item, indent + 1);
                    if (itemText.Contains("\n"))
                        sb.AppendLine("-").AppendLine(Indent(itemText, 1));
                    else
                        sb.Append("- ").AppendLine(itemText);
                }
                return sb.ToString().TrimEnd();
            }

            if (token is JObject obj)
            {
                var sb = new StringBuilder();
                foreach (var key in obj.Keys)
                {
                    string valueText = FormatToken(obj[key], indent + 1);
                    if (valueText.Contains("\n"))
                        sb.Append(NicifyKey(key)).AppendLine(":").AppendLine(Indent(valueText, 1));
                    else
                        sb.Append(NicifyKey(key)).Append(": ").AppendLine(valueText);
                }
                return sb.ToString().TrimEnd();
            }

            return token.ToString();
        }

        private static string Indent(string text, int levels)
        {
            string prefix = new string(' ', levels * 2);
            return prefix + text.Replace("\n", "\n" + prefix);
        }

        private static string NicifyKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";

            var sb = new StringBuilder();
            for (int i = 0; i < key.Length; i++)
            {
                char c = key[i];
                if (c == '_' || c == '-')
                {
                    sb.Append(' ');
                    continue;
                }

                if (i > 0 && char.IsUpper(c) && char.IsLower(key[i - 1]))
                    sb.Append(' ');

                sb.Append(c);
            }

            if (sb.Length > 0)
                sb[0] = char.ToUpperInvariant(sb[0]);
            return sb.ToString();
        }

        private void ClearStepItems()
        {
            _stepItems.Clear();
            if (_stepListContent == null) return;
            for (int i = _stepListContent.childCount - 1; i >= 0; i--)
                Destroy(_stepListContent.GetChild(i).gameObject);
        }

        private void ClearParameterRows()
        {
            _parameterRows.Clear();
            if (_parameterContent == null) return;
            for (int i = _parameterContent.childCount - 1; i >= 0; i--)
                Destroy(_parameterContent.GetChild(i).gameObject);
        }

        private static Font BuiltinFont()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font == null)
                font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            return font;
        }

        private void OnDestroy()
        {
            if (_currentSprite != null) Destroy(_currentSprite);
            if (_currentTexture != null) Destroy(_currentTexture);
        }
    }
}
