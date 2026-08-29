using System.Threading.Tasks;
using OpenAIRealtime.Json;

namespace OpenAIRealtime.Tools
{
    /// <summary>
    /// A function the model is allowed to call ("function calling" / tools).
    /// Implement this to let the assistant trigger gameplay actions, query state,
    /// control the scene, etc. Register instances with a <see cref="ToolRegistry"/>.
    /// </summary>
    public interface IRealtimeTool
    {
        /// <summary>Unique function name the model will reference.</summary>
        string Name { get; }

        /// <summary>Natural-language description shown to the model.</summary>
        string Description { get; }

        /// <summary>
        /// JSON Schema for the function arguments (a JObject with
        /// "type":"object", "properties":{...}, "required":[...]).
        /// Return null for a no-argument tool.
        /// </summary>
        JObject ParametersSchema { get; }

        /// <summary>
        /// Executes the tool. <paramref name="arguments"/> is the parsed argument
        /// object from the model. Return a string (often JSON) that is sent back as
        /// the function_call_output. Runs on Unity's main thread.
        /// </summary>
        Task<string> ExecuteAsync(JObject arguments);
    }
}
