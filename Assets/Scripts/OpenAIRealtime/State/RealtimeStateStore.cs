using System;
using System.IO;
using LightingTutor;
using OpenAIRealtime.Json;
using RuntimeData;
using UnityEngine;
using UnityEngine.Events;

namespace OpenAIRealtime.State
{
    /// <summary>Where the JSON state file lives.</summary>
    public enum StateFileLocation
    {
        /// <summary>No file — use the inline JSON + (optional) PlayerPrefs.</summary>
        None,
        /// <summary>Assets/StreamingAssets/&lt;fileName&gt; — editable in the project (PC/editor).</summary>
        StreamingAssets,
        /// <summary>Application.persistentDataPath/&lt;fileName&gt; — writable on all platforms.</summary>
        PersistentData,
    }

    /// <summary>
    /// Holds a JSON "state" object that the model can update during a conversation
    /// (via the <c>UpdateStateTool</c> function call). Define your variables and the
    /// schema of updatable fields in the inspector; subscribe to <see cref="OnStateChanged"/>
    /// (or the inspector UnityEvent) to drive UI, gameplay, persistence, etc.
    ///
    /// The model is told to call the update function whenever the conversation implies
    /// a change, so values update *while* it replies by voice.
    /// </summary>
    public class RealtimeStateStore : MonoBehaviour
    {
        [Tooltip("Initial values, as a JSON object.")]
        [TextArea(2, 8)]
        public string initialStateJson = "{\n  \"mood\": \"neutral\",\n  \"score\": 0\n}";

        [Tooltip("JSON Schema describing which fields the model may set. Becomes the " +
                 "update tool's parameters. List every field you want the model to control.")]
        [TextArea(4, 16)]
        public string parametersSchemaJson =
            "{\n" +
            "  \"type\": \"object\",\n" +
            "  \"properties\": {\n" +
            "    \"mood\":  { \"type\": \"string\", \"description\": \"User's current mood\" },\n" +
            "    \"score\": { \"type\": \"number\", \"description\": \"Running score 0-100\" }\n" +
            "  }\n" +
            "}";

        [Header("JSON File (optional)")]
        [Tooltip("Load/save the state from a JSON file instead of the inline string. " +
                 "StreamingAssets = editable in the project (good for PC testing).")]
        public StateFileLocation fileLocation = StateFileLocation.None;
        [Tooltip("File name used with the location above, e.g. LightState.json")]
        public string fileName = "LightState.json";

        [Tooltip("If set, persist the state to PlayerPrefs under this key across sessions.")]
        public string persistKey = "";

        [Header("Runtime JSON Session (auto-found on this GameObject if empty)")]
        [SerializeField] private RuntimeJsonSession _runtimeJsonSession;
        [SerializeField] private LightingPlanTracker _planTracker;
        [Tooltip("Start every new teaching Session from the state loaded when this scene opened.")]
        [SerializeField] private bool _resetStateForNewSession = true;

        /// <summary>Serializable string event so it draws in the Inspector (bind UI text here).</summary>
        [Serializable] public class StringEvent : UnityEvent<string> { }

        [Header("Fired whenever the state changes (newest JSON)")]
        public StringEvent OnStateChangedJson;

        /// <summary>Raised with the full state object after any change (main thread).</summary>
        public event Action<JObject> OnStateChanged;

        /// <summary>The live state. Read individual values with State["score"], etc.</summary>
        public JObject State { get; private set; }

        private string _startupStateJson;

        private void Awake()
        {
            if (_runtimeJsonSession == null) _runtimeJsonSession = GetComponent<RuntimeJsonSession>();
            if (_planTracker == null) _planTracker = GetComponent<LightingPlanTracker>();
            if (_runtimeJsonSession != null)
                _runtimeJsonSession.OnSessionStarted += HandleRuntimeJsonSessionStarted;

            // Priority: JSON file (if configured) → PlayerPrefs → inline default.
            string source = LoadFromFile() ?? LoadPersisted() ?? initialStateJson;
            State = TryParse(source) ?? new JObject();
            _startupStateJson = State.ToString();

            // Seed the file with defaults on first run so it exists for editing.
            if (fileLocation != StateFileLocation.None && LoadFromFile() == null)
                WriteToFile();
        }

        private void OnDestroy()
        {
            if (_runtimeJsonSession != null)
                _runtimeJsonSession.OnSessionStarted -= HandleRuntimeJsonSessionStarted;
        }

        /// <summary>Merges a patch into the state (deep-merges nested objects) and notifies listeners.</summary>
        public void Merge(JObject patch)
        {
            if (patch == null) return;
            DeepMerge(State, patch);
            Persist();
            OnStateChanged?.Invoke(State);
            OnStateChangedJson?.Invoke(State.ToString());
        }

        /// <summary>Replaces the whole state.</summary>
        public void Set(JObject newState)
        {
            State = newState ?? new JObject();
            Persist();
            OnStateChanged?.Invoke(State);
            OnStateChangedJson?.Invoke(State.ToString());
        }

        public string ToJson() => State?.ToString() ?? "{}";

        /// <summary>The JSON Schema the update tool exposes to the model.</summary>
        public JObject BuildSchema()
        {
            return TryParse(parametersSchemaJson)
                   ?? new JObject { ["type"] = "object", ["properties"] = new JObject() };
        }

        private static void DeepMerge(JObject target, JObject patch)
        {
            foreach (var key in patch.Keys)
            {
                var incoming = patch[key];
                if (incoming is JObject incomingObj && target[key] is JObject existingObj)
                    DeepMerge(existingObj, incomingObj);
                else
                    target[key] = incoming;
            }
        }

        private void Persist()
        {
            if (fileLocation != StateFileLocation.None) WriteToFile();

            if (!string.IsNullOrEmpty(persistKey))
            {
                PlayerPrefs.SetString(persistKey, ToJson());
                PlayerPrefs.Save();
            }
        }

        private string LoadPersisted()
        {
            if (string.IsNullOrEmpty(persistKey) || !PlayerPrefs.HasKey(persistKey)) return null;
            return PlayerPrefs.GetString(persistKey);
        }

        /// <summary>Full path of the JSON file for the current location, or null if None.</summary>
        public string ResolveFilePath()
        {
            if (_runtimeJsonSession != null && _runtimeJsonSession.HasActiveSession)
                return _runtimeJsonSession.StatePath;

            switch (fileLocation)
            {
                case StateFileLocation.StreamingAssets:
                    return Path.Combine(Application.streamingAssetsPath, fileName);
                case StateFileLocation.PersistentData:
                    return Path.Combine(Application.persistentDataPath, fileName);
                default:
                    return null;
            }
        }

        private void HandleRuntimeJsonSessionStarted(RuntimeJsonSession session)
        {
            if (_resetStateForNewSession)
                State = TryParse(_startupStateJson) ?? new JObject();

            // Target exercises do not analyze or persist conversational parameters.
            // Their Session folder is intentionally limited to the plan and Q&A logs.
            if (!IsTargetExercise())
                Persist();
            OnStateChanged?.Invoke(State);
            OnStateChangedJson?.Invoke(State.ToString());
        }

        private bool IsTargetExercise()
        {
            return string.Equals(
                (string)_planTracker?.Root?["exercise"]?["mode"],
                "target",
                StringComparison.OrdinalIgnoreCase);
        }

        private string LoadFromFile()
        {
            var path = ResolveFilePath();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try { return File.ReadAllText(path); }
            catch (Exception e) { Debug.LogWarning($"[StateStore] Could not read {path}: {e.Message}"); return null; }
        }

        private void WriteToFile()
        {
            var path = ResolveFilePath();
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, ToJson());
            }
            catch (Exception e) { Debug.LogWarning($"[StateStore] Could not write {path}: {e.Message}"); }
        }

        private static JObject TryParse(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            try { return JObject.Parse(s); }
            catch (Exception e) { Debug.LogWarning($"[StateStore] Invalid JSON: {e.Message}"); return null; }
        }
    }
}
