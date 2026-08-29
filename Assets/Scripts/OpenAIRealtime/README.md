# OpenAI Realtime API for Unity

Voice + real-time image input and audio/text/tool output for the OpenAI Realtime
API, over WebSocket. Designed in swappable layers so you can extend or replace any
piece without touching the rest.

## Layout

| Layer | Files | Responsibility |
|-------|-------|----------------|
| **Transport** | `Transport/IRealtimeTransport.cs`, `WebSocketRealtimeTransport.cs` | Raw bidirectional connection. Swap for WebRTC / a proxy / a mock. |
| **Protocol** | `Protocol/RealtimeEventTypes.cs`, `RealtimeSessionOptions.cs` | Wire-format constants + the `session.update` model. The only place protocol details live. |
| **Config** | `Config/RealtimeConfig.cs` | ScriptableObject: endpoint, model, API key, default session. |
| **Core** | `Core/RealtimeClient.cs`, `RealtimeFunctionCall.cs` | Connect, send typed events, parse server events → C# events (on main thread). |
| **Audio** | `Audio/MicrophoneCapture.cs`, `AudioStreamPlayer.cs`, `AudioUtils.cs` | Mic → PCM16/24 kHz; streamed PCM playback with a ring buffer. |
| **Vision** | `Vision/ImageInputProvider.cs` | Camera / WebCam / Texture → JPEG frames. |
| **Tools** | `Tools/IRealtimeTool.cs`, `ToolRegistry.cs`, `Examples/…` | Function calling. Implement `IRealtimeTool` and register it. |
| **Orchestrator** | `RealtimeConversationController.cs` | One MonoBehaviour that wires it all together. |

## Dependencies

**None.** A small self-contained JSON model + parser lives in `Json/Json.cs`
(namespace `OpenAIRealtime.Json`) and mirrors the slice of the `JObject`/`JArray`
API this project uses, so there's no Newtonsoft / package dependency. If you'd
rather use Newtonsoft later, install `com.unity.nuget.newtonsoft-json` and change
each `using OpenAIRealtime.Json;` to `using Newtonsoft.Json.Linq;`.

## Quick start

1. **Create config**: right-click in Project → *Create → OpenAI Realtime → Config*.
   Set `model` (default `gpt-realtime`) and provide the API key. Prefer leaving
   `apiKey` blank and setting the `OPENAI_API_KEY` environment variable (see Security).
2. **Scene setup**: add an empty GameObject, add `RealtimeConversationController`,
   assign the config asset. The controller auto-creates `MicrophoneCapture` and
   `AudioStreamPlayer` if you don't assign them.
3. **Vision (optional)**: add an `ImageInputProvider` component, pick a source
   (Camera / WebCam / ExternalTexture), and assign it on the controller.
4. **Press Play**. It connects, configures the session, and starts streaming the mic.
   Speak — server-side VAD detects your turn and the assistant replies with audio.

### Sending a frame with your voice question

```csharp
// e.g. on a UI button: ask about what the in-game camera sees
controller.CaptureAndSendImage("请用简体中文描述你在这个场景中看到的内容。");
```

### Typed text

```csharp
controller.SendText("Summarize the lighting setup.");
```

### Conversation JSON logging

`RealtimeConversationController` writes a live text log by default. In the
Inspector, see **Conversation JSON Log**:

- `Write Conversation Json Log`: enable/disable logging.
- `Conversation Json Log Path`: empty or relative paths are saved under
  `Application.persistentDataPath`; the default is
  `OpenAIRealtime/conversation_log.json`.
- `Append Conversation Json Sessions`: keep previous lessons and add a new
  `session` each run.
- `Flush Assistant Transcript Deltas`: update the JSON while the assistant is
  still streaming, throttled by `Conversation Json Partial Flush Interval`.

The file stores `sessions[].turns[]` with `userText`, `assistantText`, source
fields, UTC timestamps, and a status such as `waiting_for_assistant`,
`assistant_streaming`, or `completed`.

### Lighting teaching-turn records

For the lighting-training scene, `LightingConversationRecorder` is attached to
the same object as `RealtimeConversationController` and `LightingPlanTracker`.
It writes a separate, teaching-oriented JSON file by default at:

```text
Application.persistentDataPath/LightingTutor/lesson_turn_records.json
```

Each `sessions[].records[]` entry contains the frozen `stepId`, `stepTitle`,
`stepGoal`, `userQuestion`, `aiResponse`, and `aiAnalysis`. The step is frozen
when the user begins the turn, so a later `mark_step_completed` call cannot
move the record to the next step. The JPEG passed to the analysis model is the
same capture that was attached to that Runtime turn.

In the Inspector, change the public `outputFilePath`, `analysisModel`,
`analysisEndpoint`, and especially `analysisPrompt`. The prompt supports:

```text
{STEP_ID} {STEP_TITLE} {STEP_GOAL} {STEP_PARAMETERS_JSON}
{USER_QUESTION} {AI_RESPONSE}
```

The vision analysis is a separate Chat Completions request made after the
Runtime answer finishes. It reuses `RealtimeConfig.ResolveApiKey()` and the
configured proxy. A Realtime-only ephemeral credential may not be valid for
that HTTP request; in production, route the analysis through your backend or
an authenticated relay instead of shipping a standard API key.

### Adding a tool (function calling)

```csharp
controller.OnBeforeConnect += () =>
    controller.RegisterTool(new ChangeLightColorTool(mySceneLight));
```

The model can now call `set_light_color`; the controller runs it and returns the
result automatically. See `Tools/Examples/ChangeLightColorTool.cs`.

## Extending

- **Different transport (WebGL / WebRTC)**: implement `IRealtimeTransport` and pass
  it into `new RealtimeClient(config, tools, myTransport)`.
- **Custom server events**: subscribe to `RealtimeClient.OnServerEvent` for the raw
  `JObject` — nothing is hidden.
- **Custom outgoing events**: `RealtimeClient.Send(jObject)` is a public escape hatch.
- **Direct use without the controller**: `RealtimeClient` is a plain C# class. Call
  `Tick()` each frame to flush events to the main thread.

## Security (read before shipping)

Embedding a standard API key in a client build is unsafe — it can be extracted.
For production:

1. Stand up a small backend endpoint that calls OpenAI's
   `POST /v1/realtime/sessions` (or client-secrets endpoint) with your secret key.
2. Return the short-lived **ephemeral** client secret to the app.
3. Put that ephemeral secret in `RealtimeConfig.apiKey` at runtime (or extend
   `ResolveApiKey`).

During development the env var (`OPENAI_API_KEY`) keeps the key out of the asset/repo.

## Notes & assumptions

- Targets the **GA** Realtime API (`type: "realtime"` session, `output_modalities`,
  nested `audio.input`/`audio.output`, `format: {type:"audio/pcm", rate:24000}`,
  and `response.output_audio.*` / `response.output_text.*` events). The legacy Beta
  API (and its `OpenAI-Beta: realtime=v1` header) is no longer used — sending that
  header now errors with "The Realtime Beta API is no longer supported."
- Audio is `pcm16` mono @ 24 kHz both directions (`RealtimeConstants`).
- The `session.update` shape lives entirely in `RealtimeSessionOptions.ToSessionJson`
  — the single place to adjust if the protocol changes again.
- `WebSocketRealtimeTransport` uses `ClientWebSocket`, which supports custom auth
  headers on Editor/desktop but **not** WebGL. For WebGL, supply a JS-bridge
  transport and authenticate via an ephemeral token.
- Image input requires an image-capable Realtime model (e.g. `gpt-realtime`).
