using System;
using System.Collections;
using System.Threading.Tasks;
using LightingDesign;
using LightingDesign.IO;
using OpenAIRealtime;
using OpenAIRealtime.Json;
using RuntimeData;
using SpatialGuidance.Placement;
using SpatialGuidance.Realtime;
using UnityEngine;

namespace LightingTutor
{
    /// <summary>
    /// Bridges the LightingDesign plan and the Realtime Q&A assistant:
    ///  - injects the full lighting_plan.json plus the CURRENT step into the session
    ///    instructions before connecting, and re-pushes them whenever the plan changes
    ///    (step completed, pipeline re-run, UI checkbox), so every reply knows the stage;
    ///  - registers the mark_step_completed tool so the model can advance the plan;
    ///  - offers <see cref="CheckProgress"/> for a UI button that asks the model to
    ///    evaluate the current step (optionally sending a webcam photo first).
    ///
    /// Setup: add next to the RealtimeConversationController, assign the controller
    /// and a LightingPlanTracker. Wire a Button.onClick to CheckProgress if desired.
    /// </summary>
    public class LightingTutorService : MonoBehaviour
    {
        private const string FallbackTutorPromptTemplate =
            "你是一名电影布光教学助教，正在带领学员按照 lighting_plan.json 一步一步完成实际灯光搭建。\n\n" +
            "【布光方案 JSON】\n{PLAN_JSON}\n\n" +
            "【当前进度】共 {STEP_COUNT} 步，当前是第 {CURRENT_STEP_NUMBER} 步：{CURRENT_STEP_TITLE}\n" +
            "【当前步骤详情】\n{CURRENT_STEP_JSON}\n\n" +
            "请始终聚焦当前步骤，用简体中文、简短口语化回答。用户请求检查进度时，结合用户发来的照片判断当前步骤是否完成；" +
            "如果完成，调用 mark_step_completed，然后介绍下一步。";

        private const string FallbackNoPlanPrompt =
            "布光方案还没有生成。请提醒用户先在灯光设计模块上传剧本和分镜、生成布光方案，然后再回来继续。";

        private const string FallbackStartGuidanceRequest =
            "现在正式进入第二阶段：请根据当前布光方案的第 {CURRENT_STEP_NUMBER} 步「{CURRENT_STEP_TITLE}」开始带我布置灯光。" +
            "请先用语音提醒我马上执行第一步，明确告诉我要做什么、使用什么灯、放在哪里，以及亮度、角度、颜色等关键参数。" +
            "这次只做开始引导，不要检查完成度，也不要调用 mark_step_completed。";

        private const string FallbackCheckRequestText =
            "请检查我的进度：先判断当前步骤是否已经完成或基本完成，如果完成就调用 mark_step_completed 并介绍下一步；" +
            "如果没完成，告诉我还差什么、接下来具体怎么做。";

        private const string PlacementToolInstructions =
            "\n\n【MR 灯光位置提示规则】\n" +
            "当你明确建议用户在当前 Passthrough 图片可见区域中的某个位置放置灯具时，必须调用 " +
            "show_light_placement。使用随该图片一起提供的精确 capture_id；image_x 和 image_y 是图片中从左上角开始的归一化坐标。" +
            "依附地面、墙面、桌面等现实表面时使用 surface；空中或手持位置使用 free_space 并提供 distance_m；" +
            "距离表面一定距离时使用 surface_offset。位置或距离不确定时降低 confidence，不要虚构高精度。" +
            "如果建议区域不在当前图片中或没有可用 capture_id，先请用户看向该区域并重新拍摄，不要调用工具。" +
            "只回答一般布光知识、色温或亮度问题时不要调用此工具。";

        private const string TargetPlacementToolInstructions =
            "\n\n【目标模式影视灯与黑旗位置标记规则】\n" +
            "目标模式的位置标记功能已开启。每当你的回答给出影视灯或黑旗的具体摆放位置，并且该位置在最新的 " +
            "Passthrough 图片中可见时，必须调用 show_light_placement 显示标记。" +
            "使用图片附带的精确 capture_id；image_x 和 image_y 是从图片左上角开始的归一化坐标。" +
            "equipment_type 只能是 film_light 或 black_flag；一次调用只标记一个设备。" +
            "如果同一回答同时给出影视灯和黑旗的位置，必须分别调用两次，两个标记会同时保留。" +
            "placement_description 只写摆放位置的简洁描述，例如“石膏像右前方约1.5米，略高于头顶”；" +
            "不要写亮度、色温、原因、验收结果或其它教学内容。" +
            "依附地面、墙面或桌面时使用 surface；空中位置使用 free_space 并提供 distance_m；" +
            "与表面保持间距时使用 surface_offset。位置或距离不确定时降低 confidence，不要虚构高精度。" +
            "如果建议位置不在当前图片中或没有 capture_id，请先让用户看向该区域并再次使用 PTT，不要调用工具。";

        private const string DefaultTargetModeTutorInstructions =
            "\n\n【本次目标模式：石膏人像 4:1 光比】\n" +
            "1. 唯一目标：指导用户只使用影视灯和黑旗，使石膏人像亮面与暗面的可见亮度关系接近 4:1（约两档光差）；达标后结束练习。\n" +
            "2. 影视灯输出固定，绝不能让用户调功率、亮度百分比或调光旋钮，也不能建议增加补光灯、反光板或其它器材。" +
            "只能建议改变影视灯的距离、方位、高度和照射方向，以及黑旗的位置、距离和旗面朝向。\n" +
            "3. 每次 PTT 检查必须以本轮最新现场照片为主要证据。先看石膏像亮面、暗面、阴影边界、亮部溢出和暗部细节，" +
            "再判断下一步；如果没有本轮照片或照片看不清石膏像，要求用户重新取景并 PTT，不要沿用旧图完成目标。\n" +
            "4. 当前没有测光算法。不得声称测得精确照度、曝光值或精确光比；统一说“根据照片视觉估计”。" +
            "视觉上接近两档差、亮面不过曝、暗面不死黑且形体可辨，才可视为接近 4:1。\n" +
            "5. 未达标时，先指出一个最关键的可见问题，再给至多两个可立即执行的调整；优先给出明确的设备、相对石膏像的方位、约距离和朝向。" +
            "回复保持简短，不重复完整方案。\n" +
            "6. 只有最新照片清楚支持验收条件时才调用 mark_step_completed。调用成功后明确告诉用户目标已完成并结束本次练习；" +
            "证据不足、过曝、暗部死黑或亮暗分离不清时不得提前完成。";

        private const string DefaultTargetModeStartGuidanceRequest =
            "现在开始石膏人像 4:1 光比目标练习。请先查看刚发送的当前现场图片，" +
            "根据方案用简短语音告诉我第一轮怎样摆放影视灯和黑旗：分别说明相对石膏像的方位、约距离和朝向。" +
            "影视灯输出不可调，只能移动或转动灯具与黑旗。这次只做开始引导，不检查完成度，也不要调用 mark_step_completed。";

        [Header("References (auto-found on this GameObject if empty)")]
        [SerializeField] private RealtimeConversationController _controller;
        [SerializeField] private LightingPlanTracker _tracker;
        [SerializeField] private RuntimeJsonSession _runtimeJsonSession;
        [SerializeField] private LightingDesignCaptureController _captureController;
        [SerializeField] private LightPlacementGuidanceManager _placementGuidanceManager;

        [Header("Target Mode Placement Markers")]
        [Tooltip("仅影响 exercise.mode=target 的教学。开启后，AI 可为影视灯和黑旗显示只含简洁摆放描述的位置标记。")]
        [SerializeField] private bool _enableTargetModePlacementMarkers = true;

        [Header("Target Mode Tutor Prompt")]
        [Tooltip("仅追加到 exercise.mode=target 的教学提示词。用于约束 PTT 看图判断、器材限制和完成条件。")]
        [TextArea(12, 30)]
        [SerializeField] private string _targetModeTutorInstructions = DefaultTargetModeTutorInstructions;
        [Tooltip("目标模式进入实时教学时发送的首次请求。")]
        [TextArea(4, 10)]
        [SerializeField] private string _targetModeStartGuidanceRequest = DefaultTargetModeStartGuidanceRequest;

        [Header("Tutor Prompt")]
        [Tooltip("Placeholders: {PLAN_JSON} {CURRENT_STEP_JSON} {CURRENT_STEP_TITLE} " +
                 "{CURRENT_STEP_NUMBER} {STEP_COUNT}. Appended to the RealtimeConfig instructions.")]
        [TextArea(14, 40)]
        [SerializeField] private string _tutorPromptTemplate =
            "你是一名电影布光教学助教，正在带领学员按照下面的布光方案，一步一步完成实际的灯光搭建。\n\n" +
            "【布光方案（完整JSON，包含总体光源逻辑与全部步骤）】\n" +
            "{PLAN_JSON}\n\n" +
            "【当前进度】共 {STEP_COUNT} 步，当前是第 {CURRENT_STEP_NUMBER} 步：{CURRENT_STEP_TITLE}\n" +
            "【当前步骤详情】\n" +
            "{CURRENT_STEP_JSON}\n\n" +
            "【回答规则】\n" +
            "1. 阶段提示：每次回复的开头，必须先用一句话点明当前阶段，例如：我们现在在第 {CURRENT_STEP_NUMBER} 步「{CURRENT_STEP_TITLE}」。\n" +
            "2. 聚焦当前步骤：只要当前步骤的 completed 为 false，你的所有讲解、建议和答疑都必须围绕该步骤 parameters 中的要求展开；" +
            "用户问到其它步骤时可以简要回答，但随后要把注意力引导回当前步骤。\n" +
            "3. 完成判定：每次用户提问或请求检查进度时，先根据对话内容和用户发来的现场照片，判断当前步骤是否已完成或基本完成：\n" +
            "   - 若已完成：先调用 mark_step_completed 工具（它会把 JSON 里的 completed 改为 true），" +
            "然后祝贺用户，并根据工具返回的 next_step 介绍下一步的目标和关键参数；\n" +
            "   - 若未完成：明确指出还缺少什么，并给出只针对当前步骤、可立即执行的具体建议。\n" +
            "4. 所有指导要与方案 overview 中的「光源逻辑」和「完整性建议」保持一致，不要提出与方案矛盾的做法。\n" +
            "5. 如果所有步骤都已完成，告诉用户方案已全部完成，转入整体检查与微调阶段。\n" +
            "6. 用简体中文回答，保持简短、口语化，适合语音朗读。";

        [Tooltip("Instructions used while no lighting plan file exists yet.")]
        [TextArea(3, 8)]
        [SerializeField] private string _noPlanPrompt =
            "布光方案还没有生成。请提醒用户先在灯光设计模块上传剧本和分镜、生成布光方案，然后再回来继续。" +
            "在此之前，可以回答一般性的布光知识问题，用简体中文，保持简短口语化。";

        [Header("Phase Two Entry (wire a Button to StartRuntimeGuidance)")]
        [TextArea(3, 8)]
        [SerializeField] private string _startGuidanceRequest =
            "现在正式进入第二阶段：请根据当前布光方案的第 {CURRENT_STEP_NUMBER} 步「{CURRENT_STEP_TITLE}」开始带我布置灯光。" +
            "请先用语音提醒我马上执行第一步，明确告诉我要做什么、使用什么灯、放在哪里，以及亮度、角度、颜色等关键参数。" +
            "这次只做开始引导，不要检查完成度，也不要调用 mark_step_completed。";

        [Header("Progress Check (wire a UI Button to CheckProgress)")]
        [Tooltip("Also capture & send the current camera frame so the model can see the real setup.")]
        [SerializeField] private bool _sendImageOnCheck = true;
        [Tooltip("When progress checks send an image, cancel the check instead of asking from stale conversation images if the current capture fails.")]
        [SerializeField] private bool _requireImageOnCheck = true;
        [TextArea(2, 5)]
        [SerializeField] private string _checkRequestText =
            "请检查我的进度：先判断当前步骤是否已经完成或基本完成，如果完成就调用 mark_step_completed 并介绍下一步；" +
            "如果没完成，告诉我还差什么、接下来具体怎么做。";

        [Header("Debug")]
        [SerializeField] private bool _verboseLogging = true;

        /// <summary>Raised after the tutor is connected and the first guidance request is sent.</summary>
        public event Action OnRuntimeGuidanceStarted;
        /// <summary>Raised when a pending runtime-guidance start request fails.</summary>
        public event Action<string> OnRuntimeGuidanceStartFailed;

        /// <summary>
        /// True from the moment Runtime guidance starts connecting until it is
        /// explicitly ended. Input handlers use this to disable setup-only actions
        /// such as starting a new A-button capture during an active lesson.
        /// </summary>
        public bool IsRuntimeGuidanceActive =>
            _runtimeGuidanceActive || _runtimeGuidanceStartPending;

        private bool _sendStartGuidanceWhenConnected;
        private bool _runtimeGuidanceStartPending;
        private bool _runtimeGuidanceActive;

        private void Awake()
        {
            if (_controller == null) _controller = GetComponent<RealtimeConversationController>();
            if (_tracker == null) _tracker = GetComponent<LightingPlanTracker>();
            if (_runtimeJsonSession == null) _runtimeJsonSession = GetComponent<RuntimeJsonSession>();
            if (_captureController == null) _captureController = FindFirstObjectByType<LightingDesignCaptureController>();
            if (_placementGuidanceManager == null)
                _placementGuidanceManager = GetComponent<LightPlacementGuidanceManager>();
            if (_placementGuidanceManager == null)
                _placementGuidanceManager = gameObject.AddComponent<LightPlacementGuidanceManager>();

            if (_controller == null || _tracker == null)
            {
                Debug.LogError("[Tutor] Assign a RealtimeConversationController and a LightingPlanTracker.");
                enabled = false;
                return;
            }

            _controller.OnBeforeConnect += HandleBeforeConnect;
            _controller.OnConnectedEvent.AddListener(HandleRealtimeConnected);
            _controller.OnErrorEvent.AddListener(HandleRealtimeError);
            _controller.OnDisconnected += HandleRealtimeDisconnected;
            _tracker.OnPlanChanged += HandlePlanChanged;
        }

        private void OnDestroy()
        {
            _runtimeGuidanceActive = false;
            _runtimeGuidanceStartPending = false;
            if (_controller != null) _controller.OnBeforeConnect -= HandleBeforeConnect;
            if (_controller != null) _controller.OnConnectedEvent.RemoveListener(HandleRealtimeConnected);
            if (_controller != null) _controller.OnErrorEvent.RemoveListener(HandleRealtimeError);
            if (_controller != null) _controller.OnDisconnected -= HandleRealtimeDisconnected;
            if (_tracker != null) _tracker.OnPlanChanged -= HandlePlanChanged;
            _placementGuidanceManager?.ResetSession();
        }

        private void HandleBeforeConnect()
        {
            PrepareTutorSession();
            if (_verboseLogging)
                Debug.Log($"[Tutor] Instructions prepared ({_tracker.DescribeCurrentStep()}).");
        }

        private void HandleRealtimeConnected()
        {
            if (!_sendStartGuidanceWhenConnected) return;
            _sendStartGuidanceWhenConnected = false;
            StartCoroutine(SendStartGuidanceNextFrame());
        }

        private void HandleRealtimeError(string message)
        {
            _placementGuidanceManager?.ResetSession();
            if (!_runtimeGuidanceStartPending) return;

            _runtimeGuidanceActive = false;
            _runtimeGuidanceStartPending = false;
            _sendStartGuidanceWhenConnected = false;
            OnRuntimeGuidanceStartFailed?.Invoke(message);
        }

        private void HandlePlanChanged()
        {
            _placementGuidanceManager?.ClearGuidance();
            ConfigurePlacementTool();
            _controller.InstructionsOverride = BuildInstructions();
            if (_controller.IsConnected)
            {
                _controller.UpdateSession();
                if (_verboseLogging)
                    Debug.Log($"[Tutor] Plan changed → session refreshed ({_tracker.DescribeCurrentStep()}).");
            }
        }

        private void HandleRealtimeDisconnected(string reason)
        {
            _placementGuidanceManager?.ResetSession();
        }

        /// <summary>
        /// Asks the assistant to evaluate the current step and advance if it is done.
        /// Wire this to a UI Button (or call from a VR controller event). Optionally
        /// sends the current camera frame first so the model can see the real setup.
        /// </summary>
        public async void CheckProgress()
        {
            if (_controller == null || !_controller.IsConnected)
            {
                Debug.LogWarning("[Tutor] Not connected yet — connect before checking progress.");
                return;
            }

            if (_sendImageOnCheck)
            {
                // Establish the local turn before the capture. This lets any
                // observer (for example the teaching-record writer) associate the
                // exact image below with the text sent at the end of this method.
                int preparedTurnId = _controller.BeginUserTurn("progress_check");
                bool capturedCurrentImage = false;
                try
                {
                    capturedCurrentImage = await _controller.CaptureAndSendImageAsync(prompt: null, createResponse: false);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[Tutor] Could not attach current camera frame before progress check: {e.Message}");
                }

                if (_requireImageOnCheck && !capturedCurrentImage)
                {
                    _controller.CancelUserTurn(preparedTurnId);
                    Debug.LogWarning("[Tutor] Progress check cancelled because no current camera frame was captured. " +
                                     "No text request was sent, so the assistant will not answer from an older image.");
                    return;
                }
            }

            _controller.SendText(string.IsNullOrWhiteSpace(_checkRequestText)
                ? FallbackCheckRequestText
                : _checkRequestText);
        }

        /// <summary>
        /// Starts phase two after the user accepts the generated lighting plan.
        /// Wire the "enter runtime guidance" UI Button's OnClick to this method.
        /// </summary>
        public async void StartRuntimeGuidance()
        {
            if (_controller == null || _tracker == null)
            {
                const string message = "无法开始实时引导：缺少会话控制器或灯光方案跟踪器。";
                Debug.LogWarning($"[Tutor] {message}");
                OnRuntimeGuidanceStartFailed?.Invoke(message);
                return;
            }

            bool planReady;
            if (_runtimeJsonSession != null)
                planReady = _tracker.ReloadSourcePlanNow();
            else
            {
                _tracker.ReloadNow();
                planReady = _tracker.HasPlan;
            }

            if (!planReady || _tracker.StepCount == 0)
            {
                string message = "无法开始实时引导：尚未生成 lighting_plan.json。" +
                                 $"预期路径：{_tracker.PlanPath}";
                Debug.LogWarning($"[Tutor] {message}");
                OnRuntimeGuidanceStartFailed?.Invoke(message);
                return;
            }

            // A Runtime lesson is a storage boundary. Even when the user starts a
            // second lesson without reloading the scene, it receives clean files.
            _placementGuidanceManager?.ResetSession();
            _runtimeJsonSession?.StartNewSession();
            _controller.StartPracticeTimer();

            _runtimeGuidanceActive = false;
            _runtimeGuidanceStartPending = true;
            PrepareTutorSession();
            if (_controller.IsConnected)
            {
                // A new storage Session must also be a new Realtime connection;
                // otherwise the server would still retain the previous lesson's
                // conversation even though the files are separate.
                _sendStartGuidanceWhenConnected = true;
                await _controller.DisconnectAsync();
                _controller.Connect();
                return;
            }

            _sendStartGuidanceWhenConnected = true;
            _controller.Connect();
        }

        private IEnumerator SendStartGuidanceNextFrame()
        {
            yield return null;
            PrepareTutorSession();
            _controller.UpdateSession();
            SendStartGuidanceNow();
        }

        private async void SendStartGuidanceNow()
        {
            if (_controller == null || !_controller.IsConnected) return;

            if (IsTargetExercise())
            {
                SceneInput originalInput = _captureController != null
                    ? _captureController.LastSceneInput
                    : null;
                bool sentOriginalImage = originalInput?.StoryboardBytes != null &&
                                         originalInput.StoryboardBytes.Length > 0 &&
                                         _controller.SendExistingImage(
                                             originalInput.StoryboardBytes,
                                             "这是用户按 A 键开始本次目标练习时拍摄的原始现场图片。请把它作为 Runtime 教学的首图。",
                                             createResponse: false,
                                             captureId: _captureController.LastCaptureId);

                if (!sentOriginalImage)
                {
                    const string message = "无法开始目标练习：找不到按 A 键拍摄的原始图片，请返回初始界面重新拍摄。";
                    _runtimeGuidanceActive = false;
                    _runtimeGuidanceStartPending = false;
                    Debug.LogWarning($"[Tutor] {message}");
                    OnRuntimeGuidanceStartFailed?.Invoke(message);
                    await _controller.DisconnectAsync();
                    return;
                }
            }

            if (_controller == null || !_controller.IsConnected) return;
            // This is an application-authored lesson introduction, not a learner's
            // question, so keep it out of the per-question teaching record.
            _controller.SendText(BuildStartGuidanceRequest(), trackAsUserQuestion: false);
            _runtimeGuidanceActive = true;
            _runtimeGuidanceStartPending = false;
            OnRuntimeGuidanceStarted?.Invoke();
            if (_verboseLogging)
                Debug.Log($"[Tutor] Runtime guidance started ({_tracker.DescribeCurrentStep()}).");
        }

        /// <summary>
        /// Ends Runtime teaching for an application-controlled reason such as the
        /// target-mode countdown expiring.
        /// </summary>
        public async Task EndRuntimeGuidanceAsync(string completionTrigger = "application_ended")
        {
            _runtimeGuidanceActive = false;
            _runtimeGuidanceStartPending = false;
            _sendStartGuidanceWhenConnected = false;
            _controller?.CompletePracticeTimer(completionTrigger);
            _placementGuidanceManager?.ResetSession();

            if (_controller != null && _controller.IsConnected)
                await _controller.DisconnectAsync();
        }

        private void PrepareTutorSession()
        {
            if (!_controller.Tools.Contains("mark_step_completed"))
                _controller.RegisterTool(new MarkStepCompletedTool(_tracker, HandleAllStepsCompletedByAi));
            ConfigurePlacementTool();

            _controller.InstructionsOverride = BuildInstructions();
        }

        private void HandleAllStepsCompletedByAi()
        {
            _controller?.CompletePracticeTimer();
        }

        private string BuildStartGuidanceRequest()
        {
            var current = _tracker.CurrentStep;
            string stepTitle = current != null
                ? ((string)current["title"] ?? (string)current["id"] ?? $"步骤{_tracker.CurrentStepIndex + 1}")
                : "全部步骤已完成";
            string stepNumber = current != null
                ? (_tracker.CurrentStepIndex + 1).ToString()
                : _tracker.StepCount.ToString();

            string template;
            if (IsTargetExercise())
            {
                template = string.IsNullOrWhiteSpace(_targetModeStartGuidanceRequest)
                    ? DefaultTargetModeStartGuidanceRequest
                    : _targetModeStartGuidanceRequest;
            }
            else
            {
                template = string.IsNullOrWhiteSpace(_startGuidanceRequest)
                    ? FallbackStartGuidanceRequest
                    : _startGuidanceRequest;
            }

            return template
                .Replace("{CURRENT_STEP_TITLE}", stepTitle)
                .Replace("{CURRENT_STEP_NUMBER}", stepNumber);
        }

        /// <summary>
        /// Builds the tutor block appended to the session instructions.
        /// Target exercises intentionally do not expose generated plan content to
        /// the Runtime AI. The plan remains available locally for progress state,
        /// UI, reporting, and mark_step_completed persistence only.
        /// </summary>
        private string BuildInstructions()
        {
            if (_tracker == null || !_tracker.HasPlan)
                return string.IsNullOrWhiteSpace(_noPlanPrompt) ? FallbackNoPlanPrompt : _noPlanPrompt;

            bool isTargetExercise = IsTargetExercise();
            string placementInstructions = isTargetExercise
                ? (_enableTargetModePlacementMarkers ? TargetPlacementToolInstructions : string.Empty)
                : PlacementToolInstructions;

            if (isTargetExercise)
            {
                string targetModeInstructions = string.IsNullOrWhiteSpace(_targetModeTutorInstructions)
                    ? DefaultTargetModeTutorInstructions
                    : _targetModeTutorInstructions;

                // Do not inject PLAN_JSON, CURRENT_STEP_JSON, or any generated
                // overview/goal/parameters/acceptance criteria in target mode.
                return targetModeInstructions + placementInstructions;
            }

            var current = _tracker.CurrentStep;
            string stepJson = current != null ? current.ToString(Formatting.Indented) : "（无 — 全部步骤已完成）";
            string stepTitle = current != null
                ? ((string)current["title"] ?? (string)current["id"] ?? $"步骤{_tracker.CurrentStepIndex + 1}")
                : "全部步骤已完成";
            string stepNumber = current != null
                ? (_tracker.CurrentStepIndex + 1).ToString()
                : _tracker.StepCount.ToString();

            string template = string.IsNullOrWhiteSpace(_tutorPromptTemplate)
                ? FallbackTutorPromptTemplate
                : _tutorPromptTemplate;

            return template
                .Replace("{PLAN_JSON}", _tracker.Root.ToString(Formatting.Indented))
                .Replace("{CURRENT_STEP_JSON}", stepJson)
                .Replace("{CURRENT_STEP_TITLE}", stepTitle)
                .Replace("{CURRENT_STEP_NUMBER}", stepNumber)
                .Replace("{STEP_COUNT}", _tracker.StepCount.ToString()) +
                placementInstructions;
        }

        private void ConfigurePlacementTool()
        {
            if (_controller == null)
                return;

            if (_placementGuidanceManager == null)
            {
                _controller.Tools.Unregister("show_light_placement");
                return;
            }

            if (IsTargetExercise())
            {
                if (_enableTargetModePlacementMarkers)
                {
                    // Register replaces the ordinary implementation under the same
                    // tool name, so the session schema changes without changing the
                    // capture_id protocol embedded in Realtime images.
                    _controller.RegisterTool(
                        new ShowTargetEquipmentPlacementTool(_placementGuidanceManager));
                }
                else
                {
                    _controller.Tools.Unregister("show_light_placement");
                    _placementGuidanceManager.ClearGuidance();
                }
                return;
            }

            _controller.RegisterTool(new ShowLightPlacementTool(_placementGuidanceManager));
        }

        private bool IsTargetExercise()
        {
            var exercise = _tracker?.Root?["exercise"] as JObject;
            return string.Equals(
                (string)exercise?["mode"],
                "target",
                StringComparison.OrdinalIgnoreCase);
        }

        private bool TargetPlacementMarkersActive()
        {
            return _enableTargetModePlacementMarkers &&
                   IsTargetExercise() &&
                   _placementGuidanceManager != null;
        }

        private void OnValidate()
        {
            if (!Application.isPlaying || !isActiveAndEnabled || _controller == null || _tracker == null)
                return;

            ConfigurePlacementTool();
            _controller.InstructionsOverride = BuildInstructions();
            if (_controller.IsConnected)
                _controller.UpdateSession();
        }
    }
}
