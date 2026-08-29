using System;
using System.Threading;
using System.Threading.Tasks;
using LightingDesign.Config;
using LightingDesign.IO;
using LightingDesign.Net;
using OpenAIRealtime.Json;

namespace LightingDesign.Render
{
    /// <summary>
    /// <see cref="ILightingRenderer"/> using OpenAI's image edit endpoint.
    /// Sends the captured/base image plus the lighting prompt and returns PNG bytes.
    /// </summary>
    public sealed class OpenAIImageRenderer : ILightingRenderer
    {
        private readonly OpenAIHttp _http;
        private readonly LightingDesignConfig _config;

        public OpenAIImageRenderer(OpenAIHttp http, LightingDesignConfig config)
        {
            _http = http;
            _config = config;
        }

        public async Task<RenderResult> RenderAsync(SceneInput input, string lightingPrompt, CancellationToken ct)
        {
            string response = await _http
                .PostImageEditAsync(
                    _config.RenderEndpoint,
                    _config.RenderModel,
                    lightingPrompt,
                    _config.imageSize,
                    input.StoryboardBytes,
                    ImageFileName(input),
                    input.StoryboardMimeType,
                    ct)
                .ConfigureAwait(false);

            var root = JObject.Parse(response);
            var b64 = (string)root["data"]?[0]?["b64_json"];
            if (string.IsNullOrEmpty(b64))
                throw new Exception("渲染模型的响应中没有图像数据（b64_json）。");

            return new RenderResult { ImageBytes = Convert.FromBase64String(b64) };
        }

        private static string ImageFileName(SceneInput input)
        {
            string fileName = System.IO.Path.GetFileName(input.StoryboardPath);
            if (!string.IsNullOrEmpty(fileName)) return fileName;

            return input.StoryboardMimeType == "image/png"
                ? "captured_shot.png"
                : "captured_shot.jpg";
        }
    }
}
