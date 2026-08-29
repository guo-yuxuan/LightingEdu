using System.Collections.Generic;
using System.Threading.Tasks;
using OpenAIRealtime.Json;
using UnityEngine;

namespace OpenAIRealtime.Tools
{
    /// <summary>
    /// Holds the set of <see cref="IRealtimeTool"/>s available to the model,
    /// produces the tool schema array for <c>session.update</c>, and dispatches
    /// incoming function calls to the matching tool.
    /// </summary>
    public class ToolRegistry
    {
        private readonly Dictionary<string, IRealtimeTool> _tools = new Dictionary<string, IRealtimeTool>();

        public IReadOnlyCollection<IRealtimeTool> Tools => _tools.Values;
        public int Count => _tools.Count;

        public void Register(IRealtimeTool tool)
        {
            if (tool == null || string.IsNullOrEmpty(tool.Name))
            {
                Debug.LogWarning("[ToolRegistry] Ignoring null or unnamed tool.");
                return;
            }
            _tools[tool.Name] = tool;
        }

        public void Unregister(string name) => _tools.Remove(name);
        public void Clear() => _tools.Clear();
        public bool Contains(string name) => _tools.ContainsKey(name);

        /// <summary>Builds the "tools" array embedded in a session.update payload.</summary>
        public JArray BuildToolDefinitions()
        {
            var array = new JArray();
            foreach (var tool in _tools.Values)
            {
                array.Add(new JObject
                {
                    ["type"] = "function",
                    ["name"] = tool.Name,
                    ["description"] = tool.Description ?? string.Empty,
                    ["parameters"] = tool.ParametersSchema ?? EmptyObjectSchema(),
                });
            }
            return array;
        }

        /// <summary>
        /// Executes the named tool. Returns a JSON string result, or an error
        /// object if the tool is unknown or throws.
        /// </summary>
        public async Task<string> ExecuteAsync(string name, JObject arguments)
        {
            if (!_tools.TryGetValue(name, out var tool))
                return new JObject { ["error"] = $"Unknown tool '{name}'." }.ToString();

            try
            {
                return await tool.ExecuteAsync(arguments ?? new JObject());
            }
            catch (System.Exception ex)
            {
                Debug.LogException(ex);
                return new JObject { ["error"] = ex.Message }.ToString();
            }
        }

        private static JObject EmptyObjectSchema() => new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject(),
        };
    }
}
