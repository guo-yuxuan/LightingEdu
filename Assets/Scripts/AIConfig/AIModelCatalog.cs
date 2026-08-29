using System;
using UnityEngine;

namespace AIConfig
{
    [Serializable]
    public sealed class AIModelEndpoint
    {
        public string model = "";
        public string endpoint = "";

        public string ResolveModel(string fallback) =>
            string.IsNullOrWhiteSpace(model) ? fallback : model.Trim();

        public string ResolveEndpoint(string fallback) =>
            string.IsNullOrWhiteSpace(endpoint) ? fallback : endpoint.Trim();
    }

    [Serializable]
    public sealed class AIModelName
    {
        public string model = "";

        public string Resolve(string fallback) =>
            string.IsNullOrWhiteSpace(model) ? fallback : model.Trim();
    }

    /// <summary>
    /// Single Inspector overview for every AI model used by the application.
    /// Prompts, schemas and task-specific behavior remain in their owning configs.
    /// </summary>
    [CreateAssetMenu(fileName = "AIModelCatalog", menuName = "AI/Model Catalog", order = 0)]
    public sealed class AIModelCatalog : ScriptableObject
    {
        [Header("Stage 1 - Lighting Design")]
        [Tooltip("Storyboard + script analysis that produces lighting_plan.json.")]
        public AIModelEndpoint lightingPlanAnalysis = new AIModelEndpoint
        {
            model = "gpt-5.5",
            endpoint = "https://api.openai.com/v1/chat/completions",
        };

        [Tooltip("Image edit model that produces the relit reference render.")]
        public AIModelEndpoint lightingReferenceRender = new AIModelEndpoint
        {
            model = "gpt-image-2",
            endpoint = "https://api.openai.com/v1/images/edits",
        };

        [Header("Stage 2 - Runtime Teaching")]
        [Tooltip("Realtime voice/vision teaching assistant.")]
        public AIModelEndpoint realtimeTutor = new AIModelEndpoint
        {
            model = "gpt-realtime",
            endpoint = "wss://api.openai.com/v1/realtime",
        };

        [Tooltip("Realtime input-audio transcription model.")]
        public AIModelName inputTranscription = new AIModelName { model = "whisper-1" };

        [Header("Teaching Records and State")]
        [Tooltip("Text sidecar that extracts light-control values after a turn.")]
        public AIModelEndpoint stateExtraction = new AIModelEndpoint
        {
            model = "gpt-4o-mini",
            endpoint = "https://api.openai.com/v1/chat/completions",
        };

        [Tooltip("Independent vision review written to lesson_turn_records.json.")]
        public AIModelEndpoint lessonImageReview = new AIModelEndpoint
        {
            model = "gpt-4o-mini",
            endpoint = "https://api.openai.com/v1/chat/completions",
        };

        [Header("Training Report and Reinforcement")]
        [Tooltip("Analyzes lesson_turn_records.json and produces the learner report.")]
        public AIModelEndpoint lessonReportAnalysis = new AIModelEndpoint
        {
            model = "gpt-4o-mini",
            endpoint = "https://api.openai.com/v1/chat/completions",
        };

        [Tooltip("Creates the one-to-two-step targeted lighting plan for reinforcement training.")]
        public AIModelEndpoint reinforcementPlanAnalysis = new AIModelEndpoint
        {
            model = "gpt-4o-mini",
            endpoint = "https://api.openai.com/v1/chat/completions",
        };
    }
}
