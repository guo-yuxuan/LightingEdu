using Meta.XR;
using SpatialGuidance.Models;
using UnityEngine;

namespace SpatialGuidance.Placement
{
    /// <summary>Converts image coordinates plus a depth mode into one safe world point.</summary>
    public sealed class PlacementPositionResolver : MonoBehaviour
    {
        private const float MinimumDistance = 0.3f;
        private const float MaximumDistance = 8f;

        [SerializeField] private PassthroughCameraAccess _cameraAccess;
        [SerializeField] private EnvironmentRaycastManager _environmentRaycast;
        [SerializeField] private float _maximumRaycastDistance = MaximumDistance;

        public void Configure(
            PassthroughCameraAccess cameraAccess,
            EnvironmentRaycastManager environmentRaycast)
        {
            _cameraAccess = cameraAccess;
            _environmentRaycast = environmentRaycast;
        }

        public PlacementResolution Resolve(
            LightPlacementSuggestion suggestion,
            GuidanceCaptureContext context)
        {
            if (suggestion == null || context == null)
                return PlacementResolution.Failed("invalid_resolution_input");

            Vector2 viewportPoint = ImageToViewportPoint(suggestion.ImageX, suggestion.ImageY);
            Ray ray = CreateCapturedRay(viewportPoint, context);
            if (!IsFinite(ray.origin) || !IsFinite(ray.direction) || ray.direction.sqrMagnitude < 0.9f)
                return PlacementResolution.Failed("camera_ray_unavailable");

            switch (suggestion.DepthMode)
            {
                case PlacementDepthMode.FreeSpace:
                    if (!suggestion.HasDistance)
                        return PlacementResolution.Failed("distance_required", ray);
                    return ResolveFreeSpace(suggestion, ray, usedFallback: false, "not_attempted");

                case PlacementDepthMode.Surface:
                case PlacementDepthMode.SurfaceOffset:
                    return ResolveSurface(suggestion, ray);

                default:
                    return PlacementResolution.Failed("unsupported_depth_mode", ray);
            }
        }

        public static Vector2 ImageToViewportPoint(float imageX, float imageY)
        {
            return new Vector2(imageX, 1f - imageY);
        }

        private Ray CreateCapturedRay(Vector2 viewportPoint, GuidanceCaptureContext context)
        {
            if (_cameraAccess == null)
                _cameraAccess = FindAnyObjectByType<PassthroughCameraAccess>(FindObjectsInactive.Include);

            if (_cameraAccess != null && _cameraAccess.IsPlaying)
            {
                Ray apiRay = _cameraAccess.ViewportPointToRay(viewportPoint, context.CameraPose);
                if (apiRay.direction.sqrMagnitude > 0.9f && IsFinite(apiRay.direction))
                    return apiRay;
            }

            return CalculateCapturedRay(viewportPoint, context);
        }

        /// <summary>MRUK-equivalent fallback kept centralized for Editor math tests.</summary>
        public static Ray CalculateCapturedRay(Vector2 viewportPoint, GuidanceCaptureContext context)
        {
            if (context == null || context.FocalLength.x <= 0f || context.FocalLength.y <= 0f ||
                context.SensorResolution.x <= 0 || context.SensorResolution.y <= 0 ||
                context.CameraResolution.x <= 0 || context.CameraResolution.y <= 0)
            {
                return default;
            }

            Vector2 sensorResolution = context.SensorResolution;
            Vector2 currentResolution = context.CameraResolution;
            Vector2 scaleFactor = new Vector2(
                currentResolution.x / sensorResolution.x,
                currentResolution.y / sensorResolution.y);
            float largestScale = Mathf.Max(scaleFactor.x, scaleFactor.y);
            if (largestScale <= Mathf.Epsilon)
                return default;
            scaleFactor /= largestScale;

            Rect crop = new Rect(
                sensorResolution.x * (1f - scaleFactor.x) * 0.5f,
                sensorResolution.y * (1f - scaleFactor.y) * 0.5f,
                sensorResolution.x * scaleFactor.x,
                sensorResolution.y * scaleFactor.y);
            Vector3 localDirection = new Vector3(
                (crop.x + crop.width * viewportPoint.x - context.PrincipalPoint.x) / context.FocalLength.x,
                (crop.y + crop.height * viewportPoint.y - context.PrincipalPoint.y) / context.FocalLength.y,
                1f).normalized;
            return new Ray(context.CameraPose.position, context.CameraPose.rotation * localDirection);
        }

        private PlacementResolution ResolveSurface(LightPlacementSuggestion suggestion, Ray ray)
        {
            string raycastStatus = "NotSupported";
            bool supported = false;
            try
            {
                supported = EnvironmentRaycastManager.IsSupported;
            }
            catch
            {
                supported = false;
            }

            if (supported)
            {
                if (_environmentRaycast == null)
                    _environmentRaycast = FindAnyObjectByType<EnvironmentRaycastManager>(FindObjectsInactive.Include);

                if (_environmentRaycast != null)
                {
                    try
                    {
                        bool didHit = _environmentRaycast.Raycast(
                            ray,
                            out EnvironmentRaycastHit hit,
                            Mathf.Clamp(_maximumRaycastDistance, MinimumDistance, MaximumDistance));
                        raycastStatus = hit.status.ToString();
                        if (didHit)
                        {
                            Vector3 position = hit.point;
                            Vector3 normal = hit.normal.sqrMagnitude > 0.0001f
                                ? hit.normal.normalized
                                : Vector3.zero;

                            if (suggestion.DepthMode == PlacementDepthMode.SurfaceOffset)
                            {
                                if (normal == Vector3.zero)
                                    return FallbackOrFail(suggestion, ray, "surface_normal_unavailable", raycastStatus);
                                position += normal * Mathf.Clamp(suggestion.SurfaceOffsetMeters, -2f, 2f);
                            }

                            if (!IsSafePosition(position, ray.origin))
                                return PlacementResolution.Failed("resolved_position_too_close_or_invalid", ray, raycastStatus);

                            return new PlacementResolution
                            {
                                Success = true,
                                WorldPosition = position,
                                SourceMode = suggestion.DepthMode,
                                UsedFallback = false,
                                NeedsConfirmation = false,
                                Confidence = suggestion.Confidence,
                                PlacementRay = ray,
                                SurfaceNormal = normal,
                                RaycastStatus = raycastStatus,
                                DistanceAlongRay = Mathf.Clamp(
                                    Vector3.Dot(position - ray.origin, ray.direction),
                                    MinimumDistance,
                                    MaximumDistance),
                            };
                        }
                    }
                    catch (System.Exception ex)
                    {
                        raycastStatus = "Exception:" + ex.GetType().Name;
                    }
                }
            }

            return FallbackOrFail(suggestion, ray, "environment_raycast_failed", raycastStatus);
        }

        private PlacementResolution FallbackOrFail(
            LightPlacementSuggestion suggestion,
            Ray ray,
            string reason,
            string raycastStatus)
        {
            return suggestion.HasDistance
                ? ResolveFreeSpace(suggestion, ray, usedFallback: true, raycastStatus)
                : PlacementResolution.Failed(reason, ray, raycastStatus);
        }

        private static PlacementResolution ResolveFreeSpace(
            LightPlacementSuggestion suggestion,
            Ray ray,
            bool usedFallback,
            string raycastStatus)
        {
            float distance = Mathf.Clamp(suggestion.DistanceMeters, MinimumDistance, MaximumDistance);
            Vector3 position = ray.origin + ray.direction.normalized * distance;
            if (!IsSafePosition(position, ray.origin))
                return PlacementResolution.Failed("resolved_position_too_close_or_invalid", ray, raycastStatus);

            return new PlacementResolution
            {
                Success = true,
                WorldPosition = position,
                SourceMode = PlacementDepthMode.FreeSpace,
                UsedFallback = usedFallback,
                NeedsConfirmation = false,
                Confidence = suggestion.Confidence,
                PlacementRay = ray,
                SurfaceNormal = Vector3.zero,
                RaycastStatus = raycastStatus,
                DistanceAlongRay = distance,
            };
        }

        private static bool IsSafePosition(Vector3 position, Vector3 cameraPosition)
        {
            return IsFinite(position) && Vector3.Distance(position, cameraPosition) >= MinimumDistance - 0.001f;
        }

        private static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
                   !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
                   !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }
    }
}
