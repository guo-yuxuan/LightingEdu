using System.Threading;
using System.Threading.Tasks;
using OpenAIRealtime.Json;

namespace OpenAIRealtime.Extraction
{
    /// <summary>
    /// Turns a conversation turn into a structured-state patch. Implementations run
    /// off the main thread (HTTP). Swap this to use a different model/provider, a
    /// local model, or a rules-based extractor without touching the rest of the system.
    ///
    /// Convention: return a JObject whose fields match the configured schema. Fields
    /// the turn did NOT determine should be JSON null — the service then applies only
    /// the non-null fields, so "nothing matched" means "no update".
    /// </summary>
    public interface IStateExtractor
    {
        Task<JObject> ExtractAsync(ExtractionRequest request, CancellationToken cancellationToken);
    }
}
