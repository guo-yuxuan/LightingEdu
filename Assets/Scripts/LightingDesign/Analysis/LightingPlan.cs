using System.Collections.Generic;
using OpenAIRealtime.Json;

namespace LightingDesign.Analysis
{
    /// <summary>
    /// Generic, two-level lighting plan:
    ///   level 1 = steps (each with a "completed" flag),
    ///   level 2 = that step's "parameters" object.
    ///
    /// Deliberately schema-agnostic: it wraps the raw JSON, so you can change the
    /// prompt/parameters later WITHOUT touching C#. Use <see cref="Steps"/> for typed
    /// access to the common fields.
    /// </summary>
    public sealed class LightingPlan
    {
        public JObject Root { get; }

        public LightingPlan(JObject root) => Root = root ?? new JObject();

        /// <summary>The step objects (level 1). Empty if the JSON has no "steps" array.</summary>
        public IReadOnlyList<LightingStep> Steps
        {
            get
            {
                var list = new List<LightingStep>();
                if (Root["steps"] is JArray arr)
                    foreach (var token in arr)
                        if (token is JObject obj)
                            list.Add(new LightingStep(obj));
                return list;
            }
        }

        public string ToJson() => Root.ToString();
    }

    /// <summary>One major step of the lighting setup (level 1) plus its parameters (level 2).</summary>
    public sealed class LightingStep
    {
        public JObject Raw { get; }

        public LightingStep(JObject raw) => Raw = raw ?? new JObject();

        public string Id => (string)Raw["id"];
        public string Title => (string)Raw["title"];
        /// <summary>
        /// Human-readable outcome for this step. New plans generate this as a
        /// top-level field; older plans may omit it, so callers should retain a
        /// compatible fallback such as parameters["目标"].
        /// </summary>
        public string Goal => (string)Raw["goal"];

        /// <summary>Step-level completion flag.</summary>
        public bool Completed
        {
            get => (bool)Raw["completed"];
            set => Raw["completed"] = value;
        }

        /// <summary>The step's concrete settings (level 2). May be null if absent.</summary>
        public JObject Parameters => Raw["parameters"] as JObject;
    }
}
