using System;
using System.Text;
using System.Threading.Tasks;
using OpenAIRealtime.Json;
using OpenAIRealtime.Tools;
using SpatialGuidance.Models;
using SpatialGuidance.Placement;
using UnityEngine;

namespace SpatialGuidance.Realtime
{
    /// <summary>
    /// Target-mode variant of show_light_placement. It supports the fixed-output
    /// film light and black flag used by the exercise, and renders only a concise
    /// placement description instead of lighting parameters.
    /// </summary>
    public sealed class ShowTargetEquipmentPlacementTool : IRealtimeTool
    {
        private const int MaximumDescriptionLength = 48;
        private const string FilmLight = "film_light";
        private const string BlackFlag = "black_flag";

        private readonly LightPlacementGuidanceManager _manager;

        public ShowTargetEquipmentPlacementTool(LightPlacementGuidanceManager manager)
        {
            _manager = manager;
        }

        // Keep the existing name so capture_id hints embedded in Realtime images
        // continue to work and ordinary-mode clients do not need a protocol change.
        public string Name => "show_light_placement";

        public string Description =>
            "In target exercise mode, show one concise world-space placement marker for either the fixed-output " +
            "film light or the black flag. Call whenever your answer gives a concrete placement for either item " +
            "that is visible in the latest passthrough image. Call once per item when answering about both.";

        public JObject ParametersSchema => new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject
            {
                ["capture_id"] = StringProperty("Exact capture_id supplied with the current passthrough image."),
                ["image_x"] = NumberProperty("Normalized image X from left (0) to right (1).", 0, 1),
                ["image_y"] = NumberProperty("Normalized image Y from top (0) to bottom (1).", 0, 1),
                ["depth_mode"] = new JObject
                {
                    ["type"] = "string",
                    ["enum"] = new JArray { "surface", "free_space", "surface_offset" },
                    ["description"] = "Depth source for the equipment placement point.",
                },
                ["distance_m"] = NumberProperty(
                    "Distance along the captured image ray. Required for free_space and used as surface fallback.",
                    0.3,
                    8),
                ["surface_offset_m"] = NumberProperty(
                    "Offset from a surface along its normal; positive moves outward.",
                    -2,
                    2),
                ["equipment_type"] = new JObject
                {
                    ["type"] = "string",
                    ["enum"] = new JArray { FilmLight, BlackFlag },
                    ["description"] = "film_light 表示固定输出影视灯；black_flag 表示黑旗。",
                },
                ["placement_description"] = new JObject
                {
                    ["type"] = "string",
                    ["maxLength"] = MaximumDescriptionLength,
                    ["description"] =
                        "只写简短摆放位置，例如“石膏像右前方约1.5米，略高于头顶”。" +
                        "不要写亮度、色温、原因、验收结果或其它教学信息。",
                },
                ["confidence"] = NumberProperty("Confidence in the proposed image position and depth.", 0, 1),
            },
            ["required"] = new JArray
            {
                "capture_id",
                "image_x",
                "image_y",
                "depth_mode",
                "equipment_type",
                "placement_description",
                "confidence",
            },
            ["additionalProperties"] = false,
        };

        public Task<string> ExecuteAsync(JObject arguments)
        {
            if (_manager == null)
                return ResultError("guidance_unavailable", "目标模式位置标记当前不可用。");

            if (!TryParseSuggestion(
                    arguments,
                    out LightPlacementSuggestion suggestion,
                    out string equipmentType,
                    out string validationError))
            {
                return ResultError("invalid_arguments", validationError);
            }

            PlacementResolution resolution = _manager.ShowTargetSuggestion(suggestion);
            if (!resolution.Success)
            {
                return Task.FromResult(new JObject
                {
                    ["success"] = false,
                    ["error"] = resolution.FailureReason ?? "placement_failed",
                    ["capture_id"] = suggestion.CaptureId,
                    ["equipment_type"] = equipmentType,
                    ["raycast_status"] = resolution.RaycastStatus ?? "not_attempted",
                    ["user_action"] = FailureUserAction(resolution.FailureReason),
                }.ToString());
            }

            return Task.FromResult(new JObject
            {
                ["success"] = true,
                ["capture_id"] = suggestion.CaptureId,
                ["equipment_type"] = equipmentType,
                ["placement_description"] = suggestion.PlacementDescription,
                ["source_mode"] = ModeName(resolution.SourceMode),
                ["used_fallback"] = resolution.UsedFallback,
                ["raycast_status"] = resolution.RaycastStatus ?? "not_attempted",
                ["world_position"] = new JObject
                {
                    ["x"] = resolution.WorldPosition.x,
                    ["y"] = resolution.WorldPosition.y,
                    ["z"] = resolution.WorldPosition.z,
                },
            }.ToString());
        }

        private static bool TryParseSuggestion(
            JObject arguments,
            out LightPlacementSuggestion suggestion,
            out string equipmentType,
            out string error)
        {
            suggestion = null;
            equipmentType = null;
            error = null;
            if (arguments == null)
            {
                error = "缺少调用参数。";
                return false;
            }

            string captureId = (string)arguments["capture_id"];
            string depthModeText = (string)arguments["depth_mode"];
            equipmentType = ((string)arguments["equipment_type"])?.Trim();
            string rawDescription = (string)arguments["placement_description"];
            if (string.IsNullOrWhiteSpace(captureId) ||
                string.IsNullOrWhiteSpace(equipmentType) ||
                string.IsNullOrWhiteSpace(rawDescription))
            {
                error = "capture_id、equipment_type 和 placement_description 为必填项。";
                return false;
            }

            if (equipmentType != FilmLight && equipmentType != BlackFlag)
            {
                error = "equipment_type 必须为 film_light 或 black_flag。";
                return false;
            }
            if (!TryParseMode(depthModeText, out PlacementDepthMode depthMode))
            {
                error = "depth_mode 必须为 surface、free_space 或 surface_offset。";
                return false;
            }
            if (!TryRequiredFinite(arguments, "image_x", out float imageX) || imageX < 0f || imageX > 1f ||
                !TryRequiredFinite(arguments, "image_y", out float imageY) || imageY < 0f || imageY > 1f ||
                !TryRequiredFinite(arguments, "confidence", out float confidence))
            {
                error = "image_x/image_y 必须介于 0 到 1，且数值字段必须为有限数。";
                return false;
            }

            bool hasDistance = TryOptionalFinite(arguments, "distance_m", out float distance);
            if (depthMode == PlacementDepthMode.FreeSpace && !hasDistance)
            {
                error = "使用 free_space 时必须提供 distance_m。";
                return false;
            }

            TryOptionalFinite(arguments, "surface_offset_m", out float surfaceOffset);
            string equipmentName = equipmentType == FilmLight ? "影视灯" : "黑旗";
            string placementDescription = FormatPlacementDescription(equipmentName, rawDescription);
            suggestion = new LightPlacementSuggestion
            {
                CaptureId = captureId.Trim(),
                ImageX = imageX,
                ImageY = imageY,
                DepthMode = depthMode,
                HasDistance = hasDistance,
                DistanceMeters = Mathf.Clamp(distance, 0.3f, 8f),
                SurfaceOffsetMeters = Mathf.Clamp(surfaceOffset, -2f, 2f),
                LampType = equipmentName,
                ColorTemperatureKelvin = 4300,
                BrightnessPercent = 0f,
                ColorHex = equipmentType == FilmLight ? "#F5B94C" : "#A9B0BA",
                Instruction = placementDescription,
                Confidence = Mathf.Clamp01(confidence),
                DisplayMode = PlacementGuidanceDisplayMode.CompactPlacement,
                PlacementDescription = placementDescription,
                GuidanceSlot = equipmentType,
            };
            return true;
        }

        public static string FormatPlacementDescription(string equipmentName, string description)
        {
            string name = string.IsNullOrWhiteSpace(equipmentName) ? "设备" : CollapseWhitespace(equipmentName);
            string compact = CollapseWhitespace(description);
            string result = compact.StartsWith(name, StringComparison.Ordinal)
                ? compact
                : $"{name}：{compact}";

            return result.Length <= MaximumDescriptionLength
                ? result
                : result.Substring(0, MaximumDescriptionLength - 1) + "…";
        }

        private static string CollapseWhitespace(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var builder = new StringBuilder(value.Length);
            bool previousWasSpace = false;
            foreach (char c in value.Trim())
            {
                if (char.IsWhiteSpace(c))
                {
                    if (!previousWasSpace)
                        builder.Append(' ');
                    previousWasSpace = true;
                    continue;
                }

                builder.Append(c);
                previousWasSpace = false;
            }
            return builder.ToString();
        }

        private static bool TryParseMode(string value, out PlacementDepthMode mode)
        {
            switch (value)
            {
                case "surface": mode = PlacementDepthMode.Surface; return true;
                case "free_space": mode = PlacementDepthMode.FreeSpace; return true;
                case "surface_offset": mode = PlacementDepthMode.SurfaceOffset; return true;
                default: mode = default; return false;
            }
        }

        private static bool TryRequiredFinite(JObject arguments, string key, out float value)
        {
            if (arguments[key] == null)
            {
                value = 0f;
                return false;
            }
            value = (float)arguments[key];
            return IsFinite(value);
        }

        private static bool TryOptionalFinite(JObject arguments, string key, out float value)
        {
            if (arguments[key] == null)
            {
                value = 0f;
                return false;
            }
            value = (float)arguments[key];
            return IsFinite(value);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static JObject StringProperty(string description)
        {
            return new JObject { ["type"] = "string", ["description"] = description };
        }

        private static JObject NumberProperty(string description, double minimum, double maximum)
        {
            return new JObject
            {
                ["type"] = "number",
                ["minimum"] = minimum,
                ["maximum"] = maximum,
                ["description"] = description,
            };
        }

        private static Task<string> ResultError(string code, string message)
        {
            return Task.FromResult(new JObject
            {
                ["success"] = false,
                ["error"] = code,
                ["message"] = message,
            }.ToString());
        }

        private static string FailureUserAction(string reason)
        {
            if (reason == "capture_expired" || reason == "capture_not_found")
                return "请让用户看向目标区域并再次使用 PTT 拍摄当前画面。";
            if (reason == "environment_raycast_failed" || reason == "surface_normal_unavailable")
                return "请让用户再次看向目标表面，或提供 distance_m 作为固定距离的备用方案。";
            return "重试前，请让用户再次看向建议摆放区域。";
        }

        private static string ModeName(PlacementDepthMode mode)
        {
            return mode switch
            {
                PlacementDepthMode.Surface => "surface",
                PlacementDepthMode.SurfaceOffset => "surface_offset",
                _ => "free_space",
            };
        }
    }
}
