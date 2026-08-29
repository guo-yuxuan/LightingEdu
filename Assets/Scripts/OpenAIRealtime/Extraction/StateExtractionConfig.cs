using AIConfig;
using UnityEngine;

namespace OpenAIRealtime.Extraction
{
    /// <summary>
    /// =====================================================================
    ///  THIS IS WHERE YOU EDIT THE EXTRACTION PROMPT & SCHEMA.
    /// =====================================================================
    /// Authored as an asset: Create > OpenAI Realtime > State Extraction Config.
    ///
    /// To EXTEND the tracked JSON (e.g. add "saturation"):
    ///   1. Add the field + its initial value to the JSON file (LightState.json).
    ///   2. Add the field to <see cref="schemaJson"/> below (type + null, see notes).
    ///   3. Mention it in <see cref="systemPrompt"/> so the model knows what to look for.
    ///
    /// The API key and proxy are reused from the RealtimeConfig — you don't re-enter them.
    /// </summary>
    [CreateAssetMenu(fileName = "StateExtractionConfig", menuName = "OpenAI Realtime/State Extraction Config", order = 1)]
    public class StateExtractionConfig : ScriptableObject
    {
        [Header("AI Models (single source of truth)")]
        [Tooltip("Open this asset to view and edit every AI model used by the project.")]
        public AIModelCatalog aiModels;

        [Header("Model")]
        [Tooltip("A small/cheap text model that supports Structured Outputs.")]
        [HideInInspector]
        public string model = "gpt-4o-mini";

        [Tooltip("Chat Completions endpoint (override for Azure/proxy).")]
        [HideInInspector]
        public string chatEndpoint = "https://api.openai.com/v1/chat/completions";

        public string ResolvedModel => aiModels != null
            ? aiModels.stateExtraction.ResolveModel(model)
            : model;

        public string ResolvedEndpoint => aiModels != null
            ? aiModels.stateExtraction.ResolveEndpoint(chatEndpoint)
            : chatEndpoint;

        [Header("Prompt (EDIT ME) — instructions for the extractor")]
        [TextArea(8, 24)]
        public string systemPrompt =
            "You extract light-control values from a short conversation between a user and a voice assistant.\n" +
            "\n" +
            "You are given the CURRENT state JSON, the user's message, and the assistant's reply.\n" +
            "Decide whether the conversation determines a NEW value for any tracked field.\n" +
            "\n" +
            "Tracked fields:\n" +
            "- colorTemperature: light color temperature in Kelvin, range 2000-10000. " +
            "Lower = warmer/orange, higher = cooler/blue.\n" +
            "- brightness: light brightness from 0.0 (off) to 1.0 (full).\n" +
            "\n" +
            "RULES (important):\n" +
            "1. Only set a field if the conversation CLEARLY specifies or implies a new value for it.\n" +
            "2. If a field is not mentioned or not changed, set it to null. Do NOT guess or invent values.\n" +
            "3. If nothing relevant is mentioned, set ALL fields to null — meaning no update.\n" +
            "4. Never output a value outside the field's valid range.\n" +
            "5. Output must match the provided JSON schema exactly.";

        [Header("Schema (EDIT ME) — Structured Outputs JSON Schema")]
        [Tooltip("All fields must be in 'required' and nullable (type: [\"number\",\"null\"]) so the " +
                 "model can return null = 'no change'. additionalProperties must be false (strict mode).")]
        [TextArea(8, 24)]
        public string schemaJson =
            "{\n" +
            "  \"type\": \"object\",\n" +
            "  \"properties\": {\n" +
            "    \"colorTemperature\": { \"type\": [\"number\", \"null\"], \"description\": \"Kelvin 2000-10000, or null if unchanged\" },\n" +
            "    \"brightness\":       { \"type\": [\"number\", \"null\"], \"description\": \"0.0-1.0, or null if unchanged\" }\n" +
            "  },\n" +
            "  \"required\": [\"colorTemperature\", \"brightness\"],\n" +
            "  \"additionalProperties\": false\n" +
            "}";

        [Tooltip("Name for the schema (sent to the API; any stable identifier).")]
        public string schemaName = "light_state_update";
    }
}
