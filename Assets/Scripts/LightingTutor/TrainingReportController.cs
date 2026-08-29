using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AIConfig;
using LightingDesign;
using LightingDesign.Config;
using LightingDesign.IO;
using LightingDesign.Net;
using OpenAIRealtime;
using OpenAIRealtime.Json;
using RuntimeData;
using UnityEngine;
using UnityEngine.UI;

namespace LightingTutor
{
    /// <summary>
    /// Owns the post-lesson report and the transition into a targeted follow-up
    /// lesson. UI objects are references only: layout remains fully scene-owned.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class TrainingReportController : MonoBehaviour
    {
        private const string DefaultReportPrompt =
            "你是一名电影灯光训练评估专家。请分析本轮训练的完整记录，并用简体中文生成可直接展示给学员的报告。\n\n" +
            "【本轮 Lighting Plan】\n{LIGHTING_PLAN_JSON}\n\n" +
            "【Lesson Turn Records】\n{LESSON_TURN_RECORDS_JSON}\n\n" +
            "报告必须包含以下三个清晰分区：\n" +
            "一、用户画像：总结用户常问的内容、薄弱的知识点和操作流程、能否主动发现问题、偏好的指导类型。\n" +
            "二、薄弱点分析：明确指出最薄弱的灯光类别，例如主光、人物打光、背景光或辅光，并引用训练记录中的行为证据。\n" +
            "三、改进建议：给出具体、可执行、按优先级排序的练习建议。\n" +
            "不要虚构记录中没有的信息；证据不足时明确说明。不要输出 JSON 或 Markdown 代码块。";

        private const string DefaultReinforcementPrompt =
            "你是一名电影灯光专项训练设计师。根据学员报告、原训练方案和当前场景照片，为学员最薄弱的一个光源专项设计一套更简单的强化练习。\n\n" +
            "【学员报告】\n{REPORT}\n\n" +
            "【原训练方案】\n{ORIGINAL_PLAN_JSON}\n\n" +
            "要求：\n" +
            "1. 只训练报告中最薄弱的灯光类别；步骤必须为 1 到 2 步。\n" +
            "2. 每一步都应比原练习更简单，目标可观察、参数可执行，并适合当前场景。\n" +
            "3. 输出且只输出以下结构的有效 JSON，不要输出 Markdown：\n" +
            "{\n" +
            "  \"overview\": {\"专项主题\": \"...\", \"训练原因\": \"...\", \"难度\": \"基础强化\"},\n" +
            "  \"steps\": [\n" +
            "    {\"id\": \"1\", \"title\": \"...\", \"goal\": \"...\", \"completed\": false, \"parameters\": {\"...\": \"...\"}}\n" +
            "  ]\n" +
            "}\n" +
            "4. 保持 id、title、goal、completed、parameters 字段；completed 初始值必须为 false；所有可读内容和参数名使用简体中文。";

        private const string DefaultReinforcementRenderPrompt =
            "仅修改当前照片的灯光，生成一张写实、电影感、可作为基础专项练习目标的参考图。" +
            "保持原构图、机位、人物、道具和背景布局不变。严格执行下面这套简化强化训练方案：\n{PLAN}";

        [Header("References (auto-found when possible)")]
        [SerializeField] private RuntimeJsonSession _runtimeJsonSession;
        [SerializeField] private LightingConversationRecorder _conversationRecorder;
        [SerializeField] private RealtimeConversationController _realtimeController;
        [SerializeField] private LightingPlanTracker _planTracker;
        [SerializeField] private LightingDesignCaptureController _captureController;
        [SerializeField] private LightingDesignRunner _lightingDesignRunner;
        [SerializeField] private LightingTutorService _tutorService;
        [SerializeField] private LightingDesignConfig _lightingDesignConfig;
        [Tooltip("Optional override. Empty = the catalog referenced by LightingDesignConfig.")]
        [SerializeField] private AIModelCatalog _aiModels;

        [Header("Report UI (create and position these manually)")]
        [Tooltip("The hidden report Canvas root. It is shown only after a report succeeds.")]
        [SerializeField] private GameObject _reportCanvas;
        [Tooltip("UGUI Text that receives the generated report.")]
        [SerializeField] private Text _reportText;
        [Tooltip("Optional. Drag the report Canvas's Reinforcement Training button here, or bind its OnClick to StartReinforcementTraining manually.")]
        [SerializeField] private Button _reinforcementTrainingButton;
        [SerializeField] private bool _hideReportCanvasOnStart = true;

        [Header("Report Request")]
        [HideInInspector] [SerializeField] private string _reportModel = "gpt-4o-mini";
        [HideInInspector] [SerializeField] private string _reportEndpoint = "https://api.openai.com/v1/chat/completions";
        [Min(128)] [SerializeField] private int _reportMaxCompletionTokens = 6000;
        [Tooltip("Reasoning effort for GPT-5 family report models. Empty = use the model default.")]
        [SerializeField] private string _reportReasoningEffort = "low";
        [Min(1f)] [SerializeField] private float _recordFlushTimeoutSeconds = 90f;
        [Tooltip("Tokens: {LESSON_TURN_RECORDS_JSON}, {LIGHTING_PLAN_JSON}.")]
        [TextArea(16, 40)]
        [SerializeField] private string _reportPrompt = DefaultReportPrompt;

        [Header("Reinforcement Lighting Design")]
        [HideInInspector] [SerializeField] private string _reinforcementModel = "gpt-4o-mini";
        [HideInInspector] [SerializeField] private string _reinforcementEndpoint = "https://api.openai.com/v1/chat/completions";
        [Tooltip("Tokens: {REPORT}, {ORIGINAL_PLAN_JSON}. The current image is appended by the shared Lighting Design analyzer; no script is used.")]
        [TextArea(16, 40)]
        [SerializeField] private string _reinforcementPlanPrompt = DefaultReinforcementPrompt;
        [Tooltip("Token: {PLAN}. Used by the existing image generation stage.")]
        [TextArea(6, 20)]
        [SerializeField] private string _reinforcementRenderPrompt = DefaultReinforcementRenderPrompt;
        [Tooltip("Normally disabled: after the reinforcement plan is generated, wait for the user to click the Start Practice button.")]
        [SerializeField] private bool _startTeachingAutomaticallyAfterPlanGeneration;

        [Header("Debug")]
        [SerializeField] private bool _verboseLogging = true;

        public event Action<bool> OnBusyChanged;
        public event Action<string> OnStatusChanged;
        public event Action<string> OnReportGenerated;
        public event Action<string> OnOperationFailed;
        public event Action OnReinforcementTrainingStarted;

        public bool IsBusy { get; private set; }
        public string LatestReport { get; private set; }

        private CancellationTokenSource _lifetimeCancellation;
        private bool _buttonBound;
        private bool _sessionEventsBound;

        private void Awake()
        {
            ResolveDependencies();
            _lifetimeCancellation = new CancellationTokenSource();
            if (_hideReportCanvasOnStart && _reportCanvas != null)
                _reportCanvas.SetActive(false);
        }

        private void OnEnable()
        {
            BindButton();
        }

        private void OnDisable()
        {
            UnbindButton();
        }

        private void OnDestroy()
        {
            UnbindSessionEvents();
            try { _lifetimeCancellation?.Cancel(); } catch { /* scene is closing */ }
            _lifetimeCancellation?.Dispose();
        }

        [ContextMenu("生成课程报告")]
        public async void GenerateReport()
        {
            if (IsBusy) return;
            SetBusy(true);
            try
            {
                await GenerateReportAsync(_lifetimeCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                Fail("报告生成已取消。");
            }
            catch (Exception e)
            {
                Fail($"生成训练报告失败：{e.Message}");
            }
            finally
            {
                SetBusy(false);
            }
        }

        public async Task<string> GenerateReportAsync(CancellationToken cancellationToken)
        {
            ResolveDependencies();
            if (IsTargetExercise())
                throw new InvalidOperationException("目标模式不生成训练分析报告，请使用“重新开始”进入新一轮练习。");
            if (_planTracker == null || !_planTracker.AllCompleted)
                throw new InvalidOperationException("只有在所有训练步骤都标记为已完成后才能生成报告。");
            if (_runtimeJsonSession == null || !_runtimeJsonSession.HasActiveSession)
                throw new InvalidOperationException("当前没有有效的运行时 JSON 会话。");
            if (_lightingDesignConfig == null)
                throw new InvalidOperationException("未绑定灯光设计配置，无法解析 API 设置。");

            RaiseStatus("正在整理最后一轮训练记录…");
            using (var flushCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                flushCts.CancelAfter(TimeSpan.FromSeconds(Mathf.Max(1f, _recordFlushTimeoutSeconds)));
                if (_conversationRecorder != null)
                    await _conversationRecorder.WaitForIdleAsync(flushCts.Token);
                else
                {
                    while (_realtimeController != null && _realtimeController.IsResponseInProgress)
                        await Task.Delay(50, flushCts.Token);
                }
            }

            string recordsPath = _runtimeJsonSession.TeachingRecordsPath;
            if (string.IsNullOrEmpty(recordsPath) || !File.Exists(recordsPath))
                throw new FileNotFoundException("找不到本次训练的 lesson_turn_records.json。", recordsPath);

            string recordsJson = File.ReadAllText(recordsPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(recordsJson))
                throw new InvalidOperationException("lesson_turn_records.json 内容为空。");

            string planJson = _planTracker.Root != null
                ? _planTracker.Root.ToString(Formatting.Indented)
                : "{}";
            string prompt = BuildReportPrompt(recordsJson, planJson);
            string apiKey = _lightingDesignConfig.ResolveApiKey();
            if (string.IsNullOrWhiteSpace(apiKey))
                throw new InvalidOperationException("灯光设计配置无法解析 API 密钥。");

            RaiseStatus("AI 正在分析用户画像和薄弱点…");
            string model = ResolveReportModel();
            string endpoint = ResolveReportEndpoint();
            var body = new JObject
            {
                ["model"] = model,
                ["messages"] = new JArray
                {
                    new JObject { ["role"] = "system", ["content"] = prompt },
                    new JObject { ["role"] = "user", ["content"] = "请用简体中文生成本轮灯光训练分析报告。" },
                },
                ["max_completion_tokens"] = Mathf.Max(128, _reportMaxCompletionTokens),
            };
            if (SupportsReasoningEffort(model) && !string.IsNullOrWhiteSpace(_reportReasoningEffort))
                body["reasoning_effort"] = _reportReasoningEffort.Trim();

            using (var http = new OpenAIHttp(apiKey, _lightingDesignConfig.BuildProxy()))
            {
                string response = await http.PostJsonAsync(endpoint, body.ToString(Formatting.None), cancellationToken);
                JObject root = JObject.Parse(response);
                string report = ExtractAssistantText(root);
                if (string.IsNullOrWhiteSpace(report))
                {
                    string diagnostic = BuildEmptyReportDiagnostic(
                        root, model, Mathf.Max(128, _reportMaxCompletionTokens));
                    Debug.LogWarning($"[TrainingReport] 模型响应为空。{diagnostic}");
                    throw new InvalidOperationException(diagnostic);
                }

                LatestReport = report.Trim();
            }

            string reportPath = _runtimeJsonSession.LessonReportPath;
            if (!string.IsNullOrEmpty(reportPath))
            {
                string directory = Path.GetDirectoryName(reportPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                File.WriteAllText(reportPath, LatestReport, Encoding.UTF8);
            }

            if (_reportText != null) _reportText.text = LatestReport;
            if (_reportCanvas != null) _reportCanvas.SetActive(true);
            OnReportGenerated?.Invoke(LatestReport);
            RaiseStatus("训练分析报告已生成。");
            if (_verboseLogging) Debug.Log($"[TrainingReport] 报告已保存：{reportPath}");
            return LatestReport;
        }

        [ContextMenu("开始强化训练")]
        public async void StartReinforcementTraining()
        {
            if (IsBusy) return;
            SetBusy(true);
            try
            {
                await StartReinforcementTrainingAsync(_lifetimeCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                Fail("强化训练生成已取消。");
            }
            catch (Exception e)
            {
                if (_reportCanvas != null) _reportCanvas.SetActive(true);
                Fail($"启动强化训练失败：{e.Message}");
            }
            finally
            {
                SetBusy(false);
            }
        }

        public async Task<LightingDesignResult> StartReinforcementTrainingAsync(CancellationToken cancellationToken)
        {
            ResolveDependencies();
            EnsureLatestReportLoaded();
            if (string.IsNullOrWhiteSpace(LatestReport))
                throw new InvalidOperationException("尚未生成可用于强化训练的报告。");
            if (_captureController == null || _lightingDesignRunner == null)
                throw new InvalidOperationException("未绑定场景捕获控制器或灯光设计运行器。");
            if (_startTeachingAutomaticallyAfterPlanGeneration && _tutorService == null)
                throw new InvalidOperationException("未绑定灯光教学服务，无法自动开始下一轮教学。");

            string originalPlanJson = _planTracker?.Root != null
                ? _planTracker.Root.ToString(Formatting.Indented)
                : "{}";
            string analysisPrompt = BuildReinforcementPrompt(LatestReport, originalPlanJson);

            RaiseStatus("正在拍摄当前场景并生成专项强化练习…");
            SceneInput sceneInput = await _captureController.CaptureSceneInputWithoutScriptAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (sceneInput == null)
                throw new InvalidOperationException("当前场景捕获失败。");

            var options = new LightingDesignRunOptions
            {
                AnalysisModelOverride = ResolveReinforcementModel(),
                AnalysisEndpointOverride = ResolveReinforcementEndpoint(),
                AnalysisPromptOverride = analysisPrompt,
                RenderPromptOverride = string.IsNullOrWhiteSpace(_reinforcementRenderPrompt)
                    ? DefaultReinforcementRenderPrompt
                    : _reinforcementRenderPrompt,
                ProgressLabel = "强化训练",
            };

            LightingDesignResult result = await _lightingDesignRunner.RunRequestAsync(sceneInput, options);
            cancellationToken.ThrowIfCancellationRequested();
            if (result == null)
                throw new InvalidOperationException("专项灯光设计方案或参考图生成失败。");

            NormalizeReinforcementPlan(result);
            _planTracker?.ReloadSourcePlanNow();
            if (_reportCanvas != null) _reportCanvas.SetActive(false);
            RaiseStatus("专项强化练习已生成，请点击开始练习。");

            if (_startTeachingAutomaticallyAfterPlanGeneration)
                _tutorService.StartRuntimeGuidance();

            OnReinforcementTrainingStarted?.Invoke();

            return result;
        }

        /// <summary>
        /// Keeps the generated exercise executable even if the model returns too
        /// many steps or accidentally marks a step complete. This also guarantees
        /// that the status bar can expose the Start Practice button.
        /// </summary>
        private static void NormalizeReinforcementPlan(LightingDesignResult result)
        {
            JArray generatedSteps = result?.Plan?.Root?["steps"] as JArray;
            if (generatedSteps == null || generatedSteps.Count == 0)
                throw new InvalidOperationException("专项灯光设计方案中没有可练习的步骤。");

            var normalizedSteps = new JArray();
            int count = Mathf.Min(2, generatedSteps.Count);
            for (int i = 0; i < count; i++)
            {
                if (generatedSteps[i] is JObject step)
                {
                    step["completed"] = false;
                    normalizedSteps.Add(step);
                }
            }

            if (normalizedSteps.Count == 0)
                throw new InvalidOperationException("专项灯光设计方案的步骤格式无效。");

            result.Plan.Root["steps"] = normalizedSteps;
            if (!string.IsNullOrEmpty(result.PlanJsonPath))
                File.WriteAllText(result.PlanJsonPath, result.Plan.ToJson(), Encoding.UTF8);
        }

        [ContextMenu("加载已有报告")]
        public void LoadExistingReport()
        {
            ResolveDependencies();
            EnsureLatestReportLoaded();
            if (string.IsNullOrWhiteSpace(LatestReport)) return;
            if (_reportText != null) _reportText.text = LatestReport;
            if (_reportCanvas != null) _reportCanvas.SetActive(true);
        }

        private string BuildReportPrompt(string recordsJson, string planJson)
        {
            string template = string.IsNullOrWhiteSpace(_reportPrompt) ? DefaultReportPrompt : _reportPrompt;
            bool hadRecordsToken = template.Contains("{LESSON_TURN_RECORDS_JSON}");
            string result = template
                .Replace("{LESSON_TURN_RECORDS_JSON}", recordsJson ?? "{}")
                .Replace("{LIGHTING_PLAN_JSON}", planJson ?? "{}");
            if (!hadRecordsToken)
                result += "\n\n【Lesson Turn Records】\n" + (recordsJson ?? "{}");
            return result;
        }

        private string BuildReinforcementPrompt(string report, string originalPlanJson)
        {
            string template = string.IsNullOrWhiteSpace(_reinforcementPlanPrompt)
                ? DefaultReinforcementPrompt
                : _reinforcementPlanPrompt;
            bool hadReportToken = template.Contains("{REPORT}");
            string result = template
                .Replace("{REPORT}", report ?? "")
                .Replace("{ORIGINAL_PLAN_JSON}", originalPlanJson ?? "{}");
            if (!hadReportToken)
                result += "\n\n【学员报告】\n" + (report ?? "");
            result += "\n\n【本次强化练习输入规则】\n" +
                      "本次不提供也不需要剧本。不要推测剧情、角色动机或未在图片中出现的内容；" +
                      "只根据学员薄弱点、原方案和当前场景图片，针对一个具体光源给出可直接执行的打灯建议。" +
                      "建议应优先明确光源角色、位置、方向、高度、距离、色温、强度、软硬程度、覆盖范围和观察标准；所有可读输出必须使用简体中文。";
            return result;
        }

        private string ResolveReportModel()
        {
            AIModelCatalog catalog = ResolveCatalog();
            return catalog?.lessonReportAnalysis != null
                ? catalog.lessonReportAnalysis.ResolveModel(_reportModel)
                : _reportModel;
        }

        private static bool SupportsReasoningEffort(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return false;
            string normalized = model.Trim().ToLowerInvariant();
            return normalized.StartsWith("gpt-5") || normalized.StartsWith("o1") ||
                   normalized.StartsWith("o3") || normalized.StartsWith("o4");
        }

        private static string ExtractAssistantText(JObject root)
        {
            JToken content = root?["choices"]?[0]?["message"]?["content"];
            if (content is JValue)
                return (string)content;

            if (content is JObject contentObject)
            {
                string objectText = (string)contentObject["text"] ??
                                    (string)contentObject["value"] ??
                                    (string)contentObject["output_text"];
                return objectText;
            }

            if (content is JArray parts)
            {
                var text = new StringBuilder();
                foreach (JToken partToken in parts)
                {
                    if (partToken is JValue)
                    {
                        string value = (string)partToken;
                        if (!string.IsNullOrWhiteSpace(value)) text.AppendLine(value);
                        continue;
                    }

                    if (!(partToken is JObject part)) continue;
                    string partText = (string)part["text"] ??
                                      (string)part["value"] ??
                                      (string)part["output_text"];
                    if (string.IsNullOrWhiteSpace(partText) && part["text"] is JObject nestedText)
                        partText = (string)nestedText["value"];
                    if (!string.IsNullOrWhiteSpace(partText)) text.AppendLine(partText);
                }
                return text.ToString().Trim();
            }

            return null;
        }

        private static string BuildEmptyReportDiagnostic(JObject root, string requestedModel, int maxTokens)
        {
            JToken choice = root?["choices"]?[0];
            string finishReason = (string)choice?["finish_reason"];
            string refusal = (string)choice?["message"]?["refusal"];
            string responseModel = (string)root?["model"];
            int completionTokens = (int)root?["usage"]?["completion_tokens"];
            int reasoningTokens = (int)root?["usage"]?["completion_tokens_details"]?["reasoning_tokens"];
            string model = string.IsNullOrWhiteSpace(responseModel) ? requestedModel : responseModel;

            if (!string.IsNullOrWhiteSpace(refusal))
                return $"报告模型拒绝生成内容：{refusal}";

            string details = $"模型={model}，结束原因={finishReason ?? "未知"}，" +
                             $"输出令牌数={completionTokens}，推理令牌数={reasoningTokens}，" +
                             $"最大输出令牌数={maxTokens}";
            if (string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase))
                return $"报告输出达到令牌上限，正文尚未生成。{details}";
            if (string.Equals(finishReason, "content_filter", StringComparison.OrdinalIgnoreCase))
                return $"报告内容被安全过滤器省略。{details}";
            return $"报告模型没有返回文本内容。{details}";
        }

        private string ResolveReportEndpoint()
        {
            AIModelCatalog catalog = ResolveCatalog();
            return catalog?.lessonReportAnalysis != null
                ? catalog.lessonReportAnalysis.ResolveEndpoint(_reportEndpoint)
                : _reportEndpoint;
        }

        private string ResolveReinforcementModel()
        {
            AIModelCatalog catalog = ResolveCatalog();
            return catalog?.reinforcementPlanAnalysis != null
                ? catalog.reinforcementPlanAnalysis.ResolveModel(_reinforcementModel)
                : _reinforcementModel;
        }

        private string ResolveReinforcementEndpoint()
        {
            AIModelCatalog catalog = ResolveCatalog();
            return catalog?.reinforcementPlanAnalysis != null
                ? catalog.reinforcementPlanAnalysis.ResolveEndpoint(_reinforcementEndpoint)
                : _reinforcementEndpoint;
        }

        private AIModelCatalog ResolveCatalog()
        {
            return _aiModels != null ? _aiModels : _lightingDesignConfig?.aiModels;
        }

        private void EnsureLatestReportLoaded()
        {
            if (!string.IsNullOrWhiteSpace(LatestReport)) return;
            string path = _runtimeJsonSession != null ? _runtimeJsonSession.LessonReportPath : null;
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                LatestReport = File.ReadAllText(path, Encoding.UTF8).Trim();
        }

        private void ResolveDependencies()
        {
            if (_runtimeJsonSession == null) _runtimeJsonSession = GetComponent<RuntimeJsonSession>();
            if (_runtimeJsonSession == null) _runtimeJsonSession = FindFirstObjectByType<RuntimeJsonSession>();
            if (_conversationRecorder == null) _conversationRecorder = GetComponent<LightingConversationRecorder>();
            if (_conversationRecorder == null) _conversationRecorder = FindFirstObjectByType<LightingConversationRecorder>();
            if (_realtimeController == null) _realtimeController = GetComponent<RealtimeConversationController>();
            if (_realtimeController == null) _realtimeController = FindFirstObjectByType<RealtimeConversationController>();
            if (_planTracker == null) _planTracker = GetComponent<LightingPlanTracker>();
            if (_planTracker == null) _planTracker = FindFirstObjectByType<LightingPlanTracker>();
            if (_captureController == null) _captureController = FindFirstObjectByType<LightingDesignCaptureController>();
            if (_lightingDesignRunner == null) _lightingDesignRunner = FindFirstObjectByType<LightingDesignRunner>();
            if (_tutorService == null) _tutorService = GetComponent<LightingTutorService>();
            if (_tutorService == null) _tutorService = FindFirstObjectByType<LightingTutorService>();
            if (_lightingDesignConfig == null && _lightingDesignRunner != null)
                _lightingDesignConfig = _lightingDesignRunner.Config;
            BindSessionEvents();
        }

        private bool IsTargetExercise()
        {
            return string.Equals(
                (string)_planTracker?.Root?["exercise"]?["mode"],
                "target",
                StringComparison.OrdinalIgnoreCase);
        }

        private void BindSessionEvents()
        {
            if (_sessionEventsBound || _runtimeJsonSession == null) return;
            _runtimeJsonSession.OnSessionStarted += HandleSessionChanged;
            _runtimeJsonSession.OnExistingSessionActivated += HandleSessionChanged;
            _sessionEventsBound = true;
        }

        private void UnbindSessionEvents()
        {
            if (!_sessionEventsBound || _runtimeJsonSession == null) return;
            _runtimeJsonSession.OnSessionStarted -= HandleSessionChanged;
            _runtimeJsonSession.OnExistingSessionActivated -= HandleSessionChanged;
            _sessionEventsBound = false;
        }

        private void HandleSessionChanged(RuntimeJsonSession session)
        {
            LatestReport = null;
            if (_reportText != null) _reportText.text = "";
            if (_reportCanvas != null) _reportCanvas.SetActive(false);
        }

        private void BindButton()
        {
            if (_buttonBound || _reinforcementTrainingButton == null) return;
            _reinforcementTrainingButton.onClick.AddListener(StartReinforcementTraining);
            _buttonBound = true;
        }

        private void UnbindButton()
        {
            if (!_buttonBound || _reinforcementTrainingButton == null) return;
            _reinforcementTrainingButton.onClick.RemoveListener(StartReinforcementTraining);
            _buttonBound = false;
        }

        private void SetBusy(bool busy)
        {
            IsBusy = busy;
            if (_reinforcementTrainingButton != null)
                _reinforcementTrainingButton.interactable = !busy;
            OnBusyChanged?.Invoke(busy);
        }

        private void RaiseStatus(string message)
        {
            if (_verboseLogging) Debug.Log($"[TrainingReport] {message}");
            OnStatusChanged?.Invoke(message);
        }

        private void Fail(string message)
        {
            Debug.LogWarning($"[TrainingReport] {message}");
            OnOperationFailed?.Invoke(message);
        }
    }
}
