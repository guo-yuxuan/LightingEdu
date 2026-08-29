using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using LightingDesign;
using LightingTutor;
using OpenAIRealtime.Json;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace LightingUI
{
    /// <summary>
    /// Status bar shared by the Lighting Design workflow and Runtime plan steps.
    /// It can use assigned UGUI references or build a default bar at runtime.
    /// </summary>
    public class LightingStatusBar : MonoBehaviour
    {
        private enum RunnerSignalType { Started, Progress, Completed, Failed }

        private readonly struct RunnerSignal
        {
            public readonly RunnerSignalType Type;
            public readonly string Message;

            public RunnerSignal(RunnerSignalType type, string message = null)
            {
                Type = type;
                Message = message;
            }
        }

        [Header("Workflow Sources")]
        [SerializeField] private LightingDesignCaptureController _captureController;
        [SerializeField] private LightingDesignRunner _runner;
        [SerializeField] private LightingPlanTracker _planTracker;
        [SerializeField] private LightingTutorService _tutorService;
        [SerializeField] private TrainingReportController _trainingReportController;
        [Tooltip("If enabled, an already existing plan is shown when the scene starts. Disable this to always begin with the upload prompt.")]
        [SerializeField] private bool _showExistingPlanOnStart;

        [Header("Manual UI References")]
        [Tooltip("Optional parent retained for compatibility. UI elements are no longer generated automatically.")]
        [SerializeField] private Transform _uiParent;
        [Tooltip("Text used before the tutorial starts: upload, capture, waiting, generation, and errors.")]
        [FormerlySerializedAs("_statusText")]
        [SerializeField] private Text _preTutorialStatusText;
        [Tooltip("Separate text used during the tutorial to display the current step name/status.")]
        [SerializeField] private Text _tutorialStepText;
        [Tooltip("Optional container to show/hide together with the Slider. Leave empty to use the Slider GameObject itself.")]
        [SerializeField] private GameObject _progressRoot;
        [Tooltip("Optional legacy Image fill. For a new setup, bind Progress Slider instead.")]
        [SerializeField] private Image _progressFill;
        [Tooltip("Text displayed beside the Slider during teaching, for example 1/3, 2/3, 3/3.")]
        [FormerlySerializedAs("_progressText")]
        [SerializeField] private Text _progressStageText;
        [Tooltip("Drag your manually created Slider here. Its current min/max range is respected.")]
        [SerializeField] private Slider _progressSlider;
        [Tooltip("Drag the manually positioned Upload Script button here.")]
        [SerializeField] private Button _uploadButton;
        [Tooltip("Drag the manually positioned Start Teaching button here.")]
        [SerializeField] private Button _startTeachingButton;
        [Tooltip("Drag the completion button. Ordinary lessons use it for analysis; target lessons relabel it as Restart.")]
        [SerializeField] private Button _generateReportButton;
        [HideInInspector] [SerializeField] private bool _createUiIfMissing;

        [Header("Lighting Design Text")]
        [TextArea(1, 3)] [SerializeField] private string _uploadScriptPrompt = "请先上传剧本";
        [TextArea(1, 3)] [SerializeField] private string _capturePrompt = "剧本上传完成，请按 A 键拍摄当前场景";
        [TextArea(1, 3)] [SerializeField] private string _targetCapturePrompt = "目标模式已开启，请按 A 键拍摄当前场景";
        [TextArea(1, 3)] [SerializeField] private string _capturingPrompt = "正在拍摄当前场景…";
        [TextArea(1, 3)] [SerializeField] private string _generatingPrompt = "正在生成灯光方案…";
        [TextArea(1, 3)] [SerializeField] private string _targetGeneratingPrompt = "正在根据练习目标生成单步骤方案和参考图…";
        [TextArea(1, 3)] [SerializeField] private string _readyToStartTeachingPrompt = "方案已生成，请点击开始练习";
        [SerializeField] private string _uploadButtonText = "上传剧本";
        [SerializeField] private string _startTeachingButtonText = "开始练习";
        [Tooltip("Optional pipeline detail. Tokens: {PROMPT}, {DETAIL}.")]
        [TextArea(1, 4)] [SerializeField] private string _generationDetailTemplate = "{PROMPT}\n{DETAIL}";
        [SerializeField] private bool _showPipelineProgressDetails;

        [Header("Runtime Step Text")]
        [Tooltip("Tokens: {STEP_NAME}, {CURRENT}, {TOTAL}.")]
        [TextArea(1, 3)] [SerializeField] private string _currentStepTemplate = "当前步骤：{STEP_NAME}";
        [Tooltip("Tokens: {CURRENT}, {TOTAL}.")]
        [SerializeField] private string _progressCounterTemplate = "{CURRENT}/{TOTAL}";
        [Tooltip("Tokens: {CURRENT}, {TOTAL}.")]
        [SerializeField] private string _fallbackStepNameTemplate = "步骤 {CURRENT}";
        [TextArea(1, 3)] [SerializeField] private string _allStepsCompletedPrompt = "所有布光步骤已完成";
        [TextArea(1, 3)] [SerializeField] private string _generatingReportPrompt = "正在生成训练分析报告…";
        [TextArea(1, 3)] [SerializeField] private string _emptyPlanPrompt = "方案中没有可执行步骤";
        [SerializeField] private string _restartButtonText = "重新开始";
        [SerializeField] private string _restartingPrompt = "正在重新开始…";
        [Tooltip("Token: {MESSAGE}.")]
        [TextArea(1, 3)] [SerializeField] private string _errorTemplate = "操作失败：{MESSAGE}";

        [Header("Target Mode Countdown")]
        [Min(0.1f)] [SerializeField] private float _targetPracticeDurationMinutes = 20f;
        [Tooltip("Token: {TIME}, formatted as MM:SS.")]
        [SerializeField] private string _targetCountdownTemplate = "剩余时间 {TIME}";
        [TextArea(1, 3)] [SerializeField] private string _targetCountdownExpiredPrompt = "练习时间已结束，正在返回初始界面…";

        [Header("Auto-created UI Style")]
        [SerializeField] private Vector2 _anchorMin = new Vector2(0.03f, 0.90f);
        [SerializeField] private Vector2 _anchorMax = new Vector2(0.97f, 0.98f);
        [SerializeField] private Color _backgroundColor = new Color(0.035f, 0.055f, 0.09f, 0.92f);
        [SerializeField] private Color _progressBackgroundColor = new Color(1f, 1f, 1f, 0.18f);
        [SerializeField] private Color _progressFillColor = new Color(0.19f, 0.68f, 1f, 1f);
        [SerializeField] private bool _useRoundedProgressBar = true;
        [Range(4f, 31f)] [SerializeField] private float _progressCornerRadius = 30f;
        [SerializeField] private Color _uploadButtonColor = new Color(0.12f, 0.48f, 0.86f, 1f);
        [SerializeField] private Color _startTeachingButtonColor = new Color(0.12f, 0.68f, 0.38f, 1f);
        [SerializeField] private Color _textColor = Color.white;
        [SerializeField] private Font _font;
        [SerializeField] private int _fontSize = 26;
        [SerializeField] private float _progressBarWidth = 420f;
        [SerializeField] private float _buttonWidth = 180f;
        [SerializeField] private Vector2 _buttonAnchorMin = new Vector2(0.78f, 0.54f);
        [SerializeField] private Vector2 _buttonAnchorMax = new Vector2(0.97f, 0.92f);
        [SerializeField] private int _horizontalPadding = 24;
        [SerializeField] private int _verticalPadding = 10;
        [SerializeField] private float _spacing = 18f;

        private readonly ConcurrentQueue<RunnerSignal> _runnerSignals = new ConcurrentQueue<RunnerSignal>();
        private bool _runtimeProgressActive;
        private bool _teachingStarted;
        private bool _teachingStartPending;
        private bool _eventsBound;
        private string _defaultCompletionButtonText;
        private Texture2D _roundedProgressTexture;
        private Sprite _roundedProgressSprite;
        private readonly Dictionary<Graphic, bool> _targetCountdownGraphicStates = new Dictionary<Graphic, bool>();
        private bool _targetCountdownVisualApplied;
        private bool _progressSliderWasInteractable;
        private bool _targetCountdownTextColorCaptured;
        private Color _targetCountdownTextOriginalColor;
        private bool _targetCountdownActive;
        private bool _targetCountdownExpiryHandling;
        private float _targetCountdownRemainingSeconds;
        private int _lastDisplayedCountdownSeconds = -1;

        private void Awake()
        {
            _createUiIfMissing = false;
            MigrateLegacyTeachingText();
            ResolveDependencies();
            EnsureUi();
            CaptureDefaultCompletionButtonText();
        }

        private void OnEnable()
        {
            ResolveDependencies();
            BindEvents();
        }

        private void Start()
        {
            EnsureUi();

            // Target mode always starts from a fresh A-button capture. Do not let
            // a plan generated by an earlier ordinary lesson bypass that capture.
            if (IsTargetModeEnabled())
            {
                ShowCapturePrompt();
            }
            else if (_showExistingPlanOnStart && _planTracker != null && _planTracker.HasPlan)
            {
                _runtimeProgressActive = true;
                _teachingStarted = false;
                _teachingStartPending = false;
                ShowPreTutorialStatus(_readyToStartTeachingPrompt);
                RefreshRuntimeProgress();
                SetUploadButtonVisible(false);
                SetStartTeachingButtonVisible(CanStartTeaching());
            }
            else if (_captureController != null && _captureController.HasUploadedScript)
            {
                ShowCapturePrompt();
            }
            else
            {
                ShowUploadPrompt();
            }
        }

        private void Update()
        {
            while (_runnerSignals.TryDequeue(out RunnerSignal signal))
            {
                switch (signal.Type)
                {
                    case RunnerSignalType.Started:
                        ShowGenerationPrompt();
                        break;
                    case RunnerSignalType.Progress:
                        if (_showPipelineProgressDetails)
                            ShowPreTutorialStatus(ReplaceTokens(_generationDetailTemplate,
                                ("{PROMPT}", CurrentGeneratingPrompt()),
                                ("{DETAIL}", signal.Message)));
                        break;
                    case RunnerSignalType.Completed:
                        EnterRuntimeStage();
                        break;
                    case RunnerSignalType.Failed:
                        ShowError(signal.Message);
                        break;
                    }
                }

            UpdateTargetCountdown();
        }

        private void OnDisable()
        {
            UnbindEvents();
        }

        private void OnValidate()
        {
            _createUiIfMissing = false;
            MigrateLegacyTeachingText();
            _fontSize = Mathf.Max(1, _fontSize);
            _progressBarWidth = Mathf.Max(40f, _progressBarWidth);
            _buttonWidth = Mathf.Max(60f, _buttonWidth);
            _progressCornerRadius = Mathf.Clamp(_progressCornerRadius, 4f, 31f);
            _horizontalPadding = Mathf.Max(0, _horizontalPadding);
            _verticalPadding = Mathf.Max(0, _verticalPadding);
            _spacing = Mathf.Max(0f, _spacing);
            _targetPracticeDurationMinutes = Mathf.Max(0.1f, _targetPracticeDurationMinutes);
            Vector2 minimum = Vector2.Min(_anchorMin, _anchorMax);
            Vector2 maximum = Vector2.Max(_anchorMin, _anchorMax);
            _anchorMin = minimum;
            _anchorMax = maximum;
        }

        /// <summary>Applies English copy for a scene-specific offline presentation.</summary>
        public void UseEnglishLocalization()
        {
            _uploadScriptPrompt = "Upload a script to begin.";
            _capturePrompt = "Script uploaded. Press A to capture the current scene.";
            _targetCapturePrompt = "Press A to capture the current scene.";
            _capturingPrompt = "Capturing current scene...";
            _generatingPrompt = "Generating...";
            _targetGeneratingPrompt = "Generating...";
            _readyToStartTeachingPrompt = "Lighting Design Ready";
            _uploadButtonText = "Upload Script";
            _startTeachingButtonText = "Start Training";
            _currentStepTemplate = "{STEP_NAME}";
            _progressCounterTemplate = "{CURRENT}/{TOTAL}";
            _fallbackStepNameTemplate = "Stage {CURRENT}";
            _allStepsCompletedPrompt = "Task Complete";
            _generatingReportPrompt = "Generating report...";
            _emptyPlanPrompt = "No training stages are available.";
            _restartButtonText = "Restart";
            _defaultCompletionButtonText = "generate report";
            _restartingPrompt = "Restarting...";
            _errorTemplate = "Operation failed: {MESSAGE}";
            _targetCountdownTemplate = "Time remaining {TIME}";
            _targetCountdownExpiredPrompt = "Training time has ended. Returning to the start...";
            SetButtonLabel(_uploadButton, _uploadButtonText);
            SetButtonLabel(_startTeachingButton, _startTeachingButtonText);
        }

        [ContextMenu("显示上传提示")]
        public void ShowUploadPrompt()
        {
            StopTargetCountdown();
            if (IsTargetModeEnabled())
            {
                ShowCapturePrompt();
                return;
            }

            _runtimeProgressActive = false;
            _teachingStarted = false;
            _teachingStartPending = false;
            ShowPreTutorialStatus(_uploadScriptPrompt);
            SetProgressVisible(false);
            SetUploadButtonVisible(true);
            SetStartTeachingButtonVisible(false);
            SetGenerateReportButtonVisible(false);
        }

        [ContextMenu("显示拍摄提示")]
        public void ShowCapturePrompt()
        {
            StopTargetCountdown();
            _runtimeProgressActive = false;
            _teachingStarted = false;
            _teachingStartPending = false;
            ShowPreTutorialStatus(IsTargetModeEnabled() ? _targetCapturePrompt : _capturePrompt);
            SetProgressVisible(false);
            SetUploadButtonVisible(false);
            SetStartTeachingButtonVisible(false);
            SetGenerateReportButtonVisible(false);
        }

        public void ShowCapturingPrompt()
        {
            _runtimeProgressActive = false;
            ShowPreTutorialStatus(_capturingPrompt);
            SetProgressVisible(false);
            SetUploadButtonVisible(false);
            SetStartTeachingButtonVisible(false);
            SetGenerateReportButtonVisible(false);
        }

        [ContextMenu("显示生成提示")]
        public void ShowGenerationPrompt()
        {
            StopTargetCountdown();
            _runtimeProgressActive = false;
            _teachingStartPending = false;
            ShowPreTutorialStatus(CurrentGeneratingPrompt());
            SetProgressVisible(false);
            SetUploadButtonVisible(false);
            SetStartTeachingButtonVisible(false);
            SetGenerateReportButtonVisible(false);
        }

        /// <summary>Switches the bar to plan-step progress. Can also be called by a phase-two UI button.</summary>
        [ContextMenu("进入练习阶段")]
        public void EnterRuntimeStage() => EnterRuntimeStageInternal(reloadSourcePlan: true);

        /// <summary>
        /// Shows the plan-ready state without replacing the tracker's current plan.
        /// Used by deterministic offline/demo scenes that supply an in-memory plan.
        /// </summary>
        public void EnterRuntimeStageWithCurrentPlan() => EnterRuntimeStageInternal(reloadSourcePlan: false);

        private void EnterRuntimeStageInternal(bool reloadSourcePlan)
        {
            StopTargetCountdown();
            _runtimeProgressActive = true;
            _teachingStarted = false;
            _teachingStartPending = false;
            if (_startTeachingButton != null)
                _startTeachingButton.interactable = true;
            if (reloadSourcePlan && _planTracker != null)
                _planTracker.ReloadSourcePlanNow();
            ShowPreTutorialStatus(_readyToStartTeachingPrompt);
            RefreshRuntimeProgress();
            SetUploadButtonVisible(false);
            SetStartTeachingButtonVisible(CanStartTeaching());
            SetGenerateReportButtonVisible(false);
        }

        [ContextMenu("刷新练习进度")]
        public void RefreshRuntimeProgress()
        {
            EnsureUi();
            if (_planTracker == null || !_planTracker.HasPlan)
            {
                ShowTutorialStatus(_emptyPlanPrompt);
                SetProgressVisible(_teachingStarted);
                SetProgress(0f, ReplaceCounter(0, 0));
                SetGenerateReportButtonVisible(false);
                return;
            }

            int total = _planTracker.StepCount;
            if (total <= 0)
            {
                ShowTutorialStatus(_emptyPlanPrompt);
                SetProgressVisible(_teachingStarted);
                SetProgress(0f, ReplaceCounter(0, 0));
                SetGenerateReportButtonVisible(false);
                return;
            }

            int currentIndex = _planTracker.CurrentStepIndex;
            if (currentIndex < 0)
            {
                if (IsTargetExercise())
                    StopTargetCountdown();
                ShowTutorialStatus(_allStepsCompletedPrompt);
                SetProgressVisible(false);
                SetProgress(1f, ReplaceCounter(total, total));
                SetGenerateReportButtonVisible(true);
                return;
            }

            int current = currentIndex + 1;
            JObject step = _planTracker.CurrentStep;
            string title = step != null ? (string)step["title"] : null;
            string id = step != null ? (string)step["id"] : null;
            string stepName = !string.IsNullOrWhiteSpace(title) ? title : id;
            if (string.IsNullOrWhiteSpace(stepName))
            {
                stepName = ReplaceTokens(_fallbackStepNameTemplate,
                    ("{CURRENT}", current.ToString()),
                    ("{TOTAL}", total.ToString()));
            }

            ShowTutorialStatus(ReplaceTokens(_currentStepTemplate,
                ("{STEP_NAME}", stepName),
                ("{CURRENT}", current.ToString()),
                ("{TOTAL}", total.ToString())));
            SetProgressVisible(_teachingStarted);
            SetGenerateReportButtonVisible(false);
            SetProgress((float)current / total, ReplaceCounter(current, total));
        }

        /// <summary>
        /// Moves the existing scene UI into the runtime/post-lesson state without
        /// starting Realtime teaching. Used by the desktop Session replay tool.
        /// </summary>
        public void EnterPostLessonTestStage()
        {
            ResolveDependencies();
            _runtimeProgressActive = true;
            _teachingStarted = true;
            _teachingStartPending = false;
            SetUploadButtonVisible(false);
            SetStartTeachingButtonVisible(false);
            RefreshRuntimeProgress();
        }

        public void ShowError(string message)
        {
            ShowPreTutorialStatus(ReplaceTokens(_errorTemplate, ("{MESSAGE}", message ?? string.Empty)));
            SetProgressVisible(false);
            SetUploadButtonVisible(!IsTargetModeEnabled() &&
                                   (_captureController == null || !_captureController.HasUploadedScript));
            SetStartTeachingButtonVisible(false);
            SetGenerateReportButtonVisible(false);
        }

        /// <summary>UI entry point for the status bar's upload button.</summary>
        public void UploadScript()
        {
            _captureController?.UploadScriptInteractive();
        }

        /// <summary>Starts phase two and consumes the one-shot teaching button.</summary>
        public void StartTeaching()
        {
            if (_teachingStarted || _teachingStartPending || _tutorService == null)
                return;

            _teachingStartPending = true;
            if (_startTeachingButton != null)
                _startTeachingButton.interactable = false;
            SetProgressVisible(false);
            if (IsTargetExercise())
                StartTargetCountdown();
            SetGenerateReportButtonVisible(false);
            _tutorService.StartRuntimeGuidance();
        }

        /// <summary>UI entry point for the action shown after every lesson step is completed.</summary>
        public void GenerateTrainingReport()
        {
            // Target exercises intentionally finish without post-lesson analysis.
            // Their completion button is routed to RestartApplication instead.
            if (IsTargetExercise())
                return;

            if (_trainingReportController == null || _trainingReportController.IsBusy)
                return;

            if (_generateReportButton != null)
                _generateReportButton.interactable = false;
            SetProgressVisible(false);
            ShowTutorialStatus(_generatingReportPrompt);
            _trainingReportController.GenerateReport();
        }

        /// <summary>Reloads the active scene so the learner can start a clean lesson.</summary>
        [ContextMenu("重新开始应用")]
        public void RestartApplication()
        {
            StopTargetCountdown();
            if (_generateReportButton != null)
                _generateReportButton.interactable = false;

            ShowTutorialStatus(_restartingPrompt);
            Scene activeScene = SceneManager.GetActiveScene();
            if (activeScene.buildIndex >= 0)
                SceneManager.LoadScene(activeScene.buildIndex);
            else if (!string.IsNullOrEmpty(activeScene.name))
                SceneManager.LoadScene(activeScene.name);
        }

        private void HandleCompletionButtonClicked()
        {
            if (IsTargetExercise())
                RestartApplication();
            else
                GenerateTrainingReport();
        }

        private void HandleRuntimeGuidanceStarted()
        {
            _teachingStartPending = false;
            _teachingStarted = true;
            if (IsTargetExercise() && !_targetCountdownActive)
                StartTargetCountdown();
            if (_startTeachingButton != null)
                _startTeachingButton.interactable = true;
            SetStartTeachingButtonVisible(false);
            RefreshRuntimeProgress();
        }

        private void HandleRuntimeGuidanceStartFailed(string message)
        {
            StopTargetCountdown();
            _teachingStartPending = false;
            _teachingStarted = false;
            if (_startTeachingButton != null)
            {
                _startTeachingButton.interactable = true;
                _startTeachingButton.gameObject.SetActive(true);
            }
            SetProgressVisible(false);
            ShowPreTutorialStatus(ReplaceTokens(_errorTemplate, ("{MESSAGE}", message ?? string.Empty)));
        }

        private void HandleScriptUploaded() => ShowCapturePrompt();
        private void HandleScriptCleared() => ShowUploadPrompt();
        private void HandleCaptureRequested() => ShowCapturingPrompt();
        private void HandleCaptureStarted() => ShowGenerationPrompt();
        private void HandleCaptureError(string message) => ShowError(message);
        private void HandleRunnerStarted() => _runnerSignals.Enqueue(new RunnerSignal(RunnerSignalType.Started));
        private void HandleRunnerProgress(string message) => _runnerSignals.Enqueue(new RunnerSignal(RunnerSignalType.Progress, message));
        private void HandleRunnerCompleted(LightingDesignResult result) => _runnerSignals.Enqueue(new RunnerSignal(RunnerSignalType.Completed));
        private void HandleRunnerFailed(string message) => _runnerSignals.Enqueue(new RunnerSignal(RunnerSignalType.Failed, message));

        private void HandleReportBusyChanged(bool busy)
        {
            if (_generateReportButton != null)
                _generateReportButton.interactable = !busy;
        }

        private void HandleReportGenerated(string report)
        {
            SetGenerateReportButtonVisible(false);
            ShowTutorialStatus(_allStepsCompletedPrompt);
        }

        private void HandleReportOperationFailed(string message)
        {
            ShowTutorialStatus(ReplaceTokens(_errorTemplate, ("{MESSAGE}", message ?? string.Empty)));
            SetGenerateReportButtonVisible(_planTracker != null && _planTracker.AllCompleted);
        }

        private void HandlePlanChanged()
        {
            if (_runtimeProgressActive)
                RefreshRuntimeProgress();
        }

        private void ResolveDependencies()
        {
            if (_captureController == null) _captureController = GetComponent<LightingDesignCaptureController>();
            if (_captureController == null) _captureController = FindFirstObjectByType<LightingDesignCaptureController>();
            if (_runner == null) _runner = GetComponent<LightingDesignRunner>();
            if (_runner == null) _runner = FindFirstObjectByType<LightingDesignRunner>();
            if (_planTracker == null) _planTracker = FindFirstObjectByType<LightingPlanTracker>();
            if (_tutorService == null) _tutorService = FindFirstObjectByType<LightingTutorService>();
            if (_trainingReportController == null) _trainingReportController = FindFirstObjectByType<TrainingReportController>();
        }

        private bool IsTargetModeEnabled()
        {
            return _captureController != null && _captureController.TargetModeEnabled;
        }

        private bool IsTargetExercise()
        {
            if (string.Equals(
                    (string)_planTracker?.Root?["exercise"]?["mode"],
                    "target",
                    StringComparison.OrdinalIgnoreCase))
                return true;

            return IsTargetModeEnabled();
        }

        private string CurrentGeneratingPrompt()
        {
            return IsTargetModeEnabled() ? _targetGeneratingPrompt : _generatingPrompt;
        }

        private void BindEvents()
        {
            if (_eventsBound) return;

            if (_captureController != null)
            {
                _captureController.OnScriptUploaded?.AddListener(HandleScriptUploaded);
                _captureController.OnScriptCleared?.AddListener(HandleScriptCleared);
                _captureController.OnCaptureRequested?.AddListener(HandleCaptureRequested);
                _captureController.OnCaptureStarted?.AddListener(HandleCaptureStarted);
                _captureController.OnError?.AddListener(HandleCaptureError);
            }

            if (_runner != null)
            {
                _runner.OnStarted += HandleRunnerStarted;
                _runner.OnProgress += HandleRunnerProgress;
                _runner.OnComplete += HandleRunnerCompleted;
                _runner.OnFailed += HandleRunnerFailed;
            }

            if (_planTracker != null)
                _planTracker.OnPlanChanged += HandlePlanChanged;

            if (_tutorService != null)
            {
                _tutorService.OnRuntimeGuidanceStarted += HandleRuntimeGuidanceStarted;
                _tutorService.OnRuntimeGuidanceStartFailed += HandleRuntimeGuidanceStartFailed;
            }

            if (_trainingReportController != null)
            {
                _trainingReportController.OnBusyChanged += HandleReportBusyChanged;
                _trainingReportController.OnReportGenerated += HandleReportGenerated;
                _trainingReportController.OnOperationFailed += HandleReportOperationFailed;
            }

            _uploadButton?.onClick.AddListener(UploadScript);
            _startTeachingButton?.onClick.AddListener(StartTeaching);
            _generateReportButton?.onClick.AddListener(HandleCompletionButtonClicked);

            _eventsBound = true;
        }

        private void UnbindEvents()
        {
            if (!_eventsBound) return;

            if (_captureController != null)
            {
                _captureController.OnScriptUploaded?.RemoveListener(HandleScriptUploaded);
                _captureController.OnScriptCleared?.RemoveListener(HandleScriptCleared);
                _captureController.OnCaptureRequested?.RemoveListener(HandleCaptureRequested);
                _captureController.OnCaptureStarted?.RemoveListener(HandleCaptureStarted);
                _captureController.OnError?.RemoveListener(HandleCaptureError);
            }

            if (_runner != null)
            {
                _runner.OnStarted -= HandleRunnerStarted;
                _runner.OnProgress -= HandleRunnerProgress;
                _runner.OnComplete -= HandleRunnerCompleted;
                _runner.OnFailed -= HandleRunnerFailed;
            }

            if (_planTracker != null)
                _planTracker.OnPlanChanged -= HandlePlanChanged;

            if (_tutorService != null)
            {
                _tutorService.OnRuntimeGuidanceStarted -= HandleRuntimeGuidanceStarted;
                _tutorService.OnRuntimeGuidanceStartFailed -= HandleRuntimeGuidanceStartFailed;
            }

            if (_trainingReportController != null)
            {
                _trainingReportController.OnBusyChanged -= HandleReportBusyChanged;
                _trainingReportController.OnReportGenerated -= HandleReportGenerated;
                _trainingReportController.OnOperationFailed -= HandleReportOperationFailed;
            }

            _uploadButton?.onClick.RemoveListener(UploadScript);
            _startTeachingButton?.onClick.RemoveListener(StartTeaching);
            _generateReportButton?.onClick.RemoveListener(HandleCompletionButtonClicked);

            _eventsBound = false;
        }

        private void EnsureUi()
        {
            // Progress Text is optional for a hand-built bar. When omitted, the
            // fill still represents N/M without overwriting the status label.
            if (_preTutorialStatusText != null && _progressRoot != null && _progressFill != null)
            {
                ConfigureRoundedProgressBar();
                EnsureActionButtons(ResolveActionButtonParent(_preTutorialStatusText.transform.parent));
                return;
            }
            if (!_createUiIfMissing) return;

            Transform parent = ResolveUiParent();
            if (parent == null) return;

            GameObject root = CreateUiObject("LightingStatusBar", parent, typeof(Image), typeof(HorizontalLayoutGroup));
            RectTransform rootRect = (RectTransform)root.transform;
            rootRect.anchorMin = _anchorMin;
            rootRect.anchorMax = _anchorMax;
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;
            root.transform.SetAsLastSibling();
            root.GetComponent<Image>().color = _backgroundColor;

            HorizontalLayoutGroup layout = root.GetComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(_horizontalPadding, _horizontalPadding, _verticalPadding, _verticalPadding);
            layout.spacing = _spacing;
            layout.childAlignment = TextAnchor.MiddleCenter;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = true;

            GameObject statusGo = CreateUiObject("StatusText", root.transform, typeof(Text), typeof(LayoutElement));
            _preTutorialStatusText = statusGo.GetComponent<Text>();
            ConfigureText(_preTutorialStatusText, TextAnchor.MiddleLeft);
            LayoutElement statusLayout = statusGo.GetComponent<LayoutElement>();
            statusLayout.flexibleWidth = 1f;
            statusLayout.minWidth = 200f;

            _progressRoot = CreateUiObject("ProgressBar", root.transform, typeof(Image), typeof(LayoutElement));
            _progressRoot.GetComponent<Image>().color = _progressBackgroundColor;
            LayoutElement progressLayout = _progressRoot.GetComponent<LayoutElement>();
            progressLayout.preferredWidth = _progressBarWidth;
            progressLayout.minWidth = 120f;
            progressLayout.preferredHeight = Mathf.Max(24f, _fontSize + 10f);

            GameObject fillGo = CreateUiObject("Fill", _progressRoot.transform, typeof(Image));
            _progressFill = fillGo.GetComponent<Image>();
            _progressFill.color = _progressFillColor;
            RectTransform fillRect = (RectTransform)fillGo.transform;
            fillRect.anchorMin = Vector2.zero;
            fillRect.anchorMax = Vector2.one;
            fillRect.offsetMin = Vector2.zero;
            fillRect.offsetMax = Vector2.zero;

            GameObject counterGo = CreateUiObject("ProgressText", _progressRoot.transform, typeof(Text));
            _progressStageText = counterGo.GetComponent<Text>();
            ConfigureText(_progressStageText, TextAnchor.MiddleCenter);
            RectTransform counterRect = (RectTransform)counterGo.transform;
            counterRect.anchorMin = Vector2.zero;
            counterRect.anchorMax = Vector2.one;
            counterRect.offsetMin = Vector2.zero;
            counterRect.offsetMax = Vector2.zero;

            ConfigureRoundedProgressBar();
            EnsureActionButtons(root.transform);
        }

        private void ConfigureRoundedProgressBar()
        {
            if (!_useRoundedProgressBar || _progressRoot == null || _progressFill == null)
                return;

            Sprite roundedSprite = GetRoundedProgressSprite();

            Image background = _progressRoot.GetComponent<Image>();
            if (background == null)
                background = _progressRoot.AddComponent<Image>();
            ApplyRoundedSprite(background, roundedSprite, _progressBackgroundColor);
            ApplyRoundedSprite(_progressFill, roundedSprite, _progressFillColor);
        }

        private Sprite GetRoundedProgressSprite()
        {
            if (_roundedProgressSprite != null)
                return _roundedProgressSprite;

            const int size = 64;
            float radius = Mathf.Clamp(_progressCornerRadius, 4f, size * 0.5f - 1f);
            var pixels = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f;
                    float py = y + 0.5f;
                    float closestX = Mathf.Clamp(px, radius, size - radius);
                    float closestY = Mathf.Clamp(py, radius, size - radius);
                    float distance = Vector2.Distance(new Vector2(px, py), new Vector2(closestX, closestY));
                    byte alpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(radius + 0.5f - distance) * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, alpha);
                }
            }

            _roundedProgressTexture = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = "LightingStatusBar Rounded Progress",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            _roundedProgressTexture.SetPixels32(pixels);
            _roundedProgressTexture.Apply(false, true);

            _roundedProgressSprite = Sprite.Create(
                _roundedProgressTexture,
                new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f),
                1f,
                0,
                SpriteMeshType.FullRect,
                new Vector4(radius, radius, radius, radius));
            _roundedProgressSprite.name = "LightingStatusBar Rounded Progress";
            return _roundedProgressSprite;
        }

        private static void ApplyRoundedSprite(Image image, Sprite sprite, Color color)
        {
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
            image.color = color;
            image.raycastTarget = false;
        }

        private Transform ResolveActionButtonParent(Transform fallback)
        {
            if (fallback != null && fallback.GetComponent<HorizontalLayoutGroup>() != null)
                return fallback;

            Transform progressParent = _progressRoot != null ? _progressRoot.transform.parent : null;
            if (progressParent != null && progressParent.GetComponent<HorizontalLayoutGroup>() != null)
                return progressParent;

            return _uiParent != null ? _uiParent : fallback;
        }

        private void EnsureActionButtons(Transform parent)
        {
            // Hand-built buttons still receive the configured labels. Runtime UI
            // creation remains disabled unless the legacy flag is explicitly set.
            SetButtonLabel(_uploadButton, _uploadButtonText);
            SetButtonLabel(_startTeachingButton, _startTeachingButtonText);

            if (!_createUiIfMissing || parent == null) return;

            if (_uploadButton == null)
                _uploadButton = CreateActionButton(parent, "UploadScriptButton", _uploadButtonText, _uploadButtonColor);

            if (_startTeachingButton == null)
            {
                _startTeachingButton = CreateActionButton(parent, "StartTeachingButton", _startTeachingButtonText, _startTeachingButtonColor);
                _startTeachingButton.gameObject.SetActive(false);
            }
        }

        private void MigrateLegacyTeachingText()
        {
            if (string.IsNullOrWhiteSpace(_readyToStartTeachingPrompt) ||
                _readyToStartTeachingPrompt == "方案已生成，请点击“开始教学”" ||
                _readyToStartTeachingPrompt == "Plan ready. Click Start Practice")
                _readyToStartTeachingPrompt = "方案已生成，请点击开始练习";

            if (string.IsNullOrWhiteSpace(_startTeachingButtonText) ||
                _startTeachingButtonText == "开始教学" ||
                _startTeachingButtonText == "Start Practice")
                _startTeachingButtonText = "开始练习";

            if (string.IsNullOrWhiteSpace(_targetGeneratingPrompt) ||
                _targetGeneratingPrompt == "正在根据练习目标生成单步骤方案和参考图…")
                _targetGeneratingPrompt = "正在根据练习目标生成单步骤方案…";

            SetButtonLabel(_uploadButton, _uploadButtonText);
            SetButtonLabel(_startTeachingButton, _startTeachingButtonText);
        }

        private Button CreateActionButton(Transform parent, string name, string label, Color color)
        {
            GameObject buttonGo = CreateUiObject(name, parent, typeof(Image), typeof(Button), typeof(LayoutElement));
            Image background = buttonGo.GetComponent<Image>();
            background.color = color;

            Button button = buttonGo.GetComponent<Button>();
            button.targetGraphic = background;

            LayoutElement buttonLayout = buttonGo.GetComponent<LayoutElement>();
            buttonLayout.preferredWidth = _buttonWidth;
            buttonLayout.minWidth = 90f;
            buttonLayout.preferredHeight = Mathf.Max(32f, _fontSize + 14f);

            RectTransform buttonRect = (RectTransform)buttonGo.transform;
            if (parent.GetComponent<HorizontalLayoutGroup>() == null)
            {
                buttonRect.anchorMin = _buttonAnchorMin;
                buttonRect.anchorMax = _buttonAnchorMax;
                buttonRect.offsetMin = Vector2.zero;
                buttonRect.offsetMax = Vector2.zero;
            }

            GameObject textGo = CreateUiObject("Text", buttonGo.transform, typeof(Text));
            Text text = textGo.GetComponent<Text>();
            ConfigureText(text, TextAnchor.MiddleCenter);
            RectTransform textRect = (RectTransform)textGo.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(8f, 2f);
            textRect.offsetMax = new Vector2(-8f, -2f);
            text.text = label;
            return button;
        }

        private static void SetButtonLabel(Button button, string label)
        {
            if (button == null) return;
            Text text = button.GetComponentInChildren<Text>(true);
            if (text != null)
                text.text = label ?? string.Empty;
        }

        private void CaptureDefaultCompletionButtonText()
        {
            if (_generateReportButton == null || !string.IsNullOrEmpty(_defaultCompletionButtonText))
                return;

            Text text = _generateReportButton.GetComponentInChildren<Text>(true);
            _defaultCompletionButtonText = text != null && !string.IsNullOrWhiteSpace(text.text)
                ? text.text
                : "generate report";
        }

        private Transform ResolveUiParent()
        {
            if (_uiParent != null) return _uiParent;
            if (_preTutorialStatusText != null) return _preTutorialStatusText.transform.parent;
            if (_tutorialStepText != null) return _tutorialStepText.transform.parent;

            Canvas parentCanvas = GetComponentInParent<Canvas>();
            if (parentCanvas == null)
            {
                Canvas[] canvases = FindObjectsByType<Canvas>(FindObjectsSortMode.None);
                for (int i = 0; i < canvases.Length; i++)
                {
                    if (canvases[i].renderMode == RenderMode.WorldSpace)
                    {
                        parentCanvas = canvases[i];
                        break;
                    }
                }
                if (parentCanvas == null && canvases.Length > 0)
                    parentCanvas = canvases[0];
            }

            if (parentCanvas != null)
            {
                _uiParent = parentCanvas.transform;
                return _uiParent;
            }

            GameObject canvasGo = new GameObject("LightingStatusBarCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            Canvas canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            CanvasScaler scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            _uiParent = canvasGo.transform;
            return _uiParent;
        }

        private void ConfigureText(Text text, TextAnchor alignment)
        {
            text.font = _font != null ? _font : BuiltinFont();
            text.fontSize = _fontSize;
            text.color = _textColor;
            text.alignment = alignment;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.raycastTarget = false;
        }

        private void ShowPreTutorialStatus(string value)
        {
            EnsureUi();
            SetTextVisible(_tutorialStepText, false);
            SetTextVisible(_preTutorialStatusText, true);
            if (_preTutorialStatusText != null)
                _preTutorialStatusText.text = value ?? string.Empty;
        }

        private void ShowTutorialStatus(string value)
        {
            EnsureUi();
            if (_tutorialStepText != null)
                _tutorialStepText.text = value ?? string.Empty;

            bool canShowTutorialText = _teachingStarted && _tutorialStepText != null;
            SetTextVisible(_tutorialStepText, canShowTutorialText);
            if (canShowTutorialText)
                SetTextVisible(_preTutorialStatusText, false);
        }

        private static void SetTextVisible(Text text, bool visible)
        {
            if (text != null && text.gameObject.activeSelf != visible)
                text.gameObject.SetActive(visible);
        }

        private void SetProgressVisible(bool visible)
        {
            EnsureUi();
            if (IsTargetExercise())
            {
                SetTargetCountdownVisible(visible && _teachingStarted && _targetCountdownActive);
                return;
            }

            RestoreTargetCountdownVisual();
            bool shouldShow = visible && _teachingStarted;
            GameObject target = _progressRoot != null
                ? _progressRoot
                : (_progressSlider != null ? _progressSlider.gameObject : null);
            if (target != null)
                target.SetActive(shouldShow);
            if (_progressSlider != null && _progressSlider.gameObject != target)
                _progressSlider.gameObject.SetActive(shouldShow);
            if (_progressStageText != null)
                _progressStageText.gameObject.SetActive(shouldShow);
        }

        private void SetUploadButtonVisible(bool visible)
        {
            EnsureUi();
            if (_uploadButton != null)
                _uploadButton.gameObject.SetActive(visible);
        }

        private void SetStartTeachingButtonVisible(bool visible)
        {
            EnsureUi();
            if (_startTeachingButton != null)
                _startTeachingButton.gameObject.SetActive(visible && !_teachingStarted);
        }

        private void SetGenerateReportButtonVisible(bool visible)
        {
            EnsureUi();
            if (_generateReportButton == null) return;

            CaptureDefaultCompletionButtonText();
            bool targetExercise = IsTargetExercise();
            SetButtonLabel(
                _generateReportButton,
                targetExercise ? _restartButtonText : _defaultCompletionButtonText);

            bool shouldShow = visible && _teachingStarted;
            _generateReportButton.gameObject.SetActive(shouldShow);
            _generateReportButton.interactable = shouldShow &&
                (targetExercise || _trainingReportController == null || !_trainingReportController.IsBusy);
        }

        private bool CanStartTeaching()
        {
            return _planTracker != null &&
                   _planTracker.HasPlan &&
                   _planTracker.StepCount > 0 &&
                   !_planTracker.AllCompleted;
        }

        private void SetProgress(float normalized, string counter)
        {
            // Target mode owns the progress-text slot while its timer is running.
            // A plan refresh (for example when the Runtime Session copy is created)
            // must not replace the visible countdown with the ordinary "1/1" text.
            if (IsTargetExercise() && _targetCountdownActive)
            {
                UpdateTargetCountdownDisplay(force: true);
                return;
            }

            normalized = Mathf.Clamp01(normalized);
            if (_progressSlider != null)
            {
                float sliderValue = Mathf.Lerp(_progressSlider.minValue, _progressSlider.maxValue, normalized);
                _progressSlider.SetValueWithoutNotify(sliderValue);
            }

            if (_progressFill != null)
            {
                if (_progressFill.type == Image.Type.Filled && _progressFill.sprite != null)
                {
                    _progressFill.fillAmount = normalized;
                }
                else if (_progressFill.transform is RectTransform fillRect)
                {
                    fillRect.anchorMin = Vector2.zero;
                    fillRect.anchorMax = new Vector2(normalized, 1f);
                    fillRect.offsetMin = Vector2.zero;
                    fillRect.offsetMax = Vector2.zero;
                }
            }

            if (_progressStageText != null)
                _progressStageText.text = counter ?? string.Empty;
        }

        private void StartTargetCountdown()
        {
            _targetCountdownRemainingSeconds = Mathf.Max(0.1f, _targetPracticeDurationMinutes) * 60f;
            _targetCountdownActive = true;
            _targetCountdownExpiryHandling = false;
            _lastDisplayedCountdownSeconds = -1;
            UpdateTargetCountdownDisplay(force: true);
            SetTargetCountdownVisible(true);
        }

        private void StopTargetCountdown()
        {
            _targetCountdownActive = false;
            _lastDisplayedCountdownSeconds = -1;
            SetTargetCountdownVisible(false);
        }

        private void UpdateTargetCountdown()
        {
            if (!_targetCountdownActive || _targetCountdownExpiryHandling)
                return;

            _targetCountdownRemainingSeconds = Mathf.Max(
                0f,
                _targetCountdownRemainingSeconds - Time.unscaledDeltaTime);
            UpdateTargetCountdownDisplay(force: false);

            if (_targetCountdownRemainingSeconds <= 0f)
                HandleTargetCountdownExpired();
        }

        private void UpdateTargetCountdownDisplay(bool force)
        {
            int totalSeconds = Mathf.Max(0, Mathf.CeilToInt(_targetCountdownRemainingSeconds));
            if (!force && totalSeconds == _lastDisplayedCountdownSeconds)
                return;

            _lastDisplayedCountdownSeconds = totalSeconds;
            int minutes = totalSeconds / 60;
            int seconds = totalSeconds % 60;
            string formattedTime = $"{minutes:00}:{seconds:00}";
            if (_progressStageText != null)
                _progressStageText.text = ReplaceTokens(
                    _targetCountdownTemplate,
                    ("{TIME}", formattedTime));
        }

        private async void HandleTargetCountdownExpired()
        {
            if (_targetCountdownExpiryHandling)
                return;

            _targetCountdownExpiryHandling = true;
            _targetCountdownActive = false;
            _targetCountdownRemainingSeconds = 0f;
            UpdateTargetCountdownDisplay(force: true);
            ShowTutorialStatus(_targetCountdownExpiredPrompt);
            SetStartTeachingButtonVisible(false);
            SetGenerateReportButtonVisible(false);

            if (_tutorService != null)
                await _tutorService.EndRuntimeGuidanceAsync("countdown_expired");

            RestartApplication();
        }

        private void SetTargetCountdownVisible(bool visible)
        {
            GameObject target = _progressRoot != null
                ? _progressRoot
                : (_progressSlider != null ? _progressSlider.gameObject : null);
            if (target == null)
                return;

            if (visible)
            {
                target.SetActive(true);
                ApplyTargetCountdownVisual(target);
                if (_progressStageText != null)
                {
                    _progressStageText.gameObject.SetActive(true);
                    UpdateTargetCountdownDisplay(force: true);
                }
            }
            else
            {
                RestoreTargetCountdownVisual();
                target.SetActive(false);
            }
        }

        private void ApplyTargetCountdownVisual(GameObject target)
        {
            if (_targetCountdownVisualApplied || target == null)
                return;

            _targetCountdownGraphicStates.Clear();
            Graphic[] graphics = target.GetComponentsInChildren<Graphic>(includeInactive: true);
            for (int i = 0; i < graphics.Length; i++)
            {
                Graphic graphic = graphics[i];
                if (graphic == null || graphic == _progressStageText)
                    continue;

                _targetCountdownGraphicStates[graphic] = graphic.enabled;
                graphic.enabled = false;
            }

            if (_progressStageText != null)
            {
                if (!_targetCountdownTextColorCaptured)
                {
                    _targetCountdownTextOriginalColor = _progressStageText.color;
                    _targetCountdownTextColorCaptured = true;
                }

                // The hand-built Interface-T progress label is black because it
                // normally sits on the light Slider artwork. Target mode removes
                // that artwork, so force the configured status-bar text colour.
                _progressStageText.enabled = true;
                _progressStageText.color = _textColor;
            }

            if (_progressSlider != null)
            {
                _progressSliderWasInteractable = _progressSlider.interactable;
                _progressSlider.interactable = false;
            }
            _targetCountdownVisualApplied = true;
        }

        private void RestoreTargetCountdownVisual()
        {
            if (!_targetCountdownVisualApplied)
                return;

            foreach (KeyValuePair<Graphic, bool> entry in _targetCountdownGraphicStates)
            {
                if (entry.Key != null)
                    entry.Key.enabled = entry.Value;
            }
            _targetCountdownGraphicStates.Clear();

            if (_progressSlider != null)
                _progressSlider.interactable = _progressSliderWasInteractable;
            if (_progressStageText != null && _targetCountdownTextColorCaptured)
                _progressStageText.color = _targetCountdownTextOriginalColor;
            _targetCountdownTextColorCaptured = false;
            _targetCountdownVisualApplied = false;
        }

        private string ReplaceCounter(int current, int total)
        {
            return ReplaceTokens(_progressCounterTemplate,
                ("{CURRENT}", current.ToString()),
                ("{TOTAL}", total.ToString()));
        }

        private static string ReplaceTokens(string template, params (string token, string value)[] replacements)
        {
            string result = template ?? string.Empty;
            for (int i = 0; i < replacements.Length; i++)
                result = result.Replace(replacements[i].token, replacements[i].value ?? string.Empty);
            return result;
        }

        private static GameObject CreateUiObject(string name, Transform parent, params Type[] components)
        {
            Type[] allComponents = new Type[components.Length + 1];
            allComponents[0] = typeof(RectTransform);
            Array.Copy(components, 0, allComponents, 1, components.Length);
            GameObject go = new GameObject(name, allComponents);
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            return go;
        }

        private void OnDestroy()
        {
            RestoreTargetCountdownVisual();
            if (_roundedProgressSprite != null)
                Destroy(_roundedProgressSprite);
            if (_roundedProgressTexture != null)
                Destroy(_roundedProgressTexture);
        }

        private static Font BuiltinFont()
        {
            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font == null)
                font = Resources.GetBuiltinResource<Font>("Arial.ttf");
            return font;
        }
    }
}
