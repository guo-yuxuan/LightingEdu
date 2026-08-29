using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace LightingDesign.Net
{
    /// <summary>
    /// Shared HTTP helper for the standalone Lighting Design pipeline.
    ///
    /// If an explicit proxy is configured, it uses HttpClient so the proxy can be set.
    /// If no proxy is configured, it uses UnityWebRequest to avoid Unity Mono
    /// SecureChannelFailure issues seen with direct HTTPS requests.
    /// </summary>
    public sealed class OpenAIHttp : IDisposable
    {
        private readonly string _apiKey;
        private readonly HttpClient _http;
        private readonly bool _useUnityWebRequest;

        public OpenAIHttp(string apiKey, IWebProxy proxy, int timeoutSeconds = 120)
        {
            _apiKey = apiKey;
            _useUnityWebRequest = proxy == null;

            var handler = new HttpClientHandler();
            if (proxy != null) { handler.Proxy = proxy; handler.UseProxy = true; }
            else handler.UseProxy = false;

            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
            _http.DefaultRequestHeaders.Add("Authorization", $"Bearer {apiKey}");
        }

        public async Task<string> PostJsonAsync(string url, string json, CancellationToken ct)
        {
            if (_useUnityWebRequest)
                return await PostJsonUnityAsync(url, json, ct).ConfigureAwait(false);

            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var resp = await _http.PostAsync(url, content, ct).ConfigureAwait(false))
                {
                    var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        throw new Exception($"HTTP {(int)resp.StatusCode} {url}: {text}");
                    return text;
                }
            }
            catch (Exception e) when (!e.Message.StartsWith("HTTP "))
            {
                throw new Exception($"向 {url} 发送 JSON 请求失败：{e.Message}", e);
            }
        }

        public async Task<string> PostImageEditAsync(string url, string model, string prompt, string size,
                                                     byte[] imageBytes, string imageFileName, string mimeType,
                                                     CancellationToken ct)
        {
            if (_useUnityWebRequest)
                return await PostImageEditUnityAsync(url, model, prompt, size, imageBytes,
                                                     imageFileName, mimeType, ct).ConfigureAwait(false);

            var form = new MultipartFormDataContent
            {
                { new StringContent(model), "model" },
                { new StringContent(prompt), "prompt" },
                { new StringContent(size), "size" },
            };

            var image = new ByteArrayContent(imageBytes);
            image.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mimeType);
            form.Add(image, "image", imageFileName);
            return await PostMultipartAsync(url, form, ct).ConfigureAwait(false);
        }

        /// <summary>POSTs prebuilt multipart content through HttpClient.</summary>
        public async Task<string> PostMultipartAsync(string url, HttpContent content, CancellationToken ct)
        {
            try
            {
                using (content)
                using (var resp = await _http.PostAsync(url, content, ct).ConfigureAwait(false))
                {
                    var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        throw new Exception($"HTTP {(int)resp.StatusCode} {url}: {text}");
                    return text;
                }
            }
            catch (Exception e) when (!e.Message.StartsWith("HTTP "))
            {
                throw new Exception($"向 {url} 发送多部分请求失败：{e.Message}", e);
            }
        }

        public void Dispose() => _http?.Dispose();

        private async Task<string> PostJsonUnityAsync(string url, string json, CancellationToken ct)
        {
            using (var req = new UnityWebRequest(url, UnityWebRequest.kHttpVerbPOST))
            {
                byte[] body = Encoding.UTF8.GetBytes(json);
                req.uploadHandler = new UploadHandlerRaw(body);
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.SetRequestHeader("Authorization", $"Bearer {_apiKey}");
                return await SendUnityRequestAsync(req, "POST JSON", url, ct).ConfigureAwait(false);
            }
        }

        private async Task<string> PostImageEditUnityAsync(string url, string model, string prompt, string size,
                                                           byte[] imageBytes, string imageFileName, string mimeType,
                                                           CancellationToken ct)
        {
            var sections = new List<IMultipartFormSection>
            {
                new MultipartFormDataSection("model", model),
                new MultipartFormDataSection("prompt", prompt),
                new MultipartFormDataSection("size", size),
                new MultipartFormFileSection("image", imageBytes, imageFileName, mimeType),
            };

            using (var req = UnityWebRequest.Post(url, sections))
            {
                req.SetRequestHeader("Authorization", $"Bearer {_apiKey}");
                return await SendUnityRequestAsync(req, "POST multipart", url, ct).ConfigureAwait(false);
            }
        }

        private static Task<string> SendUnityRequestAsync(UnityWebRequest req, string label, string url, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<string>();
            CancellationTokenRegistration registration = default;

            if (ct.CanBeCanceled)
            {
                registration = ct.Register(() =>
                {
                    req.Abort();
                    tcs.TrySetCanceled();
                });
            }

            var op = req.SendWebRequest();
            op.completed += _ =>
            {
                registration.Dispose();

                if (req.result == UnityWebRequest.Result.Success)
                {
                    tcs.TrySetResult(req.downloadHandler.text);
                    return;
                }

                string body = req.downloadHandler != null ? req.downloadHandler.text : "";
                tcs.TrySetException(new Exception(
                    $"{label} failed for {url}: {req.responseCode} {req.error}\n{body}"));
            };

            return tcs.Task;
        }
    }
}
