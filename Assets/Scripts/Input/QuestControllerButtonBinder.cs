using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.XR;

namespace Controls
{
    /// <summary>
    /// Polls the physical buttons on both Quest Touch controllers and exposes
    /// click / long-press UnityEvents per button, so app actions (capture a photo,
    /// push-to-talk, ...) can be bound in the inspector without any Input Actions
    /// asset and without touching the XRI interaction setup.
    ///
    /// Button naming on Quest:
    ///   PrimaryButton   = A (right controller) / X (left controller)
    ///   SecondaryButton = B (right controller) / Y (left controller)
    ///   MenuButton      = the ☰ button (left controller only; the Meta button on
    ///                     the right controller is reserved by the OS)
    ///
    /// Event semantics per binding:
    ///   OnPressed          - the moment the button goes down
    ///   OnClick            - released before Long Press Seconds (a normal click)
    ///   OnLongPressStarted - held for Long Press Seconds (fires once per hold)
    ///   OnLongPressEnded   - released after a long press
    ///   OnReleased         - every release, after OnClick / OnLongPressEnded
    ///
    /// Push-to-talk example: bind OnPressed -> BeginPushToTalk and
    /// OnReleased -> EndPushToTalk on the same binding. Use the long-press events
    /// only when an action should wait for the threshold before it starts.
    /// </summary>
    public class QuestControllerButtonBinder : MonoBehaviour
    {
        public enum Hand { Left, Right }

        public enum Button
        {
            PrimaryButton,    // A (right) / X (left)
            SecondaryButton,  // B (right) / Y (left)
            Trigger,          // index trigger (also used by XRI for UI clicks)
            Grip,             // side grip (also used by XRI for grabbing)
            ThumbstickClick,  // pressing the thumbstick in
            MenuButton,       // left controller ☰ button
        }

        [Serializable] public class ButtonBinding
        {
            [Tooltip("Optional label shown in logs; purely descriptive.")]
            public string name = "";
            public Hand hand = Hand.Right;
            public Button button = Button.PrimaryButton;

            [Tooltip("Hold time in seconds before the press counts as a long press instead of a click.")]
            [Min(0.05f)] public float longPressSeconds = 0.5f;

            [Tooltip("Fired the moment the button goes down.")]
            public UnityEvent OnPressed;
            [Tooltip("Fired when the button is released before the long-press time (a normal click).")]
            public UnityEvent OnClick;
            [Tooltip("Fired once when the button has been held for Long Press Seconds (e.g. start push-to-talk).")]
            public UnityEvent OnLongPressStarted;
            [Tooltip("Fired when the button is released after a long press (e.g. end push-to-talk).")]
            public UnityEvent OnLongPressEnded;
            [Tooltip("Fired on every release, after OnClick or OnLongPressEnded.")]
            public UnityEvent OnReleased;

            [NonSerialized] public bool IsPressed;
            [NonSerialized] public bool LongPressFired;
            [NonSerialized] public float PressStartTime;

            public string Description =>
                string.IsNullOrEmpty(name) ? $"{hand} {button}" : $"{name} ({hand} {button})";
        }

        [SerializeField] private List<ButtonBinding> _bindings = new List<ButtonBinding>();
        [Tooltip("Log every fired event to the console; useful while wiring things up.")]
        [SerializeField] private bool _logEvents = false;

        private InputDevice _leftController;
        private InputDevice _rightController;

        public IReadOnlyList<ButtonBinding> Bindings => _bindings;

        /// <summary>Returns the first inspector binding for this button, or null.</summary>
        public ButtonBinding GetBinding(Hand hand, Button button) =>
            _bindings.Find(b => b.hand == hand && b.button == button);

        /// <summary>Adds a binding from code and returns it for event subscription.</summary>
        public ButtonBinding AddBinding(Hand hand, Button button, float longPressSeconds = 0.5f)
        {
            var binding = new ButtonBinding
            {
                hand = hand,
                button = button,
                longPressSeconds = longPressSeconds,
                OnPressed = new UnityEvent(),
                OnClick = new UnityEvent(),
                OnLongPressStarted = new UnityEvent(),
                OnLongPressEnded = new UnityEvent(),
                OnReleased = new UnityEvent(),
            };
            _bindings.Add(binding);
            return binding;
        }

        private void Update()
        {
            for (int i = 0; i < _bindings.Count; i++)
                UpdateBinding(_bindings[i]);
        }

        private void OnDisable()
        {
            // Release everything so a long press (e.g. push-to-talk) is never left stuck.
            foreach (var binding in _bindings)
                if (binding.IsPressed)
                    HandleRelease(binding);
        }

        private void UpdateBinding(ButtonBinding binding)
        {
            // A lost/sleeping controller reads as released, which also ends long presses.
            bool pressed = TryReadPressed(binding, out bool value) && value;

            if (pressed && !binding.IsPressed)
            {
                binding.IsPressed = true;
                binding.LongPressFired = false;
                binding.PressStartTime = Time.unscaledTime;
                Fire(binding, binding.OnPressed, "pressed");
            }
            else if (pressed && !binding.LongPressFired &&
                     Time.unscaledTime - binding.PressStartTime >= EffectiveLongPressSeconds(binding))
            {
                binding.LongPressFired = true;
                Fire(binding, binding.OnLongPressStarted, "long press started");
            }
            else if (!pressed && binding.IsPressed)
            {
                HandleRelease(binding);
            }
        }

        private void HandleRelease(ButtonBinding binding)
        {
            binding.IsPressed = false;
            if (binding.LongPressFired)
            {
                binding.LongPressFired = false;
                Fire(binding, binding.OnLongPressEnded, "long press ended");
            }
            else
            {
                Fire(binding, binding.OnClick, "click");
            }
            Fire(binding, binding.OnReleased, "released");
        }

        private static float EffectiveLongPressSeconds(ButtonBinding binding)
        {
            // Bindings added via the inspector's "+" button start with all fields
            // zeroed (Unity does not apply field initializers to new list elements).
            // A 0s threshold would turn every press into an instant long press and
            // OnClick would never fire, so fall back to a sane default.
            return binding.longPressSeconds > 0.01f ? binding.longPressSeconds : 0.5f;
        }

        private bool TryReadPressed(ButtonBinding binding, out bool pressed)
        {
            pressed = false;
            InputDevice device = GetController(binding.hand);
            return device.isValid && device.TryGetFeatureValue(UsageFor(binding.button), out pressed);
        }

        private InputDevice GetController(Hand hand)
        {
            if (hand == Hand.Left)
            {
                if (!_leftController.isValid)
                    _leftController = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
                return _leftController;
            }

            if (!_rightController.isValid)
                _rightController = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            return _rightController;
        }

        private static InputFeatureUsage<bool> UsageFor(Button button)
        {
            switch (button)
            {
                case Button.SecondaryButton: return CommonUsages.secondaryButton;
                case Button.Trigger: return CommonUsages.triggerButton;
                case Button.Grip: return CommonUsages.gripButton;
                case Button.ThumbstickClick: return CommonUsages.primary2DAxisClick;
                case Button.MenuButton: return CommonUsages.menuButton;
                default: return CommonUsages.primaryButton;
            }
        }

        private void Fire(ButtonBinding binding, UnityEvent evt, string phase)
        {
            if (_logEvents)
                Debug.Log($"[QuestButtons] {binding.Description}: {phase}");
            evt?.Invoke();
        }
    }
}
