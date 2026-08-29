using System;
using System.Globalization;
using System.IO;
using System.Text;
using OpenAIRealtime.Json;
using OpenAIRealtime.State;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace OpenAIRealtime.UI
{
    /// <summary>
    /// On-screen panel that shows the tracked JSON values (色温/明度 …) and updates in
    /// real time. Two sources:
    ///   • StateStore (recommended): binds to <see cref="RealtimeStateStore.OnStateChanged"/>
    ///     — instant, no polling.
    ///   • JsonFile: re-reads the JSON file on an interval — use this to watch the file
    ///     directly (e.g. when it's edited outside the app).
    ///
    /// Add the component and press Play (it auto-builds a small overlay), or assign your
    /// own TMP_Text to <see cref="_panelText"/> for a custom layout.
    /// </summary>
    public class StateJsonView : MonoBehaviour
    {
        public enum Source { StateStore, JsonFile }

        [Header("Source")]
        [SerializeField] private Source _source = Source.StateStore;

        [Tooltip("StateStore source: the store to read from (event-driven, recommended).")]
        [SerializeField] private RealtimeStateStore _store;

        [Header("JsonFile source (only when Source = JsonFile)")]
        [SerializeField] private StateFileLocation _fileLocation = StateFileLocation.StreamingAssets;
        [SerializeField] private string _fileName = "LightState.json";
        [SerializeField] private float _pollInterval = 0.5f;

        [Header("Display")]
        [Tooltip("Optional: assign your own text. Leave empty to auto-build a corner overlay.")]
        [SerializeField] private TMP_Text _panelText;
        [SerializeField] private bool _autoBuildUI = true;
        [SerializeField] private string _title = "灯光状态";

        [Serializable]
        public class FieldBinding
        {
            [Tooltip("JSON field name, must match the schema.")]
            public string jsonField = "colorTemperature";
            public string label = "色温";
            [Tooltip("Appended after the value, e.g. K, %.")]
            public string unit = " K";
            [Tooltip(".NET numeric format, e.g. F0, F2. Leave empty for raw text.")]
            public string format = "F0";
        }

        [Tooltip("Which fields to show, and how to label/format them. " +
                 "Leave empty to dump the whole JSON.")]
        [SerializeField] private FieldBinding[] _bindings =
        {
            new FieldBinding { jsonField = "colorTemperature", label = "色温", unit = " K", format = "F0" },
            new FieldBinding { jsonField = "brightness",       label = "明度", unit = "",   format = "F2" },
        };

        private float _pollTimer;
        private string _lastFileText;

        private void Start()
        {
            if (_panelText == null && _autoBuildUI)
                BuildOverlay();

            if (_source == Source.StateStore && _store != null)
            {
                _store.OnStateChanged += Refresh;
                Refresh(_store.State);
            }
            else if (_source == Source.JsonFile)
            {
                RefreshFromFile(force: true);
            }
        }

        private void OnDestroy()
        {
            if (_store != null) _store.OnStateChanged -= Refresh;
        }

        private void Update()
        {
            if (_source != Source.JsonFile) return;
            _pollTimer += Time.deltaTime;
            if (_pollTimer >= _pollInterval)
            {
                _pollTimer = 0f;
                RefreshFromFile(force: false);
            }
        }

        private void RefreshFromFile(bool force)
        {
            var path = ResolveFilePath();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            string text;
            try { text = File.ReadAllText(path); }
            catch { return; }

            if (!force && text == _lastFileText) return; // unchanged
            _lastFileText = text;

            try { Refresh(JObject.Parse(text)); }
            catch { /* file mid-write / invalid — ignore this tick */ }
        }

        private void Refresh(JObject state)
        {
            if (_panelText == null || state == null) return;

            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(_title)) sb.AppendLine($"<b>{_title}</b>");

            if (_bindings != null && _bindings.Length > 0)
            {
                foreach (var b in _bindings)
                    sb.AppendLine($"{b.label}: {FormatValue(state[b.jsonField], b.format)}{b.unit}");
            }
            else
            {
                sb.AppendLine(state.ToString());
            }

            _panelText.text = sb.ToString().TrimEnd();
        }

        private static string FormatValue(JToken value, string format)
        {
            if (value == null || (value is JValue jv && jv.IsNull)) return "—";

            string raw = value.ToString();
            if (!string.IsNullOrEmpty(format) &&
                double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var d))
                return d.ToString(format, CultureInfo.InvariantCulture);

            return raw;
        }

        private string ResolveFilePath()
        {
            switch (_fileLocation)
            {
                case StateFileLocation.StreamingAssets:
                    return Path.Combine(Application.streamingAssetsPath, _fileName);
                case StateFileLocation.PersistentData:
                    return Path.Combine(Application.persistentDataPath, _fileName);
                default:
                    return null;
            }
        }

        // -------------------------------------------------------------------
        // Auto-built overlay (top-left). Replace by assigning your own _panelText.
        // -------------------------------------------------------------------
        private void BuildOverlay()
        {
            if (TMP_Settings.defaultFontAsset == null)
                Debug.LogWarning("[StateJsonView] No TMP default font. If the panel is blank, run " +
                                 "Window > TextMeshPro > Import TMP Essential Resources.");

            var canvasGo = new GameObject("StateViewCanvas");
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            canvasGo.AddComponent<CanvasScaler>();
            canvasGo.AddComponent<GraphicRaycaster>();

            var panelGo = new GameObject("Panel");
            panelGo.transform.SetParent(canvasGo.transform, false);
            var bg = panelGo.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.55f);
            var prt = bg.rectTransform;
            prt.anchorMin = prt.anchorMax = prt.pivot = new Vector2(0f, 1f); // top-left
            prt.anchoredPosition = new Vector2(16f, -16f);
            prt.sizeDelta = new Vector2(280f, 110f);

            var textGo = new GameObject("Text");
            textGo.transform.SetParent(panelGo.transform, false);
            _panelText = textGo.AddComponent<TextMeshProUGUI>();
            _panelText.fontSize = 26;
            _panelText.color = Color.white;
            _panelText.alignment = TextAlignmentOptions.TopLeft;
            var trt = _panelText.rectTransform;
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(12f, 10f);
            trt.offsetMax = new Vector2(-12f, -10f);

            _panelText.text = $"<b>{_title}</b>\n…";
        }
    }
}
