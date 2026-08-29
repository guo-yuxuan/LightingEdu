using System;
using System.Collections.Generic;
using OpenAIRealtime.Json;
using UnityEngine;

namespace OpenAIRealtime.Protocol
{
    /// <summary>
    /// Serializable description of a Realtime session. Maps to the <c>session</c>
    /// object inside a <c>session.update</c> event. Exposed in the inspector via
    /// <c>RealtimeConfig</c> and also constructable/overridable at runtime.
    ///
    /// <see cref="ToSessionJson"/> centralizes the wire format so that protocol
    /// tweaks live in exactly one place.
    /// </summary>
    [Serializable]
    public class RealtimeSessionOptions
    {
        [Header("Modalities")]
        [Tooltip("GA allows a single output modality. If audio is enabled the model " +
                 "speaks (and also returns a text transcript); otherwise it returns text only.")]
        public bool enableAudio = true;

        [Header("Behavior")]
        [TextArea(3, 8)]
        public string instructions =
            "你是嵌入 Unity 应用中的语音助手。所有面向用户的回答必须使用简体中文，并保持简洁、口语化。";

        [Tooltip("Reasoning effort for reasoning-capable Realtime models. " +
                 "Leave empty to use the server default; supported values depend on the selected model.")]
        public string reasoningEffort = "low";

        [Tooltip("Voice for audio output: alloy, ash, ballad, coral, sage, verse, marin, cedar...")]
        public string voice = "alloy";

        [Header("Audio Formats")]
        public string inputAudioFormat = RealtimeConstants.AudioFormatPcm16;
        public string outputAudioFormat = RealtimeConstants.AudioFormatPcm16;

        [Header("Input Transcription")]
        [Tooltip("Transcribe the user's microphone audio. Leave empty to disable.")]
        [HideInInspector] public string inputTranscriptionModel = "whisper-1";

        [Header("Turn Detection (server-side VAD)")]
        public bool useServerVad = true;
        public string turnDetectionType = RealtimeConstants.TurnDetectionServerVad;
        [Tooltip("Higher = less sensitive. Raise toward 0.7-0.9 if using speakers, so the " +
                 "AI's own voice (echo) doesn't falsely trigger speech detection.")]
        [Range(0f, 1f)] public float vadThreshold = 0.5f;
        public int vadPrefixPaddingMs = 300;
        public int vadSilenceDurationMs = 500;
        [Tooltip("When VAD detects end of speech, automatically create a response.")]
        public bool vadCreateResponse = true;
        [Tooltip("Allow detected speech to interrupt the assistant mid-reply. Turn OFF " +
                 "when using speakers to stop echo from cutting the AI's response.")]
        public bool vadInterruptResponse = true;

        /// <summary>
        /// Builds the GA <c>session</c> JSON object (type "realtime").
        /// <paramref name="toolDefinitions"/> is an optional array of tool/function
        /// schemas supplied by the ToolRegistry. This method is the single source of
        /// truth for the wire format — adjust here if the protocol changes.
        /// </summary>
        public JObject ToSessionJson(JArray toolDefinitions = null)
        {
            // GA accepts a single output modality.
            var outputModalities = new JArray
            {
                enableAudio ? RealtimeConstants.ModalityAudio : RealtimeConstants.ModalityText
            };

            var input = new JObject
            {
                ["format"] = BuildFormatObject(inputAudioFormat),
            };
            if (!string.IsNullOrEmpty(inputTranscriptionModel))
                input["transcription"] = new JObject { ["model"] = inputTranscriptionModel };

            input["turn_detection"] = useServerVad
                ? new JObject
                {
                    ["type"] = turnDetectionType,
                    ["threshold"] = vadThreshold,
                    ["prefix_padding_ms"] = vadPrefixPaddingMs,
                    ["silence_duration_ms"] = vadSilenceDurationMs,
                    ["create_response"] = vadCreateResponse,
                    ["interrupt_response"] = vadInterruptResponse,
                }
                : (JToken)JValue.CreateNull();

            var output = new JObject
            {
                ["format"] = BuildFormatObject(outputAudioFormat),
            };
            if (enableAudio)
                output["voice"] = voice;

            var session = new JObject
            {
                ["type"] = "realtime",
                ["instructions"] = instructions ?? string.Empty,
                ["output_modalities"] = outputModalities,
                ["audio"] = new JObject
                {
                    ["input"] = input,
                    ["output"] = output,
                },
            };

            if (!string.IsNullOrWhiteSpace(reasoningEffort))
            {
                session["reasoning"] = new JObject
                {
                    ["effort"] = reasoningEffort.Trim().ToLowerInvariant(),
                };
            }

            if (toolDefinitions != null && toolDefinitions.Count > 0)
            {
                session["tools"] = toolDefinitions;
                session["tool_choice"] = "auto";
            }

            return session;
        }

        /// <summary>Maps our format constant to the GA audio format object.</summary>
        private static JObject BuildFormatObject(string fmt)
        {
            switch (fmt)
            {
                case RealtimeConstants.AudioFormatG711Ulaw:
                    return new JObject { ["type"] = "audio/pcmu" };
                case RealtimeConstants.AudioFormatG711Alaw:
                    return new JObject { ["type"] = "audio/pcma" };
                default: // pcm16
                    return new JObject { ["type"] = "audio/pcm", ["rate"] = RealtimeConstants.AudioSampleRate };
            }
        }

        /// <summary>Convenience: whether server-side VAD will auto-trigger responses.</summary>
        public bool ServerVadAutoResponds => useServerVad && vadCreateResponse;

        /// <summary>
        /// Returns a field-by-field copy. Use this to derive a per-run variant (e.g.
        /// push-to-talk with VAD disabled) without mutating the shared config asset.
        /// </summary>
        public RealtimeSessionOptions Clone()
        {
            return new RealtimeSessionOptions
            {
                enableAudio = enableAudio,
                instructions = instructions,
                reasoningEffort = reasoningEffort,
                voice = voice,
                inputAudioFormat = inputAudioFormat,
                outputAudioFormat = outputAudioFormat,
                inputTranscriptionModel = inputTranscriptionModel,
                useServerVad = useServerVad,
                turnDetectionType = turnDetectionType,
                vadThreshold = vadThreshold,
                vadPrefixPaddingMs = vadPrefixPaddingMs,
                vadSilenceDurationMs = vadSilenceDurationMs,
                vadCreateResponse = vadCreateResponse,
                vadInterruptResponse = vadInterruptResponse,
            };
        }
    }
}
