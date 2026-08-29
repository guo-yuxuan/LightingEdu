using System;
using System.IO;
using System.Threading.Tasks;
using LightingDesign.Analysis;
using LightingDesign.Config;
using LightingDesign.IO;
using LightingTutor;
using OpenAIRealtime.Json;
using OpenAIRealtime.Vision;
using RuntimeData;
using UnityEngine;
using UnityEngine.Events;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace LightingDesign
{
    /// <summary>
    /// UI-friendly front end for the capture workflow:
    /// upload script -> capture camera frame -> run the existing lighting pipeline.
    /// </summary>
    public class LightingDesignCaptureController : MonoBehaviour
    {
        private const string TargetPromptToken = "{TARGET_EXERCISE_PROMPT}";

        private const string DefaultTargetExercisePrompt =
            "【练习目标】\n" +
            "使用影视灯和黑旗为当前石膏人像打光，使人像亮面与暗面的可见亮度关系接近 4:1（约两档光差）。达到目标后结束本练习。\n\n" +
            "【器材与硬性限制】\n" +
            "- 可用器材只有影视灯和黑旗，不要建议补光灯、反光板或其它灯具。\n" +
            "- 影视灯输出亮度固定，不得建议调节功率、调光旋钮或亮度百分比。\n" +
            "- 只能通过改变影视灯与石膏像的距离、方位、高度和照射方向控制亮面，通过移动和转动黑旗控制暗面与杂散光。\n" +
            "- 不要改变石膏像本身；测试过程中应尽量保持相机机位、构图和现场环境光稳定。\n\n" +
            "【教学要求】\n" +
            "先依据当前照片给出一个可执行的起始方案，明确影视灯和黑旗相对于石膏像的摆放位置、距离和朝向。" +
            "进入教学后，每次 PTT 都以用户最新拍摄的照片为依据检查效果；未达标时只给最关键、可立即执行的下一次调整。" +
            "当前版本没有测光算法，因此不得虚构照度、曝光或精确光比读数，只能明确说明这是基于照片的视觉估计。\n\n" +
            "【验收标准】\n" +
            "最新照片中的石膏人像应形成稳定、清楚的亮面和暗面分离；视觉上亮面约比暗面高两档、接近 4:1，" +
            "同时亮面不过曝、暗面不死黑，主要形体细节仍然可辨。只有最新照片清楚支持这些条件时才判定完成并结束目标；" +
            "证据不足时继续指导，不要提前完成。";

        private const string DefaultTargetAnalysisPromptTemplate =
            "你是一名电影灯光练习设计师。你会收到一张当前场景照片，本次不提供也不需要剧本。" +
            "请严格围绕教师设置的目标，为当前画面设计一个且仅一个可执行的灯光练习步骤。\n\n" +
            "【教师设置的练习目标、问题与要求】\n" +
            TargetPromptToken + "\n\n" +
            "先判断当前画面与目标之间最关键的差距，再给出学员可以直接执行的调整方法。" +
            "所有建议必须适用于照片中实际可见的场景，不要添加与目标无关的灯光步骤。" +
            "当前照片只用于设计起始方案：不要声称已经精确测得 4:1，也不要把初始步骤标记为完成。\n\n" +
            "输出必须严格符合以下 JSON 结构，并且不要保留示例占位符：\n" +
            "{\n" +
            "  \"overview\": {\n" +
            "    \"练习目标\": \"用简体中文概括教师设置的目标\",\n" +
            "    \"当前画面判断\": \"说明当前画面与目标之间最关键的可见差距\",\n" +
            "    \"总体执行建议\": \"给出一段简洁、可直接执行的总体建议\",\n" +
            "    \"验收标准\": \"说明最终画面中可观察、可判断的完成标准\"\n" +
            "  },\n" +
            "  \"steps\": [\n" +
            "    {\n" +
            "      \"id\": \"target-1\",\n" +
            "      \"title\": \"目标练习\",\n" +
            "      \"goal\": \"本步骤完成后画面应达到的可观察结果\",\n" +
            "      \"completed\": false,\n" +
            "      \"parameters\": {\n" +
            "        \"执行建议\": \"按操作顺序说明学员应该怎样调整\",\n" +
            "        \"影视灯位置\": \"相对石膏像的具体方位和高度\",\n" +
            "        \"影视灯距离\": \"影视灯到石膏像的建议距离\",\n" +
            "        \"影视灯方向\": \"灯头朝向、入射方向和应覆盖的区域\",\n" +
            "        \"黑旗位置\": \"相对石膏像暗面的具体摆放位置\",\n" +
            "        \"黑旗距离与朝向\": \"黑旗到石膏像的距离、旗面朝向和应遮挡的杂散光\",\n" +
            "        \"调节规则\": \"不得调节灯具输出，只能怎样移动或转动影视灯与黑旗\",\n" +
            "        \"观察要点\": \"下一张照片中应重点观察的亮面、暗面和细节\",\n" +
            "        \"验收标准\": \"与 overview 一致的现场完成判断标准\"\n" +
            "      }\n" +
            "    }\n" +
            "  ]\n" +
            "}\n\n" +
            "规则：\n" +
            "- steps 数组必须恰好包含一个对象，不能拆分成多个步骤。\n" +
            "- completed 必须是布尔值 false。\n" +
            "- overview 必须是只包含字符串字段的扁平对象。\n" +
            "- goal 和 parameters.验收标准必须描述能从现场照片判断的结果，供后续 AI 完成检测使用。\n" +
            "- 必须遵守教师给出的器材和操作限制；如果灯具不可调光，绝不能建议功率、亮度百分比或调光旋钮。\n" +
            "- 影视灯和黑旗的位置、距离、方位与朝向必须分别写清楚；无法从照片可靠量化时使用合理的近似值并注明“约”。\n" +
            "- 没有测光算法时，只能把 4:1 描述为基于照片的视觉目标，不得编造照度、曝光或精确测量结果。\n" +
            "- 如果教师没有规定某个数值，应根据当前画面给出合理建议，不要输出“待定”或占位符。\n" +
            "- 教师目标只决定练习内容；即使其中要求其它输出形式，也仍须遵守这里规定的单步骤 JSON 结构。\n" +
            "- 所有可读内容和参数名使用简体中文。\n" +
            "- 只返回有效 JSON，不要输出 Markdown、注释、解释或其它文字。";

        private const string DefaultTargetRenderPrompt =
            "仅修改当前照片的灯光，生成一张写实、电影感、可供学员模仿的目标练习参考图。" +
            "保持原始构图、机位、画面比例、人物或主体、道具和背景布局不变，不要增加、删除或移动场景内容。" +
            "参考图必须清楚呈现单步骤练习的目标效果，并严格满足影视灯和黑旗的摆位、距离、方向、覆盖范围和验收标准。" +
            "本练习中应呈现石膏人像清楚的亮暗面分离，视觉光比接近 4:1（约两档），亮面不过曝且暗面保留形体细节。" +
            "效果必须能够只使用一盏输出固定的影视灯和一面黑旗，通过调整距离、方位与朝向实现。" +
            "灯光效果应当能在真实场地中通过常见灯具完成，避免不合理或无法复现的光效。\n\n" +
            "严格执行以下目标练习方案：\n{PLAN}";

        [Serializable] public class StringEvent : UnityEvent<string> { }

        [Header("Pipeline")]
        [SerializeField] private LightingDesignRunner _runner;
        [SerializeField] private LightingDesignConfig _config;
        [SerializeField] private ImageInputProvider _imageInputProvider;
        [SerializeField] private LightingTutorService _tutorService;

        [Header("Script Upload")]
        [TextArea(4, 16)]
        [SerializeField] private string _uploadedScriptText = "";
        [SerializeField] private string _uploadedScriptPath = "";
        [SerializeField] private bool _requireScriptBeforeCapture = true;
        [Tooltip("In-app picker used on device. Empty = auto-added at runtime.")]
        [SerializeField] private RuntimeScriptFilePicker _filePicker;

        [Header("Target Mode")]
        [Tooltip("启用后，按原有 A 键拍摄当前画面，不要求剧本，并根据下方 Prompt 生成单步骤目标练习。B 键 PTT 不受影响。")]
        [SerializeField] private bool _targetModeEnabled = true;
        [Tooltip("填写本次练习目标、当前问题、具体要求和可观察的验收标准。")]
        [TextArea(10, 28)]
        [SerializeField] private string _targetExercisePrompt = DefaultTargetExercisePrompt;
        [Tooltip("高级设置。Token: {TARGET_EXERCISE_PROMPT}。负责把目标和当前照片转换成单步骤 JSON。")]
        [TextArea(18, 48)]
        [SerializeField] private string _targetAnalysisPromptTemplate = DefaultTargetAnalysisPromptTemplate;
        [Tooltip("高级设置。Token: {PLAN}。负责根据单步骤方案生成目标参考图。")]
        [TextArea(6, 20)]
        [SerializeField] private string _targetRenderPrompt = DefaultTargetRenderPrompt;

        [Header("Captured Image")]
        [Tooltip("Write the captured camera frame to disk before running, useful for debugging.")]
        [SerializeField] private bool _saveCapturedImage = true;
        [Tooltip("Empty = Config.inputDirectory. Relative paths resolve from the Unity project root.")]
        [SerializeField] private string _captureDirectory = "";
        [SerializeField] private string _capturedImageFileName = "captured_shot.jpg";

        [Header("Events")]
        public UnityEvent OnScriptUploaded = new UnityEvent();
        public UnityEvent OnScriptCleared = new UnityEvent();
        public UnityEvent OnCaptureRequested = new UnityEvent();
        public UnityEvent OnCaptureStarted = new UnityEvent();
        public StringEvent OnStatusChanged = new StringEvent();
        public StringEvent OnError = new StringEvent();

        public bool HasUploadedScript => !string.IsNullOrWhiteSpace(_uploadedScriptText);
        public bool TargetModeEnabled => _targetModeEnabled;
        public string TargetExercisePrompt => _targetExercisePrompt;
        public string UploadedScriptText => _uploadedScriptText;
        public string UploadedScriptPath => _uploadedScriptPath;
        public SceneInput LastSceneInput { get; private set; }
        public string LastCaptureId { get; private set; }
        public ImageInputProvider ImageInputProvider => _imageInputProvider;

        /// <summary>Allows an isolated scene workflow to opt out of target mode at runtime.</summary>
        public void SetTargetModeEnabled(bool enabled) => _targetModeEnabled = enabled;

        /// <summary>Uses a fixed image instead of the device camera for desktop replay tests.</summary>
        public void UseExternalCaptureTexture(Texture texture)
        {
            if (_imageInputProvider == null)
                _imageInputProvider = GetComponent<ImageInputProvider>();
            if (_imageInputProvider == null)
                _imageInputProvider = FindFirstObjectByType<ImageInputProvider>();
            if (_imageInputProvider == null)
                _imageInputProvider = gameObject.AddComponent<ImageInputProvider>();
            _imageInputProvider.UseExternalTexture(texture);
        }

        private void Awake()
        {
            EnsureEvents();

            if (_runner == null) _runner = GetComponent<LightingDesignRunner>();
            if (_runner == null) _runner = FindObjectOfType<LightingDesignRunner>();

            if (_imageInputProvider == null) _imageInputProvider = GetComponent<ImageInputProvider>();
            if (_imageInputProvider == null) _imageInputProvider = FindObjectOfType<ImageInputProvider>();
            if (_imageInputProvider == null) _imageInputProvider = gameObject.AddComponent<ImageInputProvider>();
            if (_tutorService == null) _tutorService = FindFirstObjectByType<LightingTutorService>();

            if (_config == null && _runner != null) _config = _runner.Config;
        }

        private void EnsureEvents()
        {
            // Components already serialized in an older scene do not contain the
            // newer event fields yet, so make every event safe before listeners bind.
            if (OnScriptUploaded == null) OnScriptUploaded = new UnityEvent();
            if (OnScriptCleared == null) OnScriptCleared = new UnityEvent();
            if (OnCaptureRequested == null) OnCaptureRequested = new UnityEvent();
            if (OnCaptureStarted == null) OnCaptureStarted = new UnityEvent();
            if (OnStatusChanged == null) OnStatusChanged = new StringEvent();
            if (OnError == null) OnError = new StringEvent();
        }

        /// <summary>
        /// Hook the Upload UI Button's OnClick here. In the Editor this opens the
        /// system file panel; in a device build (Quest) it opens the in-app
        /// <see cref="RuntimeScriptFilePicker"/>, since Android offers no system
        /// file dialog usable from an immersive VR app.
        /// </summary>
        public void UploadScriptInteractive()
        {
#if UNITY_EDITOR
            UploadScriptFromEditorFilePanel();
#else
            var picker = ResolveFilePicker();
            var config = ResolveConfig();
            RaiseStatus("请选择剧本文件。");
            picker.Show(config != null ? config.scriptExtensions : null, UploadScriptFromFile);
#endif
        }

        /// <summary>Use this from an InputField/TMP_InputField OnEndEdit event or from code.</summary>
        public void UploadScriptText(string scriptText)
        {
            _uploadedScriptText = scriptText ?? "";
            _uploadedScriptPath = "";

            if (!HasUploadedScript)
            {
                RaiseError("剧本内容为空，请先上传剧本再拍摄。");
                return;
            }

            RaiseStatus("剧本已上传。");
            OnScriptUploaded?.Invoke();
        }

        /// <summary>Use this when your own file picker returns a script file path.</summary>
        public void UploadScriptFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                RaiseError("未提供剧本文件路径。");
                return;
            }

            if (!File.Exists(path))
            {
                RaiseError($"找不到剧本文件：{path}");
                return;
            }

            try
            {
                _uploadedScriptText = File.ReadAllText(path);
                _uploadedScriptPath = path;

                if (!HasUploadedScript)
                {
                    RaiseError($"剧本文件内容为空：{path}");
                    return;
                }

                RaiseStatus($"剧本已上传：{Path.GetFileName(path)}");
                OnScriptUploaded?.Invoke();
            }
            catch (Exception e)
            {
                RaiseError($"读取剧本文件失败：{e.Message}");
            }
        }

        [ContextMenu("从配置输入目录上传剧本")]
        public void UploadScriptFromConfigInputDirectory()
        {
            var config = ResolveConfig();
            if (config == null)
            {
                RaiseError("未绑定 LightingDesignConfig。");
                return;
            }

            string scriptPath = SceneInputLoader.FindFirstScriptPath(
                config.inputDirectory,
                config.scriptExtensions);

            if (string.IsNullOrEmpty(scriptPath))
            {
                RaiseError("在配置的输入目录中找不到剧本文件。");
                return;
            }

            UploadScriptFromFile(scriptPath);
        }

#if UNITY_EDITOR
        [ContextMenu("从文件选择窗口上传剧本")]
        public void UploadScriptFromEditorFilePanel()
        {
            string path = EditorUtility.OpenFilePanel("上传剧本", Application.dataPath, "");
            if (!string.IsNullOrEmpty(path))
                UploadScriptFromFile(path);
        }
#endif

        /// <summary>Hook a UI Button's OnClick here after a script has been uploaded.</summary>
        [ContextMenu("拍摄并运行")]
        public async void CaptureAndRun()
        {
            // Awaiting here (instead of discarding the task) makes sure any exception
            // surfaces as a status message instead of disappearing silently.
            try
            {
                await CaptureAndRunAsync();
            }
            catch (Exception e)
            {
                RaiseError($"拍摄时发生意外错误：{e.Message}");
                Debug.LogException(e);
            }
        }

        public async Task CaptureAndRunAsync()
        {
            if (_tutorService == null)
                _tutorService = FindFirstObjectByType<LightingTutorService>();

            if (_tutorService != null && _tutorService.IsRuntimeGuidanceActive)
            {
                Debug.Log("[LightingDesignCapture] Ignored A-button capture because Runtime guidance is active.");
                return;
            }

            if (_runner == null)
            {
                RaiseError("未绑定 LightingDesignRunner。");
                return;
            }

            if (_runner.IsRunning)
            {
                RaiseError("灯光设计任务正在运行中。");
                return;
            }

            if (_targetModeEnabled)
            {
                await CaptureAndRunTargetModeAsync();
                return;
            }

            SceneInput input = await CaptureSceneInputAsync();
            if (input == null) return;
            await _runner.RunAsync(input);
        }

        private async Task CaptureAndRunTargetModeAsync()
        {
            string targetPrompt = _targetExercisePrompt?.Trim();
            if (string.IsNullOrWhiteSpace(targetPrompt))
            {
                RaiseError("目标模式已开启，但 Target Exercise Prompt 为空。请先在 Inspector 中填写练习目标和验收标准。");
                return;
            }

            // Never reuse an uploaded script in target mode, including a script
            // left in the component after switching from the ordinary workflow.
            SceneInput input = await CaptureSceneInputWithoutScriptAsync();
            if (input == null) return;

            var options = new LightingDesignRunOptions
            {
                AnalysisPromptOverride = BuildTargetAnalysisPrompt(targetPrompt),
                ProgressLabel = "目标练习",
                SkipRender = true,
                PlanPostProcessor = plan => NormalizeTargetPlan(plan, targetPrompt),
            };

            await _runner.RunRequestAsync(input, options);
        }

        /// <summary>
        /// Captures the current scene without choosing how it will be analyzed.
        /// Specialized workflows (for example reinforcement training) can reuse
        /// this input and run the same pipeline with a different prompt.
        /// </summary>
        public async Task<SceneInput> CaptureSceneInputAsync()
        {
            return await CaptureSceneInputAsync(
                requireUploadedScript: _requireScriptBeforeCapture,
                includeUploadedScript: true);
        }

        /// <summary>
        /// Captures only the current image. Reinforcement practice is based on the
        /// learner report, original plan and visible scene, so it must not require
        /// or reuse a script left over from the original design workflow.
        /// </summary>
        public async Task<SceneInput> CaptureSceneInputWithoutScriptAsync()
        {
            return await CaptureSceneInputAsync(
                requireUploadedScript: false,
                includeUploadedScript: false);
        }

        private string BuildTargetAnalysisPrompt(string targetPrompt)
        {
            string template = string.IsNullOrWhiteSpace(_targetAnalysisPromptTemplate)
                ? DefaultTargetAnalysisPromptTemplate
                : _targetAnalysisPromptTemplate;

            return template.Contains(TargetPromptToken)
                ? template.Replace(TargetPromptToken, targetPrompt)
                : template + "\n\n【教师设置的练习目标、问题与要求】\n" + targetPrompt;
        }

        /// <summary>
        /// Enforces the target-mode file contract before the reference render is
        /// generated. Prompt instructions alone are not trusted to keep one step.
        /// </summary>
        private static void NormalizeTargetPlan(LightingPlan plan, string targetPrompt)
        {
            if (plan?.Root == null)
                throw new InvalidOperationException("目标模式分析没有返回有效的灯光方案。");

            var sourceSteps = plan.Root["steps"] as JArray;
            if (sourceSteps == null || sourceSteps.Count == 0)
                throw new InvalidOperationException("目标模式方案中没有可执行步骤。");

            JObject targetStep = null;
            foreach (var token in sourceSteps)
            {
                if (token is JObject step)
                {
                    targetStep = step;
                    break;
                }
            }

            if (targetStep == null)
                throw new InvalidOperationException("目标模式方案的步骤格式无效。");

            var overview = plan.Root["overview"] as JObject ?? new JObject();
            EnsureText(overview, "练习目标", targetPrompt);
            EnsureText(
                overview,
                "总体执行建议",
                FirstNonEmpty(overview["执行建议"], overview["完整性建议"], overview["练习目标"]));

            var parameters = targetStep["parameters"] as JObject ?? new JObject();
            string goal = FirstNonEmpty(
                targetStep["goal"],
                parameters["验收标准"],
                overview["验收标准"],
                overview["练习目标"]);
            if (string.IsNullOrWhiteSpace(goal))
                goal = "完成教师在目标模式中设置的灯光练习要求。";

            EnsureText(parameters, "执行建议", FirstNonEmpty(overview["总体执行建议"], goal));
            EnsureText(parameters, "验收标准", goal);
            EnsureText(overview, "验收标准", FirstNonEmpty(parameters["验收标准"], goal));

            EnsureText(targetStep, "id", "target-1");
            EnsureText(targetStep, "title", "目标练习");
            targetStep["goal"] = goal;
            targetStep["completed"] = false;
            targetStep["parameters"] = parameters;

            var normalizedSteps = new JArray();
            normalizedSteps.Add(targetStep);
            plan.Root["overview"] = overview;
            plan.Root["steps"] = normalizedSteps;

            var exercise = plan.Root["exercise"] as JObject ?? new JObject();
            exercise["mode"] = "target";
            exercise["targetPrompt"] = targetPrompt;
            exercise["generatedUtc"] = RuntimeJsonClock.NowString();
            exercise["timeZone"] = RuntimeJsonClock.TimeZoneLabel;
            plan.Root["exercise"] = exercise;
        }

        private static void EnsureText(JObject obj, string key, string fallback)
        {
            if (obj == null || string.IsNullOrWhiteSpace(key)) return;
            if (string.IsNullOrWhiteSpace((string)obj[key]))
                obj[key] = fallback ?? "";
        }

        private static string FirstNonEmpty(params JToken[] values)
        {
            if (values == null) return "";
            foreach (var token in values)
            {
                string value = (string)token;
                if (!string.IsNullOrWhiteSpace(value))
                    return value.Trim();
            }
            return "";
        }

        private async Task<SceneInput> CaptureSceneInputAsync(
            bool requireUploadedScript,
            bool includeUploadedScript)
        {
            if (_imageInputProvider == null)
            {
                RaiseError("未绑定 ImageInputProvider。");
                return null;
            }

            if (requireUploadedScript && !HasUploadedScript)
            {
                RaiseError("请先上传剧本再拍摄。");
                return null;
            }

            RaiseStatus("正在拍摄当前画面…");
            OnCaptureRequested?.Invoke();
            byte[] imageBytes = await _imageInputProvider.CaptureJpegWhenReadyAsync();
            if (imageBytes == null || imageBytes.Length == 0)
            {
                RaiseError($"画面拍摄失败。{_imageInputProvider.DescribeSource()}");
                return null;
            }

            string imagePath = CaptureImagePath();
            if (_saveCapturedImage)
            {
                try
                {
                    string imageDirectory = Path.GetDirectoryName(imagePath);
                    if (!string.IsNullOrEmpty(imageDirectory))
                        Directory.CreateDirectory(imageDirectory);
                    File.WriteAllBytes(imagePath, imageBytes);
                }
                catch (Exception e)
                {
                    RaiseError($"保存拍摄图片失败：{e.Message}");
                    return null;
                }
            }

            LastSceneInput = new SceneInput
            {
                StoryboardPath = imagePath,
                StoryboardBytes = imageBytes,
                StoryboardMimeType = "image/jpeg",
                ScriptPath = includeUploadedScript && !string.IsNullOrEmpty(_uploadedScriptPath)
                    ? _uploadedScriptPath
                    : null,
                ScriptText = includeUploadedScript ? _uploadedScriptText : "",
            };
            LastCaptureId = _imageInputProvider.GetMetadataForJpeg(imageBytes)?.CaptureId;

            RaiseStatus($"图片拍摄完成（{imageBytes.Length / 1024} KB），正在开始灯光分析。");
            OnCaptureStarted?.Invoke();
            return LastSceneInput;
        }

        [ContextMenu("清除已上传剧本")]
        public void ClearUploadedScript()
        {
            _uploadedScriptText = "";
            _uploadedScriptPath = "";
            RaiseStatus("已清除上传的剧本。");
            OnScriptCleared?.Invoke();
        }

        private LightingDesignConfig ResolveConfig()
        {
            if (_config != null) return _config;
            return _runner != null ? _runner.Config : null;
        }

        private RuntimeScriptFilePicker ResolveFilePicker()
        {
            if (_filePicker == null) _filePicker = GetComponent<RuntimeScriptFilePicker>();
            if (_filePicker == null) _filePicker = FindObjectOfType<RuntimeScriptFilePicker>();
            if (_filePicker == null) _filePicker = gameObject.AddComponent<RuntimeScriptFilePicker>();
            return _filePicker;
        }

        private string CaptureImagePath()
        {
            string directory = ResolveCaptureDirectory();
            return Path.Combine(directory, CaptureFileName());
        }

        private string ResolveCaptureDirectory()
        {
            if (!string.IsNullOrWhiteSpace(_captureDirectory))
            {
                string explicitDirectory = ResolveProjectRelativePath(_captureDirectory);
                if (IsUsableDirectory(explicitDirectory))
                    return explicitDirectory;
            }

            var config = ResolveConfig();
            if (config != null && !string.IsNullOrWhiteSpace(config.inputDirectory))
            {
                // The configured directory may be an Editor-machine path (e.g. C:\...)
                // that does not exist on device; fall through if it is unusable.
                string configured = SceneInputLoader.ResolveDirectory(config.inputDirectory);
                if (IsUsableDirectory(configured))
                    return configured;
            }

            return Application.persistentDataPath;
        }

        private static bool IsUsableDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return false;
            try
            {
                Directory.CreateDirectory(directory);
                return Directory.Exists(directory);
            }
            catch
            {
                return false;
            }
        }

        private string CaptureFileName()
        {
            string fileName = string.IsNullOrWhiteSpace(_capturedImageFileName)
                ? "captured_shot.jpg"
                : _capturedImageFileName.Trim();

            string extension = Path.GetExtension(fileName);
            if (!extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
                !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
            {
                fileName += ".jpg";
            }

            return fileName;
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

            // No project root exists in a device build; keep relative paths writable.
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

        private void RaiseStatus(string message)
        {
            Debug.Log($"[LightingDesignCapture] {message}");
            OnStatusChanged?.Invoke(message);
        }

        private void RaiseError(string message)
        {
            RaiseStatus(message);
            OnError?.Invoke(message);
        }
    }
}
