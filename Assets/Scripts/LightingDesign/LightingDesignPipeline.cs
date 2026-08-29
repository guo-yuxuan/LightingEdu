using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LightingDesign.Analysis;
using LightingDesign.Config;
using LightingDesign.IO;
using LightingDesign.Render;
using UnityEngine;

namespace LightingDesign
{
    /// <summary>
    /// The lighting-design pipeline as a plain class so it can be driven from a
    /// folder input, a runtime camera capture, or an Editor tool.
    /// </summary>
    public sealed class LightingDesignPipeline
    {
        private readonly LightingDesignConfig _config;
        private readonly ILightingAnalyzer _analyzer;
        private readonly ILightingRenderer _renderer;
        private readonly LightingDesignRunOptions _options;

        /// <summary>
        /// Optional per-stage progress callback (may fire on a background thread).
        /// The runner wires this to Debug.Log so progress is visible while testing.
        /// </summary>
        public System.Action<string> Progress { get; set; }

        public LightingDesignPipeline(LightingDesignConfig config,
                                      ILightingAnalyzer analyzer,
                                      ILightingRenderer renderer,
                                      LightingDesignRunOptions options = null)
        {
            _config = config;
            _analyzer = analyzer;
            _renderer = renderer;
            _options = options;
        }

        public async Task<LightingDesignResult> RunAsync(CancellationToken ct)
        {
            var input = SceneInputLoader.Load(_config.inputDirectory, _config.imageExtensions, _config.scriptExtensions);
            return await RunAsync(input, ct).ConfigureAwait(false);
        }

        public async Task<LightingDesignResult> RunAsync(SceneInput input, CancellationToken ct)
        {
            if (input == null)
                throw new System.ArgumentNullException(nameof(input));
            if (!input.HasImage)
                throw new System.ArgumentException("LightingDesign 输入必须包含图片。", nameof(input));

            var totalWatch = System.Diagnostics.Stopwatch.StartNew();
            string label = string.IsNullOrWhiteSpace(_options?.ProgressLabel)
                ? "灯光设计"
                : _options.ProgressLabel.Trim();
            string analysisModel = string.IsNullOrWhiteSpace(_options?.AnalysisModelOverride)
                ? _config.AnalysisModel
                : _options.AnalysisModelOverride;
            bool skipRender = _options?.SkipRender == true;
            int totalStages = skipRender ? 2 : 3;
            Progress?.Invoke($"{label} - 第 1/{totalStages} 步：正在使用 {analysisModel} 分析" +
                             $"（图片 {input.StoryboardBytes.Length / 1024} KB，" +
                             $"剧本 {input.ScriptText?.Length ?? 0} 个字符）…");

            var plan = await _analyzer.AnalyzeAsync(input, ct);
            _options?.PlanPostProcessor?.Invoke(plan);
            ct.ThrowIfCancellationRequested();

            RenderResult render = null;
            if (skipRender)
            {
                Progress?.Invoke($"{label} - 第 2/2 步：分析完成，用时 {totalWatch.Elapsed.TotalSeconds:0} 秒。" +
                                 "正在保存方案 JSON…");
            }
            else
            {
                Progress?.Invoke($"{label} - 第 2/3 步：分析完成，用时 {totalWatch.Elapsed.TotalSeconds:0} 秒。" +
                                 $"正在使用 {_config.RenderModel} 生成参考图（可能需要 1–2 分钟）…");

                string renderPrompt = BuildRenderPrompt(plan);
                var renderWatch = System.Diagnostics.Stopwatch.StartNew();
                render = await _renderer.RenderAsync(input, renderPrompt, ct);

                Progress?.Invoke($"{label} - 第 3/3 步：参考图生成完成，用时 {renderWatch.Elapsed.TotalSeconds:0} 秒" +
                                 $"（{render.ImageBytes.Length / 1024} KB）。正在保存输出…");
            }

            string outDir = ResolveOutputDir(input);
            Directory.CreateDirectory(outDir);

            string planPath = Path.Combine(outDir, _config.planFileName);
            File.WriteAllText(planPath, plan.ToJson(), Encoding.UTF8);

            string renderPath = null;
            if (render != null)
            {
                renderPath = Path.Combine(outDir, _config.renderFileName);
                File.WriteAllBytes(renderPath, render.ImageBytes);
                render.SavedPath = renderPath;
            }

            Progress?.Invoke($"{label}已完成，总用时 {totalWatch.Elapsed.TotalSeconds:0} 秒。输出目录：{outDir}");

            return new LightingDesignResult
            {
                Plan = plan,
                RenderImageBytes = render?.ImageBytes,
                PlanJsonPath = planPath,
                RenderImagePath = renderPath,
            };
        }

        private string ResolveOutputDir(SceneInput input)
        {
            if (!string.IsNullOrEmpty(_config.outputDirectory))
            {
                string configuredOutput = ResolveConfiguredDirectory(_config.outputDirectory);
                if (!string.IsNullOrEmpty(configuredOutput))
                    return configuredOutput;
            }

            string baseDir = !string.IsNullOrEmpty(input.StoryboardPath)
                ? Path.GetDirectoryName(input.StoryboardPath)
                : null;
            if (string.IsNullOrEmpty(baseDir))
                baseDir = SceneInputLoader.ResolveDirectory(_config.inputDirectory);
            if (string.IsNullOrEmpty(baseDir))
            {
#if UNITY_EDITOR
                baseDir = Directory.GetCurrentDirectory();
#else
                baseDir = Application.persistentDataPath;
#endif
            }

            return Path.Combine(baseDir, "output");
        }

        private static string ResolveConfiguredDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            if (Path.IsPathRooted(path)) return path;

#if UNITY_EDITOR
            string baseDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
#else
            if (LooksLikeWindowsAbsolutePath(path))
                return "";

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

        /// <summary>Builds the render prompt by injecting a readable summary of the plan into {PLAN}.</summary>
        private string BuildRenderPrompt(LightingPlan plan)
        {
            var summary = new StringBuilder();
            var overview = plan.Root["overview"];
            if (overview != null)
            {
                summary.Append("Lighting overview: ").Append(overview.ToString()).AppendLine();
            }

            foreach (var step in plan.Steps)
            {
                summary.Append("- ").Append(step.Title ?? step.Id ?? "step");
                if (step.Parameters != null) summary.Append(": ").Append(step.Parameters.ToString());
                summary.AppendLine();
            }
            string planText = summary.Length > 0 ? summary.ToString().TrimEnd() : plan.ToJson();

            string template = string.IsNullOrWhiteSpace(_options?.RenderPromptOverride)
                ? _config.renderPrompt
                : _options.RenderPromptOverride;
            return template.Contains("{PLAN}")
                ? template.Replace("{PLAN}", planText)
                : template + "\n" + planText;
        }
    }
}
