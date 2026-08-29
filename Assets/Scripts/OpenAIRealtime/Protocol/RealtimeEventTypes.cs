namespace OpenAIRealtime.Protocol
{
    /// <summary>
    /// String constants for the Realtime API event "type" field. Kept in one place
    /// so protocol changes only touch this file. See:
    /// https://platform.openai.com/docs/api-reference/realtime
    /// </summary>
    public static class RealtimeEventTypes
    {
        // ---- Client -> Server -------------------------------------------------
        public static class Client
        {
            public const string SessionUpdate = "session.update";

            public const string InputAudioBufferAppend = "input_audio_buffer.append";
            public const string InputAudioBufferCommit = "input_audio_buffer.commit";
            public const string InputAudioBufferClear = "input_audio_buffer.clear";

            public const string ConversationItemCreate = "conversation.item.create";
            public const string ConversationItemDelete = "conversation.item.delete";
            public const string ConversationItemTruncate = "conversation.item.truncate";

            public const string ResponseCreate = "response.create";
            public const string ResponseCancel = "response.cancel";
        }

        // ---- Server -> Client -------------------------------------------------
        public static class Server
        {
            public const string Error = "error";

            public const string SessionCreated = "session.created";
            public const string SessionUpdated = "session.updated";

            public const string ConversationItemCreated = "conversation.item.created";
            public const string InputAudioTranscriptionCompleted =
                "conversation.item.input_audio_transcription.completed";
            public const string InputAudioTranscriptionFailed =
                "conversation.item.input_audio_transcription.failed";

            public const string SpeechStarted = "input_audio_buffer.speech_started";
            public const string SpeechStopped = "input_audio_buffer.speech_stopped";
            public const string InputAudioBufferCommitted = "input_audio_buffer.committed";

            public const string ResponseCreated = "response.created";
            public const string ResponseDone = "response.done";

            public const string ResponseOutputItemAdded = "response.output_item.added";
            public const string ResponseContentPartAdded = "response.content_part.added";

            // Text streaming (GA names + legacy beta names kept as fallbacks).
            public const string ResponseOutputTextDelta = "response.output_text.delta";
            public const string ResponseOutputTextDone = "response.output_text.done";
            public const string ResponseTextDelta = "response.text.delta";
            public const string ResponseTextDone = "response.text.done";

            // Audio + its transcript streaming (GA names + legacy beta names).
            public const string ResponseOutputAudioDelta = "response.output_audio.delta";
            public const string ResponseOutputAudioDone = "response.output_audio.done";
            public const string ResponseOutputAudioTranscriptDelta = "response.output_audio_transcript.delta";
            public const string ResponseOutputAudioTranscriptDone = "response.output_audio_transcript.done";
            public const string ResponseAudioDelta = "response.audio.delta";
            public const string ResponseAudioDone = "response.audio.done";
            public const string ResponseAudioTranscriptDelta = "response.audio_transcript.delta";
            public const string ResponseAudioTranscriptDone = "response.audio_transcript.done";

            // Function / tool calling
            public const string ResponseFunctionCallArgumentsDelta = "response.function_call_arguments.delta";
            public const string ResponseFunctionCallArgumentsDone = "response.function_call_arguments.done";
        }
    }

    /// <summary>Common string enums used in the protocol.</summary>
    public static class RealtimeConstants
    {
        public const string AudioFormatPcm16 = "pcm16";
        public const string AudioFormatG711Ulaw = "g711_ulaw";
        public const string AudioFormatG711Alaw = "g711_alaw";

        public const string TurnDetectionServerVad = "server_vad";
        public const string TurnDetectionSemanticVad = "semantic_vad";

        public const string ModalityText = "text";
        public const string ModalityAudio = "audio";

        /// <summary>PCM sample rate (Hz) required by the Realtime API for pcm16.</summary>
        public const int AudioSampleRate = 24000;
    }
}
