using System.Net;
using AIConfig;
using OpenAIRealtime.Protocol;
using UnityEngine;

namespace OpenAIRealtime.Config
{
    /// <summary>How the WebSocket transport should resolve its HTTP proxy.</summary>
    public enum ConnectionProxyMode
    {
        /// <summary>Use the OS/.NET default proxy (Windows Internet Options). Can hang if a stale proxy is configured.</summary>
        SystemDefault,
        /// <summary>Ignore any system proxy and connect directly.</summary>
        DirectNoProxy,
        /// <summary>Tunnel through an explicit HTTP proxy (e.g. Clash/V2Ray mixed port).</summary>
        Custom,
    }

    /// <summary>
    /// Connection + default-session configuration for the Realtime API, authored
    /// as an asset (Create > OpenAI Realtime > Config).
    ///
    /// SECURITY: Do NOT ship a real API key inside a client build — it can be
    /// extracted. For production, mint a short-lived ephemeral key on your own
    /// backend and feed it in via <see cref="ResolveApiKey"/> / an override.
    /// See README for the recommended token-server flow.
    /// </summary>
    [CreateAssetMenu(fileName = "RealtimeConfig", menuName = "OpenAI Realtime/Config", order = 0)]
    public class RealtimeConfig : ScriptableObject
    {
        [Header("Connection")]
        [Tooltip("API key or ephemeral client secret. Prefer leaving blank and " +
                 "injecting at runtime, or read from an environment variable.")]
        public string apiKey = "";

        [Tooltip("If set, read the key from this environment variable when apiKey is blank.")]
        public string apiKeyEnvironmentVariable = "OPENAI_API_KEY";

        [Header("AI Models (single source of truth)")]
        [Tooltip("Open this asset to view and edit every AI model used by the project.")]
        public AIModelCatalog aiModels;

        [Tooltip("Realtime-capable model. e.g. gpt-realtime, gpt-4o-realtime-preview-2024-12-17")]
        [HideInInspector]
        public string model = "gpt-realtime";

        [Tooltip("Base wss endpoint. Override for Azure OpenAI or a relay/proxy.")]
        [HideInInspector]
        public string baseUrl = "wss://api.openai.com/v1/realtime";

        [Header("Proxy (fixes silent connect hangs)")]
        [Tooltip("SystemDefault can hang if Windows has a stale proxy set. If a direct " +
                 "curl works, try DirectNoProxy. Behind GFW, use Custom + your local proxy port.")]
        public ConnectionProxyMode proxyMode = ConnectionProxyMode.SystemDefault;

        [Tooltip("HTTP proxy URL for Custom mode, e.g. http://127.0.0.1:7897 (Clash mixed port).")]
        public string proxyUrl = "http://127.0.0.1:7897";

        [Tooltip("Fail the connection attempt after this many seconds instead of hanging forever.")]
        public int connectTimeoutSeconds = 15;

        [Header("Default Session")]
        public RealtimeSessionOptions session = new RealtimeSessionOptions();

        /// <summary>
        /// Resolves the API key: explicit field first, then environment variable.
        /// Returns null if neither is available.
        /// </summary>
        public string ResolveApiKey()
        {
            if (!string.IsNullOrEmpty(apiKey))
                return apiKey;

            if (!string.IsNullOrEmpty(apiKeyEnvironmentVariable))
            {
                var fromEnv = System.Environment.GetEnvironmentVariable(apiKeyEnvironmentVariable);
                if (!string.IsNullOrEmpty(fromEnv))
                    return fromEnv;
            }

            return null;
        }

        /// <summary>Full connection URI including the model query parameter.</summary>
        public System.Uri BuildUri()
        {
            return new System.Uri($"{ResolvedBaseUrl}?model={ResolvedModel}");
        }

        public string ResolvedModel => aiModels != null
            ? aiModels.realtimeTutor.ResolveModel(model)
            : model;

        public string ResolvedBaseUrl => aiModels != null
            ? aiModels.realtimeTutor.ResolveEndpoint(baseUrl)
            : baseUrl;

        /// <summary>Returns a copy with the catalog's transcription model applied.</summary>
        public RealtimeSessionOptions ApplyModelCatalog(RealtimeSessionOptions options)
        {
            var resolved = (options ?? session)?.Clone();
            if (resolved == null) return null;
            if (aiModels != null)
                resolved.inputTranscriptionModel =
                    aiModels.inputTranscription.Resolve(resolved.inputTranscriptionModel);
            return resolved;
        }

        /// <summary>True when the transport should explicitly set Options.Proxy (override the system default).</summary>
        public bool OverrideProxy => proxyMode != ConnectionProxyMode.SystemDefault;

        /// <summary>
        /// The proxy to apply when <see cref="OverrideProxy"/> is true. Returns null for
        /// DirectNoProxy (which forces a direct connection), or a WebProxy for Custom.
        /// </summary>
        public IWebProxy BuildProxy()
        {
            if (proxyMode == ConnectionProxyMode.Custom && !string.IsNullOrEmpty(proxyUrl))
                return new WebProxy(proxyUrl);
            return null;
        }
    }
}
