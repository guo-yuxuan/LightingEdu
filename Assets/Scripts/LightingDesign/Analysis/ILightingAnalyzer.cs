using System.Threading;
using System.Threading.Tasks;
using LightingDesign.IO;

namespace LightingDesign.Analysis
{
    /// <summary>
    /// Produces a <see cref="LightingPlan"/> from a storyboard + script. Implement this
    /// to swap the analysis backend (different model, local model, mock, …).
    /// </summary>
    public interface ILightingAnalyzer
    {
        Task<LightingPlan> AnalyzeAsync(SceneInput input, CancellationToken cancellationToken);
    }
}
