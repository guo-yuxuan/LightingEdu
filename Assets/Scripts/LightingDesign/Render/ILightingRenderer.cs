using System.Threading;
using System.Threading.Tasks;
using LightingDesign.IO;

namespace LightingDesign.Render
{
    /// <summary>
    /// Produces a relit image from the storyboard + a lighting prompt. Implement this to
    /// swap the image backend (different model, local Stable Diffusion, mock, …).
    /// </summary>
    public interface ILightingRenderer
    {
        Task<RenderResult> RenderAsync(SceneInput input, string lightingPrompt, CancellationToken cancellationToken);
    }
}
