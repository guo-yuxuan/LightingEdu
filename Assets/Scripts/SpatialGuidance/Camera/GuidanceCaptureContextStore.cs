using System.Collections.Generic;
using OpenAIRealtime.Vision;
using SpatialGuidance.Models;
using UnityEngine;

namespace SpatialGuidance.Camera
{
    /// <summary>Keeps a short-lived mapping from capture_id to capture-time camera state.</summary>
    public sealed class GuidanceCaptureContextStore : MonoBehaviour
    {
        [SerializeField, Min(1)] private int _maximumContexts = 8;
        [SerializeField, Min(1f)] private float _expirySeconds = 30f;

        private readonly Dictionary<string, GuidanceCaptureContext> _byId =
            new Dictionary<string, GuidanceCaptureContext>();
        private readonly LinkedList<string> _order = new LinkedList<string>();
        private ImageInputProvider _provider;
        private bool _subscribed;

        public string LatestCaptureId => _order.Last != null ? _order.Last.Value : null;

        private void Awake()
        {
            Configure(GetComponentInChildren<ImageInputProvider>());
        }

        private void OnDisable()
        {
            Unsubscribe();
        }

        private void OnEnable()
        {
            Subscribe();
        }

        public void Configure(ImageInputProvider provider)
        {
            if (ReferenceEquals(_provider, provider))
                return;

            if (_provider != null)
                Unsubscribe();

            _provider = provider;
            if (_provider != null && isActiveAndEnabled)
            {
                Subscribe();
                HandleCaptureMetadata(_provider.LastCaptureMetadata);
            }
        }

        private void Subscribe()
        {
            if (_provider == null || _subscribed) return;
            _provider.OnCaptureMetadataCreated += HandleCaptureMetadata;
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (_provider != null && _subscribed)
                _provider.OnCaptureMetadataCreated -= HandleCaptureMetadata;
            _subscribed = false;
        }

        public bool TryGet(string captureId, out GuidanceCaptureContext context, out string failureReason)
        {
            context = null;
            if (string.IsNullOrWhiteSpace(captureId) || !_byId.TryGetValue(captureId, out context))
            {
                failureReason = "capture_not_found";
                return false;
            }

            if (Time.realtimeSinceStartup - context.CaptureCreatedRealtime > _expirySeconds)
            {
                Remove(captureId);
                context = null;
                failureReason = "capture_expired";
                return false;
            }

            failureReason = null;
            return true;
        }

        public void Clear()
        {
            _byId.Clear();
            _order.Clear();
        }

        private void HandleCaptureMetadata(ImageCaptureMetadata metadata)
        {
            if (metadata == null || !metadata.HasSpatialPose || string.IsNullOrEmpty(metadata.CaptureId))
                return;

            Remove(metadata.CaptureId);
            _byId[metadata.CaptureId] = new GuidanceCaptureContext
            {
                CaptureId = metadata.CaptureId,
                CameraTimestamp = metadata.CameraTimestamp,
                CameraPose = metadata.CameraPose,
                FocalLength = metadata.FocalLength,
                PrincipalPoint = metadata.PrincipalPoint,
                SensorResolution = metadata.SensorResolution,
                CameraResolution = metadata.CameraResolution,
                EncodedImageSize = metadata.EncodedImageSize,
                CaptureCreatedRealtime = metadata.CreatedRealtime,
            };
            _order.AddLast(metadata.CaptureId);

            while (_order.Count > Mathf.Max(1, _maximumContexts))
                Remove(_order.First.Value);
            RemoveExpired();
        }

        private void RemoveExpired()
        {
            while (_order.First != null)
            {
                string id = _order.First.Value;
                if (!_byId.TryGetValue(id, out GuidanceCaptureContext context) ||
                    Time.realtimeSinceStartup - context.CaptureCreatedRealtime > _expirySeconds)
                {
                    Remove(id);
                    continue;
                }
                break;
            }
        }

        private void Remove(string captureId)
        {
            _byId.Remove(captureId);
            LinkedListNode<string> node = _order.Find(captureId);
            if (node != null)
                _order.Remove(node);
        }
    }
}
