using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

namespace SpatialGuidance.Placement
{
    /// <summary>Handles cancellation input while a final AI placement is visible.</summary>
    public sealed class PlacementAdjustmentController : MonoBehaviour
    {
        private LightPlacementGuidanceManager _manager;
        private UnityEngine.XR.InputDevice _rightController;
        private UnityEngine.XR.InputDevice _leftController;
        private bool _isShowing;
        private bool _previousCancel;

        public void Configure(LightPlacementGuidanceManager manager)
        {
            _manager = manager;
        }

        public void Begin()
        {
            _isShowing = true;
            _previousCancel = false;
        }

        public void Stop()
        {
            _isShowing = false;
        }

        private void Update()
        {
            if (!_isShowing || _manager == null)
                return;

            if (!_rightController.isValid)
                _rightController = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (!_leftController.isValid)
                _leftController = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);

            Keyboard keyboard = Keyboard.current;
            bool cancel = Read(_rightController, UnityEngine.XR.CommonUsages.secondaryButton) ||
                          Read(_leftController, UnityEngine.XR.CommonUsages.primaryButton) ||
                          (keyboard != null && keyboard.escapeKey.isPressed);

            if (cancel && !_previousCancel)
                _manager.ClearGuidance();

            _previousCancel = cancel;
        }

        private static bool Read(
            UnityEngine.XR.InputDevice controller,
            InputFeatureUsage<bool> usage)
        {
            return controller.isValid &&
                   controller.TryGetFeatureValue(usage, out bool value) && value;
        }
    }
}
