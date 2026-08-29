#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using LightingDesign;
using LightingTutor;
using LightingUI;
using RuntimeData;
using UnityEditor;
using UnityEngine;

namespace LightingEdu.EditorTools
{
    /// <summary>
    /// Desktop-only entry point for replaying the post-lesson report and targeted
    /// reinforcement workflow from an existing Runtime JSON Session.
    /// </summary>
    public sealed class PostLessonTestWindow : EditorWindow
    {
        private string[] _sessionDirectories = Array.Empty<string>();
        private string[] _sessionLabels = Array.Empty<string>();
        [SerializeField] private int _selectedSessionIndex;
        [SerializeField] private string _imagePath = "";
        private string _message = "";
        private MessageType _messageType = MessageType.Info;
        private Vector2 _scroll;
        private Texture2D _desktopTexture;
        private string _operationStatus = "尚未执行报告生成";
        private MessageType _operationStatusType = MessageType.None;
        private DateTime? _lastReportSuccessTime;

        private RuntimeJsonSession _runtimeSession;
        private LightingPlanTracker _planTracker;
        private TrainingReportController _reportController;
        private LightingDesignCaptureController _captureController;
        private LightingStatusBar _statusBar;
        private TrainingReportController _boundReportController;

        [MenuItem("工具/灯光教学/教学后测试")]
        public static void Open()
        {
            var window = GetWindow<PostLessonTestWindow>("教学后测试");
            window.minSize = new Vector2(520f, 560f);
            window.Show();
        }

        private void OnEnable()
        {
            EditorApplication.playModeStateChanged += HandlePlayModeStateChanged;
            ResolveRuntimeObjects();
            RefreshSessions();
        }

        private void OnDisable()
        {
            EditorApplication.playModeStateChanged -= HandlePlayModeStateChanged;
            UnbindReportEvents();
        }

        private void OnInspectorUpdate()
        {
            if (EditorApplication.isPlaying)
            {
                if (_runtimeSession == null || _reportController == null)
                    ResolveRuntimeObjects();
                Repaint();
            }
        }

        private void HandlePlayModeStateChanged(PlayModeStateChange state)
        {
            ResolveRuntimeObjects();
            RefreshSessions();
            Repaint();
        }

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.LabelField("教学完成后测试入口", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "选择已有会话后，可以跳过实时教学，直接测试报告和专项强化练习。" +
                "会话原文件不会在激活时被覆盖。",
                MessageType.Info);

            DrawRuntimeState();
            EditorGUILayout.Space(8f);
            DrawSessionSelection();
            EditorGUILayout.Space(8f);
            DrawReportActions();
            EditorGUILayout.Space(8f);
            DrawDesktopInput();
            EditorGUILayout.Space(8f);
            DrawReinforcementAction();

            if (!string.IsNullOrWhiteSpace(_message))
            {
                EditorGUILayout.Space(8f);
                EditorGUILayout.HelpBox(_message, _messageType);
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawRuntimeState()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("运行状态", GUILayout.Width(90f));
                EditorGUILayout.LabelField(EditorApplication.isPlaying ? "播放模式" : "编辑模式");
                if (GUILayout.Button("重新查找组件", GUILayout.Width(110f)))
                {
                    ResolveRuntimeObjects();
                    RefreshSessions();
                }
            }

            if (!EditorApplication.isPlaying)
            {
                EditorGUILayout.HelpBox("请先打开 Assets/Scenes/lightedu.unity 并进入播放模式。", MessageType.Warning);
                return;
            }

            if (_runtimeSession == null || _planTracker == null || _reportController == null)
            {
                EditorGUILayout.HelpBox(
                    "场景中缺少 RuntimeJsonSession、LightingPlanTracker 或 TrainingReportController。",
                    MessageType.Error);
            }
        }

        private void DrawSessionSelection()
        {
            EditorGUILayout.LabelField("1. 激活已有会话", EditorStyles.boldLabel);
            string root = ResolveSessionRoot();
            EditorGUILayout.SelectableLabel(root, EditorStyles.textField, GUILayout.Height(20f));

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("打开会话文件夹", GUILayout.Width(150f)))
                {
                    Directory.CreateDirectory(root);
                    EditorUtility.RevealInFinder(root);
                }
                if (GUILayout.Button("刷新列表", GUILayout.Width(90f)))
                    RefreshSessions();
            }

            if (_sessionLabels.Length == 0)
            {
                EditorGUILayout.HelpBox("没有找到包含 lighting_plan.json 的会话文件夹。", MessageType.Warning);
            }
            else
            {
                _selectedSessionIndex = EditorGUILayout.Popup(
                    "会话", Mathf.Clamp(_selectedSessionIndex, 0, _sessionLabels.Length - 1), _sessionLabels);
            }

            bool canActivate = EditorApplication.isPlaying && _runtimeSession != null && _sessionDirectories.Length > 0;
            using (new EditorGUI.DisabledScope(!canActivate))
            {
                if (GUILayout.Button("激活所选会话", GUILayout.Height(30f)))
                    ActivateSelectedSession();
            }

            DrawActiveSessionStatus();
        }

        private void DrawActiveSessionStatus()
        {
            if (_runtimeSession == null || !_runtimeSession.HasActiveSession)
            {
                EditorGUILayout.LabelField("当前会话：未激活");
                return;
            }

            EditorGUILayout.LabelField("当前会话", _runtimeSession.SessionId ?? "");
            EditorGUILayout.LabelField("计划步骤", _planTracker == null
                ? "未找到方案跟踪器"
                : $"{_planTracker.StepCount} 个；" + (_planTracker.AllCompleted ? "已全部完成" : "仍有未完成步骤"));
            DrawFileState("lighting_plan.json", _runtimeSession.PlanPath);
            DrawFileState("lesson_turn_records.json", _runtimeSession.TeachingRecordsPath);
            DrawFileState("lesson_report.txt", _runtimeSession.LessonReportPath, optional: true);
        }

        private static void DrawFileState(string label, string path, bool optional = false)
        {
            bool exists = !string.IsNullOrEmpty(path) && File.Exists(path);
            string state = exists ? "存在" : optional ? "不存在（生成强化前需要）" : "缺失";
            EditorGUILayout.LabelField(label, state);
        }

        private void DrawReportActions()
        {
            EditorGUILayout.LabelField("2. 报告测试", EditorStyles.boldLabel);
            bool active = EditorApplication.isPlaying &&
                          _runtimeSession != null && _runtimeSession.HasActiveSession &&
                          _reportController != null && !_reportController.IsBusy;
            bool canGenerate = active && _planTracker != null && _planTracker.AllCompleted &&
                               File.Exists(_runtimeSession.TeachingRecordsPath);
            bool hasReport = active && File.Exists(_runtimeSession.LessonReportPath);

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!canGenerate))
                {
                    if (GUILayout.Button("生成新报告", GUILayout.Height(28f)))
                    {
                        _operationStatus = "正在提交报告生成请求…";
                        _operationStatusType = MessageType.Info;
                        _lastReportSuccessTime = null;
                        if (_statusBar != null)
                            _statusBar.GenerateTrainingReport();
                        else
                            _reportController.GenerateReport();
                    SetMessage("报告生成已开始；测试窗口和场景界面会同步显示状态。", MessageType.Info);
                    }
                }

                using (new EditorGUI.DisabledScope(!hasReport))
                {
                    if (GUILayout.Button("加载已有报告", GUILayout.Height(28f)))
                    {
                        _reportController.LoadExistingReport();
                    SetMessage("已从当前会话加载 lesson_report.txt。", MessageType.Info);
                    }
                }
            }

            DrawReportGenerationStatus();

            if (active && _planTracker != null && !_planTracker.AllCompleted)
                EditorGUILayout.HelpBox("生成报告要求 lighting_plan.json 中所有步骤的 completed 都为 true。", MessageType.Warning);
        }

        private void DrawReportGenerationStatus()
        {
            string state = _reportController != null && _reportController.IsBusy
                ? "生成中"
                : _lastReportSuccessTime.HasValue
                    ? $"生成成功（{_lastReportSuccessTime.Value:HH:mm:ss}）"
                    : _operationStatus;
            EditorGUILayout.HelpBox(state, _operationStatusType);

            string reportPath = _runtimeSession?.LessonReportPath;
            if (string.IsNullOrEmpty(reportPath) || !File.Exists(reportPath))
            {
                EditorGUILayout.LabelField("报告文件", "尚未生成");
                return;
            }

            var info = new FileInfo(reportPath);
            EditorGUILayout.LabelField("报告文件", $"已存在，{info.Length} 字节");
            EditorGUILayout.LabelField("最后写入", info.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"));
            EditorGUILayout.SelectableLabel(reportPath, EditorStyles.textField, GUILayout.Height(20f));
            if (GUILayout.Button("在资源管理器中显示报告", GUILayout.Width(180f)))
                EditorUtility.RevealInFinder(reportPath);
        }

        private void DrawDesktopInput()
        {
            EditorGUILayout.LabelField("3. 桌面强化输入", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "固定图片会替代 Quest 透视画面。强化练习只读取当前图片，不需要上传或读取剧本。",
                MessageType.None);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel("测试图片");
                EditorGUILayout.SelectableLabel(ShortPath(_imagePath), EditorStyles.textField, GUILayout.Height(20f));
                if (GUILayout.Button("选择…", GUILayout.Width(70f)))
                    SelectImage();
            }

            bool canApply = EditorApplication.isPlaying && _captureController != null && File.Exists(_imagePath);
            using (new EditorGUI.DisabledScope(!canApply))
            {
                if (GUILayout.Button("加载并应用测试图片", GUILayout.Height(28f)))
                    ApplyDesktopInput();
            }

            if (_captureController != null)
            {
                string imageSource = _captureController.ImageInputProvider != null
                    ? ImageSourceLabel(_captureController.ImageInputProvider.Source)
                    : "未找到";
                EditorGUILayout.LabelField("当前图片源", imageSource);
                Texture applied = _captureController.ImageInputProvider?.ExternalTexture;
                EditorGUILayout.LabelField("图片状态", applied == null
                    ? "未加载"
                    : $"已加载（{applied.width} × {applied.height}）");
            }
        }

        private void DrawReinforcementAction()
        {
            EditorGUILayout.LabelField("4. 强化训练生成", EditorStyles.boldLabel);
            bool canStart = EditorApplication.isPlaying &&
                            _runtimeSession != null && _runtimeSession.HasActiveSession &&
                            _reportController != null && !_reportController.IsBusy &&
                            _captureController != null &&
                            _captureController.ImageInputProvider != null &&
                            _captureController.ImageInputProvider.Source == OpenAIRealtime.Vision.ImageSource.ExternalTexture &&
                            _captureController.ImageInputProvider.ExternalTexture != null &&
                            File.Exists(_runtimeSession.LessonReportPath);

            using (new EditorGUI.DisabledScope(!canStart))
            {
                if (GUILayout.Button("生成专项强化练习", GUILayout.Height(34f)))
                {
                    // Load the selected Session's report before starting, so switching
                    // Sessions can never reuse a previous Session's cached report.
                    _reportController.LoadExistingReport();
                    _reportController.StartReinforcementTraining();
                    SetMessage("已开始生成专项计划和参考图；请查看控制台中的三阶段进度。", MessageType.Info);
                }
            }

            if (!canStart && EditorApplication.isPlaying)
                EditorGUILayout.HelpBox("需要：活动会话、lesson_report.txt 和已应用的桌面测试图片。", MessageType.None);
        }

        private static string ImageSourceLabel(OpenAIRealtime.Vision.ImageSource source)
        {
            return source switch
            {
                OpenAIRealtime.Vision.ImageSource.Camera => "场景相机",
                OpenAIRealtime.Vision.ImageSource.WebCam => "网络摄像头",
                OpenAIRealtime.Vision.ImageSource.ExternalTexture => "外部图片",
                OpenAIRealtime.Vision.ImageSource.PassthroughCameraAccess => "Quest 透视相机",
                _ => "未知来源",
            };
        }

        private void ResolveRuntimeObjects()
        {
            if (!EditorApplication.isPlaying)
            {
                UnbindReportEvents();
                _runtimeSession = null;
                _planTracker = null;
                _reportController = null;
                _captureController = null;
                _statusBar = null;
                return;
            }

            _runtimeSession = FindFirstObjectByType<RuntimeJsonSession>();
            _planTracker = FindFirstObjectByType<LightingPlanTracker>();
            TrainingReportController reportController = FindFirstObjectByType<TrainingReportController>();
            if (reportController != _boundReportController)
            {
                UnbindReportEvents();
                _reportController = reportController;
                BindReportEvents();
            }
            else
            {
                _reportController = reportController;
            }
            _captureController = FindFirstObjectByType<LightingDesignCaptureController>();
            _statusBar = FindFirstObjectByType<LightingStatusBar>();
        }

        private void BindReportEvents()
        {
            if (_reportController == null) return;
            _boundReportController = _reportController;
            _boundReportController.OnBusyChanged += HandleReportBusyChanged;
            _boundReportController.OnStatusChanged += HandleReportStatusChanged;
            _boundReportController.OnReportGenerated += HandleReportGenerated;
            _boundReportController.OnOperationFailed += HandleReportFailed;
        }

        private void UnbindReportEvents()
        {
            if (_boundReportController == null) return;
            _boundReportController.OnBusyChanged -= HandleReportBusyChanged;
            _boundReportController.OnStatusChanged -= HandleReportStatusChanged;
            _boundReportController.OnReportGenerated -= HandleReportGenerated;
            _boundReportController.OnOperationFailed -= HandleReportFailed;
            _boundReportController = null;
        }

        private void HandleReportBusyChanged(bool busy)
        {
            if (busy)
            {
                _operationStatus = "操作进行中，请稍候…";
                _operationStatusType = MessageType.Info;
            }
            Repaint();
        }

        private void HandleReportStatusChanged(string status)
        {
            _operationStatus = status ?? "";
            _operationStatusType = MessageType.Info;
            Repaint();
        }

        private void HandleReportGenerated(string report)
        {
            _lastReportSuccessTime = DateTime.Now;
            _operationStatus = "报告生成成功，已写入当前会话。";
            _operationStatusType = MessageType.Info;
            SetMessage(_operationStatus, MessageType.Info);
        }

        private void HandleReportFailed(string error)
        {
            _lastReportSuccessTime = null;
            _operationStatus = "操作失败：" + (error ?? "未知错误");
            _operationStatusType = MessageType.Error;
            SetMessage(_operationStatus, MessageType.Error);
        }

        private void RefreshSessions()
        {
            string previous = _sessionDirectories.Length > 0 &&
                              _selectedSessionIndex >= 0 && _selectedSessionIndex < _sessionDirectories.Length
                ? _sessionDirectories[_selectedSessionIndex]
                : null;
            string root = ResolveSessionRoot();
            Directory.CreateDirectory(root);

            _sessionDirectories = Directory.GetDirectories(root)
                .Where(path => File.Exists(Path.Combine(path, "lighting_plan.json")))
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .ToArray();
            _sessionLabels = _sessionDirectories
                .Select(path => new DirectoryInfo(path).Name)
                .ToArray();

            int previousIndex = string.IsNullOrEmpty(previous)
                ? -1
                : Array.FindIndex(_sessionDirectories,
                    path => string.Equals(path, previous, StringComparison.OrdinalIgnoreCase));
            _selectedSessionIndex = previousIndex >= 0 ? previousIndex : 0;
        }

        private string ResolveSessionRoot()
        {
            if (_runtimeSession != null)
                return _runtimeSession.RootDirectory;
            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", "RuntimeData", "Json", "Sessions"));
        }

        private void ActivateSelectedSession()
        {
            int index = Mathf.Clamp(_selectedSessionIndex, 0, _sessionDirectories.Length - 1);
            if (!_runtimeSession.ActivateExistingSession(_sessionDirectories[index], out string error))
            {
                SetMessage(error, MessageType.Error);
                return;
            }

            if (_planTracker == null || !_planTracker.HasPlan)
            {
                SetMessage("会话已激活，但 lighting_plan.json 无法解析；请查看控制台。", MessageType.Error);
                return;
            }

            _statusBar?.EnterPostLessonTestStage();
            _operationStatus = File.Exists(_runtimeSession.LessonReportPath)
                ? "当前会话已有报告；可以加载或重新生成。"
                : "当前会话尚未生成报告。";
            _operationStatusType = MessageType.None;
            _lastReportSuccessTime = null;

            SetMessage(
                $"已激活 {_runtimeSession.SessionId}；{_planTracker.StepCount} 个步骤，" +
                (_planTracker.AllCompleted ? "全部完成；场景界面已切换到报告阶段。" : "仍有未完成步骤；场景界面已同步。"),
                _planTracker.AllCompleted ? MessageType.Info : MessageType.Warning);
        }

        private void SelectImage()
        {
            string initial = File.Exists(_imagePath) ? Path.GetDirectoryName(_imagePath) : Application.dataPath;
            string selected = EditorUtility.OpenFilePanelWithFilters(
                "选择桌面测试图片",
                initial,
                new[] { "图片文件", "png,jpg,jpeg", "所有文件", "*" });
            if (string.IsNullOrEmpty(selected)) return;
            _imagePath = selected;
            if (EditorApplication.isPlaying && _captureController != null)
                ApplyDesktopInput();
            else
                SetMessage("图片已选择；进入播放模式后点击“加载并应用测试图片”。", MessageType.Info);
        }

        private void ApplyDesktopInput()
        {
            try
            {
                byte[] imageBytes = File.ReadAllBytes(_imagePath);
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    name = "PostLessonDesktopTestImage",
                    hideFlags = HideFlags.DontSave,
                };
                if (!ImageConversion.LoadImage(texture, imageBytes, markNonReadable: false))
                {
                    DestroyImmediate(texture);
                    SetMessage("无法读取所选图片，请使用有效的 PNG 或 JPG。", MessageType.Error);
                    return;
                }

                Texture2D previousTexture = _desktopTexture;
                _desktopTexture = texture;
                _captureController.UseExternalCaptureTexture(_desktopTexture);
                if (previousTexture != null && previousTexture != _desktopTexture)
                    DestroyImmediate(previousTexture);
                SetMessage(
                    $"测试图片已加载：{Path.GetFileName(_imagePath)}（{texture.width} × {texture.height}）。",
                    MessageType.Info);
            }
            catch (Exception e)
            {
                SetMessage($"应用桌面输入失败：{e.Message}", MessageType.Error);
            }
        }

        private void SetMessage(string message, MessageType type)
        {
            _message = message;
            _messageType = type;
            Repaint();
        }

        private static string ShortPath(string path)
        {
            return string.IsNullOrEmpty(path) ? "未选择" : path;
        }
    }
}
#endif
