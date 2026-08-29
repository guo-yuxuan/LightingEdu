using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenAIRealtime.Json;
using OpenAIRealtime.Config;
using OpenAIRealtime.Protocol;
using OpenAIRealtime.Tools;
using OpenAIRealtime.Transport;
using UnityEngine;

namespace OpenAIRealtime.Core
{
    /// <summary>
    /// High-level, engine-agnostic client for the OpenAI Realtime API. It owns a
    /// transport, sends typed client events, parses server events and re-raises
    /// them as C# events.
    ///
    /// THREADING: the transport receives on a background thread. Incoming work is
    /// queued and flushed to subscribers from <see cref="Tick"/>, which the owning
    /// MonoBehaviour calls every frame. Therefore every public event below fires on
    /// Unity's main thread and is safe to use with the engine API.
    /// </summary>
    public class RealtimeClient : IDisposable
    {
        private readonly RealtimeConfig _config;
        private readonly IRealtimeTransport _transport;
        private readonly ToolRegistry _tools;

        private readonly ConcurrentQueue<Action> _mainThreadQueue = new ConcurrentQueue<Action>();

        // Accumulates streamed function-call arguments keyed by call_id.
        private readonly Dictionary<string, string> _functionCallNames = new Dictionary<string, string>();

        private CancellationTokenSource _cts;

        public bool IsConnected => _transport != null && _transport.IsConnected;
        public ToolRegistry Tools => _tools;

        /// <summary>
        /// If set before connecting, this session is pushed on connect instead of the
        /// config default. Lets the controller swap in a per-run variant (e.g. VAD off
        /// for push-to-talk) without mutating the config asset.
        /// </summary>
        public RealtimeSessionOptions SessionOverride { get; set; }

        // ---- Lifecycle events ----------------------------------------------------
        public event Action OnConnected;
        public event Action<string> OnDisconnected;
        public event Action<string> OnError;

        /// <summary>Raw access to every server event (escape hatch for extensibility).</summary>
        public event Action<JObject> OnServerEvent;
        public event Action<JObject> OnSessionCreated;
        public event Action<JObject> OnSessionUpdated;

        // ---- Speech / VAD --------------------------------------------------------
        public event Action OnUserSpeechStarted;
        public event Action OnUserSpeechStopped;

        // ---- Transcripts ---------------------------------------------------------
        /// <summary>Final transcript of the user's spoken input.</summary>
        public event Action<string> OnUserTranscriptCompleted;
        /// <summary>Streaming transcript of the assistant's spoken audio.</summary>
        public event Action<string> OnAssistantTranscriptDelta;
        public event Action<string> OnAssistantTranscriptDone;

        // ---- Assistant text (when text modality is used) -------------------------
        public event Action<string> OnAssistantTextDelta;
        public event Action<string> OnAssistantTextDone;

        // ---- Assistant audio -----------------------------------------------------
        /// <summary>A chunk of decoded PCM16 output audio (mono, 24 kHz, [-1,1]).</summary>
        public event Action<float[]> OnAudioDelta;
        public event Action OnAudioDone;

        // ---- Responses & tools ---------------------------------------------------
        public event Action OnResponseDone;
        public event Action<RealtimeFunctionCall> OnFunctionCall;

        public RealtimeClient(RealtimeConfig config, ToolRegistry tools = null, IRealtimeTransport transport = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _tools = tools ?? new ToolRegistry();
            _transport = transport ?? new WebSocketRealtimeTransport(
                _config.BuildProxy(), _config.OverrideProxy, _config.connectTimeoutSeconds);

            _transport.OnOpen += () => _mainThreadQueue.Enqueue(HandleOpen);
            _transport.OnMessage += OnTransportMessage;
            _transport.OnError += err => _mainThreadQueue.Enqueue(() => OnError?.Invoke(err));
            _transport.OnClose += reason => _mainThreadQueue.Enqueue(() => OnDisconnected?.Invoke(reason));
        }

        // =====================================================================
        // Connection
        // =====================================================================
        public async Task ConnectAsync()
        {
            var key = _config.ResolveApiKey();
            if (string.IsNullOrEmpty(key))
            {
                OnError?.Invoke("No API key resolved (set RealtimeConfig.apiKey or the env var).");
                return;
            }

            // GA Realtime API: only Bearer auth. The old "OpenAI-Beta: realtime=v1"
            // header now routes to the removed Beta API and must NOT be sent.
            var headers = new Dictionary<string, string>
            {
                ["Authorization"] = $"Bearer {key}",
            };

            _cts = new CancellationTokenSource();

            var uri = _config.BuildUri();
            Debug.Log($"[RealtimeClient] Connecting to {uri} (key ...{key.Substring(Math.Max(0, key.Length - 4))}). " +
                      "If 'Connected.' never appears, the connection is blocked/hanging " +
                      "(in mainland China, api.openai.com needs a VPN/proxy).");
            try
            {
                await _transport.ConnectAsync(uri, headers, _cts.Token);
            }
            catch (Exception ex)
            {
                _mainThreadQueue.Enqueue(() => OnError?.Invoke($"Connect failed: {ex.Message}"));
            }
        }

        public async Task DisconnectAsync()
        {
            try { _cts?.Cancel(); } catch { /* ignore */ }
            if (_transport != null)
                await _transport.CloseAsync();
        }

        private void HandleOpen()
        {
            OnConnected?.Invoke();
            // Push the session configuration as soon as we connect (override if provided).
            UpdateSession(SessionOverride ?? _config.session);
        }

        // =====================================================================
        // Main-thread pump — call this once per frame from a MonoBehaviour.
        // =====================================================================
        public void Tick()
        {
            while (_mainThreadQueue.TryDequeue(out var action))
            {
                try { action(); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
        }

        // =====================================================================
        // Outgoing client events
        // =====================================================================

        /// <summary>Sends an arbitrary client event. The low-level escape hatch.</summary>
        public void Send(JObject clientEvent)
        {
            if (clientEvent == null) return;
            _ = _transport.SendAsync(clientEvent.ToString(Formatting.None));
        }

        /// <summary>Pushes a (re)configuration of the session, including current tools.</summary>
        public void UpdateSession(RealtimeSessionOptions options)
        {
            options = _config.ApplyModelCatalog(options);
            if (options == null) return;
            var toolDefs = _tools.Count > 0 ? _tools.BuildToolDefinitions() : null;
            Send(new JObject
            {
                ["type"] = RealtimeEventTypes.Client.SessionUpdate,
                ["session"] = options.ToSessionJson(toolDefs),
            });
        }

        /// <summary>Appends base64 PCM16 audio to the input buffer.</summary>
        public void AppendAudioBase64(string base64Pcm16)
        {
            if (string.IsNullOrEmpty(base64Pcm16)) return;
            Send(new JObject
            {
                ["type"] = RealtimeEventTypes.Client.InputAudioBufferAppend,
                ["audio"] = base64Pcm16,
            });
        }

        /// <summary>Appends a chunk of PCM16 bytes (little-endian) to the input buffer.</summary>
        public void AppendAudio(byte[] pcm16)
        {
            if (pcm16 == null || pcm16.Length == 0) return;
            AppendAudioBase64(Convert.ToBase64String(pcm16));
        }

        public void CommitAudio() =>
            Send(new JObject { ["type"] = RealtimeEventTypes.Client.InputAudioBufferCommit });

        public void ClearAudioBuffer() =>
            Send(new JObject { ["type"] = RealtimeEventTypes.Client.InputAudioBufferClear });

        /// <summary>Adds a user text message to the conversation.</summary>
        public void SendUserText(string text, bool createResponse = true)
        {
            Send(new JObject
            {
                ["type"] = RealtimeEventTypes.Client.ConversationItemCreate,
                ["item"] = new JObject
                {
                    ["type"] = "message",
                    ["role"] = "user",
                    ["content"] = new JArray
                    {
                        new JObject { ["type"] = "input_text", ["text"] = text }
                    }
                }
            });
            if (createResponse) CreateResponse();
        }

        /// <summary>
        /// Adds an image to the conversation as user input. <paramref name="jpegOrPng"/>
        /// is raw encoded image bytes; <paramref name="mimeType"/> e.g. "image/jpeg".
        /// Optionally pair it with a text prompt and/or auto-request a response.
        /// </summary>
        public void SendUserImage(byte[] jpegOrPng, string mimeType = "image/jpeg",
                                  string accompanyingText = null, bool createResponse = true,
                                  string detail = "auto")
        {
            if (jpegOrPng == null || jpegOrPng.Length == 0) return;

            var content = new JArray();
            if (!string.IsNullOrEmpty(accompanyingText))
                content.Add(new JObject { ["type"] = "input_text", ["text"] = accompanyingText });

            var dataUrl = $"data:{mimeType};base64,{Convert.ToBase64String(jpegOrPng)}";
            content.Add(new JObject
            {
                ["type"] = "input_image",
                ["image_url"] = dataUrl,
                ["detail"] = detail,
            });

            Send(new JObject
            {
                ["type"] = RealtimeEventTypes.Client.ConversationItemCreate,
                ["item"] = new JObject
                {
                    ["type"] = "message",
                    ["role"] = "user",
                    ["content"] = content,
                }
            });
            if (createResponse) CreateResponse();
        }

        /// <summary>Requests a model response. Optionally override modalities/instructions.</summary>
        public void CreateResponse(JObject responseOverrides = null)
        {
            var evt = new JObject { ["type"] = RealtimeEventTypes.Client.ResponseCreate };
            if (responseOverrides != null) evt["response"] = responseOverrides;
            Send(evt);
        }

        /// <summary>Cancels the in-progress response (e.g. on user barge-in).</summary>
        public void CancelResponse() =>
            Send(new JObject { ["type"] = RealtimeEventTypes.Client.ResponseCancel });

        /// <summary>Returns a tool result to the model and (optionally) asks it to continue.</summary>
        public void SendFunctionResult(string callId, string outputJson, bool createResponse = true)
        {
            Send(new JObject
            {
                ["type"] = RealtimeEventTypes.Client.ConversationItemCreate,
                ["item"] = new JObject
                {
                    ["type"] = "function_call_output",
                    ["call_id"] = callId,
                    ["output"] = outputJson ?? "",
                }
            });
            if (createResponse) CreateResponse();
        }

        // =====================================================================
        // Incoming server events
        // =====================================================================

        /// <summary>
        /// Runs on the transport's BACKGROUND thread. Parses the event and fast-paths
        /// audio deltas (decode + enqueue) right here, fully decoupled from the Unity
        /// frame loop / GC — this prevents frame hitches from causing audible gaps.
        /// Everything else is marshalled to the main thread via the pump.
        /// The whole body is guarded so a handler exception never bubbles into the
        /// transport's receive loop (which would mistake it for a socket error).
        /// </summary>
        private void OnTransportMessage(string json)
        {
            try
            {
                JObject evt;
                try { evt = JObject.Parse(json); }
                catch (Exception ex)
                {
                    _mainThreadQueue.Enqueue(() => OnError?.Invoke($"Failed to parse server event: {ex.Message}"));
                    return;
                }

                var type = (string)evt["type"];
                if (type == RealtimeEventTypes.Server.ResponseOutputAudioDelta ||
                    type == RealtimeEventTypes.Server.ResponseAudioDelta)
                {
                    HandleAudioDelta((string)evt["delta"]);   // background-thread decode + enqueue
                    return;
                }

                _mainThreadQueue.Enqueue(() => HandleMessage(evt));
            }
            catch (Exception ex)
            {
                _mainThreadQueue.Enqueue(() => OnError?.Invoke($"Message handling error: {ex.Message}"));
            }
        }

        private void HandleMessage(JObject evt)
        {
            var type = (string)evt["type"];
            OnServerEvent?.Invoke(evt);

            switch (type)
            {
                case RealtimeEventTypes.Server.Error:
                    OnError?.Invoke(evt["error"]?["message"]?.ToString() ?? evt.ToString());
                    break;

                case RealtimeEventTypes.Server.SessionCreated:
                    OnSessionCreated?.Invoke(evt);
                    break;
                case RealtimeEventTypes.Server.SessionUpdated:
                    OnSessionUpdated?.Invoke(evt);
                    break;

                case RealtimeEventTypes.Server.SpeechStarted:
                    OnUserSpeechStarted?.Invoke();
                    break;
                case RealtimeEventTypes.Server.SpeechStopped:
                    OnUserSpeechStopped?.Invoke();
                    break;

                case RealtimeEventTypes.Server.InputAudioTranscriptionCompleted:
                    OnUserTranscriptCompleted?.Invoke((string)evt["transcript"] ?? "");
                    break;

                case RealtimeEventTypes.Server.ResponseOutputTextDelta:
                case RealtimeEventTypes.Server.ResponseTextDelta:
                    OnAssistantTextDelta?.Invoke((string)evt["delta"] ?? "");
                    break;
                case RealtimeEventTypes.Server.ResponseOutputTextDone:
                case RealtimeEventTypes.Server.ResponseTextDone:
                    OnAssistantTextDone?.Invoke((string)evt["text"] ?? "");
                    break;

                case RealtimeEventTypes.Server.ResponseOutputAudioTranscriptDelta:
                case RealtimeEventTypes.Server.ResponseAudioTranscriptDelta:
                    OnAssistantTranscriptDelta?.Invoke((string)evt["delta"] ?? "");
                    break;
                case RealtimeEventTypes.Server.ResponseOutputAudioTranscriptDone:
                case RealtimeEventTypes.Server.ResponseAudioTranscriptDone:
                    OnAssistantTranscriptDone?.Invoke((string)evt["transcript"] ?? "");
                    break;

                case RealtimeEventTypes.Server.ResponseOutputAudioDelta:
                case RealtimeEventTypes.Server.ResponseAudioDelta:
                    HandleAudioDelta((string)evt["delta"]);
                    break;
                case RealtimeEventTypes.Server.ResponseOutputAudioDone:
                case RealtimeEventTypes.Server.ResponseAudioDone:
                    OnAudioDone?.Invoke();
                    break;

                case RealtimeEventTypes.Server.ResponseOutputItemAdded:
                    TrackFunctionCallName(evt);
                    break;
                case RealtimeEventTypes.Server.ResponseFunctionCallArgumentsDone:
                    HandleFunctionCallDone(evt);
                    break;

                case RealtimeEventTypes.Server.ResponseDone:
                    OnResponseDone?.Invoke();
                    break;
            }
        }

        private void HandleAudioDelta(string base64)
        {
            if (string.IsNullOrEmpty(base64)) return;
            byte[] pcm;
            try { pcm = Convert.FromBase64String(base64); }
            catch { return; }

            var floats = OpenAIRealtime.Audio.AudioUtils.Pcm16ToFloat(pcm);
            OnAudioDelta?.Invoke(floats);
        }

        private void TrackFunctionCallName(JObject evt)
        {
            var item = evt["item"];
            if (item != null && (string)item["type"] == "function_call")
            {
                var callId = (string)item["call_id"];
                var name = (string)item["name"];
                if (!string.IsNullOrEmpty(callId) && !string.IsNullOrEmpty(name))
                    _functionCallNames[callId] = name;
            }
        }

        private void HandleFunctionCallDone(JObject evt)
        {
            var callId = (string)evt["call_id"];
            var args = (string)evt["arguments"] ?? "{}";

            string name = (string)evt["name"];
            if (string.IsNullOrEmpty(name) && callId != null)
                _functionCallNames.TryGetValue(callId, out name);

            if (callId != null) _functionCallNames.Remove(callId);

            OnFunctionCall?.Invoke(new RealtimeFunctionCall(name, callId, args));
        }

        public void Dispose()
        {
            try { _cts?.Cancel(); } catch { /* ignore */ }
            _cts?.Dispose();
            _transport?.Dispose();
        }
    }
}
