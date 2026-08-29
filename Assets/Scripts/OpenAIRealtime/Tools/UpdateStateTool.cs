using System.Threading.Tasks;
using OpenAIRealtime.Json;
using OpenAIRealtime.State;

namespace OpenAIRealtime.Tools
{
    /// <summary>
    /// Exposes a <see cref="RealtimeStateStore"/> to the model as a function the model
    /// can call to update tracked values mid-conversation. Register it on the
    /// controller; the model then updates your JSON state while it replies by voice.
    ///
    /// Usage:
    ///   controller.OnBeforeConnect += () =>
    ///       controller.RegisterTool(new UpdateStateTool(myStateStore));
    /// </summary>
    public class UpdateStateTool : IRealtimeTool
    {
        private readonly RealtimeStateStore _store;

        public UpdateStateTool(RealtimeStateStore store, string name = null, string description = null)
        {
            _store = store;
            Name = name ?? "update_state";
            Description = description ??
                "Update the tracked state values. Call this whenever the conversation implies " +
                "any tracked value should change. Pass ONLY the fields that changed.";
        }

        public string Name { get; }
        public string Description { get; }

        // The schema comes from the store, so designers can edit it in the inspector.
        public JObject ParametersSchema => _store.BuildSchema();

        public Task<string> ExecuteAsync(JObject arguments)
        {
            _store.Merge(arguments);
            // Return the new full state so the model knows the result.
            return Task.FromResult(_store.ToJson());
        }
    }
}
