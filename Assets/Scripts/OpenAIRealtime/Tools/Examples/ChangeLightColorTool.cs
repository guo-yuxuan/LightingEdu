using System.Threading.Tasks;
using OpenAIRealtime.Json;
using OpenAIRealtime.Tools;
using UnityEngine;

namespace OpenAIRealtime.Tools.Examples
{
    /// <summary>
    /// Example tool: lets the assistant change the color of a target Light by voice
    /// ("make the light warm orange"). Use this as a template for your own tools —
    /// implement <see cref="IRealtimeTool"/>, then register it with the controller:
    ///
    ///   controller.RegisterTool(new ChangeLightColorTool(myLight));
    ///
    /// Fits this project's "lightingEdu" theme; delete if not needed.
    /// </summary>
    public class ChangeLightColorTool : IRealtimeTool
    {
        private readonly Light _light;

        public ChangeLightColorTool(Light light) => _light = light;

        public string Name => "set_light_color";

        public string Description =>
            "Set the color and optional intensity of the scene light. " +
            "Use when the user asks to change lighting color or brightness.";

        public JObject ParametersSchema => new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject
            {
                ["hex_color"] = new JObject
                {
                    ["type"] = "string",
                    ["description"] = "Color as a hex string, e.g. #FFAA33",
                },
                ["intensity"] = new JObject
                {
                    ["type"] = "number",
                    ["description"] = "Optional light intensity (0-8).",
                },
            },
            ["required"] = new JArray { "hex_color" },
        };

        public Task<string> ExecuteAsync(JObject arguments)
        {
            if (_light == null)
                return Task.FromResult(new JObject { ["error"] = "No light assigned." }.ToString());

            string hex = (string)arguments["hex_color"] ?? "#FFFFFF";
            if (ColorUtility.TryParseHtmlString(hex, out var color))
                _light.color = color;

            if (arguments["intensity"] != null)
                _light.intensity = Mathf.Clamp((float)arguments["intensity"], 0f, 8f);

            return Task.FromResult(new JObject
            {
                ["success"] = true,
                ["applied_color"] = hex,
            }.ToString());
        }
    }
}
