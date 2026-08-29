using System;
using System.Threading.Tasks;
using OpenAIRealtime.Json;
using OpenAIRealtime.Tools;
using SpatialGuidance.Models;
using SpatialGuidance.Placement;
using UnityEngine;

namespace SpatialGuidance.Realtime
{
    /// <summary>Structured Realtime tool that creates one spatial lamp-placement hint.</summary>
    public sealed class ShowLightPlacementTool : IRealtimeTool
    {
        private readonly LightPlacementGuidanceManager _manager;

        public ShowLightPlacementTool(LightPlacementGuidanceManager manager)
        {
            _manager = manager;
        }

        public string Name => "show_light_placement";

        public string Description =>
            "Show one world-space light placement target for a position visible in the most recently supplied " +
            "passthrough image. Use the exact capture_id included with that image. Do not call for general " +
            "lighting knowledge or when the intended region is not visible.";

        public JObject ParametersSchema => new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject
            {
                ["capture_id"] = StringProperty("Exact capture_id supplied with the image."),
                ["image_x"] = NumberProperty("Normalized image X from left (0) to right (1).", 0, 1),
                ["image_y"] = NumberProperty("Normalized image Y from top (0) to bottom (1).", 0, 1),
                ["depth_mode"] = new JObject
                {
                    ["type"] = "string",
                    ["enum"] = new JArray { "surface", "free_space", "surface_offset" },
                    ["description"] = "Depth source for the suggested point.",
                },
                ["distance_m"] = NumberProperty(
                    "Distance along the captured image ray. Required for free_space and used as surface fallback.",
                    0.3,
                    8),
                ["surface_offset_m"] = NumberProperty(
                    "Offset from a surface along its normal; positive moves outward.",
                    -2,
                    2),
                ["lamp_type"] = StringProperty("使用简体中文填写显示在空间提示卡上的灯具类型。"),
                ["color_temperature_k"] = new JObject
                {
                    ["type"] = "integer",
                    ["minimum"] = 1000,
                    ["maximum"] = 20000,
                    ["description"] = "Recommended color temperature in Kelvin.",
                },
                ["brightness_percent"] = NumberProperty("Recommended brightness percentage.", 0, 100),
                ["color_hex"] = StringProperty("Optional UI color swatch in #RRGGBB form."),
                ["instruction"] = StringProperty("使用简体中文提供简短的放置或朝向说明。"),
                ["confidence"] = NumberProperty("Confidence in the proposed image position and depth.", 0, 1),
            },
            ["required"] = new JArray
            {
                "capture_id",
                "image_x",
                "image_y",
                "depth_mode",
                "lamp_type",
                "color_temperature_k",
                "brightness_percent",
                "confidence",
            },
            ["additionalProperties"] = false,
        };

        public Task<string> ExecuteAsync(JObject arguments)
        {
            if (_manager == null)
                return ResultError("guidance_unavailable", "空间引导管理器当前不可用。");

            if (!TryParseSuggestion(arguments, out LightPlacementSuggestion suggestion, out string validationError))
                return ResultError("invalid_arguments", validationError);

            PlacementResolution resolution = _manager.ShowSuggestion(suggestion);
            if (!resolution.Success)
            {
                return Task.FromResult(new JObject
                {
                    ["success"] = false,
                    ["error"] = resolution.FailureReason ?? "placement_failed",
                    ["capture_id"] = suggestion.CaptureId,
                    ["raycast_status"] = resolution.RaycastStatus ?? "not_attempted",
                    ["user_action"] = FailureUserAction(resolution.FailureReason),
                }.ToString());
            }

            return Task.FromResult(new JObject
            {
                ["success"] = true,
                ["capture_id"] = suggestion.CaptureId,
                ["source_mode"] = ModeName(resolution.SourceMode),
                ["used_fallback"] = resolution.UsedFallback,
                ["needs_confirmation"] = resolution.NeedsConfirmation,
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
            out string error)
        {
            suggestion = null;
            error = null;
            if (arguments == null)
            {
                error = "缺少调用参数。";
                return false;
            }

            string captureId = (string)arguments["capture_id"];
            string depthModeText = (string)arguments["depth_mode"];
            string lampType = (string)arguments["lamp_type"];
            if (string.IsNullOrWhiteSpace(captureId) || string.IsNullOrWhiteSpace(lampType))
            {
                error = "capture_id 和 lamp_type 为必填项。";
                return false;
            }
            if (!TryParseMode(depthModeText, out PlacementDepthMode depthMode))
            {
                error = "depth_mode 必须为 surface、free_space 或 surface_offset。";
                return false;
            }

            if (!TryRequiredFinite(arguments, "image_x", out float imageX) || imageX < 0f || imageX > 1f ||
                !TryRequiredFinite(arguments, "image_y", out float imageY) || imageY < 0f || imageY > 1f ||
                !TryRequiredFinite(arguments, "brightness_percent", out float brightness) ||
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
            int kelvin = arguments["color_temperature_k"] != null
                ? (int)arguments["color_temperature_k"]
                : 4300;
            string instruction = (string)arguments["instruction"] ?? string.Empty;
            if (instruction.Length > 80)
                instruction = instruction.Substring(0, 80);

            suggestion = new LightPlacementSuggestion
            {
                CaptureId = captureId.Trim(),
                ImageX = imageX,
                ImageY = imageY,
                DepthMode = depthMode,
                HasDistance = hasDistance,
                DistanceMeters = Mathf.Clamp(distance, 0.3f, 8f),
                SurfaceOffsetMeters = Mathf.Clamp(surfaceOffset, -2f, 2f),
                LampType = lampType.Trim(),
                ColorTemperatureKelvin = Mathf.Clamp(kelvin, 1000, 20000),
                BrightnessPercent = Mathf.Clamp(brightness, 0f, 100f),
                ColorHex = (string)arguments["color_hex"],
                Instruction = instruction,
                Confidence = Mathf.Clamp01(confidence),
            };
            return true;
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
                return "请让用户看向目标区域并重新拍摄图像。";
            if (reason == "environment_raycast_failed" || reason == "surface_normal_unavailable")
                return "请让用户再次看向目标表面，或提供 distance_m 作为固定距离的备用方案。";
            return "重试前，请让用户再次看向建议区域。";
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
