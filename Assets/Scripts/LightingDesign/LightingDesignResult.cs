using LightingDesign.Analysis;

namespace LightingDesign
{
    /// <summary>Everything the pipeline produced for one run.</summary>
    public sealed class LightingDesignResult
    {
        public LightingPlan Plan;
        public byte[] RenderImageBytes;

        public string PlanJsonPath;
        public string RenderImagePath;
    }
}
