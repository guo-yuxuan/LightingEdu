using SpatialGuidance.Models;
using SpatialGuidance.Placement;
using UnityEngine;

namespace SpatialGuidance.Debugging
{
    /// <summary>Inspector-driven calibration input for Quest and Editor device tests.</summary>
    public sealed class LightPlacementDebugPanel : MonoBehaviour
    {
        [SerializeField] private LightPlacementGuidanceManager _manager;
        [SerializeField, Range(0f, 1f)] private float _imageX = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _imageY = 0.5f;
        [SerializeField, Range(0.3f, 8f)] private float _distanceMeters = 2f;
        [SerializeField] private PlacementDepthMode _depthMode = PlacementDepthMode.FreeSpace;
        [SerializeField, Range(-2f, 2f)] private float _surfaceOffsetMeters;

        [ContextMenu("根据最新拍摄显示测试位置")]
        public void ShowLatestCaptureTest()
        {
            if (_manager == null)
                _manager = FindAnyObjectByType<LightPlacementGuidanceManager>();
            if (_manager == null || string.IsNullOrEmpty(_manager.LatestCaptureId))
            {
                Debug.LogWarning("[SpatialGuidanceDebug] Capture a Realtime passthrough image first.");
                return;
            }

            _manager.ShowSuggestion(new LightPlacementSuggestion
            {
                CaptureId = _manager.LatestCaptureId,
                ImageX = _imageX,
                ImageY = _imageY,
                DepthMode = _depthMode,
                HasDistance = true,
                DistanceMeters = _distanceMeters,
                SurfaceOffsetMeters = _surfaceOffsetMeters,
                LampType = "小型 LED 聚光灯（调试）",
                ColorTemperatureKelvin = 4300,
                BrightnessPercent = 35f,
                ColorHex = "#FFD8B0",
                Instruction = "朝向主体面部，略高于视线",
                Confidence = 0.5f,
            });
        }

        [ContextMenu("清除测试位置")]
        public void ClearTestPlacement()
        {
            _manager?.ClearGuidance();
        }
    }
}
