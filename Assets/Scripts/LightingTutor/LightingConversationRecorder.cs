using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIConfig;
using LightingDesign.Net;
using OpenAIRealtime;
using OpenAIRealtime.Core;
using OpenAIRealtime.Json;
using RuntimeData;
using UnityEngine;

namespace LightingTutor
{
    /// <summary>
    /// Writes one teaching record per Runtime-AI question. Ordinary lessons freeze
    /// the current step and can run a separate vision analysis. Target exercises use
    /// a deliberately minimal question/answer-only record and never retain or analyze
    /// the turn image, step goal, or step parameters.
    ///
    /// This is intentionally separate from RealtimeConversationController's generic
    /// conversation log: it keeps the pedagogical JSON shape stable while the lower
    /// level Realtime log remains useful for protocol/debug history.
    /// </summary>
    [DisallowMultipleComponent]
    public class LightingConversationRecorder : MonoBehaviour
    {
        private const string DefaultAnalysisPrompt =
            "你是一名电影布光教学评估助手。请根据本轮用户发起提问时拍摄的现场图片，" +
            "评估当前布光是否符合该步骤的目标。\n\n" +
            "【步骤 ID】{STEP_ID}\n" +
            "【步骤标题】{STEP_TITLE}\n" +
            "【步骤目标】{STEP_GOAL}\n" +
            "【步骤参数 JSON】\n{STEP_PARAMETERS_JSON}\n\n" +
            "【用户问题】{USER_QUESTION}\n" +
            "【Runtime AI 回复】{AI_RESPONSE}\n\n" +
            "请只输出可直接写入 AI Analysis 字段的简体中文分析，不要输出 JSON、Markdown 代码块或无关寒暄。" +
            "分析应包含：1) 图片中与当前步骤有关的可见布光现状；" +
            "2) 与步骤目标或参数之间的差异；3) 最优先、可实际执行的改进建议。" +
            "无法从图片可靠判断的内容要明确说明，不要臆测。";

        [Header("References (auto-found on this GameObject if empty)")]
        [SerializeField] private RealtimeConversationController _controller;
        [SerializeField] private LightingPlanTracker _tracker;
        [SerializeField] private RuntimeJsonSession _runtimeJsonSession;
        [Tooltip("Open this asset to view and edit every AI model used by the project.")]
        [SerializeField] private AIModelCatalog _aiModels;

        [Header("JSON Output")]
        [Tooltip("Enable the dedicated teaching-turn JSON file. The original Realtime conversation log is unaffected.")]
        public bool writeRecords = true;

        [Tooltip("Output JSON path. Empty or relative paths are resolved under Application.persistentDataPath; absolute paths are used as-is.")]
        public string outputFilePath = "LightingTutor/lesson_turn_records.json";

        [Tooltip("Keep prior runs in the same file under sessions. Disable to start a new file on every app launch.")]
        public bool appendSessions = true;

        [Header("AI Analysis")]
        [Tooltip("Run a separate image-analysis request after each ordinary Runtime response. Target exercises always skip it.")]
        public bool analyzeImages = true;

        [Tooltip("Vision-capable Chat Completions model used only for the AI Analysis field.")]
        [HideInInspector]
        public string analysisModel = "gpt-4o-mini";

        [Tooltip("Chat Completions endpoint. Override this for Azure/OpenAI-compatible relays.")]
        [HideInInspector]
        public string analysisEndpoint = "https://api.openai.com/v1/chat/completions";

        [Tooltip("Image detail sent to the analysis model: low, high, or auto.")]
        public string analysisImageDetail = "low";

        [Tooltip("Maximum time an image captured immediately before a typed question may be reused for that question.")]
        [Min(0.1f)]
        public float recentImageMaxAgeSeconds = 20f;

        [Tooltip("Timeout for the independent AI Analysis request.")]
        [Min(5)]
        public int analysisTimeoutSeconds = 45;

        [Tooltip("Maximum tokens reserved for the AI Analysis response.")]
        [Min(64)]
        public int analysisMaxTokens = 700;

        [Header("AI Analysis Prompt (public — edit freely)")]
        [Tooltip("Available placeholders: {STEP_ID}, {STEP_TITLE}, {STEP_GOAL}, {STEP_PARAMETERS_JSON}, {USER_QUESTION}, {AI_RESPONSE}.")]
        [TextArea(12, 32)]
        public string analysisPrompt = DefaultAnalysisPrompt;

        [Header("Debug")]
        public bool verboseLogging = false;

        /// <summary>Resolved absolute output path after Awake, or null when disabled.</summary>
        public string ResolvedOutputFilePath => _resolvedOutputPath;

        /// <summary>Raised whenever a question record is created or updated.</summary>
        public event Action<JObject> OnRecordUpdated;

        /// <summary>
        /// Waits until the active learner turn is persisted and every queued image
        /// analysis has finished. Report generation uses this as a consistency
        /// boundary so it does not read a half-written final turn.
        /// </summary>
        public async Task WaitForIdleAsync(CancellationToken cancellationToken)
        {
            while (_currentTurn != null && _currentTurn.HasQuestion && !_currentTurn.Finalized)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(50, cancellationToken);
            }

            await _analysisGate.WaitAsync(cancellationToken);
            _analysisGate.Release();
        }

        private sealed class TurnContext
        {
            public int TurnId;
            public string Source;
            public string StartedUtc;
            public bool QuestionAnswerOnly;
            public StepSnapshot Step;
            public byte[] ImageBytes;
            public string ImageCapturedUtc;
            public string UserQuestion;
            public string AudioTranscriptDeltas = "";
            public string AudioTranscriptFinal = "";
            public string TextDeltas = "";
            public string TextFinal = "";
            public bool HasQuestion;
            public bool Finalized;
            public string TerminalStatus;
            public JObject Record;
        }

        private struct StepSnapshot
        {
            public string Id;
            public string Title;
            public string Goal;
            public string GoalSource;
            public string ParametersJson;
            public int Index;
        }

        private RealtimeClient _client;
        private CancellationTokenSource _cancellation;
        private bool _subscribed;
        private string _resolvedOutputPath;
        private JObject _root;
        private JArray _sessions;
        private JObject _session;
        private JArray _records;
        private int _recordIndex;
        private TurnContext _currentTurn;
        private byte[] _recentUnassignedImage;
        private DateTime _recentUnassignedImageUtc;
        private string _recentUnassignedImageCapturedUtc;
        // Preserve turn order and avoid overlapping image requests / JSON writes.
        // A later PTT turn waits here; it never cancels or replaces the earlier image.
        private readonly SemaphoreSlim _analysisGate = new SemaphoreSlim(1, 1);

        private void Awake()
        {
            if (_controller == null) _controller = GetComponent<RealtimeConversationController>();
            if (_tracker == null) _tracker = GetComponent<LightingPlanTracker>();
            if (_runtimeJsonSession == null) _runtimeJsonSession = GetComponent<RuntimeJsonSession>();

            if (_controller == null || _tracker == null)
            {
                Debug.LogError("[TeachingRecord] Assign a RealtimeConversationController and LightingPlanTracker.");
                enabled = false;
                return;
            }

            if (_runtimeJsonSession != null)
                _runtimeJsonSession.OnSessionStarted += HandleRuntimeJsonSessionStarted;
            InitializeLog();
            _cancellation = new CancellationTokenSource();
        }

        private void Start()
        {
            if (!writeRecords) return;
            _client = _controller != null ? _controller.Client : null;
            if (_client == null)
            {
                Debug.LogError("[TeachingRecord] RealtimeConversationController has no client; recorder disabled.");
                enabled = false;
                return;
            }

            Subscribe();
        }

        private void OnDestroy()
        {
            if (_currentTurn != null && _currentTurn.HasQuestion && !_currentTurn.Finalized)
                FinalizeTurn(_currentTurn, "session_ended", runImageAnalysis: false);

            Unsubscribe();
            if (_runtimeJsonSession != null)
                _runtimeJsonSession.OnSessionStarted -= HandleRuntimeJsonSessionStarted;
            try { _cancellation?.Cancel(); } catch { /* application is closing */ }
            _cancellation?.Dispose();
        }

        private void Subscribe()
        {
            if (_subscribed) return;

            _controller.OnUserTurnStarted += HandleUserTurnStarted;
            _controller.OnUserTurnImageCaptured += HandleUserTurnImageCaptured;
            _controller.OnUserQuestionSubmitted += HandleUserQuestionSubmitted;
            _client.OnAssistantTranscriptDelta += HandleAssistantTranscriptDelta;
            _client.OnAssistantTranscriptDone += HandleAssistantTranscriptDone;
            _client.OnAssistantTextDelta += HandleAssistantTextDelta;
            _client.OnAssistantTextDone += HandleAssistantTextDone;
            _client.OnResponseDone += HandleResponseDone;
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;

            if (_controller != null)
            {
                _controller.OnUserTurnStarted -= HandleUserTurnStarted;
                _controller.OnUserTurnImageCaptured -= HandleUserTurnImageCaptured;
                _controller.OnUserQuestionSubmitted -= HandleUserQuestionSubmitted;
            }

            if (_client != null)
            {
                _client.OnAssistantTranscriptDelta -= HandleAssistantTranscriptDelta;
                _client.OnAssistantTranscriptDone -= HandleAssistantTranscriptDone;
                _client.OnAssistantTextDelta -= HandleAssistantTextDelta;
                _client.OnAssistantTextDone -= HandleAssistantTextDone;
                _client.OnResponseDone -= HandleResponseDone;
            }

            _subscribed = false;
        }

        // =====================================================================
        // Turn correlation
        // =====================================================================
        private void HandleUserTurnStarted(int turnId, string source)
        {
            if (!LogReady || turnId <= 0) return;

            // A new question while the prior assistant is still speaking is a
            // barge-in. Preserve the previous record with its partial response.
            if (_currentTurn != null && _currentTurn.HasQuestion && !_currentTurn.Finalized)
                FinalizeTurn(_currentTurn, "interrupted");

            _currentTurn = CreateTurnContext(turnId, source);
        }

        private void HandleUserTurnImageCaptured(int turnId, byte[] jpeg)
        {
            if (!LogReady || jpeg == null || jpeg.Length == 0) return;

            // Target exercises still send the image to the Realtime tutor so it can
            // judge the goal. The teaching recorder, however, intentionally keeps
            // only the learner question and tutor answer for this mode.
            if (IsTargetExercise()) return;
            if (turnId <= 0)
            {
                _recentUnassignedImage = CopyBytes(jpeg);
                _recentUnassignedImageUtc = DateTime.UtcNow;
                _recentUnassignedImageCapturedUtc = UtcNowString();
                return;
            }

            if (_currentTurn == null || _currentTurn.TurnId != turnId || _currentTurn.HasQuestion && _currentTurn.Finalized)
                return;

            _currentTurn.ImageBytes = CopyBytes(jpeg);
            _currentTurn.ImageCapturedUtc = UtcNowString();
        }

        private void HandleUserQuestionSubmitted(int turnId, string question, string source)
        {
            if (!LogReady || string.IsNullOrWhiteSpace(question)) return;

            if (_currentTurn == null || _currentTurn.TurnId != turnId)
            {
                if (_currentTurn != null && _currentTurn.HasQuestion && !_currentTurn.Finalized)
                    FinalizeTurn(_currentTurn, "interrupted");
                _currentTurn = CreateTurnContext(turnId, source);
            }

            if (_currentTurn.HasQuestion)
                return; // A duplicate final transcript for the same local turn.

            var recordedTurn = _currentTurn;
            if (!recordedTurn.QuestionAnswerOnly)
                AttachRecentUnassignedImageIfEligible(recordedTurn);
            recordedTurn.HasQuestion = true;
            recordedTurn.UserQuestion = question.Trim();
            recordedTurn.Record = BuildRecord(recordedTurn);
            _records.Add(recordedTurn.Record);
            UpdateAndWrite(recordedTurn.Record);

            // Input transcription can arrive after the assistant has already
            // finished speaking. In that ordering, the final transcript was kept
            // on this local context and can now be committed safely.
            if (HasFinalAssistantOutput(recordedTurn))
            {
                var completed = recordedTurn;
                FinalizeTurn(completed, "completed");
                if (ReferenceEquals(_currentTurn, completed)) _currentTurn = null;
            }

            if (verboseLogging)
                Debug.Log($"[TeachingRecord] Turn {_recordIndex}: step '{recordedTurn.Step.Title}', user question recorded.");
        }

        private void HandleAssistantTranscriptDelta(string delta)
        {
            if (!CanReceiveAssistantText() || string.IsNullOrEmpty(delta)) return;
            _currentTurn.AudioTranscriptDeltas += delta;
            UpdateAssistantPreview(_currentTurn);
        }

        private void HandleAssistantTranscriptDone(string transcript)
        {
            if (!CanReceiveAssistantText()) return;
            if (!string.IsNullOrWhiteSpace(transcript))
                _currentTurn.AudioTranscriptFinal = transcript.Trim();
            UpdateAssistantPreview(_currentTurn);
            FinalizeAfterAssistantOutput();
        }

        private void HandleAssistantTextDelta(string delta)
        {
            if (!CanReceiveAssistantText() || string.IsNullOrEmpty(delta)) return;
            _currentTurn.TextDeltas += delta;
            UpdateAssistantPreview(_currentTurn);
        }

        private void HandleAssistantTextDone(string text)
        {
            if (!CanReceiveAssistantText()) return;
            if (!string.IsNullOrWhiteSpace(text))
                _currentTurn.TextFinal = text.Trim();
            UpdateAssistantPreview(_currentTurn);
            FinalizeAfterAssistantOutput();
        }

        private void HandleResponseDone()
        {
            if (!CanReceiveAssistantText() || !_currentTurn.HasQuestion) return;
            var completed = _currentTurn;
            FinalizeTurn(completed, "completed");
            if (ReferenceEquals(_currentTurn, completed))
                _currentTurn = null;
        }

        private bool CanReceiveAssistantText()
        {
            return LogReady && _currentTurn != null && !_currentTurn.Finalized;
        }

        private void FinalizeAfterAssistantOutput()
        {
            if (_currentTurn == null || !_currentTurn.HasQuestion ||
                _currentTurn.Record == null || _currentTurn.Finalized ||
                !HasFinalAssistantOutput(_currentTurn))
                return;

            var completed = _currentTurn;
            FinalizeTurn(completed, "completed");
            if (ReferenceEquals(_currentTurn, completed))
                _currentTurn = null;
        }

        private static bool HasFinalAssistantOutput(TurnContext turn)
        {
            return turn != null && (!string.IsNullOrWhiteSpace(turn.AudioTranscriptFinal) ||
                                    !string.IsNullOrWhiteSpace(turn.TextFinal));
        }

        private TurnContext CreateTurnContext(int turnId, string source)
        {
            bool questionAnswerOnly = IsTargetExercise();
            return new TurnContext
            {
                TurnId = turnId,
                Source = source ?? "",
                StartedUtc = UtcNowString(),
                QuestionAnswerOnly = questionAnswerOnly,
                Step = questionAnswerOnly ? default : CaptureCurrentStep(),
            };
        }

        // =====================================================================
        // Record creation and persistence
        // =====================================================================
        private JObject BuildRecord(TurnContext turn)
        {
            _recordIndex++;

            if (turn.QuestionAnswerOnly)
            {
                return new JObject
                {
                    ["recordId"] = Guid.NewGuid().ToString("N"),
                    ["turnIndex"] = _recordIndex,
                    ["askedUtc"] = turn.StartedUtc,
                    ["updatedUtc"] = turn.StartedUtc,
                    ["status"] = "waiting_for_ai_response",
                    ["inputSource"] = turn.Source,
                    ["userQuestion"] = turn.UserQuestion ?? "",
                    ["aiResponse"] = "",
                };
            }

            return new JObject
            {
                ["recordId"] = Guid.NewGuid().ToString("N"),
                ["turnIndex"] = _recordIndex,
                ["askedUtc"] = turn.StartedUtc,
                ["updatedUtc"] = turn.StartedUtc,
                ["status"] = "waiting_for_ai_response",
                ["inputSource"] = turn.Source,

                // Required teaching fields.
                ["stepId"] = turn.Step.Id,
                ["stepTitle"] = turn.Step.Title,
                ["stepGoal"] = turn.Step.Goal,
                ["userQuestion"] = turn.UserQuestion ?? "",
                ["aiResponse"] = "",
                ["aiAnalysis"] = "",

                // Extra source metadata makes future schemas/audits extendable
                // without having to re-parse the original plan.
                ["stepIndex"] = turn.Step.Index,
                ["stepGoalSource"] = turn.Step.GoalSource,
                ["stepParametersJson"] = turn.Step.ParametersJson,
                ["imageCapturedUtc"] = turn.ImageCapturedUtc ?? "",
                ["imageAvailable"] = turn.ImageBytes != null && turn.ImageBytes.Length > 0,
                ["analysisStatus"] = "not_started",
            };
        }

        private void UpdateAssistantPreview(TurnContext turn)
        {
            if (turn?.Record == null || turn.Finalized) return;
            turn.Record["aiResponse"] = ResolveAssistantResponse(turn);
            turn.Record["status"] = "assistant_streaming";
            UpdateAndWrite(turn.Record);
        }

        private void FinalizeTurn(TurnContext turn, string terminalStatus, bool runImageAnalysis = true)
        {
            if (turn == null || turn.Record == null || turn.Finalized) return;

            turn.Finalized = true;
            turn.TerminalStatus = string.IsNullOrEmpty(terminalStatus) ? "completed" : terminalStatus;
            turn.Record["aiResponse"] = ResolveAssistantResponse(turn);
            turn.Record["responseCompletedUtc"] = UtcNowString();
            turn.Record["status"] = turn.TerminalStatus;

            if (turn.QuestionAnswerOnly)
            {
                UpdateAndWrite(turn.Record);
                return;
            }

            if (!runImageAnalysis)
            {
                turn.Record["analysisStatus"] = "skipped_session_ended";
                UpdateAndWrite(turn.Record);
                return;
            }

            if (!analyzeImages)
            {
                turn.Record["analysisStatus"] = "skipped_disabled";
                UpdateAndWrite(turn.Record);
                return;
            }

            if (turn.ImageBytes == null || turn.ImageBytes.Length == 0)
            {
                turn.Record["analysisStatus"] = "skipped_no_turn_image";
                UpdateAndWrite(turn.Record);
                return;
            }

            var realtimeConfig = _controller != null ? _controller.Config : null;
            string apiKey = realtimeConfig != null ? realtimeConfig.ResolveApiKey() : null;
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                turn.Record["analysisStatus"] = "skipped_no_api_key";
                UpdateAndWrite(turn.Record);
                Debug.LogWarning("[TeachingRecord] AI Analysis skipped: no API key resolved from RealtimeConfig.");
                return;
            }

            turn.Record["status"] = "analysis_pending";
            turn.Record["analysisStatus"] = "pending";
            UpdateAndWrite(turn.Record);
            _ = AnalyzeTurnAsync(turn, apiKey, realtimeConfig.BuildProxy());
        }

        private async Task AnalyzeTurnAsync(TurnContext turn, string apiKey, System.Net.IWebProxy proxy)
        {
            bool enteredGate = false;
            try
            {
                await _analysisGate.WaitAsync(_cancellation.Token);
                enteredGate = true;

                string prompt = BuildAnalysisPrompt(turn);
                using (var client = new LightingImageAnalysisClient(
                           apiKey,
                           _aiModels != null
                               ? _aiModels.lessonImageReview.ResolveModel(analysisModel)
                               : analysisModel,
                           _aiModels != null
                               ? _aiModels.lessonImageReview.ResolveEndpoint(analysisEndpoint)
                               : analysisEndpoint,
                           proxy,
                           Mathf.Max(5, analysisTimeoutSeconds),
                           Mathf.Max(64, analysisMaxTokens),
                           analysisImageDetail))
                {
                    string analysis = await client.AnalyzeAsync(prompt, turn.ImageBytes, _cancellation.Token);
                    turn.Record["aiAnalysis"] = analysis ?? "";
                    turn.Record["analysisStatus"] = "completed";
                    turn.Record["status"] = turn.TerminalStatus;
                    turn.Record["analysisCompletedUtc"] = UtcNowString();
                    UpdateAndWrite(turn.Record);

                    if (verboseLogging)
                        Debug.Log($"[TeachingRecord] AI Analysis completed for turn {(int)turn.Record["turnIndex"]}.");
                }
            }
            catch (OperationCanceledException)
            {
                // Do not overwrite a usable partial record while the app is closing.
                if (turn.Record != null && (string)turn.Record["analysisStatus"] == "pending")
                {
                    turn.Record["analysisStatus"] = "cancelled";
                    turn.Record["status"] = turn.TerminalStatus;
                    UpdateAndWrite(turn.Record);
                }
            }
            catch (Exception e)
            {
                if (turn.Record != null)
                {
                    turn.Record["analysisStatus"] = "failed";
                    turn.Record["analysisError"] = e.Message;
                    turn.Record["status"] = turn.TerminalStatus;
                    UpdateAndWrite(turn.Record);
                }
                Debug.LogWarning($"[TeachingRecord] AI Analysis failed: {e.Message}");
            }
            finally
            {
                if (enteredGate) _analysisGate.Release();
            }
        }

        private string BuildAnalysisPrompt(TurnContext turn)
        {
            string template = string.IsNullOrWhiteSpace(analysisPrompt) ? DefaultAnalysisPrompt : analysisPrompt;
            return template
                .Replace("{STEP_ID}", turn.Step.Id ?? "")
                .Replace("{STEP_TITLE}", turn.Step.Title ?? "")
                .Replace("{STEP_GOAL}", turn.Step.Goal ?? "")
                .Replace("{STEP_PARAMETERS_JSON}", turn.Step.ParametersJson ?? "{}")
                .Replace("{USER_QUESTION}", turn.UserQuestion ?? "")
                .Replace("{AI_RESPONSE}", ResolveAssistantResponse(turn));
        }

        private static string ResolveAssistantResponse(TurnContext turn)
        {
            if (!string.IsNullOrWhiteSpace(turn.AudioTranscriptFinal)) return turn.AudioTranscriptFinal;
            if (!string.IsNullOrWhiteSpace(turn.TextFinal)) return turn.TextFinal;
            if (!string.IsNullOrWhiteSpace(turn.AudioTranscriptDeltas)) return turn.AudioTranscriptDeltas.Trim();
            return turn.TextDeltas?.Trim() ?? "";
        }

        private void InitializeLog()
        {
            if (!writeRecords) return;
            if (_runtimeJsonSession != null && !_runtimeJsonSession.HasActiveSession) return;

            _resolvedOutputPath = ResolveOutputPath();
            if (string.IsNullOrEmpty(_resolvedOutputPath))
            {
                Debug.LogWarning("[TeachingRecord] Output path is empty; recorder disabled.");
                writeRecords = false;
                return;
            }

            _root = LoadRoot();
            _sessions = _root["sessions"] as JArray;
            if (_sessions == null)
            {
                _sessions = new JArray();
                _root["sessions"] = _sessions;
            }

            var now = UtcNowString();
            _records = new JArray();
            _session = new JObject
            {
                ["sessionId"] = Guid.NewGuid().ToString("N"),
                ["startedUtc"] = now,
                ["updatedUtc"] = now,
                ["timeZone"] = RuntimeJsonClock.TimeZoneLabel,
                ["sceneName"] = gameObject.scene.name ?? "",
                ["recorderObject"] = name ?? "",
                ["recordingMode"] = IsTargetExercise()
                    ? "question_answer_only"
                    : "step_image_analysis",
                ["records"] = _records,
            };
            _sessions.Add(_session);
            UpdateAndWrite(null);

            if (verboseLogging)
                Debug.Log($"[TeachingRecord] JSON output: {_resolvedOutputPath}");
        }

        private JObject LoadRoot()
        {
            if (appendSessions && File.Exists(_resolvedOutputPath))
            {
                try
                {
                    var existing = JObject.Parse(File.ReadAllText(_resolvedOutputPath, Encoding.UTF8));
                    if (existing["sessions"] is JArray) return existing;

                    // Gracefully preserve a simple legacy root containing records.
                    if (existing["records"] is JArray legacyRecords)
                    {
                        var migrated = CreateRoot();
                        var sessions = migrated["sessions"] as JArray;
                        sessions?.Add(new JObject
                        {
                            ["sessionId"] = "legacy",
                            ["startedUtc"] = (string)existing["createdUtc"] ?? "",
                            ["updatedUtc"] = (string)existing["updatedUtc"] ?? "",
                            ["records"] = legacyRecords,
                        });
                        return migrated;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[TeachingRecord] Could not load existing JSON; a new root will be created. {e.Message}");
                }
            }

            return CreateRoot();
        }

        private JObject CreateRoot()
        {
            var now = UtcNowString();
            return new JObject
            {
                ["schemaVersion"] = 1,
                ["application"] = Application.productName ?? "",
                ["createdUtc"] = now,
                ["updatedUtc"] = now,
                ["timeZone"] = RuntimeJsonClock.TimeZoneLabel,
                ["sessions"] = new JArray(),
            };
        }

        private string ResolveOutputPath()
        {
            if (_runtimeJsonSession != null && _runtimeJsonSession.HasActiveSession)
                return _runtimeJsonSession.TeachingRecordsPath;

            string configured = string.IsNullOrWhiteSpace(outputFilePath)
                ? Path.Combine("LightingTutor", "lesson_turn_records.json")
                : outputFilePath.Trim();
            return Path.IsPathRooted(configured)
                ? configured
                : Path.Combine(Application.persistentDataPath, configured);
        }

        private void HandleRuntimeJsonSessionStarted(RuntimeJsonSession session)
        {
            if (_currentTurn != null && _currentTurn.HasQuestion && !_currentTurn.Finalized)
                FinalizeTurn(_currentTurn, "session_ended", runImageAnalysis: false);

            _currentTurn = null;
            _recentUnassignedImage = null;
            _root = null;
            _sessions = null;
            _session = null;
            _records = null;
            _resolvedOutputPath = null;
            _recordIndex = 0;
            InitializeLog();
        }

        private bool IsTargetExercise()
        {
            return string.Equals(
                (string)_tracker?.Root?["exercise"]?["mode"],
                "target",
                StringComparison.OrdinalIgnoreCase);
        }

        private bool LogReady => writeRecords && _root != null && _session != null &&
                                 _records != null && !string.IsNullOrEmpty(_resolvedOutputPath);

        private void UpdateAndWrite(JObject changedRecord)
        {
            if (!LogReady) return;

            var now = UtcNowString();
            _root["updatedUtc"] = now;
            _session["updatedUtc"] = now;
            if (changedRecord != null) changedRecord["updatedUtc"] = now;

            try
            {
                string directory = Path.GetDirectoryName(_resolvedOutputPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(_resolvedOutputPath, ToPrettyJson(_root), Encoding.UTF8);
                if (changedRecord != null) OnRecordUpdated?.Invoke(changedRecord);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[TeachingRecord] Failed to write JSON: {e.Message}");
            }
        }

        // =====================================================================
        // Step snapshotting
        // =====================================================================
        private StepSnapshot CaptureCurrentStep()
        {
            var step = _tracker != null ? _tracker.CurrentStep : null;
            if (step == null)
            {
                var overview = _tracker?.Root?["overview"] as JObject;
                return new StepSnapshot
                {
                    Id = "",
                    Title = _tracker != null && _tracker.AllCompleted ? "全部步骤已完成" : "",
                    Goal = FirstText(overview?["完整性建议"], overview?["Completeness Recommendations"],
                                     overview?["completeness_recommendations"], overview?["goal"], overview?["目标"]),
                    GoalSource = overview != null ? "overview" : "missing",
                    ParametersJson = "{}",
                    Index = _tracker != null ? _tracker.CurrentStepIndex + 1 : 0,
                };
            }

            var parameters = step["parameters"] as JObject;
            string directGoal = FirstText(step["goal"], step["stepGoal"], step["objective"],
                                          step["目标"], step["步骤目标"], step["description"]);
            string parameterGoal = FirstText(parameters?["目标"], parameters?["goal"],
                                             parameters?["步骤目标"], parameters?["objective"]);
            string rationale = FirstText(parameters?["理由"], parameters?["rationale"], parameters?["说明"]);

            string goal;
            string goalSource;
            if (!string.IsNullOrWhiteSpace(directGoal))
            {
                goal = directGoal;
                goalSource = "step.goal";
            }
            else if (!string.IsNullOrWhiteSpace(parameterGoal))
            {
                goal = parameterGoal;
                goalSource = "parameters.目标";
            }
            else if (!string.IsNullOrWhiteSpace(rationale))
            {
                goal = rationale;
                goalSource = "parameters.理由";
            }
            else
            {
                goal = parameters != null ? parameters.ToString(Formatting.None) : "";
                goalSource = parameters != null ? "parameters_fallback" : "missing";
            }

            string id = FirstText(step["id"], step["stepId"], step["步骤ID"]);
            string title = FirstText(step["title"], step["stepTitle"], step["标题"], id);
            return new StepSnapshot
            {
                Id = id,
                Title = title,
                Goal = goal,
                GoalSource = goalSource,
                ParametersJson = parameters != null ? parameters.ToString(Formatting.None) : "{}",
                Index = _tracker != null ? _tracker.CurrentStepIndex + 1 : 0,
            };
        }

        private static string FirstText(params JToken[] tokens)
        {
            if (tokens == null) return "";
            foreach (var token in tokens)
            {
                string text = (string)token;
                if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
            }
            return "";
        }

        private static byte[] CopyBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            var copy = new byte[bytes.Length];
            Buffer.BlockCopy(bytes, 0, copy, 0, bytes.Length);
            return copy;
        }

        private void AttachRecentUnassignedImageIfEligible(TurnContext turn)
        {
            if (turn == null || turn.ImageBytes != null || _recentUnassignedImage == null) return;

            double ageSeconds = (DateTime.UtcNow - _recentUnassignedImageUtc).TotalSeconds;
            if (ageSeconds < 0d || ageSeconds > Mathf.Max(0.1f, recentImageMaxAgeSeconds)) return;

            turn.ImageBytes = CopyBytes(_recentUnassignedImage);
            turn.ImageCapturedUtc = _recentUnassignedImageCapturedUtc;
            _recentUnassignedImage = null; // one capture belongs to at most one later text turn
            _recentUnassignedImageCapturedUtc = null;
        }

        // =====================================================================
        // Vision request and compact JSON pretty printer
        // =====================================================================
        private sealed class LightingImageAnalysisClient : IDisposable
        {
            private readonly string _model;
            private readonly string _endpoint;
            private readonly int _maxTokens;
            private readonly string _detail;
            private readonly OpenAIHttp _http;

            public LightingImageAnalysisClient(string apiKey, string model, string endpoint,
                                               System.Net.IWebProxy proxy, int timeoutSeconds,
                                               int maxTokens, string detail)
            {
                _model = string.IsNullOrWhiteSpace(model) ? "gpt-4o-mini" : model;
                _endpoint = string.IsNullOrWhiteSpace(endpoint)
                    ? "https://api.openai.com/v1/chat/completions"
                    : endpoint;
                _maxTokens = maxTokens;
                _detail = string.IsNullOrWhiteSpace(detail) ? "low" : detail;
                _http = new OpenAIHttp(apiKey, proxy, timeoutSeconds);
            }

            public async Task<string> AnalyzeAsync(string prompt, byte[] jpeg, CancellationToken cancellationToken)
            {
                var dataUrl = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg);
                var body = new JObject
                {
                    ["model"] = _model,
                    ["messages"] = new JArray
                    {
                        new JObject { ["role"] = "system", ["content"] = prompt ?? "" },
                        new JObject
                        {
                            ["role"] = "user",
                            ["content"] = new JArray
                            {
                                new JObject { ["type"] = "text", ["text"] = "请根据当前回合上下文和这张现场图片，用简体中文完成 AI Analysis。" },
                                new JObject
                                {
                                    ["type"] = "image_url",
                                    ["image_url"] = new JObject
                                    {
                                        ["url"] = dataUrl,
                                        ["detail"] = _detail,
                                    },
                                },
                            },
                        },
                    },
                    // Newer Chat Completions models reject the legacy max_tokens
                    // field. max_completion_tokens is the supported output budget.
                    ["max_completion_tokens"] = _maxTokens,
                };

                string responseText = await _http.PostJsonAsync(_endpoint, body.ToString(Formatting.None), cancellationToken);
                var root = JObject.Parse(responseText);
                string content = (string)root["choices"]?[0]?["message"]?["content"];
                if (string.IsNullOrWhiteSpace(content))
                    throw new Exception("AI 分析响应中没有文本内容。");
                return content.Trim();
            }

            public void Dispose() => _http?.Dispose();
        }

        private static string UtcNowString() => RuntimeJsonClock.NowString();

        private static string ToPrettyJson(JToken token)
        {
            var sb = new StringBuilder();
            WritePrettyJson(sb, token, 0);
            return sb.ToString();
        }

        private static void WritePrettyJson(StringBuilder sb, JToken token, int depth)
        {
            if (token == null) { sb.Append("null"); return; }

            if (token is JObject obj)
            {
                if (obj.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                for (int i = 0; i < obj.Keys.Count; i++)
                {
                    if (i > 0) sb.Append(",\n");
                    AppendIndent(sb, depth + 1);
                    sb.Append(JValue.From(obj.Keys[i]).ToString(Formatting.None));
                    sb.Append(": ");
                    WritePrettyJson(sb, obj[obj.Keys[i]], depth + 1);
                }
                sb.Append('\n');
                AppendIndent(sb, depth);
                sb.Append('}');
                return;
            }

            if (token is JArray array)
            {
                if (array.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                int index = 0;
                foreach (var item in array)
                {
                    if (index++ > 0) sb.Append(",\n");
                    AppendIndent(sb, depth + 1);
                    WritePrettyJson(sb, item, depth + 1);
                }
                sb.Append('\n');
                AppendIndent(sb, depth);
                sb.Append(']');
                return;
            }

            sb.Append(token.ToString(Formatting.None));
        }

        private static void AppendIndent(StringBuilder sb, int depth)
        {
            sb.Append(' ', Mathf.Max(0, depth) * 2);
        }
    }
}
