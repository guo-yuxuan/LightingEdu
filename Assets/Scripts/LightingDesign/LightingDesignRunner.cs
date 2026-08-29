using System;
using System.Threading;
using System.Threading.Tasks;
using LightingDesign.Analysis;
using LightingDesign.Config;
using LightingDesign.IO;
using LightingDesign.Net;
using LightingDesign.Render;
using UnityEngine;
using UnityEngine.Events;

namespace LightingDesign
{
    /// <summary>
    /// Runtime entry point for the standalone Lighting Design pipeline. Assign a
    /// <see cref="LightingDesignConfig"/>, then trigger via the inspector context menu
    /// or by calling <see cref="Run"/> from a UI button.
    /// </summary>
    public class LightingDesignRunner : MonoBehaviour
    {
        [SerializeField] private LightingDesignConfig _config;
        [SerializeField] private bool _verboseLogging = true;

        [Serializable] public class TextureEvent : UnityEvent<Texture2D> { }
        [Serializable] public class StringEvent : UnityEvent<string> { }

        [Header("Events (hook UI here)")]
        public TextureEvent OnRenderReady;
        public StringEvent OnPlanJsonReady;

        /// <summary>Raised with the full result on success.</summary>
        public event Action<LightingDesignResult> OnComplete;
        /// <summary>Raised once validation succeeds and the pipeline starts.</summary>
        public event Action OnStarted;
        /// <summary>Raised for each pipeline progress message.</summary>
        public event Action<string> OnProgress;
        /// <summary>Raised when validation or pipeline execution fails.</summary>
        public event Action<string> OnFailed;

        public LightingDesignConfig Config => _config;
        public bool IsRunning { get; private set; }

        private CancellationTokenSource _cts;

        [ContextMenu("运行灯光设计")]
        public void Run() => _ = RunAsync();

        public Task RunAsync()
        {
            return RunAsync(inputOverride: null);
        }

        public async Task RunAsync(SceneInput inputOverride)
        {
            await RunRequestAsync(inputOverride, options: null);
        }

        /// <summary>
        /// Runs the shared pipeline with optional one-shot prompt overrides and
        /// returns the generated result. A null result means validation failed,
        /// the request was cancelled, or the pipeline raised OnFailed.
        /// </summary>
        public async Task<LightingDesignResult> RunRequestAsync(
            SceneInput inputOverride,
            LightingDesignRunOptions options)
        {
            if (IsRunning) { Debug.LogWarning("[LightingDesign] 任务已在运行。"); return null; }
            if (_config == null) { Fail("未绑定灯光设计配置。"); return null; }
            if (inputOverride != null && !inputOverride.HasImage)
            {
                Fail("运行时输入中没有图片。");
                return null;
            }

            string apiKey = _config.ResolveApiKey();
            if (string.IsNullOrEmpty(apiKey))
            {
                Fail("未配置 API Key（请设置 Config.apiKey 或环境变量）。");
                return null;
            }

            if (Application.internetReachability == NetworkReachability.NotReachable)
                Debug.LogWarning("[LightingDesign] 设备当前没有网络连接，API 请求可能失败。");

            if (_verboseLogging)
            {
                string maskedKey = apiKey.Length > 4 ? "..." + apiKey.Substring(apiKey.Length - 4) : "（较短）";
                Debug.Log($"[LightingDesign] 配置：分析模型={_config.AnalysisModel}，渲染模型={_config.RenderModel}，" +
                          $"代理={(string.IsNullOrEmpty(_config.proxyUrl) ? "无" : _config.proxyUrl)}，密钥={maskedKey}");
            }

            IsRunning = true;
            OnStarted?.Invoke();
            _cts = new CancellationTokenSource();
            OpenAIHttp http = null;
            try
            {
                if (_verboseLogging)
                {
                    string source = inputOverride != null
                        ? inputOverride.StoryboardPath ?? "运行时拍摄"
                        : _config.inputDirectory;
                    Debug.Log($"[LightingDesign] 正在处理“{source}”…");
                }

                http = new OpenAIHttp(apiKey, _config.BuildProxy());
                var analyzer = new OpenAIVisionAnalyzer(
                    http,
                    _config,
                    options?.AnalysisPromptOverride,
                    options?.AnalysisModelOverride,
                    options?.AnalysisEndpointOverride);
                var renderer = new OpenAIImageRenderer(http, _config);
                var pipeline = new LightingDesignPipeline(_config, analyzer, renderer, options)
                {
                    Progress = ReportProgress,
                };

                LightingDesignResult result = inputOverride != null
                    ? await pipeline.RunAsync(inputOverride, _cts.Token)
                    : await pipeline.RunAsync(_cts.Token);

                if (_verboseLogging)
                    Debug.Log($"[LightingDesign] 已完成。\n  方案：{result.PlanJsonPath}\n  渲染图：" +
                              (string.IsNullOrEmpty(result.RenderImagePath) ? "（本次已跳过）" : result.RenderImagePath));

                OnPlanJsonReady?.Invoke(result.Plan.ToJson());

                if (result.RenderImageBytes != null)
                {
                    var tex = new Texture2D(2, 2);
                    if (ImageConversion.LoadImage(tex, result.RenderImageBytes))
                        OnRenderReady?.Invoke(tex);
                    else
                        Destroy(tex);
                }

                OnComplete?.Invoke(result);
                return result;
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception e)
            {
                Debug.LogError($"[LightingDesign] 运行失败：\n{e}");
                OnFailed?.Invoke(e.Message);
                return null;
            }
            finally
            {
                http?.Dispose();
                _cts?.Dispose();
                _cts = null;
                IsRunning = false;
            }
        }

        private void OnDestroy()
        {
            try { _cts?.Cancel(); } catch { /* ignore */ }
        }

        private void ReportProgress(string message)
        {
            // The pipeline may report from a worker thread. Listeners that touch
            // Unity objects should marshal the callback back to the main thread.
            Debug.Log($"[LightingDesign] {message}");
            OnProgress?.Invoke(message);
        }

        private void Fail(string message)
        {
            Debug.LogError($"[LightingDesign] {message}");
            OnFailed?.Invoke(message);
        }
    }
}
