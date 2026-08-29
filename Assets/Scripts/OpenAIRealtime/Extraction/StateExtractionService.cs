using System;
using System.Threading;
using System.Threading.Tasks;
using LightingTutor;
using OpenAIRealtime.Json;
using OpenAIRealtime.State;
using UnityEngine;

namespace OpenAIRealtime.Extraction
{
    /// <summary>
    /// The "second AI" sidecar. After each conversation turn (response.done) it sends
    /// the user question + assistant reply + current state to a separate text model,
    /// which returns a strict-schema JSON. Only the non-null fields are merged into the
    /// <see cref="RealtimeStateStore"/>, so turns that don't match any tracked value
    /// leave the JSON untouched.
    ///
    /// Setup: add this component, assign the controller, the state store and a
    /// StateExtractionConfig. The API key + proxy are reused from the controller's config.
    /// </summary>
    public class StateExtractionService : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private RealtimeConversationController _controller;
        [SerializeField] private RealtimeStateStore _store;
        [SerializeField] private StateExtractionConfig _config;
        [SerializeField] private LightingPlanTracker _planTracker;

        [Header("Behavior")]
        [Tooltip("Run extraction after every turn. Turn off to only call ExtractNow() manually.")]
        [SerializeField] private bool _runEveryTurn = true;
        [SerializeField] private bool _verboseLogging = true;

        private IStateExtractor _extractor;
        private string _lastUserText = "";
        private string _lastAssistantText = "";

        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1); // serialize extractions
        private CancellationTokenSource _cts;
        private bool _subscribed;

        private void Start()
        {
            if (!ValidateRefs()) { enabled = false; return; }

            var apiKey = _controller.Config.ResolveApiKey();
            if (string.IsNullOrEmpty(apiKey))
            {
                Debug.LogError("[Extraction] No API key (reused from RealtimeConfig). Disabled.");
                enabled = false;
                return;
            }

            _cts = new CancellationTokenSource();
            _extractor = new OpenAIChatStateExtractor(
                apiKey,
                _config.ResolvedModel,
                _config.ResolvedEndpoint,
                _config.systemPrompt,
                _config.schemaName,
                _config.schemaJson,
                _controller.Config.BuildProxy());   // reuse the realtime proxy (e.g. Custom 127.0.0.1:7897)

            Subscribe();
        }

        private bool ValidateRefs()
        {
            if (_controller == null) _controller = GetComponent<RealtimeConversationController>();
            if (_planTracker == null) _planTracker = GetComponent<LightingPlanTracker>();
            if (_controller == null || _controller.Config == null)
            {
                Debug.LogError("[Extraction] Assign a RealtimeConversationController (with a Config).");
                return false;
            }
            if (_store == null) { Debug.LogError("[Extraction] Assign a RealtimeStateStore."); return false; }
            if (_config == null) { Debug.LogError("[Extraction] Assign a StateExtractionConfig."); return false; }
            return true;
        }

        private void Subscribe()
        {
            if (_subscribed || _controller.Client == null) return;
            var c = _controller.Client;
            c.OnUserTranscriptCompleted += OnUserText;
            c.OnAssistantTranscriptDone += OnAssistantText;
            c.OnAssistantTextDone += OnAssistantText;   // text-modality fallback
            c.OnResponseDone += OnResponseDone;
            _subscribed = true;
        }

        private static string Truncate(string s, int max = 240)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        private void OnUserText(string t) { if (!string.IsNullOrEmpty(t)) _lastUserText = t; }
        private void OnAssistantText(string t) { if (!string.IsNullOrEmpty(t)) _lastAssistantText = t; }

        private void OnResponseDone()
        {
            if (_runEveryTurn && !IsTargetExercise()) ExtractNow();
        }

        /// <summary>Runs an extraction for the latest turn (also callable manually).</summary>
        public void ExtractNow()
        {
            if (IsTargetExercise())
            {
                if (_verboseLogging)
                    Debug.Log("[Extraction] Target exercise uses question/answer-only recording; state extraction skipped.");
                return;
            }

            _ = ProcessTurnAsync(_lastUserText, _lastAssistantText);
        }

        private bool IsTargetExercise()
        {
            return string.Equals(
                (string)_planTracker?.Root?["exercise"]?["mode"],
                "target",
                StringComparison.OrdinalIgnoreCase);
        }

        private async Task ProcessTurnAsync(string userText, string assistantText)
        {
            if (_extractor == null || _store == null) return;
            if (string.IsNullOrWhiteSpace(userText) && string.IsNullOrWhiteSpace(assistantText)) return;

            await _gate.WaitAsync();   // one extraction at a time, in order
            try
            {
                if (_verboseLogging)
                    Debug.Log($"[Extraction] turn in →\n  USER: \"{Truncate(userText)}\"\n  " +
                              $"ASSISTANT: \"{Truncate(assistantText)}\"");

                var request = new ExtractionRequest(userText, assistantText, _store.ToJson());
                JObject result = await _extractor.ExtractAsync(request, _cts.Token);

                if (_verboseLogging)
                    Debug.Log($"[Extraction] model returned: {result}");

                // Apply only the fields the model actually filled in (null = "no change").
                var patch = new JObject();
                foreach (var key in result.Keys)
                {
                    var v = result[key];
                    if (v == null || (v is JValue jv && jv.IsNull)) continue;
                    patch[key] = v;
                }

                if (patch.Count == 0)
                {
                    if (_verboseLogging) Debug.Log("[Extraction] No matching values this turn → JSON unchanged.");
                    return;
                }

                _store.Merge(patch);   // runs on main thread; writes the JSON file + fires events
                if (_verboseLogging) Debug.Log($"[Extraction] Updated state: {patch} → {_store.ToJson()}");
            }
            catch (OperationCanceledException) { /* shutting down */ }
            catch (Exception e)
            {
                Debug.LogWarning($"[Extraction] Failed (conversation unaffected): {e.Message}");
            }
            finally
            {
                _gate.Release();
            }
        }

        private void OnDestroy()
        {
            if (_subscribed && _controller != null && _controller.Client != null)
            {
                var c = _controller.Client;
                c.OnUserTranscriptCompleted -= OnUserText;
                c.OnAssistantTranscriptDone -= OnAssistantText;
                c.OnAssistantTextDone -= OnAssistantText;
                c.OnResponseDone -= OnResponseDone;
            }
            try { _cts?.Cancel(); } catch { /* ignore */ }
            _cts?.Dispose();
            (_extractor as IDisposable)?.Dispose();
        }
    }
}
