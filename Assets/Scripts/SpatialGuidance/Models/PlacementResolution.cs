using UnityEngine;

namespace SpatialGuidance.Models
{
    /// <summary>Unified output consumed by the guidance manager and view.</summary>
    public sealed class PlacementResolution
    {
        public bool Success;
        public Vector3 WorldPosition;
        public PlacementDepthMode SourceMode;
        public bool UsedFallback;
        public bool NeedsConfirmation;
        public float Confidence;
        public Ray PlacementRay;
        public Vector3 SurfaceNormal;
        public string RaycastStatus;
        public string FailureReason;
        public float DistanceAlongRay;

        public static PlacementResolution Failed(
            string reason,
            Ray ray = default,
            string raycastStatus = "not_attempted")
        {
            return new PlacementResolution
            {
                Success = false,
                FailureReason = reason,
                PlacementRay = ray,
                RaycastStatus = raycastStatus,
            };
        }
    }
}
