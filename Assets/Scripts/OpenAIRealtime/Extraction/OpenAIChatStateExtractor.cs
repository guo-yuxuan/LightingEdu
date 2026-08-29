using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenAIRealtime.Json;

namespace OpenAIRealtime.Extraction
{
    /// <summary>
    /// <see cref="IStateExtractor"/> backed by the OpenAI Chat Completions API with
    /// Structured Outputs (strict JSON schema). Runs the HTTP request on a background
    /// thread; the returned Task's continuation resumes on the caller's context.
    ///
    /// Structural validity (schema shape) is guaranteed by strict mode. Semantic
    /// correctness is the model's judgment — the prompt constrains it and the service
    /// only applies non-null fields.
    /// </summary>
    public sealed class OpenAIChatStateExtractor : IStateExtractor, IDisposable
    {
        private readonly string _model;
        private readonly string _endpoint;
        private readonly string _systemPrompt;
        private readonly string _schemaName;
        private readonly JObject _schema;
        private readonly HttpClient _http;

        public OpenAIChatStateExtractor(string apiKey, string model, string endpoint,
                                        string systemPrompt, string schemaName, string schemaJson,
                                        IWebProxy proxy)
        {
            _model = model;
            _endpoint = endpoint;
            _systemPrompt = systemPrompt;
            _schemaName = string.IsNullOrEmpty(schemaName) ? "state_update" : schemaName;
            _schema = JObject.Parse(schemaJson);

            var handler = new HttpClientHandler();
            if (proxy != null) { handler.Proxy = proxy; handler.UseProxy = true; }
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");
        }

        public async Task<JObject> ExtractAsync(ExtractionRequest request, CancellationToken cancellationToken)
        {
            var body = BuildRequestBody(request);

            using (var content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json"))
            using (var response = await _http.PostAsync(_endpoint, content, cancellationToken).ConfigureAwait(false))
            {
                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                    throw new Exception($"Extraction HTTP {(int)response.StatusCode}: {text}");

                var root = JObject.Parse(text);
                var contentStr = (string)root["choices"]?[0]?["message"]?["content"];
                if (string.IsNullOrEmpty(contentStr))
                    throw new Exception("Extraction response had no message content.");

                return JObject.Parse(contentStr);
            }
        }

        private JObject BuildRequestBody(ExtractionRequest request)
        {
            string userContent =
                $"CURRENT STATE JSON:\n{request.CurrentStateJson}\n\n" +
                $"USER SAID:\n\"{request.UserText}\"\n\n" +
                $"ASSISTANT REPLIED:\n\"{request.AssistantText}\"";

            return new JObject
            {
                ["model"] = _model,
                ["messages"] = new JArray
                {
                    new JObject { ["role"] = "system", ["content"] = _systemPrompt },
                    new JObject { ["role"] = "user", ["content"] = userContent },
                },
                ["response_format"] = new JObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JObject
                    {
                        ["name"] = _schemaName,
                        ["strict"] = true,
                        ["schema"] = _schema,
                    },
                },
            };
        }

        public void Dispose() => _http?.Dispose();
    }
}
