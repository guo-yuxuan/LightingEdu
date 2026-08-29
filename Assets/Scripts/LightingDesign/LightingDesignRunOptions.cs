using System;
using LightingDesign.Analysis;

namespace LightingDesign
{
    /// <summary>
    /// Optional per-run customization for the shared Lighting Design pipeline.
    /// Empty values fall back to LightingDesignConfig, keeping ordinary training
    /// unchanged while allowing specialized lessons to supply their own prompts.
    /// </summary>
    public sealed class LightingDesignRunOptions
    {
        public string AnalysisModelOverride;
        public string AnalysisEndpointOverride;
        public string AnalysisPromptOverride;
        public string RenderPromptOverride;
        public string ProgressLabel;

        /// <summary>
        /// When true, analyze and save the lighting plan without requesting a
        /// generated reference render. Target exercises use this path.
        /// </summary>
        public bool SkipRender;

        /// <summary>
        /// Optional plan validation/normalization hook. It runs immediately after
        /// vision analysis and before the plan is summarized for image rendering,
        /// so the saved JSON and generated reference image use the same plan.
        /// </summary>
        public Action<LightingPlan> PlanPostProcessor;
    }
}
