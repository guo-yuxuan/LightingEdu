using System;
using System.Threading;
using System.Threading.Tasks;
using LightingDesign.Config;
using LightingDesign.IO;
using LightingDesign.Net;
using OpenAIRealtime.Json;

namespace LightingDesign.Analysis
{
    /// <summary>
    /// <see cref="ILightingAnalyzer"/> using a vision LLM (Chat Completions) in JSON mode.
    /// Feeds the image (as a data URL) plus an optional script, and expects the two-level
    /// plan JSON described by <see cref="LightingDesignConfig.analysisPrompt"/>.
    /// </summary>
    public sealed class OpenAIVisionAnalyzer : ILightingAnalyzer
    {
        private readonly OpenAIHttp _http;
        private readonly LightingDesignConfig _config;
        private readonly string _analysisModelOverride;
        private readonly string _analysisEndpointOverride;
        private readonly string _analysisPromptOverride;

        public OpenAIVisionAnalyzer(OpenAIHttp http, LightingDesignConfig config,
                                    string analysisPromptOverride = null,
                                    string analysisModelOverride = null,
                                    string analysisEndpointOverride = null)
        {
            _http = http;
            _config = config;
            _analysisPromptOverride = analysisPromptOverride;
            _analysisModelOverride = analysisModelOverride;
            _analysisEndpointOverride = analysisEndpointOverride;
        }

        public async Task<LightingPlan> AnalyzeAsync(SceneInput input, CancellationToken ct)
        {
            string dataUrl = $"data:{input.StoryboardMimeType};base64,{Convert.ToBase64String(input.StoryboardBytes)}";
            string userText = input.HasScript
                ? $"【剧本】\n{input.ScriptText}\n\n" +
                  "请结合图片与剧本进行分析，然后按照指定结构输出布光方案 JSON；所有可读内容和参数名必须使用简体中文。"
                : "本次请求不提供也不需要剧本。请只根据系统指令分析当前场景图片，" +
                  "然后按照指定结构输出灯光练习方案 JSON；所有可读内容和参数名必须使用简体中文。";

            var body = new JObject
            {
                ["model"] = string.IsNullOrWhiteSpace(_analysisModelOverride)
                    ? _config.AnalysisModel
                    : _analysisModelOverride,
                ["messages"] = new JArray
                {
                    new JObject
                    {
                        ["role"] = "system",
                        ["content"] = string.IsNullOrWhiteSpace(_analysisPromptOverride)
                            ? _config.analysisPrompt
                            : _analysisPromptOverride,
                    },
                    new JObject
                    {
                        ["role"] = "user",
                        ["content"] = new JArray
                        {
                            new JObject { ["type"] = "text", ["text"] = userText },
                            new JObject
                            {
                                ["type"] = "image_url",
                                ["image_url"] = new JObject { ["url"] = dataUrl },
                            },
                        },
                    },
                },
                ["response_format"] = new JObject { ["type"] = "json_object" },
            };

            string response = await _http
                .PostJsonAsync(
                    string.IsNullOrWhiteSpace(_analysisEndpointOverride)
                        ? _config.AnalysisEndpoint
                        : _analysisEndpointOverride,
                    body.ToString(Formatting.None),
                    ct)
                .ConfigureAwait(false);

            var root = JObject.Parse(response);
            var content = (string)root["choices"]?[0]?["message"]?["content"];
            if (string.IsNullOrEmpty(content))
                throw new Exception("分析模型没有返回文本内容。");

            return new LightingPlan(JObject.Parse(content));
        }
    }
}
