using System.Collections.Generic;
using Meta.XR;
using OpenAIRealtime;
using OpenAIRealtime.Vision;
using SpatialGuidance.Camera;
using SpatialGuidance.Models;
using SpatialGuidance.UI;
using UnityEngine;

namespace SpatialGuidance.Placement
{
    /// <summary>Feature entry point and single-guidance state machine.</summary>
    public sealed class LightPlacementGuidanceManager : MonoBehaviour
    {
        [Header("Optional authored view (runtime MVP is used when empty)")]
        [SerializeField] private LightPlacementGuidanceView _guidancePrefab;

        [Header("References (auto-resolved when empty)")]
        [SerializeField] private RealtimeConversationController _realtimeController;
        [SerializeField] private ImageInputProvider _imageProvider;
        [SerializeField] private PassthroughCameraAccess _cameraAccess;
        [SerializeField] private EnvironmentRaycastManager _environmentRaycast;
        [SerializeField] private GuidanceCaptureContextStore _captureStore;
        [SerializeField] private PlacementPositionResolver _resolver;
        [SerializeField] private PlacementAdjustmentController _adjustmentController;

        private LightPlacementGuidanceView _currentView;
        private LightPlacementSuggestion _currentSuggestion;
        private PlacementResolution _currentResolution;
        private readonly Dictionary<string, LightPlacementGuidanceView> _targetViews =
            new Dictionary<string, LightPlacementGuidanceView>();

        public bool HasGuidance =>
            (_currentView != null && _currentResolution != null) || _targetViews.Count > 0;
        public string LatestCaptureId => _captureStore != null ? _captureStore.LatestCaptureId : null;
        public LightPlacementGuidanceView CurrentView => _currentView;

        private void Awake()
        {
            EnsureDependencies();
        }

        private void EnsureDependencies()
        {
            if (_realtimeController == null)
                _realtimeController = GetComponent<RealtimeConversationController>();
            if (_imageProvider == null)
                _imageProvider = _realtimeController != null
                    ? _realtimeController.ImageProvider
                    : GetComponentInChildren<ImageInputProvider>();
            if (_cameraAccess == null)
                _cameraAccess = FindAnyObjectByType<PassthroughCameraAccess>(FindObjectsInactive.Include);
            if (_environmentRaycast == null)
                _environmentRaycast = FindAnyObjectByType<EnvironmentRaycastManager>(FindObjectsInactive.Include);

            if (_environmentRaycast == null)
            {
                try
                {
                    if (EnvironmentRaycastManager.IsSupported)
                        _environmentRaycast = gameObject.AddComponent<EnvironmentRaycastManager>();
                }
                catch
                {
                    // Free-space remains available when environment depth is unsupported.
                }
            }

            if (_captureStore == null)
                _captureStore = GetComponent<GuidanceCaptureContextStore>() ??
                                gameObject.AddComponent<GuidanceCaptureContextStore>();
            if (_resolver == null)
                _resolver = GetComponent<PlacementPositionResolver>() ??
                            gameObject.AddComponent<PlacementPositionResolver>();
            if (_adjustmentController == null)
                _adjustmentController = GetComponent<PlacementAdjustmentController>() ??
                                        gameObject.AddComponent<PlacementAdjustmentController>();

            _captureStore.Configure(_imageProvider);
            _resolver.Configure(_cameraAccess, _environmentRaycast);
            _adjustmentController.Configure(this);
        }

        public PlacementResolution ShowSuggestion(LightPlacementSuggestion suggestion)
        {
            EnsureDependencies();
            ClearGuidance();

            if (suggestion == null)
                return PlacementResolution.Failed("invalid_suggestion");
            if (!_captureStore.TryGet(suggestion.CaptureId, out GuidanceCaptureContext context, out string captureFailure))
                return PlacementResolution.Failed(captureFailure);

            PlacementResolution resolution = _resolver.Resolve(suggestion, context);
            if (!resolution.Success)
            {
                Debug.LogWarning(
                    $"[SpatialGuidance] Placement failed: {resolution.FailureReason}; " +
                    $"capture={suggestion.CaptureId}, raycast={resolution.RaycastStatus}.");
                return resolution;
            }

            _currentSuggestion = suggestion;
            _currentResolution = resolution;
            // AI placement is final for the current UX; there is no adjustment or
            // confirmation phase after a successful resolution.
            _currentResolution.NeedsConfirmation = false;
            _currentView = CreateGuidanceView(resolution.WorldPosition);
            _currentView.Initialize(suggestion, resolution.WorldPosition);
            _adjustmentController.Begin();

            Debug.Log(
                $"[SpatialGuidance] Showing {resolution.SourceMode} placement at " +
                $"{resolution.WorldPosition:F3}; capture={suggestion.CaptureId}, " +
                $"raycast={resolution.RaycastStatus}.");
            return resolution;
        }

        /// <summary>
        /// Creates the original guidance view at an authored position without a
        /// camera capture or network-produced placement. The caller owns movement.
        /// </summary>
        public LightPlacementGuidanceView ShowManualSuggestion(
            LightPlacementSuggestion suggestion,
            Vector3 worldPosition,
            bool useEnglishLocalization = false)
        {
            EnsureDependencies();
            ClearGuidance();
            if (suggestion == null) return null;

            _currentSuggestion = suggestion;
            _currentResolution = new PlacementResolution
            {
                Success = true,
                WorldPosition = worldPosition,
                SourceMode = PlacementDepthMode.FreeSpace,
                UsedFallback = false,
                NeedsConfirmation = false,
                Confidence = suggestion.Confidence,
                RaycastStatus = "manual_offline",
            };

            _currentView = CreateGuidanceView(worldPosition);
            if (useEnglishLocalization)
                _currentView.UseEnglishLocalization();
            _currentView.Initialize(suggestion, worldPosition);
            return _currentView;
        }

        /// <summary>
        /// Shows one compact target-mode marker. Different equipment slots coexist;
        /// a newer suggestion only replaces the previous marker for the same slot.
        /// </summary>
        public PlacementResolution ShowTargetSuggestion(LightPlacementSuggestion suggestion)
        {
            EnsureDependencies();

            if (suggestion == null)
                return PlacementResolution.Failed("invalid_suggestion");
            if (string.IsNullOrWhiteSpace(suggestion.GuidanceSlot))
                return PlacementResolution.Failed("missing_guidance_slot");
            if (!_captureStore.TryGet(suggestion.CaptureId, out GuidanceCaptureContext context, out string captureFailure))
                return PlacementResolution.Failed(captureFailure);

            PlacementResolution resolution = _resolver.Resolve(suggestion, context);
            if (!resolution.Success)
            {
                Debug.LogWarning(
                    $"[SpatialGuidance] Target placement failed: {resolution.FailureReason}; " +
                    $"capture={suggestion.CaptureId}, raycast={resolution.RaycastStatus}.");
                return resolution;
            }

            string slot = suggestion.GuidanceSlot.Trim();
            RemoveTargetGuidance(slot);
            ClearPrimaryGuidance();

            resolution.NeedsConfirmation = false;
            LightPlacementGuidanceView view = CreateGuidanceView(resolution.WorldPosition);
            view.Initialize(suggestion, resolution.WorldPosition);
            _targetViews[slot] = view;
            _adjustmentController.Begin();

            Debug.Log(
                $"[SpatialGuidance] Showing target marker '{slot}' at " +
                $"{resolution.WorldPosition:F3}; capture={suggestion.CaptureId}, " +
                $"raycast={resolution.RaycastStatus}.");
            return resolution;
        }

        public void ClearGuidance()
        {
            _adjustmentController?.Stop();
            ClearPrimaryGuidance();

            foreach (LightPlacementGuidanceView view in _targetViews.Values)
            {
                if (view != null)
                    Destroy(view.gameObject);
            }
            _targetViews.Clear();
        }

        public void ResetSession()
        {
            ClearGuidance();
            _captureStore?.Clear();
        }

        private void OnDestroy()
        {
            ClearGuidance();
        }

        private LightPlacementGuidanceView CreateGuidanceView(Vector3 worldPosition)
        {
            return _guidancePrefab != null
                ? Instantiate(_guidancePrefab, worldPosition, Quaternion.identity)
                : new GameObject("LightPlacementGuidance").AddComponent<LightPlacementGuidanceView>();
        }

        private void ClearPrimaryGuidance()
        {
            if (_currentView != null)
                Destroy(_currentView.gameObject);
            _currentView = null;
            _currentSuggestion = null;
            _currentResolution = null;
        }

        private void RemoveTargetGuidance(string slot)
        {
            if (!_targetViews.TryGetValue(slot, out LightPlacementGuidanceView view))
                return;

            if (view != null)
                Destroy(view.gameObject);
            _targetViews.Remove(slot);
        }
    }
}
