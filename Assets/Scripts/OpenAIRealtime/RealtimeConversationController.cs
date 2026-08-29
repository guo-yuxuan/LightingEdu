using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenAIRealtime.Json;
using OpenAIRealtime.Audio;
using OpenAIRealtime.Config;
using OpenAIRealtime.Core;
using OpenAIRealtime.Protocol;
using OpenAIRealtime.Tools;
using OpenAIRealtime.Vision;
using RuntimeData;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;

namespace OpenAIRealtime
{
    /// <summary>
    /// Drop-in MonoBehaviour that connects the Realtime API and wires together
    /// microphone input, audio playback, image input and tool calls. This is the
    /// only component most scenes need. Everything it touches is swappable, so you
    /// can also bypass it and use <see cref="RealtimeClient"/> directly.
    ///
    /// Inspector setup:
    ///  - Assign a RealtimeConfig asset.
    ///  - Assign (or let it auto-find/create) MicrophoneCapture, AudioStreamPlayer,
    ///    and optionally ImageInputProvider.
    ///  - Register tools in code via <see cref="RegisterTool"/> before Connect, or in
    ///    OnBeforeConnect.
    /// </summary>
    public class RealtimeConversationController : MonoBehaviour
    {
        [Header("Configuration")]
        [SerializeField] private RealtimeConfig _config;

        [Header("I/O Components (auto-found if left empty)")]
        [SerializeField] private MicrophoneCapture _microphone;
        [SerializeField] private AudioStreamPlayer _audioPlayer;
        [SerializeField] private ImageInputProvider _imageProvider;

        /// <summary>How the microphone is gated.</summary>
        public enum ListeningMode
        {
            /// <summary>Mic always streams; server VAD decides when you start/stop talking.</summary>
            Continuous,
            /// <summary>Mic only streams while a key/button is held; release ends the turn.</summary>
            PushToTalk,
        }

        [Header("Behavior")]
        [Tooltip("Connect automatically on Start.")]
        [SerializeField] private bool _connectOnStart = true;
        [Tooltip("Continuous: always listening (server VAD). PushToTalk: hold key to talk.")]
        [SerializeField] private ListeningMode _listeningMode = ListeningMode.Continuous;
        [Tooltip("Continuous mode only: start streaming the microphone as soon as we connect.")]
        [SerializeField] private bool _autoStartMicrophone = true;
        [Tooltip("If an image provider is auto-streaming, forward its frames to the model.")]
        [SerializeField] private bool _forwardStreamedImages = false;
        [Tooltip("Stop playback immediately when the user starts speaking (barge-in).")]
        [SerializeField] private bool _bargeIn = true;

        [Header("Push-To-Talk (when ListeningMode = PushToTalk)")]
        [Tooltip("Key to hold to talk (new Input System). On VR/other input, call " +
                 "BeginPushToTalk()/EndPushToTalk() from your own button events instead.")]
        [SerializeField] private Key _pushToTalkKey = Key.Space;
        [Tooltip("Also capture & send the current camera frame when the key is pressed.")]
        [SerializeField] private bool _sendImageOnPushToTalk = false;
        [Tooltip("When image-on-push-to-talk is enabled, do not create an audio-only response if the current image capture fails.")]
        [SerializeField] private bool _requireImageOnPushToTalk = true;
        [Tooltip("How long release waits for the push-to-talk image capture before this turn is treated as image capture failure.")]
        [SerializeField] private int _pushToTalkImageWaitMs = 8000;
        [Tooltip("If the press-time image capture is unavailable on release, try one more current-frame capture before cancelling the turn.")]
        [SerializeField] private bool _retryImageCaptureOnPushToTalkRelease = true;
        [Tooltip("How long the release-time fallback image capture may wait.")]
        [SerializeField] private int _pushToTalkReleaseImageRetryMs = 2500;
        [Tooltip("Optional text sent alongside the push-to-talk image.")]
        [SerializeField] private string _pushToTalkImagePrompt = "";
        [Tooltip("Minimum hold time before buffered microphone audio is submitted. Short taps can still send image-only turns.")]
        [SerializeField] private float _pushToTalkMinimumAudioSeconds = 0.15f;
        [Tooltip("Minimum microphone RMS for the held turn to count as spoken audio. Quieter turns send the image only.")]
        [SerializeField] private float _pushToTalkAudibleRmsThreshold = 0.005f;
        private const string DefaultPushToTalkImagePrompt =
            "请结合当前摄像头图片和用户刚刚录制的语音问题，用简体中文回答。";
        private bool _pttActive;       // mic-transmit gate while a turn is held
        private float _pttStartTime;
        private bool _pttSentAudio;    // did we actually append any audio this turn?
        private bool _pttSawAudibleAudio;
        private Task _pendingPushToTalkImageTask;
        private byte[] _pendingPushToTalkImageBytes;
        private string _pendingPushToTalkCaptureId;
        private bool _pendingPushToTalkImageCapturedThisTurn;
        private CancellationTokenSource _pendingPushToTalkImageCts;
        private int _pushToTalkImageRequestId;
        // The capture normally finishes while the button is still held; the timeout
        // exists so a wedged capture can fail the turn instead of hanging forever.

        [Header("Debug")]
        [Tooltip("Log connection state, every server event, and mic/audio activity to the Console.")]
        [SerializeField] private bool _verboseLogging = true;

        [Header("Conversation JSON Log")]
        [Tooltip("Optional shared Runtime JSON Session. Auto-found on this GameObject.")]
        [SerializeField] private RuntimeJsonSession _runtimeJsonSession;
        [Tooltip("Write user text/transcripts and assistant replies to a JSON file while the lesson runs.")]
        [SerializeField] private bool _writeConversationJsonLog = true;
        [Tooltip("Empty = OpenAIRealtime/conversation_log.json under Application.persistentDataPath. Relative paths are also resolved there.")]
        [SerializeField] private string _conversationJsonLogPath = "OpenAIRealtime/conversation_log.json";
        [Tooltip("Keep old JSON data and add a new session each run. Disable to replace the file on startup.")]
        [SerializeField] private bool _appendConversationJsonSessions = true;
        [Tooltip("Persist partial assistant text during streaming, not only after the final response.")]
        [SerializeField] private bool _flushAssistantTranscriptDeltas = true;
        [Tooltip("Minimum seconds between partial streaming writes.")]
        [SerializeField] private float _conversationJsonPartialFlushInterval = 0.5f;

        private int _micFrameCount;
        private int _audioDeltaCount;
        private bool _responseInProgress;
        private JObject _conversationLogRoot;
        private JObject _conversationLogSession;
        private JArray _conversationLogSessions;
        private JArray _conversationLogTurns;
        private JObject _currentConversationLogTurn;
        private string _conversationLogResolvedPath;
        private string _pendingAssistantTranscript = "";
        private int _conversationLogTurnIndex;
        private float _conversationLogLastWriteRealtime;
        private bool _conversationLogDirty;
        private bool _currentConversationLogTurnAssistantComplete;
        private DateTime _practiceTimerStartedUtc;
        private bool _practiceTimerRunning;

        // ---------------------------------------------------------------------
        // Per-turn integration hooks
        // ---------------------------------------------------------------------
        // These events deliberately sit above the raw RealtimeClient events.  The
        // Realtime protocol's transcript callbacks do not carry the application's
        // local input identity, while a teaching flow often needs to associate one
        // exact camera image, user transcript and assistant response with a record.
        private int _nextUserTurnId;
        private int _preparedUserTurnId;
        private int _pushToTalkUserTurnId;
        private readonly Queue<int> _submittedAudioTurnIds = new Queue<int>();

        /// <summary>Serializable string event so it draws & persists in the Inspector.</summary>
        [Serializable] public class StringEvent : UnityEvent<string> { }

        [Header("Unity Events (hook UI here)")]
        public UnityEvent OnConnectedEvent;
        public StringEvent OnErrorEvent;
        public StringEvent OnUserTranscript;
        public StringEvent OnAssistantTranscriptDelta;
        public StringEvent OnAssistantTranscriptDone;

        public RealtimeClient Client { get; private set; }
        public ToolRegistry Tools { get; } = new ToolRegistry();
        public bool IsConnected => Client != null && Client.IsConnected;
        public ImageInputProvider ImageProvider => _imageProvider;
        public bool IsResponseInProgress => _responseInProgress;
        public string ConversationJsonLogFilePath => _conversationLogResolvedPath;

        /// <summary>
        /// Raised when the application starts a user turn. The integer is a local,
        /// monotonically increasing turn id; <paramref name="source"/> is e.g.
        /// "push_to_talk", "typed_text", "progress_check", or "server_vad".
        /// Call <see cref="BeginUserTurn"/> before externally capturing an image for
        /// a typed/custom question so observers can associate that image correctly.
        /// </summary>
        public event Action<int, string> OnUserTurnStarted;

        /// <summary>
        /// Raised after an explicit current-frame capture succeeds for a prepared
        /// user turn. The byte array is the exact JPEG queued to the Realtime API.
        /// It is intended for consumers that need to run an independent analysis of
        /// the same image; subscribers should copy it if retaining it asynchronously.
        /// </summary>
        public event Action<int, byte[]> OnUserTurnImageCaptured;

        /// <summary>
        /// Raised once the final user text is available. Audio turns receive this
        /// from the Realtime transcription event; typed turns receive it immediately.
        /// </summary>
        public event Action<int, string, string> OnUserQuestionSubmitted;

        /// <summary>The connection config (API key, proxy, model). Reused by side services like extraction.</summary>
        public RealtimeConfig Config => _config;

        /// <summary>
        /// Extra instructions appended to the config session's instructions (e.g. the
        /// lighting-tutor context). Set it before Connect / in OnBeforeConnect; after
        /// changing it mid-session, call <see cref="UpdateSession"/> to push it.
        /// The config asset itself is never mutated.
        /// </summary>
        public string InstructionsOverride { get; set; }

        /// <summary>Last invoked just before connecting — register tools / tweak config here.</summary>
        public event Action OnBeforeConnect;
        /// <summary>Raised whenever the underlying Realtime connection closes.</summary>
        public event Action<string> OnDisconnected;

        private void Awake()
        {
            Debug.Log($"[RT] Awake running on GameObject '{name}'. If you don't see this " +
                      "in the Console, the component isn't active or logs are filtered.");
            if (_config == null)
            {
                Debug.LogError("[RealtimeController] No RealtimeConfig assigned — component disabled.");
                enabled = false;
                return;
            }
            if (_runtimeJsonSession == null) _runtimeJsonSession = GetComponent<RuntimeJsonSession>();
            if (_runtimeJsonSession != null)
                _runtimeJsonSession.OnSessionStarted += HandleRuntimeJsonSessionStarted;
            EnsureComponents();
            InitializeConversationJsonLog();
            Client = new RealtimeClient(_config, Tools);
            WireClientEvents();
        }

        private void Start()
        {
            if (_connectOnStart)
                Connect();
        }

        private void Update()
        {
            // Pump the client's main-thread queue so all events fire here.
            Client?.Tick();

            if (_listeningMode == ListeningMode.PushToTalk)
                PollPushToTalkKey();

            FlushConversationJsonLogIfDue();
        }

        private void PollPushToTalkKey()
        {
            var keyboard = Keyboard.current;
            if (keyboard == null) return;                  // no keyboard (e.g. on a headset)
            var control = keyboard[_pushToTalkKey];
            if (control == null) return;

            if (control.wasPressedThisFrame) BeginPushToTalk();
            else if (control.wasReleasedThisFrame) EndPushToTalk();
        }

        private void OnDestroy()
        {
            if (_runtimeJsonSession != null)
                _runtimeJsonSession.OnSessionStarted -= HandleRuntimeJsonSessionStarted;
            CancelPendingPushToTalkImageCapture();
            FinishConversationJsonLog();
            if (_microphone != null) _microphone.OnAudioFrame -= HandleMicFrame;
            if (_imageProvider != null) _imageProvider.OnFrame -= HandleStreamedImage;
            Client?.Dispose();
        }

        // =====================================================================
        // Public API
        // =====================================================================
        public async void Connect()
        {
            if (_config == null)
            {
                Debug.LogError("[RealtimeController] No RealtimeConfig assigned.");
                return;
            }
            OnBeforeConnect?.Invoke();

            // Apply per-run adjustments (PTT, instruction overrides) without touching the asset.
            Client.SessionOverride = BuildEffectiveSession();

            await Client.ConnectAsync();
        }

        private RealtimeSessionOptions BuildEffectiveSession()
        {
            RealtimeSessionOptions session = null;

            // Push-to-talk controls turns manually, so disable server VAD for that run.
            if (_listeningMode == ListeningMode.PushToTalk)
            {
                session = _config.session.Clone();
                session.useServerVad = false;
            }

            if (!string.IsNullOrEmpty(InstructionsOverride))
            {
                if (session == null) session = _config.session.Clone();
                session.instructions = string.IsNullOrEmpty(session.instructions)
                    ? InstructionsOverride
                    : session.instructions + "\n\n" + InstructionsOverride;
            }

            return session; // null: use the config default as-is
        }

        public async void Disconnect()
        {
            await DisconnectAsync();
        }

        public async Task DisconnectAsync()
        {
            StopListening();
            if (Client != null) await Client.DisconnectAsync();
        }

        public void RegisterTool(IRealtimeTool tool) => Tools.Register(tool);

        /// <summary>
        /// Starts a local user-turn context and returns its id. This does not send
        /// anything to the Realtime API by itself. It is useful when custom UI code
        /// needs to capture an image before calling <see cref="SendText"/>.
        /// </summary>
        public int BeginUserTurn(string source = "external")
        {
            _preparedUserTurnId = ++_nextUserTurnId;
            OnUserTurnStarted?.Invoke(_preparedUserTurnId, source ?? "");
            return _preparedUserTurnId;
        }

        /// <summary>Cancels an externally prepared turn that will not submit text/audio.</summary>
        public void CancelUserTurn(int turnId) => DiscardPreparedUserTurn(turnId);

        private int EnsurePreparedUserTurn(string source)
        {
            return _preparedUserTurnId > 0
                ? _preparedUserTurnId
                : BeginUserTurn(source);
        }

        private void SubmitAudioUserTurn(int turnId)
        {
            if (turnId <= 0) return;
            _submittedAudioTurnIds.Enqueue(turnId);
            DiscardPreparedUserTurn(turnId);
        }

        private int ConsumeAudioUserTurn()
        {
            int turnId = _submittedAudioTurnIds.Count > 0
                ? _submittedAudioTurnIds.Dequeue()
                : EnsurePreparedUserTurn("audio_transcript");
            DiscardPreparedUserTurn(turnId);
            return turnId;
        }

        private void DiscardPreparedUserTurn(int turnId)
        {
            if (turnId > 0 && _preparedUserTurnId == turnId)
                _preparedUserTurnId = 0;
        }

        private void RaiseUserTurnImageCaptured(int turnId, byte[] jpeg)
        {
            if (turnId <= 0 || jpeg == null || jpeg.Length == 0) return;
            OnUserTurnImageCaptured?.Invoke(turnId, jpeg);
        }

        /// <summary>Begins streaming microphone audio to the model.</summary>
        public void StartListening()
        {
            if (_microphone != null) _microphone.StartCapture();
        }

        public void StopListening()
        {
            if (_microphone != null) _microphone.StopCapture();
        }

        /// <summary>
        /// Begins a push-to-talk turn: (optionally) sends the current camera frame,
        /// clears the input buffer and starts streaming the mic. Call on button/key down.
        /// Works from a keyboard, a UI button (PointerDown), or a VR controller event.
        /// </summary>
        public void BeginPushToTalk()
        {
            if (_pttActive) return;

            _pushToTalkUserTurnId = BeginUserTurn("push_to_talk");

            Debug.Log("[RT] push-to-talk pressed; starting local image capture.");

            bool connectedAtPress = Client != null && Client.IsConnected;
            if (connectedAtPress)
            {
                InterruptAssistantForPushToTalk();
                Client.ClearAudioBuffer();   // start a clean turn
            }
            else
            {
                Debug.LogWarning("[RT] push-to-talk pressed while realtime is not connected; " +
                                 "capturing the local image anyway, but release cannot upload unless the session connects.");
            }
            _pttActive = true;            // opens the mic-transmit gate (see HandleMicFrame)
            _pttStartTime = Time.time;
            _pttSentAudio = false;
            _pttSawAudibleAudio = false;
            CancelPendingPushToTalkImageCapture();
            _pendingPushToTalkImageTask = null;
            _pendingPushToTalkImageBytes = null;
            _pendingPushToTalkCaptureId = null;
            _pendingPushToTalkImageCapturedThisTurn = false;
            _pushToTalkImageRequestId++;
            _pendingPushToTalkImageCts = new CancellationTokenSource();

            if (_sendImageOnPushToTalk)
            {
                _pendingPushToTalkImageTask = CapturePushToTalkImageAsync(
                    timeoutSeconds: Mathf.Max(1f, _pushToTalkImageWaitMs / 1000f),
                    cancellationToken: _pendingPushToTalkImageCts.Token);   // don't answer yet; wait for the spoken question
                if (_verboseLogging) Debug.Log("[RT] push-to-talk image capture started");
            }
            else
            {
                _pendingPushToTalkImageTask = null;
            }
            StartListening();             // no-op if already warm; mic stays running in PTT
            if (_verboseLogging) Debug.Log("[RT] push-to-talk START");
        }

        /// <summary>
        /// Ends a push-to-talk turn. If no spoken audio was captured, this submits
        /// the press-time image by itself instead of discarding the whole turn.
        /// </summary>
        public async void EndPushToTalk()
        {
            if (!_pttActive) return;
            _pttActive = false;

            bool hasPushToTalkAudio = HasPushToTalkAudio();

            var pendingImageTask = _pendingPushToTalkImageTask;
            _pendingPushToTalkImageTask = null;
            bool imageCaptureCompleted = pendingImageTask == null;
            if (pendingImageTask != null)
            {
                if (_verboseLogging) Debug.Log("[RT] push-to-talk: waiting for image before response");
                try
                {
                    var finished = await Task.WhenAny(
                        pendingImageTask,
                        Task.Delay(Mathf.Max(1000, _pushToTalkImageWaitMs)));
                    if (finished == pendingImageTask)
                    {
                        await pendingImageTask;
                        imageCaptureCompleted = true;
                    }
                    else
                    {
                        Debug.LogWarning("[RT] push-to-talk image was not ready in time.");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[RT] push-to-talk image capture failed before response: {e.Message}");
                }

                if (_verboseLogging)
                    Debug.Log("[RT] push-to-talk image wait finished before turn submit");
            }

            if (Client == null || !Client.IsConnected)
            {
                ClearPushToTalkTurnState(invalidateImageRequest: true);
                DiscardPreparedUserTurn(_pushToTalkUserTurnId);
                _pushToTalkUserTurnId = 0;
                return;
            }

            if (_sendImageOnPushToTalk &&
                _retryImageCaptureOnPushToTalkRelease &&
                (!_pendingPushToTalkImageCapturedThisTurn ||
                 _pendingPushToTalkImageBytes == null ||
                 _pendingPushToTalkImageBytes.Length == 0))
            {
                if (_verboseLogging)
                    Debug.Log("[RT] push-to-talk: press-time image unavailable; retrying capture on release");

                CancelPendingPushToTalkImageCapture();
                _pushToTalkImageRequestId++;
                _pendingPushToTalkImageBytes = null;
                _pendingPushToTalkCaptureId = null;
                _pendingPushToTalkImageCapturedThisTurn = false;
                _pendingPushToTalkImageCts = new CancellationTokenSource();

                try
                {
                    await CapturePushToTalkImageAsync(
                        timeoutSeconds: Mathf.Max(0.25f, _pushToTalkReleaseImageRetryMs / 1000f),
                        cancellationToken: _pendingPushToTalkImageCts.Token);
                    imageCaptureCompleted = _pendingPushToTalkImageCapturedThisTurn &&
                                            _pendingPushToTalkImageBytes != null &&
                                            _pendingPushToTalkImageBytes.Length > 0;
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[RT] release-time image retry failed: {e.Message}");
                }
            }

            bool hasPushToTalkImage = _pendingPushToTalkImageCapturedThisTurn &&
                                      _pendingPushToTalkImageBytes != null &&
                                      _pendingPushToTalkImageBytes.Length > 0;
            if (_sendImageOnPushToTalk && _requireImageOnPushToTalk && !hasPushToTalkImage)
            {
                Client.ClearAudioBuffer();
                ClearPushToTalkTurnState(invalidateImageRequest: true);
                DiscardPreparedUserTurn(_pushToTalkUserTurnId);
                _pushToTalkUserTurnId = 0;
                Debug.LogWarning("[RT] push-to-talk turn cancelled because no current image was captured. " +
                                 (imageCaptureCompleted
                                     ? "Check the ImageInputProvider warnings above."
                                     : "The image capture timed out before this turn could be submitted."));
                return;
            }

            if (!hasPushToTalkAudio)
                Client.ClearAudioBuffer();

            if (hasPushToTalkImage)
                SendImageToClient(
                    _pendingPushToTalkImageBytes,
                    BuildPushToTalkImagePrompt(),
                    createResponse: !hasPushToTalkAudio,
                    captureId: _pendingPushToTalkCaptureId);
            else if (_sendImageOnPushToTalk)
                Debug.LogWarning("[RT] No push-to-talk image was available for this turn; " +
                                 (hasPushToTalkAudio ? "creating an audio-only response." : "nothing to send."));

            if (hasPushToTalkAudio)
            {
                Client.CommitAudio();
                Client.CreateResponse();
                SubmitAudioUserTurn(_pushToTalkUserTurnId);
            }
            else if (!hasPushToTalkImage)
            {
                ClearPushToTalkTurnState();
                DiscardPreparedUserTurn(_pushToTalkUserTurnId);
                _pushToTalkUserTurnId = 0;
                if (_verboseLogging) Debug.Log("[RT] push-to-talk: no image and no spoken audio; discarded");
                return;
            }

            ClearPushToTalkTurnState();
            if (!hasPushToTalkAudio)
                DiscardPreparedUserTurn(_pushToTalkUserTurnId);
            _pushToTalkUserTurnId = 0;
            if (_verboseLogging)
                Debug.Log(hasPushToTalkAudio
                    ? "[RT] push-to-talk END -> image + audio"
                    : "[RT] push-to-talk END -> image only");
        }

        /// <summary>
        /// Ends a push-to-talk turn: closes the transmit gate, commits the buffered
        /// audio and requests a response. The mic keeps running (warm) for next time.
        /// </summary>
        private async void EndPushToTalkLegacy()
        {
            if (!_pttActive) return;
            _pttActive = false;           // closes the transmit gate

            // Nothing captured (too short / mic warming up) — don't commit an empty buffer.
            if (!_pttSentAudio || Time.time - _pttStartTime < 0.15f || Client == null || !Client.IsConnected)
            {
                Client?.ClearAudioBuffer();
                CancelPendingPushToTalkImageCapture();
                _pendingPushToTalkImageTask = null; // turn discarded — don't await this task on a later turn
                _pendingPushToTalkImageBytes = null;
                _pendingPushToTalkCaptureId = null;
                _pendingPushToTalkImageCapturedThisTurn = false;
                _pushToTalkImageRequestId++; // invalidate any still-running image capture from the discarded turn
                if (_verboseLogging) Debug.Log("[RT] push-to-talk: no/too-little audio — discarded (hold a bit longer)");
                return;
            }

            var pendingImageTask = _pendingPushToTalkImageTask;
            _pendingPushToTalkImageTask = null;
            bool imageCaptureCompleted = pendingImageTask == null;
            if (pendingImageTask != null)
            {
                if (_verboseLogging) Debug.Log("[RT] push-to-talk: waiting for image before response");
                try
                {
                    // Never let a wedged capture hold the turn hostage forever.
                    // If images are required, a timeout cancels this turn below.
                    var finished = await Task.WhenAny(
                        pendingImageTask,
                        Task.Delay(Mathf.Max(1000, _pushToTalkImageWaitMs)));
                    if (finished == pendingImageTask)
                    {
                        await pendingImageTask; // surface capture exceptions
                        imageCaptureCompleted = true;
                    }
                    else
                    {
                        Debug.LogWarning("[RT] push-to-talk image was not ready in time.");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[RT] push-to-talk image capture failed before response: {e.Message}");
                }

                if (_verboseLogging)
                    Debug.Log("[RT] push-to-talk image wait finished before audio commit");
            }

            if (Client == null || !Client.IsConnected)
                return;

            if (_sendImageOnPushToTalk &&
                _retryImageCaptureOnPushToTalkRelease &&
                (!_pendingPushToTalkImageCapturedThisTurn ||
                 _pendingPushToTalkImageBytes == null ||
                 _pendingPushToTalkImageBytes.Length == 0))
            {
                if (_verboseLogging)
                    Debug.Log("[RT] push-to-talk: press-time image unavailable; retrying capture on release");

                CancelPendingPushToTalkImageCapture();
                _pushToTalkImageRequestId++; // invalidate any late result from the press-time capture
                _pendingPushToTalkImageBytes = null;
                _pendingPushToTalkCaptureId = null;
                _pendingPushToTalkImageCapturedThisTurn = false;
                _pendingPushToTalkImageCts = new CancellationTokenSource();

                try
                {
                    await CaptureAndSendImageInternalAsync(
                        string.IsNullOrEmpty(_pushToTalkImagePrompt) ? null : _pushToTalkImagePrompt,
                        createResponse: false,
                        timeoutSeconds: Mathf.Max(0.25f, _pushToTalkReleaseImageRetryMs / 1000f),
                        cancellationToken: _pendingPushToTalkImageCts.Token);
                    imageCaptureCompleted = _pendingPushToTalkImageCapturedThisTurn &&
                                            _pendingPushToTalkImageBytes != null &&
                                            _pendingPushToTalkImageBytes.Length > 0;
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[RT] release-time image retry failed: {e.Message}");
                }
            }

            bool hasPushToTalkImage = _pendingPushToTalkImageCapturedThisTurn &&
                                      _pendingPushToTalkImageBytes != null &&
                                      _pendingPushToTalkImageBytes.Length > 0;
            if (_sendImageOnPushToTalk && _requireImageOnPushToTalk && !hasPushToTalkImage)
            {
                Client.ClearAudioBuffer();
                CancelPendingPushToTalkImageCapture();
                _pendingPushToTalkImageBytes = null;
                _pendingPushToTalkCaptureId = null;
                _pendingPushToTalkImageCapturedThisTurn = false;
                _pushToTalkImageRequestId++;
                Debug.LogWarning("[RT] push-to-talk turn cancelled because no current image was captured. " +
                                 (imageCaptureCompleted
                                     ? "Check the ImageInputProvider warnings above."
                                     : "The image capture timed out before this turn could be submitted."));
                return;
            }

            if (hasPushToTalkImage)
                SendImageToClient(
                    _pendingPushToTalkImageBytes,
                    BuildPushToTalkImagePrompt(),
                    createResponse: false,
                    captureId: _pendingPushToTalkCaptureId);
            else if (_sendImageOnPushToTalk)
                Debug.LogWarning("[RT] No push-to-talk image was available for this turn; creating an audio-only response.");

            Client.CommitAudio();
            _pendingPushToTalkImageBytes = null;
            _pendingPushToTalkCaptureId = null;
            _pendingPushToTalkImageCapturedThisTurn = false;
            CancelPendingPushToTalkImageCapture();
            Client.CreateResponse();
            if (_verboseLogging) Debug.Log("[RT] push-to-talk END → commit + respond");
        }

        /// <summary>Sends a typed text message (and requests a response).</summary>
        public void SendText(string text) => SendText(text, trackAsUserQuestion: true);

        /// <summary>
        /// Sends typed text and optionally exposes it as a user question to
        /// teaching/analytics subscribers. Set <paramref name="trackAsUserQuestion"/>
        /// to false for application-authored prompts such as automatic lesson
        /// introductions; the generic conversation log still records the text.
        /// </summary>
        public void SendText(string text, bool trackAsUserQuestion)
        {
            if (string.IsNullOrEmpty(text)) return;
            RecordConversationUserText(text, "typed_text");
            if (trackAsUserQuestion)
            {
                int turnId = EnsurePreparedUserTurn("typed_text");
                OnUserQuestionSubmitted?.Invoke(turnId, text.Trim(), "typed_text");
                DiscardPreparedUserTurn(turnId);
            }
            Client?.SendUserText(text);
        }

        /// <summary>
        /// Captures the current frame from the ImageInputProvider and sends it to the
        /// model, optionally with a text prompt. With server VAD you may prefer
        /// createResponse:false and let the next spoken turn drive the response.
        /// </summary>
        public async void CaptureAndSendImage(string prompt = null, bool createResponse = true)
        {
            try
            {
                await CaptureAndSendImageAsync(prompt, createResponse);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[RT] CaptureAndSendImage failed: {e.Message}");
            }
        }

        /// <summary>
        /// Captures and sends an image, returning only after the image has been
        /// queued to the conversation. Use this when the next text/audio turn must
        /// see the current frame before a response is created.
        /// </summary>
        public Task<bool> CaptureAndSendImageAsync(
            string prompt = null,
            bool createResponse = true,
            float timeoutSeconds = 8f)
        {
            return CaptureAndSendImageInternalAsync(
                prompt,
                createResponse,
                timeoutSeconds,
                sendAfterCapture: true);
        }

        /// <summary>
        /// Sends JPEG bytes captured earlier in the same workflow. Target-mode
        /// Runtime teaching uses this to attach the original A-button photo instead
        /// of silently taking a newer frame when the learner clicks Start Practice.
        /// </summary>
        public bool SendExistingImage(
            byte[] jpeg,
            string prompt = null,
            bool createResponse = false,
            string captureId = null)
        {
            if (jpeg == null || jpeg.Length == 0)
            {
                Debug.LogWarning("[RT] Existing image is empty; nothing was sent.");
                return false;
            }
            if (Client == null || !Client.IsConnected)
            {
                Debug.LogWarning("[RT] Cannot send the existing image before Realtime is connected.");
                return false;
            }

            SendImageToClient(jpeg, prompt, createResponse, captureId);
            return true;
        }

        private async Task<bool> CaptureAndSendImageInternalAsync(
            string prompt = null,
            bool createResponse = true,
            float timeoutSeconds = 8f,
            bool sendAfterCapture = false,
            CancellationToken cancellationToken = default)
        {
            if (_imageProvider == null)
            {
                Debug.LogWarning("[RealtimeController] No ImageInputProvider assigned — " +
                                 "add an ImageInputProvider component and drag it into the controller's Image Provider slot.");
                return false;
            }
            if (Client == null || !Client.IsConnected)
            {
                Debug.LogWarning("[RT] Not connected yet — connect before sending an image.");
                return false;
            }
            if (_verboseLogging)
                Debug.Log($"[RT] Capturing image from {_imageProvider.DescribeSource()}");

            int requestId = _pushToTalkImageRequestId;
            int userTurnId = _preparedUserTurnId;
            var jpeg = await _imageProvider.CaptureJpegWhenReadyAsync(timeoutSeconds, cancellationToken);
            if (Client == null || !Client.IsConnected)
                return false;

            if (jpeg == null)
            {
                Debug.LogWarning($"[RT] Image source state: {_imageProvider.DescribeSource()}");
                if (!string.IsNullOrEmpty(_imageProvider.DebugCaptureStatusFilePath))
                    Debug.LogWarning($"[RT] Image debug status file: {_imageProvider.DebugCaptureStatusFilePath}");
                Debug.LogWarning("[RT] CaptureJpeg returned null — image source was not ready or the frame was rejected.");
                return false;
            }
            Debug.Log($"[RT] Image capture ready ({jpeg.Length / 1024f:F1} KB).");
            string captureId = _imageProvider.GetMetadataForJpeg(jpeg)?.CaptureId;
            RaiseUserTurnImageCaptured(userTurnId, jpeg);
            if (sendAfterCapture)
            {
                SendImageToClient(jpeg, prompt, createResponse, captureId);
                return true;
            }
            else if (requestId == _pushToTalkImageRequestId)
            {
                _pendingPushToTalkImageBytes = jpeg;
                _pendingPushToTalkCaptureId = captureId;
                _pendingPushToTalkImageCapturedThisTurn = true;
                return true;
            }

            return false;
        }

        private async Task<bool> CapturePushToTalkImageAsync(
            float timeoutSeconds = 8f,
            CancellationToken cancellationToken = default)
        {
            if (_imageProvider == null)
            {
                Debug.LogWarning("[RealtimeController] No ImageInputProvider assigned; push-to-talk cannot capture a local image.");
                return false;
            }

            if (_verboseLogging)
                Debug.Log($"[RT] Capturing push-to-talk image from {_imageProvider.DescribeSource()}");

            int requestId = _pushToTalkImageRequestId;
            int userTurnId = _pushToTalkUserTurnId;
            var jpeg = await _imageProvider.CaptureJpegWhenReadyAsync(timeoutSeconds, cancellationToken);
            if (jpeg == null || jpeg.Length == 0)
            {
                Debug.LogWarning($"[RT] Push-to-talk image source state: {_imageProvider.DescribeSource()}");
                if (!string.IsNullOrEmpty(_imageProvider.DebugCaptureStatusFilePath))
                    Debug.LogWarning($"[RT] Push-to-talk image debug status file: {_imageProvider.DebugCaptureStatusFilePath}");
                Debug.LogWarning("[RT] Push-to-talk local image capture returned null.");
                return false;
            }

            Debug.Log($"[RT] Push-to-talk image captured locally ({jpeg.Length / 1024f:F1} KB)" +
                      (string.IsNullOrEmpty(_imageProvider.DebugCaptureFilePath)
                          ? "."
                          : $" saved='{_imageProvider.DebugCaptureFilePath}'."));

            if (requestId != _pushToTalkImageRequestId)
                return false;

            _pendingPushToTalkImageBytes = jpeg;
            _pendingPushToTalkCaptureId = _imageProvider.GetMetadataForJpeg(jpeg)?.CaptureId;
            _pendingPushToTalkImageCapturedThisTurn = true;
            RaiseUserTurnImageCaptured(userTurnId, jpeg);
            return true;
        }

        private bool HasPushToTalkAudio()
        {
            float minimumSeconds = Mathf.Max(0f, _pushToTalkMinimumAudioSeconds);
            return _pttSentAudio &&
                   _pttSawAudibleAudio &&
                   Time.time - _pttStartTime >= minimumSeconds;
        }

        private void ClearPushToTalkTurnState(bool invalidateImageRequest = false)
        {
            _pendingPushToTalkImageTask = null;
            _pendingPushToTalkImageBytes = null;
            _pendingPushToTalkCaptureId = null;
            _pendingPushToTalkImageCapturedThisTurn = false;
            CancelPendingPushToTalkImageCapture();
            if (invalidateImageRequest)
                _pushToTalkImageRequestId++;
        }

        private void CancelPendingPushToTalkImageCapture()
        {
            if (_pendingPushToTalkImageCts == null)
                return;

            try
            {
                if (!_pendingPushToTalkImageCts.IsCancellationRequested)
                    _pendingPushToTalkImageCts.Cancel();
            }
            catch { /* best effort */ }
            finally
            {
                _pendingPushToTalkImageCts.Dispose();
                _pendingPushToTalkImageCts = null;
            }
        }

        private void SendImageToClient(
            byte[] jpeg,
            string prompt,
            bool createResponse,
            string captureId = null)
        {
            if (jpeg == null || jpeg.Length == 0 || Client == null || !Client.IsConnected)
                return;

            string effectivePrompt = AppendSpatialCaptureId(prompt, captureId);
            Debug.Log($"[RT] >> sending image ({jpeg.Length / 1024f:F1} KB) prompt='{effectivePrompt}'");
            Client.SendUserImage(jpeg, "image/jpeg", effectivePrompt, createResponse);
        }

        private static string AppendSpatialCaptureId(string prompt, string captureId)
        {
            if (string.IsNullOrEmpty(captureId))
                return prompt;

            string spatialContext =
                $"空间图片 capture_id：{captureId}。如果针对这张图片中可见的位置调用 " +
                "show_light_placement，请传入这个准确的 capture_id。";
            return string.IsNullOrWhiteSpace(prompt)
                ? spatialContext
                : prompt.TrimEnd() + "\n\n" + spatialContext;
        }

        private string BuildPushToTalkImagePrompt()
        {
            return string.IsNullOrWhiteSpace(_pushToTalkImagePrompt)
                ? DefaultPushToTalkImagePrompt
                : _pushToTalkImagePrompt;
        }

        /// <summary>
        /// Editor test: capture the current frame from the ImageInputProvider and send it.
        /// Right-click the component header in Play mode → "Test - Capture And Send Image".
        /// </summary>
        [ContextMenu("测试 - 拍摄并发送图片")]
        public void TestCaptureImage()
        {
            CaptureAndSendImage("请用简体中文简要描述你在这张图片中看到的内容。");
        }

        /// <summary>
        /// Pushes the current effective session (config + PTT + InstructionsOverride).
        /// Call after changing instructions or the override mid-session.
        /// </summary>
        public void UpdateSession() => Client?.UpdateSession(BuildEffectiveSession() ?? _config.session);

        // =====================================================================
        // Conversation JSON log
        // =====================================================================
        private bool ConversationJsonLogReady =>
            _writeConversationJsonLog &&
            _conversationLogRoot != null &&
            _conversationLogSession != null &&
            _conversationLogTurns != null &&
            !string.IsNullOrEmpty(_conversationLogResolvedPath);

        /// <summary>
        /// Starts the wall-clock timer for the current teaching Session. The timing
        /// object is deliberately appended after "turns" in conversation_log.json.
        /// </summary>
        public void StartPracticeTimer()
        {
            _practiceTimerStartedUtc = DateTime.UtcNow;
            _practiceTimerRunning = true;

            if (!ConversationJsonLogReady)
            {
                Debug.LogWarning("[RT] Practice timer started, but the conversation JSON log is not ready.");
                return;
            }

            _conversationLogSession["practiceTiming"] = new JObject
            {
                ["startedUtc"] = RuntimeJsonClock.FormatUtc(_practiceTimerStartedUtc),
                ["timeZone"] = RuntimeJsonClock.TimeZoneLabel,
                ["status"] = "running",
            };
            MarkConversationJsonLogDirty(writeNow: true);
        }

        /// <summary>
        /// Stops the current teaching timer after the AI has marked every plan step
        /// complete, then immediately persists the duration in conversation_log.json.
        /// </summary>
        public void CompletePracticeTimer()
        {
            CompletePracticeTimer("ai_marked_all_steps_completed");
        }

        /// <summary>Stops and persists the timer with an explicit completion trigger.</summary>
        public void CompletePracticeTimer(string completionTrigger)
        {
            if (!_practiceTimerRunning)
                return;

            DateTime completedUtc = DateTime.UtcNow;
            TimeSpan duration = completedUtc - _practiceTimerStartedUtc;
            if (duration < TimeSpan.Zero)
                duration = TimeSpan.Zero;
            _practiceTimerRunning = false;

            if (!ConversationJsonLogReady)
            {
                Debug.LogWarning("[RT] Practice timer completed, but the conversation JSON log is not ready.");
                return;
            }

            var timing = _conversationLogSession["practiceTiming"] as JObject;
            if (timing == null)
            {
                timing = new JObject
                {
                    ["startedUtc"] = RuntimeJsonClock.FormatUtc(_practiceTimerStartedUtc),
                    ["timeZone"] = RuntimeJsonClock.TimeZoneLabel,
                };
                _conversationLogSession["practiceTiming"] = timing;
            }

            timing["completedUtc"] = RuntimeJsonClock.FormatUtc(completedUtc);
            timing["timeZone"] = RuntimeJsonClock.TimeZoneLabel;
            timing["durationSeconds"] = Math.Round(duration.TotalSeconds, 3);
            timing["durationFormatted"] = FormatPracticeDuration(duration);
            timing["completionTrigger"] = string.IsNullOrWhiteSpace(completionTrigger)
                ? "application_ended"
                : completionTrigger.Trim();
            timing["status"] = "completed";
            MarkConversationJsonLogDirty(writeNow: true);
        }

        private void InitializeConversationJsonLog()
        {
            if (!_writeConversationJsonLog) return;

            // With a shared manager, logging begins only when Runtime teaching
            // explicitly creates a Session.
            if (_runtimeJsonSession != null && !_runtimeJsonSession.HasActiveSession) return;

            _conversationLogResolvedPath = ResolveConversationJsonLogPath();
            if (string.IsNullOrEmpty(_conversationLogResolvedPath))
                return;

            _conversationLogRoot = LoadConversationJsonLogRoot();
            _conversationLogSessions = _conversationLogRoot["sessions"] as JArray;
            if (_conversationLogSessions == null)
            {
                _conversationLogSessions = new JArray();
                _conversationLogRoot["sessions"] = _conversationLogSessions;
            }

            var now = UtcNowString();
            _conversationLogTurns = new JArray();
            _conversationLogSession = new JObject
            {
                ["sessionId"] = Guid.NewGuid().ToString("N"),
                ["startedUtc"] = now,
                ["updatedUtc"] = now,
                ["timeZone"] = RuntimeJsonClock.TimeZoneLabel,
                ["sceneName"] = gameObject.scene.name ?? "",
                ["controllerObject"] = name ?? "",
                ["turns"] = _conversationLogTurns,
            };
            _conversationLogSessions.Add(_conversationLogSession);
            _conversationLogTurnIndex = 0;
            _currentConversationLogTurn = null;
            _currentConversationLogTurnAssistantComplete = false;
            _pendingAssistantTranscript = "";

            MarkConversationJsonLogDirty(writeNow: true);
            if (_verboseLogging)
                Debug.Log($"[RT] Conversation JSON log: {_conversationLogResolvedPath}");
        }

        private JObject LoadConversationJsonLogRoot()
        {
            if (_appendConversationJsonSessions && File.Exists(_conversationLogResolvedPath))
            {
                try
                {
                    var existing = JObject.Parse(File.ReadAllText(_conversationLogResolvedPath, Encoding.UTF8));
                    if (existing["sessions"] is JArray)
                        return existing;

                    if (existing["turns"] is JArray oldTurns)
                    {
                        var migrated = CreateConversationJsonLogRoot();
                        var sessions = migrated["sessions"] as JArray;
                        sessions?.Add(new JObject
                        {
                            ["sessionId"] = "legacy",
                            ["startedUtc"] = (string)existing["createdUtc"] ?? "",
                            ["updatedUtc"] = (string)existing["updatedUtc"] ?? "",
                            ["turns"] = oldTurns,
                        });
                        return migrated;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[RT] Could not load existing conversation log; creating a new one. {e.Message}");
                }
            }

            return CreateConversationJsonLogRoot();
        }

        private JObject CreateConversationJsonLogRoot()
        {
            var now = UtcNowString();
            return new JObject
            {
                ["schemaVersion"] = 1,
                ["application"] = Application.productName ?? "",
                ["createdUtc"] = now,
                ["updatedUtc"] = now,
                ["timeZone"] = RuntimeJsonClock.TimeZoneLabel,
                ["sessions"] = new JArray(),
            };
        }

        private string ResolveConversationJsonLogPath()
        {
            if (_runtimeJsonSession != null && _runtimeJsonSession.HasActiveSession)
                return _runtimeJsonSession.ConversationLogPath;

            var configured = string.IsNullOrWhiteSpace(_conversationJsonLogPath)
                ? Path.Combine("OpenAIRealtime", "conversation_log.json")
                : _conversationJsonLogPath.Trim();

            return Path.IsPathRooted(configured)
                ? configured
                : Path.Combine(Application.persistentDataPath, configured);
        }

        private void HandleRuntimeJsonSessionStarted(RuntimeJsonSession session)
        {
            FinishConversationJsonLog();
            _conversationLogRoot = null;
            _conversationLogSession = null;
            _conversationLogSessions = null;
            _conversationLogTurns = null;
            _currentConversationLogTurn = null;
            _conversationLogResolvedPath = null;
            _conversationLogDirty = false;
            InitializeConversationJsonLog();
        }

        private void RecordConversationUserText(string text, string source)
        {
            if (!ConversationJsonLogReady || string.IsNullOrWhiteSpace(text))
                return;

            var normalizedText = text.Trim();
            if (_currentConversationLogTurn != null)
            {
                var hasUser = !string.IsNullOrWhiteSpace((string)_currentConversationLogTurn["userText"]);
                var hasAssistant = !string.IsNullOrWhiteSpace((string)_currentConversationLogTurn["assistantText"]);
                if (!hasUser)
                {
                    _currentConversationLogTurn["userText"] = normalizedText;
                    _currentConversationLogTurn["userSource"] = source ?? "";
                    _currentConversationLogTurn["updatedUtc"] = UtcNowString();
                    if (!hasAssistant)
                        _currentConversationLogTurn["status"] = "waiting_for_assistant";
                    MarkConversationJsonLogDirty(writeNow: true);
                    return;
                }

                if (HasConversationLogTurnContent(_currentConversationLogTurn))
                {
                    if (!_currentConversationLogTurnAssistantComplete)
                    {
                        _currentConversationLogTurn["status"] = "interrupted";
                        _currentConversationLogTurn["completedUtc"] = UtcNowString();
                    }

                    _currentConversationLogTurn = null;
                }
            }

            _pendingAssistantTranscript = "";
            _currentConversationLogTurn = StartConversationLogTurn(normalizedText, source, "waiting_for_assistant");
            _currentConversationLogTurnAssistantComplete = false;
            MarkConversationJsonLogDirty(writeNow: true);
        }

        private void RecordConversationAssistantDelta(string delta, string source)
        {
            if (!ConversationJsonLogReady || string.IsNullOrEmpty(delta))
                return;

            EnsureConversationLogTurnForAssistant();
            _pendingAssistantTranscript += delta;
            SetCurrentConversationAssistantText(_pendingAssistantTranscript, source, complete: false);
            _currentConversationLogTurn["status"] = "assistant_streaming";
            MarkConversationJsonLogDirty(writeNow: false);

            if (_flushAssistantTranscriptDeltas)
                FlushConversationJsonLogIfDue();
        }

        private void RecordConversationAssistantText(string text, string source, bool complete)
        {
            if (!ConversationJsonLogReady)
                return;

            var finalText = string.IsNullOrWhiteSpace(text) ? _pendingAssistantTranscript : text.Trim();
            if (string.IsNullOrWhiteSpace(finalText))
                return;

            EnsureConversationLogTurnForAssistant();
            var existing = ((string)_currentConversationLogTurn["assistantText"] ?? "").Trim();
            if (_currentConversationLogTurnAssistantComplete)
            {
                if (string.Equals(existing, finalText, StringComparison.Ordinal))
                    return;

                _currentConversationLogTurn = StartConversationLogTurn("", "", "assistant_streaming");
            }

            SetCurrentConversationAssistantText(finalText, source, complete);
            if (complete)
            {
                _pendingAssistantTranscript = "";
                _currentConversationLogTurn["status"] = "completed";
                _currentConversationLogTurn["completedUtc"] = UtcNowString();
                _currentConversationLogTurnAssistantComplete = true;
            }

            MarkConversationJsonLogDirty(writeNow: complete);
        }

        private void RecordConversationResponseDone()
        {
            if (!ConversationJsonLogReady || _currentConversationLogTurn == null)
                return;

            _currentConversationLogTurn["responseDoneUtc"] = UtcNowString();
            if (!_currentConversationLogTurnAssistantComplete)
            {
                var assistantText = ((string)_currentConversationLogTurn["assistantText"] ?? "").Trim();
                if (string.IsNullOrWhiteSpace(assistantText))
                {
                    _currentConversationLogTurn["status"] = "completed_no_assistant_text";
                    _currentConversationLogTurn["assistantComplete"] = true;
                    _currentConversationLogTurnAssistantComplete = true;
                }
                else
                {
                    _currentConversationLogTurn["status"] = "completed";
                    _currentConversationLogTurn["assistantComplete"] = true;
                    _currentConversationLogTurnAssistantComplete = true;
                }

                _currentConversationLogTurn["completedUtc"] = UtcNowString();
            }

            MarkConversationJsonLogDirty(writeNow: true);
        }

        private JObject StartConversationLogTurn(string userText, string userSource, string status)
        {
            var now = UtcNowString();
            _conversationLogTurnIndex++;
            var turn = new JObject
            {
                ["turnIndex"] = _conversationLogTurnIndex,
                ["startedUtc"] = now,
                ["updatedUtc"] = now,
                ["status"] = status ?? "",
                ["userText"] = userText ?? "",
                ["userSource"] = userSource ?? "",
                ["assistantText"] = "",
                ["assistantSource"] = "",
                ["assistantComplete"] = false,
            };
            _conversationLogTurns.Add(turn);
            return turn;
        }

        private void EnsureConversationLogTurnForAssistant()
        {
            if (_currentConversationLogTurn != null && !_currentConversationLogTurnAssistantComplete)
                return;

            _pendingAssistantTranscript = "";
            _currentConversationLogTurn = StartConversationLogTurn("", "", "assistant_streaming");
            _currentConversationLogTurnAssistantComplete = false;
        }

        private void SetCurrentConversationAssistantText(string text, string source, bool complete)
        {
            if (_currentConversationLogTurn == null)
                return;

            _currentConversationLogTurn["assistantText"] = text ?? "";
            _currentConversationLogTurn["assistantSource"] = source ?? "";
            _currentConversationLogTurn["assistantComplete"] = complete;
            _currentConversationLogTurn["updatedUtc"] = UtcNowString();
        }

        private bool HasConversationLogTurnContent(JObject turn)
        {
            if (turn == null) return false;
            return !string.IsNullOrWhiteSpace((string)turn["userText"]) ||
                   !string.IsNullOrWhiteSpace((string)turn["assistantText"]);
        }

        private void MarkConversationJsonLogDirty(bool writeNow)
        {
            if (!ConversationJsonLogReady)
                return;

            var now = UtcNowString();
            _conversationLogRoot["updatedUtc"] = now;
            _conversationLogSession["updatedUtc"] = now;
            _conversationLogDirty = true;

            if (writeNow)
                WriteConversationJsonLog();
        }

        private void FlushConversationJsonLogIfDue()
        {
            if (!_conversationLogDirty || !ConversationJsonLogReady)
                return;

            var interval = Mathf.Max(0.05f, _conversationJsonPartialFlushInterval);
            if (Time.realtimeSinceStartup - _conversationLogLastWriteRealtime >= interval)
                WriteConversationJsonLog();
        }

        private void FinishConversationJsonLog()
        {
            if (!ConversationJsonLogReady)
                return;

            if (_currentConversationLogTurn != null &&
                !_currentConversationLogTurnAssistantComplete &&
                HasConversationLogTurnContent(_currentConversationLogTurn))
            {
                _currentConversationLogTurn["status"] = "session_ended";
                _currentConversationLogTurn["completedUtc"] = UtcNowString();
            }

            MarkConversationJsonLogDirty(writeNow: true);
        }

        private void WriteConversationJsonLog()
        {
            if (!ConversationJsonLogReady)
                return;

            try
            {
                var directory = Path.GetDirectoryName(_conversationLogResolvedPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                File.WriteAllText(_conversationLogResolvedPath, ToPrettyJson(_conversationLogRoot), Encoding.UTF8);
                _conversationLogDirty = false;
                _conversationLogLastWriteRealtime = Time.realtimeSinceStartup;
            }
            catch (Exception e)
            {
                _conversationLogDirty = false;
                Debug.LogWarning($"[RT] Failed to write conversation JSON log: {e.Message}");
            }
        }

        private static string UtcNowString() => RuntimeJsonClock.NowString();

        private static string FormatPracticeDuration(TimeSpan duration)
        {
            int totalHours = (int)Math.Floor(duration.TotalHours);
            return $"{totalHours:D2}:{duration.Minutes:D2}:{duration.Seconds:D2}.{duration.Milliseconds:D3}";
        }

        private static string ToPrettyJson(JToken token)
        {
            var sb = new StringBuilder();
            WritePrettyJson(sb, token, 0);
            return sb.ToString();
        }

        private static void WritePrettyJson(StringBuilder sb, JToken token, int depth)
        {
            if (token == null)
            {
                sb.Append("null");
                return;
            }

            if (token is JObject obj)
            {
                if (obj.Count == 0)
                {
                    sb.Append("{}");
                    return;
                }

                sb.Append("{\n");
                for (int i = 0; i < obj.Keys.Count; i++)
                {
                    if (i > 0) sb.Append(",\n");
                    AppendJsonIndent(sb, depth + 1);
                    sb.Append(JsonString(obj.Keys[i]));
                    sb.Append(": ");
                    WritePrettyJson(sb, obj[obj.Keys[i]], depth + 1);
                }
                sb.Append('\n');
                AppendJsonIndent(sb, depth);
                sb.Append('}');
                return;
            }

            if (token is JArray arr)
            {
                if (arr.Count == 0)
                {
                    sb.Append("[]");
                    return;
                }

                sb.Append("[\n");
                var i = 0;
                foreach (var item in arr)
                {
                    if (i++ > 0) sb.Append(",\n");
                    AppendJsonIndent(sb, depth + 1);
                    WritePrettyJson(sb, item, depth + 1);
                }
                sb.Append('\n');
                AppendJsonIndent(sb, depth);
                sb.Append(']');
                return;
            }

            sb.Append(token.ToString(Formatting.None));
        }

        private static void AppendJsonIndent(StringBuilder sb, int depth)
        {
            sb.Append(' ', Mathf.Max(0, depth) * 2);
        }

        private static string JsonString(string value)
        {
            return JValue.From(value ?? "").ToString(Formatting.None);
        }

        // =====================================================================
        // Wiring
        // =====================================================================
        private void EnsureComponents()
        {
            if (_microphone == null) _microphone = GetComponentInChildren<MicrophoneCapture>();
            if (_microphone == null) _microphone = gameObject.AddComponent<MicrophoneCapture>();

            if (_audioPlayer == null) _audioPlayer = GetComponentInChildren<AudioStreamPlayer>();
            if (_audioPlayer == null)
            {
                var go = new GameObject("RealtimeAudioOutput");
                go.transform.SetParent(transform, false);
                go.AddComponent<AudioSource>();
                _audioPlayer = go.AddComponent<AudioStreamPlayer>();
            }

            // Image provider is optional — only auto-find, never auto-create.
            if (_imageProvider == null) _imageProvider = GetComponentInChildren<ImageInputProvider>();

            _microphone.OnAudioFrame += HandleMicFrame;
            if (_imageProvider != null) _imageProvider.OnFrame += HandleStreamedImage;
        }

        private void WireClientEvents()
        {
            Client.OnConnected += HandleConnected;
            Client.OnDisconnected += reason =>
            {
                _responseInProgress = false;
                Debug.Log($"[RealtimeController] Disconnected: {reason}");
                OnDisconnected?.Invoke(reason);
            };
            Client.OnError += err =>
            {
                Debug.LogError($"[RealtimeController] {err}");
                OnErrorEvent?.Invoke(err);
            };
            Client.OnServerEvent += TrackResponseState;

            Client.OnAudioDelta += samples => _audioPlayer.EnqueueSamples(samples);

            Client.OnUserSpeechStarted += HandleUserSpeechStarted;

            Client.OnUserTranscriptCompleted += HandleUserTranscriptCompleted;
            Client.OnAssistantTranscriptDelta += d => OnAssistantTranscriptDelta?.Invoke(d);
            Client.OnAssistantTranscriptDone += t => OnAssistantTranscriptDone?.Invoke(t);
            Client.OnAssistantTranscriptDelta += d => RecordConversationAssistantDelta(d, "audio_transcript");
            Client.OnAssistantTranscriptDone += t => RecordConversationAssistantText(t, "audio_transcript", complete: true);
            Client.OnAssistantTextDelta += d => RecordConversationAssistantDelta(d, "text");
            Client.OnAssistantTextDone += t => RecordConversationAssistantText(t, "text", complete: true);
            Client.OnResponseDone += RecordConversationResponseDone;

            Client.OnFunctionCall += HandleFunctionCall;

            if (_verboseLogging)
            {
                Client.OnServerEvent += LogServerEvent;
                Client.OnUserSpeechStarted += () => Debug.Log("[RT] << speech_started (mic heard you)");
                Client.OnUserSpeechStopped += () => Debug.Log("[RT] << speech_stopped");
                Client.OnAudioDelta += s =>
                {
                    if (_audioDeltaCount++ == 0) Debug.Log("[RT] << first audio chunk received — should be playing now");
                };
            }
        }

        private void HandleUserSpeechStarted()
        {
            if (_bargeIn) _audioPlayer.Flush();

            // PTT calls BeginUserTurn at button-down. Server VAD is disabled for
            // that mode, but avoid replacing the PTT id if a backend still emits a
            // speech-start event for any reason.
            if (_listeningMode != ListeningMode.PushToTalk)
                EnsurePreparedUserTurn("server_vad");
        }

        private void HandleUserTranscriptCompleted(string text)
        {
            OnUserTranscript?.Invoke(text);
            RecordConversationUserText(text, "audio_transcript");

            int turnId = ConsumeAudioUserTurn();
            OnUserQuestionSubmitted?.Invoke(turnId, text ?? "", "audio_transcript");
        }

        private void LogServerEvent(OpenAIRealtime.Json.JObject evt)
        {
            string t = (string)evt["type"];
            // Skip the high-frequency streaming deltas to avoid spamming the Console.
            if (t == null || t.EndsWith(".delta")) return;
            Debug.Log($"[RT] << {t}");
        }

        private void TrackResponseState(OpenAIRealtime.Json.JObject evt)
        {
            string t = (string)evt["type"];
            if (t == RealtimeEventTypes.Server.ResponseCreated)
                _responseInProgress = true;
            else if (t == RealtimeEventTypes.Server.ResponseDone)
                _responseInProgress = false;
        }

        private void InterruptAssistantForPushToTalk()
        {
            if (!_bargeIn) return;

            _audioPlayer?.Flush();

            if (_responseInProgress && Client != null && Client.IsConnected)
            {
                Client.CancelResponse();
                _responseInProgress = false;
                if (_verboseLogging)
                    Debug.Log("[RT] push-to-talk interrupted the current assistant response");
            }
        }

        private void HandleConnected()
        {
            Debug.Log("[RealtimeController] Connected.");
            OnConnectedEvent?.Invoke();

            if (_listeningMode == ListeningMode.PushToTalk)
            {
                if (_sendImageOnPushToTalk && _imageProvider != null)
                {
                    _imageProvider.StartCurrentSource();
                    if (_verboseLogging)
                        Debug.Log($"[RT] image provider warming for push-to-talk: {_imageProvider.DescribeSource()}");
                }

                // Keep the mic running (warm) so there's no startup latency on key-down;
                // HandleMicFrame gates whether audio is actually transmitted.
                StartListening();
                if (_verboseLogging)
                    Debug.Log($"[RT] Push-to-talk mode: mic warmed, hold '{_pushToTalkKey}' to talk " +
                              "(or call BeginPushToTalk/EndPushToTalk).");
                return;
            }

            if (_autoStartMicrophone)
            {
                StartListening();
                if (_verboseLogging)
                    Debug.Log(_microphone != null && _microphone.IsCapturing
                        ? "[RT] microphone capturing started"
                        : "[RT] microphone did NOT start — check device/permission");
            }
        }

        private void HandleMicFrame(byte[] pcm16)
        {
            if (Client == null || !Client.IsConnected) return;

            // Push-to-talk: only transmit while the key/button is held.
            if (_listeningMode == ListeningMode.PushToTalk && !_pttActive) return;

            Client.AppendAudio(pcm16);
            _pttSentAudio = true;
            if (_microphone != null && _microphone.LastRms >= Mathf.Max(0f, _pushToTalkAudibleRmsThreshold))
                _pttSawAudibleAudio = true;

            if (_verboseLogging && _micFrameCount++ % 50 == 0)
            {
                float level = _microphone != null ? _microphone.LastRms : 0f;
                Debug.Log($"[RT] >> mic audio frame {_micFrameCount}, {pcm16.Length} bytes, " +
                          $"level={level:F3} {(level < 0.005f ? "(near-silent — speak louder / check device)" : "")}");
            }
        }

        /// <summary>
        /// Editor test that bypasses the microphone: sends a text turn so you can
        /// verify the connection + audio playback path independently. Right-click the
        /// component header in Play mode → "Test - Send Hello".
        /// </summary>
        [ContextMenu("测试 - 发送问候")]
        public void TestSendHello()
        {
            if (Client == null || !Client.IsConnected)
            {
                Debug.LogWarning("[RT] Not connected yet — wait for '[RealtimeController] Connected.'");
                return;
            }
            Debug.Log("[RT] >> sending test text turn");
            SendText("请用简体中文简短地说一声你好。");
        }

        private void HandleStreamedImage(byte[] jpeg)
        {
            if (_forwardStreamedImages && Client != null && Client.IsConnected)
                Client.SendUserImage(jpeg, "image/jpeg", accompanyingText: null, createResponse: false);
        }

        private async void HandleFunctionCall(RealtimeFunctionCall call)
        {
            JObject args = null;
            try { args = string.IsNullOrEmpty(call.ArgumentsJson) ? new JObject() : JObject.Parse(call.ArgumentsJson); }
            catch { args = new JObject(); }

            string result = await Tools.ExecuteAsync(call.Name, args);
            Client.SendFunctionResult(call.CallId, result, createResponse: true);
        }
    }
}
