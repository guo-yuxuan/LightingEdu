namespace OpenAIRealtime.Extraction
{
    /// <summary>
    /// One conversation turn handed to a <see cref="IStateExtractor"/>: the user's
    /// question, the assistant's reply, and the current state (so the extractor can
    /// reason about deltas and leave unrelated fields unchanged).
    /// </summary>
    public readonly struct ExtractionRequest
    {
        public readonly string UserText;
        public readonly string AssistantText;
        public readonly string CurrentStateJson;

        public ExtractionRequest(string userText, string assistantText, string currentStateJson)
        {
            UserText = userText;
            AssistantText = assistantText;
            CurrentStateJson = currentStateJson;
        }
    }
}
