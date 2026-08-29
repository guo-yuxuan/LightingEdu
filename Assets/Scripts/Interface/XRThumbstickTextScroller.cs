using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;

namespace LightingUI
{
    /// <summary>
    /// Scrolls a UGUI Text/ScrollRect with an XR controller thumbstick.
    ///
    /// It can drive an existing ScrollRect, or create a ScrollRect + masked
    /// viewport around a plain Text at runtime. The Text object itself becomes the
    /// ScrollRect content, so external references (for example the report writer)
    /// remain valid.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class XRThumbstickTextScroller : MonoBehaviour
    {
        public enum ControllerHand
        {
            Left,
            Right,
        }

        [Header("Scroll UI")]
        [Tooltip("The Text that contains the report. Required when Scroll Rect is not assigned.")]
        [SerializeField] private Text _text;
        [Tooltip("Optional existing vertical ScrollRect. Leave empty to find one around Text or create one at runtime.")]
        [SerializeField] private ScrollRect _scrollRect;
        [Tooltip("When no ScrollRect exists, wrap the assigned Text in a masked ScrollRect at runtime.")]
        [SerializeField] private bool _createScrollRectIfMissing = true;
        [Tooltip("Horizontal padding applied when the Text is wrapped automatically.")]
        [Min(0f)] [SerializeField] private float _horizontalPadding = 12f;

        [Header("XR Thumbstick")]
        [SerializeField] private ControllerHand _hand = ControllerHand.Right;
        [Range(0f, 0.95f)] [SerializeField] private float _deadZone = 0.18f;
        [Tooltip("Visible text movement in UI pixels per second at full stick deflection.")]
        [Min(1f)] [SerializeField] private float _scrollSpeedPixelsPerSecond = 420f;
        [Tooltip("Enable if the desired stick direction is opposite to the default behavior.")]
        [SerializeField] private bool _invertVertical;
        [Tooltip("Ignore thumbstick input while the ScrollRect is not active and visible.")]
        [SerializeField] private bool _onlyWhenVisible = true;

        [Header("Behavior")]
        [SerializeField] private bool _scrollToTopOnEnable = true;
        [SerializeField] private bool _disableScrollRectInertiaWhileUsingStick = true;
        [SerializeField] private bool _verboseLogging;

        private InputDevice _controller;
        private bool _uiReady;
        private bool _scrollToTopPending;

        public ScrollRect ScrollRect => _scrollRect;
        public Text ContentText => _text;

        private void Awake()
        {
            EnsureScrollUi();
        }

        private void OnEnable()
        {
            EnsureScrollUi();
            _scrollToTopPending = _scrollToTopOnEnable;
        }

        private void Update()
        {
            if (!EnsureScrollUi() || !CanReceiveInput()) return;

            InputDevice controller = GetController();
            if (!controller.isValid ||
                !controller.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 axis))
                return;

            float vertical = ApplyDeadZone(axis.y);
            if (Mathf.Approximately(vertical, 0f)) return;
            if (_invertVertical) vertical = -vertical;

            ScrollByPixels(vertical * Mathf.Max(1f, _scrollSpeedPixelsPerSecond) * Time.unscaledDeltaTime);
        }

        private void LateUpdate()
        {
            if (!_scrollToTopPending || !EnsureScrollUi()) return;

            // ContentSizeFitter updates after activation. Waiting until LateUpdate
            // ensures the report's final preferred height is known before scrolling.
            RefreshLayout();
            ScrollToTop();
            _scrollToTopPending = false;
        }

        [ContextMenu("刷新滚动布局")]
        public void RefreshLayout()
        {
            if (!EnsureScrollUi()) return;
            Canvas.ForceUpdateCanvases();
            if (_scrollRect.content != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(_scrollRect.content);
            Canvas.ForceUpdateCanvases();
        }

        [ContextMenu("滚动到顶部")]
        public void ScrollToTop()
        {
            if (!EnsureScrollUi()) return;
            _scrollRect.StopMovement();
            _scrollRect.verticalNormalizedPosition = 1f;
        }

        [ContextMenu("滚动到底部")]
        public void ScrollToBottom()
        {
            if (!EnsureScrollUi()) return;
            _scrollRect.StopMovement();
            _scrollRect.verticalNormalizedPosition = 0f;
        }

        private void ScrollByPixels(float upwardPixels)
        {
            RectTransform content = _scrollRect.content;
            RectTransform viewport = _scrollRect.viewport != null
                ? _scrollRect.viewport
                : _scrollRect.transform as RectTransform;
            if (content == null || viewport == null) return;

            float overflow = Mathf.Max(0f, content.rect.height - viewport.rect.height);
            if (overflow <= 0.5f)
            {
                _scrollRect.verticalNormalizedPosition = 1f;
                return;
            }

            if (_disableScrollRectInertiaWhileUsingStick)
                _scrollRect.StopMovement();

            float normalizedDelta = upwardPixels / overflow;
            _scrollRect.verticalNormalizedPosition = Mathf.Clamp01(
                _scrollRect.verticalNormalizedPosition + normalizedDelta);
        }

        private bool EnsureScrollUi()
        {
            if (_uiReady && _scrollRect != null && _scrollRect.content != null)
                return true;

            if (_text == null)
                _text = GetComponentInChildren<Text>(true);

            if (_scrollRect == null && _text != null)
                _scrollRect = _text.GetComponentInParent<ScrollRect>(true);
            if (_scrollRect == null)
                _scrollRect = GetComponentInChildren<ScrollRect>(true);

            if (_scrollRect == null && _createScrollRectIfMissing && _text != null)
                _scrollRect = CreateScrollRectAroundText(_text);

            if (_scrollRect == null || _scrollRect.content == null)
            {
                if (_verboseLogging)
                    Debug.LogWarning("[XRTextScroll] Assign a Text/ScrollRect, or enable Create Scroll Rect If Missing.", this);
                return false;
            }

            _scrollRect.horizontal = false;
            _scrollRect.vertical = true;
            _scrollRect.movementType = ScrollRect.MovementType.Clamped;
            _uiReady = true;
            return true;
        }

        private ScrollRect CreateScrollRectAroundText(Text text)
        {
            RectTransform textRect = text != null ? text.rectTransform : null;
            RectTransform originalParent = textRect != null ? textRect.parent as RectTransform : null;
            if (textRect == null || originalParent == null)
            {
                Debug.LogWarning("[XRTextScroll] Text must be under a RectTransform before it can be wrapped.", this);
                return null;
            }

            int siblingIndex = textRect.GetSiblingIndex();
            var scrollObject = new GameObject(
                text.gameObject.name + " Scroll View",
                typeof(RectTransform),
                typeof(ScrollRect));
            scrollObject.layer = text.gameObject.layer;
            RectTransform scrollRectTransform = scrollObject.GetComponent<RectTransform>();
            scrollRectTransform.SetParent(originalParent, false);
            scrollRectTransform.SetSiblingIndex(siblingIndex);
            CopyRectTransform(textRect, scrollRectTransform);

            var viewportObject = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            viewportObject.layer = text.gameObject.layer;
            RectTransform viewport = viewportObject.GetComponent<RectTransform>();
            viewport.SetParent(scrollRectTransform, false);
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.pivot = new Vector2(0.5f, 0.5f);
            viewport.offsetMin = Vector2.zero;
            viewport.offsetMax = Vector2.zero;

            textRect.SetParent(viewport, false);
            textRect.anchorMin = new Vector2(0f, 1f);
            textRect.anchorMax = new Vector2(1f, 1f);
            textRect.pivot = new Vector2(0.5f, 1f);
            textRect.anchoredPosition = Vector2.zero;
            textRect.sizeDelta = new Vector2(-2f * Mathf.Max(0f, _horizontalPadding), 0f);
            textRect.localRotation = Quaternion.identity;
            textRect.localScale = Vector3.one;

            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;

            ContentSizeFitter fitter = text.GetComponent<ContentSizeFitter>();
            if (fitter == null) fitter = text.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            ScrollRect scroll = scrollObject.GetComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = textRect;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.inertia = true;
            scroll.scrollSensitivity = 30f;

            if (_verboseLogging)
                Debug.Log($"[XRTextScroll] Created a runtime ScrollRect around '{text.name}'.", this);
            return scroll;
        }

        private bool CanReceiveInput()
        {
            if (!_onlyWhenVisible) return true;
            return _scrollRect != null &&
                   _scrollRect.isActiveAndEnabled &&
                   _scrollRect.gameObject.activeInHierarchy;
        }

        private InputDevice GetController()
        {
            if (_controller.isValid) return _controller;
            XRNode node = _hand == ControllerHand.Left ? XRNode.LeftHand : XRNode.RightHand;
            _controller = InputDevices.GetDeviceAtXRNode(node);
            return _controller;
        }

        private float ApplyDeadZone(float value)
        {
            float absolute = Mathf.Abs(value);
            float deadZone = Mathf.Clamp(_deadZone, 0f, 0.95f);
            if (absolute <= deadZone) return 0f;
            float remapped = Mathf.InverseLerp(deadZone, 1f, absolute);
            return Mathf.Sign(value) * remapped;
        }

        private static void CopyRectTransform(RectTransform source, RectTransform destination)
        {
            destination.anchorMin = source.anchorMin;
            destination.anchorMax = source.anchorMax;
            destination.pivot = source.pivot;
            destination.anchoredPosition3D = source.anchoredPosition3D;
            destination.sizeDelta = source.sizeDelta;
            destination.localRotation = source.localRotation;
            destination.localScale = source.localScale;
        }

        private void OnValidate()
        {
            _deadZone = Mathf.Clamp(_deadZone, 0f, 0.95f);
            _scrollSpeedPixelsPerSecond = Mathf.Max(1f, _scrollSpeedPixelsPerSecond);
            _horizontalPadding = Mathf.Max(0f, _horizontalPadding);
            _uiReady = false;
        }
    }
}
