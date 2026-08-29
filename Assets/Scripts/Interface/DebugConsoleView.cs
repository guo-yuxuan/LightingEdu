using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using TMPro;
using UnityEngine;

namespace Interface
{
    /// <summary>
    /// In-headset debug console: mirrors Unity's log output (Debug.Log/Warning/Error
    /// from any script or thread) into a Text component you assign, so backend
    /// progress, AI responses, and failures are visible while wearing the Quest.
    ///
    /// Setup: add this component anywhere, drag your TMP_Text (or legacy Text) into
    /// the target field. Everything that appears in the Console window then also
    /// appears on the headset panel — no changes to existing scripts needed.
    ///
    /// Optional: use Include Filters to show only tagged lines such as
    /// "[LightingDesign]", and bind Toggle()/Clear() to a controller button.
    /// </summary>
    public class DebugConsoleView : MonoBehaviour
    {
        [Header("Target (assign one)")]
        [SerializeField] private TMP_Text _targetText;
        [SerializeField] private UnityEngine.UI.Text _targetLegacyText;

        [Header("What to show")]
        [SerializeField] private bool _showInfo = true;
        [SerializeField] private bool _showWarnings = true;
        [SerializeField] private bool _showErrors = true;
        [Tooltip("Only show messages containing at least one of these strings (e.g. \"[LightingDesign]\"). Empty = show everything.")]
        [SerializeField] private string[] _includeFilters = Array.Empty<string>();
        [Tooltip("Hide messages containing any of these strings.")]
        [SerializeField] private string[] _excludeFilters = Array.Empty<string>();
        [Tooltip("Append the first stack-trace line to errors and exceptions.")]
        [SerializeField] private bool _stackTraceForErrors = true;

        [Header("Layout")]
        [Tooltip("Newest message at the top, so the latest status is always visible.")]
        [SerializeField] private bool _newestOnTop = true;
        [SerializeField] private bool _showTimestamps = true;
        [Tooltip("How many messages to keep on the panel.")]
        [Min(1)] [SerializeField] private int _maxEntries = 25;
        [Tooltip("Longer messages (e.g. full AI JSON) are cut to this many characters.")]
        [Min(40)] [SerializeField] private int _maxCharsPerEntry = 300;

        private readonly object _pendingLock = new object();
        private readonly List<string> _pending = new List<string>();
        private readonly List<string> _entries = new List<string>();
        private readonly StringBuilder _builder = new StringBuilder(4096);
        private bool _dirty;

        private void OnEnable()
        {
            Application.logMessageReceivedThreaded += HandleLogMessage;
            _dirty = true;
        }

        private void OnDisable()
        {
            Application.logMessageReceivedThreaded -= HandleLogMessage;
        }

        private void Update()
        {
            lock (_pendingLock)
            {
                if (_pending.Count > 0)
                {
                    foreach (string entry in _pending)
                        Append(entry);
                    _pending.Clear();
                }
            }

            if (!_dirty) return;
            _dirty = false;

            _builder.Clear();
            if (_newestOnTop)
            {
                for (int i = _entries.Count - 1; i >= 0; i--)
                    _builder.AppendLine(_entries[i]);
            }
            else
            {
                foreach (string entry in _entries)
                    _builder.AppendLine(entry);
            }

            string text = _builder.ToString();
            if (_targetText != null) _targetText.text = text;
            if (_targetLegacyText != null) _targetLegacyText.text = text;
        }

        /// <summary>Append a line directly (bindable from a UnityEvent&lt;string&gt;).</summary>
        public void Log(string message) => Enqueue(Format(message, LogType.Log, null));

        [ContextMenu("清空")]
        public void Clear()
        {
            lock (_pendingLock) _pending.Clear();
            _entries.Clear();
            _dirty = true;
        }

        /// <summary>Show/hide the console text. Bind to a controller button to toggle it.</summary>
        public void Toggle()
        {
            if (_targetText != null) _targetText.enabled = !_targetText.enabled;
            if (_targetLegacyText != null) _targetLegacyText.enabled = !_targetLegacyText.enabled;
        }

        // -------------------------------------------------------------------
        // Log capture (may run on worker threads — only queue here)
        // -------------------------------------------------------------------
        private void HandleLogMessage(string message, string stackTrace, LogType type)
        {
            if (!ShouldShow(message, type)) return;
            Enqueue(Format(message, type, stackTrace));
        }

        private void Enqueue(string entry)
        {
            lock (_pendingLock) _pending.Add(entry);
        }

        private bool ShouldShow(string message, LogType type)
        {
            bool isError = type == LogType.Error || type == LogType.Exception || type == LogType.Assert;
            bool isWarning = type == LogType.Warning;

            if (isError && !_showErrors) return false;
            if (isWarning && !_showWarnings) return false;
            if (!isError && !isWarning && !_showInfo) return false;

            if (_excludeFilters.Any(f => !string.IsNullOrEmpty(f) && message.Contains(f)))
                return false;

            if (_includeFilters.Length > 0 &&
                !_includeFilters.Any(f => !string.IsNullOrEmpty(f) && message.Contains(f)))
                return false;

            return true;
        }

        private string Format(string message, LogType type, string stackTrace)
        {
            if (message.Length > _maxCharsPerEntry)
                message = message.Substring(0, _maxCharsPerEntry) + "…";

            bool isError = type == LogType.Error || type == LogType.Exception || type == LogType.Assert;
            if (isError && _stackTraceForErrors && !string.IsNullOrEmpty(stackTrace))
            {
                string firstLine = stackTrace.Split('\n').FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
                if (firstLine != null)
                    message += $"\n<color=#8A94A6>{firstLine.Trim()}</color>";
            }

            string color = isError ? "#FF6B6B"
                : type == LogType.Warning ? "#FFD166"
                : "#E8ECF4";

            string stamp = _showTimestamps
                ? $"<color=#8A94A6>{DateTime.Now:HH:mm:ss}</color> "
                : "";

            return $"{stamp}<color={color}>{message}</color>";
        }

        private void Append(string entry)
        {
            _entries.Add(entry);
            while (_entries.Count > _maxEntries)
                _entries.RemoveAt(0);
            _dirty = true;
        }
    }
}
