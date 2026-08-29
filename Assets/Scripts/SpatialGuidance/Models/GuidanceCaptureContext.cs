using System;
using UnityEngine;

namespace SpatialGuidance.Models
{
    /// <summary>Camera state bound to one exact JPEG sent to Realtime.</summary>
    public sealed class GuidanceCaptureContext
    {
        public string CaptureId;
        public DateTime CameraTimestamp;
        public Pose CameraPose;
        public Vector2 FocalLength;
        public Vector2 PrincipalPoint;
        public Vector2Int SensorResolution;
        public Vector2Int CameraResolution;
        public Vector2Int EncodedImageSize;
        public float CaptureCreatedRealtime;
    }
}
