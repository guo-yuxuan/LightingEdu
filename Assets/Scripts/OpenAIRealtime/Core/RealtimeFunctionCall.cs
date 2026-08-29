namespace OpenAIRealtime.Core
{
    /// <summary>A completed function/tool call requested by the model.</summary>
    public readonly struct RealtimeFunctionCall
    {
        public readonly string Name;
        public readonly string CallId;
        public readonly string ArgumentsJson;

        public RealtimeFunctionCall(string name, string callId, string argumentsJson)
        {
            Name = name;
            CallId = callId;
            ArgumentsJson = argumentsJson;
        }
    }
}
