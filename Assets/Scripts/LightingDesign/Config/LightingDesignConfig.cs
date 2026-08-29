using System.Net;
using AIConfig;
using UnityEngine;

namespace LightingDesign.Config
{
    /// <summary>
    /// Configuration for the standalone Lighting Design pipeline (storyboard + script →
    /// lighting plan JSON + relit render). Independent from the Realtime feature; it has
    /// its own key/proxy so the two can evolve and later be merged without coupling.
    ///
    /// Create via: Create > Lighting Design > Config.
    /// The two prompts (analysis / render) live here so you can iterate on them freely.
    /// </summary>
    [CreateAssetMenu(fileName = "LightingDesignConfig", menuName = "Lighting Design/Config", order = 0)]
    public class LightingDesignConfig : ScriptableObject
    {
        [Header("Input")]
        [Tooltip("Folder that contains one storyboard image and one script file.")]
        public string inputDirectory = "";
        [Tooltip("Storyboard image extensions to look for (first match wins).")]
        public string[] imageExtensions = { ".png", ".jpg", ".jpeg", ".webp" };
        [Tooltip("Script text extensions to look for (first match wins).")]
        public string[] scriptExtensions = { ".txt", ".md" };

        [Header("Output")]
        [Tooltip("Where to write outputs. Empty = a 'output' subfolder inside the input directory.")]
        public string outputDirectory = "";
        public string planFileName = "lighting_plan.json";
        public string renderFileName = "lit_render.png";

        [Header("Auth (independent from RealtimeConfig)")]
        public string apiKey = "";
        public string apiKeyEnvironmentVariable = "OPENAI_API_KEY";
        [Tooltip("HTTP proxy, e.g. http://127.0.0.1:7897. Empty = direct connection (no system proxy).")]
        public string proxyUrl = "http://127.0.0.1:7897";

        [Header("AI Models (single source of truth)")]
        [Tooltip("Open this asset to view and edit every AI model used by the project.")]
        public AIModelCatalog aiModels;

        [Header("Step 2 — Analysis model (vision LLM)")]
        [HideInInspector]
        public string analysisModel = "gpt-4o";
        [HideInInspector]
        public string analysisEndpoint = "https://api.openai.com/v1/chat/completions";
        [Tooltip("System prompt for the analyzer. MUST keep producing the two-level JSON shape. " +
                 "Edit freely later.")]
        [TextArea(8, 30)]
        public string analysisPrompt =
            "You are a cinematic lighting designer. You receive a storyboard image and a script excerpt.\n" +
            "Produce a lighting guideline JSON object with a scene overview plus an ordered setup plan.\n\n" +
            "First, analyze the script and storyboard together. Infer the scene's light-source logic: " +
            "the emotional tone, motivated or stylized source type, expected direction, color relationship, " +
            "contrast level, and what the lighting should reveal or conceal. Possible sources include " +
            "windows, table lamps, skylight, neon, fire, screens, practical lights, or abstract theatrical light. " +
            "Write this source-logic guidance into the JSON \"overview\" field.\n\n" +
            "Then design the lighting steps from that logic. The following framework is a reference; " +
            "add, merge, rename, or remove steps when the shot genuinely needs it, but keep the plan ordered " +
            "from scene-level decisions to concrete light placement:\n" +
            "1. Main light setup (title: \"主光设置\"): set direction, height, color temperature, coverage, " +
            "softness/hardness, target, and rationale.\n" +
            "2. Lighting ratio setup (title: \"光比设置\"): decide how dark the shadows should be based on the main light, " +
            "whether shadow detail should remain visible or sink into darkness, and the intended contrast strategy.\n" +
            "3. Fill and auxiliary light setup (title: \"设置辅光\"): specify each needed auxiliary light's type, " +
            "color temperature, intensity, direction, target, and rationale. Add multiple auxiliary lights only when useful.\n" +
            "4. Background light setup (title: \"背景光设置\"): describe background-light position, direction, " +
            "color temperature, intensity, coverage, and how it supports depth or mood.\n\n" +
            "Output JSON shape (MUST follow exactly; do not leave placeholders):\n" +
            "{\n" +
            "  \"overview\": {\n" +
            "    \"光源逻辑\": \"<一段简体中文，说明情绪、动机光源、方向、色彩关系、明暗层次与画面取舍>\",\n" +
            "    \"完整性建议\": \"<一段简体中文，说明让画面更完整的补光、背景、层次或注意事项>\"\n" +
            "  },\n" +
            "  \"steps\": [\n" +
            "    {\n" +
            "      \"id\": \"<简短中文ID或数字ID>\",\n" +
            "      \"title\": \"<中文步骤名称>\",\n" +
            "      \"goal\": \"<本步骤完成后画面应达到的、可观察的布光结果>\",\n" +
            "      \"completed\": false,\n" +
            "      \"parameters\": {\n" +
            "        \"<中文参数名>\": \"<中文参数值>\"\n" +
            "      }\n" +
            "    }\n" +
            "  ]\n" +
            "}\n\n" +
            "Rules:\n" +
            "- Keep the required structural keys exactly as shown: \"overview\", \"steps\", \"id\", \"title\", \"goal\", \"completed\", and \"parameters\".\n" +
            "- \"overview\" must be a flat object: use only top-level string fields such as \"光源逻辑\" and \"完整性建议\"; do not nest arrays or objects inside it.\n" +
            "- \"steps\" is the ordered list of major steps needed to light this shot.\n" +
            "- Each step ALWAYS has a concise top-level Simplified Chinese \"goal\" describing the visible lighting result to achieve, plus a step-level \"completed\" boolean set to false initially.\n" +
            "- \"parameters\" holds that step's concrete settings. Prefer consistent Simplified Chinese keys such as \"光源角色\", \"方向\", \"高度\", \"色温K\", \"强度0到1\", \"覆盖范围\", \"软硬程度\", \"目标\", \"主辅光比\", \"阴影密度\", \"暗部细节\", and \"理由\".\n" +
            "- If one step contains several auxiliary or background lights, group them under clear Simplified Chinese keys such as \"辅助光1\" and \"辅助光2\", each with the same subkeys where possible.\n" +
            "- Numeric values such as Kelvin and intensity may remain numbers; all human-readable JSON values and parameter names must be Simplified Chinese. The \"completed\" field must contain the boolean false.\n" +
            "- Base every decision on the storyboard image and the script's mood; do not add unmotivated lights unless the script/image calls for abstract theatrical lighting.\n" +
            "- Return valid JSON only, with no Markdown, comments, explanations, or extra text.";

        [Header("Step 3 — Render model (image)")]
        [HideInInspector]
        public string renderModel = "gpt-image-1";
        [HideInInspector]
        public string renderEndpoint = "https://api.openai.com/v1/images/edits";
        public string imageSize = "1024x1024";
        [Tooltip("Render prompt. The token {PLAN} is replaced with a summary of the analysis plan. " +
                 "Edit freely later.")]
        [TextArea(4, 16)]
        public string renderPrompt =
            "Relight this photo into a photorealistic, cinematic live-action version of the same scene, " +
            "as if it were captured by a real film camera on a physical set.\n\n" +
            "Preserve the original composition, framing, camera angle, aspect ratio, subjects, " +
            "character positions, props, and background layout. Do not change the story content or redesign the scene. " +
            "Do not generate a cartoon, illustration, anime, concept-art, or stylized painting look.\n\n" +
            "Correct unintended headset tilt, roll, or skew in the input photo: render the final image with an upright, " +
            "level camera orientation, aligning the horizon, ground plane, or dominant horizontal surfaces with the image frame " +
            "while keeping the scene content and relative framing intact.\n\n" +
            "Only modify the lighting. Render realistic film-set lighting with natural exposure, believable shadows, " +
            "practical light behavior, cinematic contrast, and physically plausible color temperature.\n\n" +
            "Strictly follow the lighting plan below before rendering:\n{PLAN}";

        // ---- helpers ------------------------------------------------------------
        public string AnalysisModel => aiModels != null
            ? aiModels.lightingPlanAnalysis.ResolveModel(analysisModel)
            : analysisModel;

        public string AnalysisEndpoint => aiModels != null
            ? aiModels.lightingPlanAnalysis.ResolveEndpoint(analysisEndpoint)
            : analysisEndpoint;

        public string RenderModel => aiModels != null
            ? aiModels.lightingReferenceRender.ResolveModel(renderModel)
            : renderModel;

        public string RenderEndpoint => aiModels != null
            ? aiModels.lightingReferenceRender.ResolveEndpoint(renderEndpoint)
            : renderEndpoint;

        public string ResolveApiKey()
        {
            if (!string.IsNullOrEmpty(apiKey)) return apiKey;
            if (!string.IsNullOrEmpty(apiKeyEnvironmentVariable))
            {
                var v = System.Environment.GetEnvironmentVariable(apiKeyEnvironmentVariable);
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return null;
        }

        /// <summary>Explicit proxy, or null for a direct connection.</summary>
        public IWebProxy BuildProxy()
        {
            return string.IsNullOrEmpty(proxyUrl) ? null : new WebProxy(proxyUrl);
        }
    }
}
