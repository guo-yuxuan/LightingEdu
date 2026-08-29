using System;
using UnityEngine;

namespace OpenAIRealtime.Vision
{
    /// <summary>
    /// Immutable metadata for the exact still image encoded by
    /// <see cref="ImageInputProvider"/>. Spatial consumers use the capture-time
    /// camera pose instead of the headset pose at AI tool-return time.
    /// </summary>
    public sealed class ImageCaptureMetadata
    {
        public string CaptureId { get; internal set; }
        public DateTime CameraTimestamp { get; internal set; }
        public Pose CameraPose { get; internal set; }
        public Vector2 FocalLength { get; internal set; }
        public Vector2 PrincipalPoint { get; internal set; }
        public Vector2Int SensorResolution { get; internal set; }
        public Vector2Int CameraResolution { get; internal set; }
        public Vector2Int EncodedImageSize { get; internal set; }
        public float CreatedRealtime { get; internal set; }
        public bool HasSpatialPose { get; internal set; }

        /// <summary>
        /// Reference to the exact byte array returned by the capture. This is used
        /// only to avoid associating concurrent captures with the wrong id.
        /// </summary>
        internal byte[] EncodedBytes { get; set; }
    }
}
