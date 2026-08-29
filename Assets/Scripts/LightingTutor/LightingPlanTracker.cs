using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LightingDesign.Config;
using OpenAIRealtime.Json;
using RuntimeData;
using UnityEngine;

namespace LightingTutor
{
    /// <summary>
    /// Runtime view of the lighting_plan.json written by the LightingDesign pipeline.
    /// Tracks the CURRENT step — the first whose "completed" is false — can mark it
    /// completed (written back to the same file), and polls the file so external
    /// changes (a pipeline re-run, the UI's completion checkboxes) are picked up.
    ///
    /// The file stays the single source of truth shared with
    /// LightingGuidelinesOutputView, so completions marked here appear in the step
    /// menu automatically, and vice versa.
    /// </summary>
    public class LightingPlanTracker : MonoBehaviour
    {
        [Header("Plan Source (same resolution rules as LightingGuidelinesOutputView)")]
        [Tooltip("Optional. If assigned, empty Output Directory resolves to Config output/input/output.")]
        [SerializeField] private LightingDesignConfig _lightingDesignConfig;
        [Tooltip("Folder containing lighting_plan.json. Relative paths resolve from the Unity project root.")]
        [SerializeField] private string _outputDirectory = "";
        [SerializeField] private string _planFileName = "lighting_plan.json";
        [SerializeField] private float _pollIntervalSeconds = 0.5f;

        [Header("Runtime JSON Session (auto-found on this GameObject if empty)")]
        [Tooltip("When assigned, Runtime teaching uses a private copy of the plan inside the active Session folder.")]
        [SerializeField] private RuntimeJsonSession _runtimeJsonSession;

        [Header("Debug")]
        [SerializeField] private bool _verboseLogging = true;

        /// <summary>Raised on the main thread after the plan (re)loads or a step is completed.</summary>
        public event Action OnPlanChanged;

        /// <summary>The whole plan object (overview + steps), or null before the file exists.</summary>
        public JObject Root { get; private set; }
        public bool HasPlan => Root != null;
        public string PlanPath => _planPath;
        /// <summary>
        /// True when a scene-specific offline workflow supplied the plan directly.
        /// In-memory plans never poll or overwrite the normal pipeline output file.
        /// </summary>
        public bool UsesInMemoryPlan { get; private set; }

        public IReadOnlyList<JObject> Steps => _steps;
        public int StepCount => _steps.Count;

        private readonly List<JObject> _steps = new List<JObject>();
        private string _planPath;
        private DateTime _lastWriteUtc;
        private float _pollTimer;
        private bool _warnedMissingPlan;

        /// <summary>Index of the first step with completed == false; -1 when no plan or all done.</summary>
        public int CurrentStepIndex
        {
            get
            {
                for (int i = 0; i < _steps.Count; i++)
                    if (!(bool)_steps[i]["completed"])
                        return i;
                return -1;
            }
        }

        /// <summary>The current step object, or null when there is no plan / all steps are completed.</summary>
        public JObject CurrentStep
        {
            get { int i = CurrentStepIndex; return i >= 0 ? _steps[i] : null; }
        }

        public bool AllCompleted => _steps.Count > 0 && CurrentStepIndex < 0;

        private void Awake()
        {
            if (_runtimeJsonSession == null) _runtimeJsonSession = GetComponent<RuntimeJsonSession>();
            if (_runtimeJsonSession != null)
            {
                _runtimeJsonSession.OnSessionStarted += HandleRuntimeJsonSessionStarted;
                _runtimeJsonSession.OnExistingSessionActivated += HandleExistingSessionActivated;
            }

            // Load in Awake so the plan is ready before any controller connects in Start.
            if (!UsesInMemoryPlan)
                LoadIfChanged(force: true);
        }

        private void OnDestroy()
        {
            if (_runtimeJsonSession != null)
            {
                _runtimeJsonSession.OnSessionStarted -= HandleRuntimeJsonSessionStarted;
                _runtimeJsonSession.OnExistingSessionActivated -= HandleExistingSessionActivated;
            }
        }

        private void Update()
        {
            if (UsesInMemoryPlan) return;

            _pollTimer += Time.unscaledDeltaTime;
            if (_pollTimer < Mathf.Max(0.05f, _pollIntervalSeconds)) return;
            _pollTimer = 0f;
            LoadIfChanged(force: false);
        }

        [ContextMenu("重新加载方案")]
        public void ReloadNow()
        {
            if (UsesInMemoryPlan)
            {
                OnPlanChanged?.Invoke();
                return;
            }

            LoadIfChanged(force: true);
        }

        /// <summary>
        /// Replaces the runtime plan without touching the generated source files.
        /// This is intended for deterministic offline/demo scenes.
        /// </summary>
        public bool LoadInMemoryPlan(string planJson)
        {
            if (string.IsNullOrWhiteSpace(planJson))
            {
                Debug.LogError("[PlanTracker] Cannot load an empty in-memory plan.");
                return false;
            }

            try
            {
                Root = JObject.Parse(planJson);
                ReadSteps();
                UsesInMemoryPlan = true;
                _planPath = null;
                _lastWriteUtc = DateTime.MinValue;
                _warnedMissingPlan = false;
                OnPlanChanged?.Invoke();
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"[PlanTracker] Failed to parse in-memory plan: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// Reloads the generated source plan, ignoring any previous Runtime Session
        /// copy. Used before a new lesson so completed flags from the prior lesson
        /// cannot leak into the next one.
        /// </summary>
        public bool ReloadSourcePlanNow()
        {
            UsesInMemoryPlan = false;
            string sourcePath = ResolveSourcePlanPath();
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
            {
                Root = null;
                _steps.Clear();
                return false;
            }

            try
            {
                Root = JObject.Parse(File.ReadAllText(sourcePath));
                ReadSteps();
                OnPlanChanged?.Invoke();
                return true;
            }
            catch (Exception e)
            {
                Root = null;
                _steps.Clear();
                Debug.LogError($"[PlanTracker] Failed to parse source plan '{sourcePath}': {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// Marks the current step completed, writes the plan file and notifies listeners.
        /// Returns the step that was completed, or null when there is no pending step.
        /// </summary>
        public JObject MarkCurrentStepCompleted()
        {
            int index = CurrentStepIndex;
            if (index < 0) return null;

            var step = _steps[index];
            step["completed"] = true;
            Save();
            if (_verboseLogging)
                Debug.Log($"[PlanTracker] 第 {index + 1} 步“{(string)step["title"]}”已标记完成。" +
                          $"当前进度：{DescribeCurrentStep()}");
            OnPlanChanged?.Invoke();
            return step;
        }

        /// <summary>Human-readable "step N/M: title" (or all-done / no-plan) for logs and prompts.</summary>
        public string DescribeCurrentStep()
        {
            if (!HasPlan) return "尚未加载方案";
            var step = CurrentStep;
            if (step == null)
                return _steps.Count > 0 ? "所有步骤均已完成" : "方案中没有步骤";
            string title = (string)step["title"] ?? (string)step["id"] ?? "未命名";
            return $"步骤 {CurrentStepIndex + 1}/{StepCount}：{title}";
        }

        // =====================================================================
        // File I/O
        // =====================================================================
        private void LoadIfChanged(bool force)
        {
            ResolvePlanPath();
            if (string.IsNullOrEmpty(_planPath)) return;
            if (!File.Exists(_planPath))
            {
                if (!_warnedMissingPlan && _verboseLogging)
                {
                    _warnedMissingPlan = true;
                    Debug.LogWarning($"[PlanTracker] 正在等待方案文件“{_planPath}”。");
                }
                return;
            }

            var writeTime = File.GetLastWriteTimeUtc(_planPath);
            if (!force && writeTime == _lastWriteUtc) return;
            _lastWriteUtc = writeTime;

            try
            {
                Root = JObject.Parse(File.ReadAllText(_planPath));
                ReadSteps();
                if (_verboseLogging) Debug.Log($"[PlanTracker] 方案已加载（{DescribeCurrentStep()}）。");
                OnPlanChanged?.Invoke();
            }
            catch (Exception e)
            {
                Debug.LogError($"[PlanTracker] 无法解析“{_planPath}”：{e.Message}");
            }
        }

        private void ReadSteps()
        {
            _steps.Clear();
            if (Root?["steps"] is JArray arr)
                foreach (var token in arr)
                    if (token is JObject obj)
                        _steps.Add(obj);
        }

        private void Save()
        {
            if (UsesInMemoryPlan || string.IsNullOrEmpty(_planPath) || Root == null) return;
            try
            {
                File.WriteAllText(_planPath, Root.ToString(Formatting.None), Encoding.UTF8);
                _lastWriteUtc = File.GetLastWriteTimeUtc(_planPath);   // don't re-load our own write
            }
            catch (Exception e)
            {
                Debug.LogError($"[PlanTracker] Failed to write '{_planPath}': {e.Message}");
            }
        }

        private void ResolvePlanPath()
        {
            if (_runtimeJsonSession != null && _runtimeJsonSession.HasActiveSession)
            {
                _planPath = _runtimeJsonSession.PlanPath;
                return;
            }

            _planPath = ResolveSourcePlanPath();
        }

        private string ResolveSourcePlanPath()
        {
            string dir = ResolveOutputDirectory();
            string planName = !string.IsNullOrEmpty(_planFileName)
                ? _planFileName
                : (_lightingDesignConfig != null ? _lightingDesignConfig.planFileName : "lighting_plan.json");
            return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, planName);
        }

        private void HandleRuntimeJsonSessionStarted(RuntimeJsonSession session)
        {
            if (session == null || string.IsNullOrEmpty(session.PlanPath)) return;
            if (Root == null)
            {
                Debug.LogWarning("[PlanTracker] Cannot seed the Runtime Session because no lighting plan is loaded.");
                return;
            }

            try
            {
                string directory = Path.GetDirectoryName(session.PlanPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(session.PlanPath, Root.ToString(Formatting.None), Encoding.UTF8);
                _planPath = session.PlanPath;
                _lastWriteUtc = File.GetLastWriteTimeUtc(_planPath);
                _warnedMissingPlan = false;
                OnPlanChanged?.Invoke();
                if (_verboseLogging) Debug.Log($"[PlanTracker] Runtime Session plan: {_planPath}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[PlanTracker] Failed to create Runtime Session plan '{session.PlanPath}': {e.Message}");
            }
        }

        private void HandleExistingSessionActivated(RuntimeJsonSession session)
        {
            _planPath = session?.PlanPath;
            _lastWriteUtc = DateTime.MinValue;
            _warnedMissingPlan = false;
            LoadIfChanged(force: true);
        }

        private string ResolveOutputDirectory()
        {
            string configured = ConfiguredOutputDirectory();

#if UNITY_EDITOR
            return configured;
#else
            // Editor-machine paths (for example C:\...) do not exist in a Quest build.
            // Runtime captures write beside the captured image, which falls back to
            // Application.persistentDataPath on device, so the plan lands in
            // persistentDataPath/output.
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
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
#else
            if (LooksLikeWindowsAbsolutePath(path))
                return "";

            string projectRoot = Application.persistentDataPath;
#endif
            return Path.GetFullPath(Path.Combine(projectRoot, path));
        }

        private static bool LooksLikeWindowsAbsolutePath(string path)
        {
            return path.Length >= 3 &&
                   char.IsLetter(path[0]) &&
                   path[1] == ':' &&
                   (path[2] == '\\' || path[2] == '/');
        }
    }
}
