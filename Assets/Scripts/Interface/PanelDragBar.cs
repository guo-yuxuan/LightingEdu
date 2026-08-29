using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace LightingUI
{
    /// <summary>
    /// Drag handle for a follow panel. Put this on the title/drag bar Image of the panel:
    /// dragging the bar moves the whole panel and pauses its <see cref="PanelFollower"/>.
    /// Works with XRI ray interactors (via TrackedDeviceGraphicRaycaster) and with the
    /// mouse in the editor.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public class PanelDragBar : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        [Tooltip("The follower to pause while dragging. Found in parents when left empty.")]
        [SerializeField] private PanelFollower _follower;
        [Tooltip("The root transform that gets moved, normally the panel's canvas. Defaults to the follower's transform.")]
        [SerializeField] private Transform _moveTarget;
        [Tooltip("Do not start a panel drag when the ray is pressing a Button, Slider, Toggle, or other selectable control.")]
        [SerializeField] private bool _ignoreSelectableControls = true;
        [Tooltip("Optional child regions that should never start a panel drag, such as a progress bar.")]
        [SerializeField] private Transform[] _ignoredDragAreas;

        private bool _dragging;
        private float _grabDistance;
        private Vector3 _grabOffset;

        private void Awake()
        {
            if (_follower == null)
                _follower = GetComponentInParent<PanelFollower>();
            if (_moveTarget == null && _follower != null)
                _moveTarget = _follower.transform;
        }

        /// <summary>Configures a runtime-added drag surface without changing authored handles.</summary>
        public void Configure(
            PanelFollower follower,
            Transform moveTarget,
            bool ignoreSelectableControls = true,
            Transform[] ignoredDragAreas = null)
        {
            _follower = follower;
            _moveTarget = moveTarget != null
                ? moveTarget
                : (_follower != null ? _follower.transform : transform);
            _ignoreSelectableControls = ignoreSelectableControls;
            _ignoredDragAreas = ignoredDragAreas;
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (_moveTarget == null || IsInteractiveControl(eventData) ||
                !TryGetPointerRay(eventData, out Ray ray))
                return;

            // Grab point = where the pointer ray crosses the panel plane.
            var panelPlane = new Plane(transform.forward, transform.position);
            if (!panelPlane.Raycast(ray, out _grabDistance))
                return;

            _grabOffset = _moveTarget.position - ray.GetPoint(_grabDistance);
            _dragging = true;

            if (_follower != null)
                _follower.StopFollowing();
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (!_dragging || !TryGetPointerRay(eventData, out Ray ray))
                return;

            // Keep the panel at the initial grab distance along the pointer ray,
            // as if it were held at the end of the ray.
            _moveTarget.position = ray.GetPoint(_grabDistance) + _grabOffset;
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            _dragging = false;
        }

        private bool IsInteractiveControl(PointerEventData eventData)
        {
            if (!_ignoreSelectableControls || eventData == null)
                return false;

            GameObject pressed = eventData.pointerPressRaycast.gameObject;
            if (pressed == null)
                pressed = eventData.pointerCurrentRaycast.gameObject;
            if (pressed == null)
                return false;

            if (_ignoredDragAreas != null)
            {
                foreach (Transform ignoredArea in _ignoredDragAreas)
                {
                    if (ignoredArea != null &&
                        (pressed.transform == ignoredArea || pressed.transform.IsChildOf(ignoredArea)))
                        return true;
                }
            }

            Selectable selectable = pressed.GetComponentInParent<Selectable>();
            return selectable != null &&
                   (selectable.transform == transform || selectable.transform.IsChildOf(transform));
        }

        private static bool TryGetPointerRay(PointerEventData eventData, out Ray ray)
        {
            // XR ray interactors report the full ray they cast for UI events.
            if (eventData is TrackedDeviceEventData trackedEvent
                && trackedEvent.rayPoints != null
                && trackedEvent.rayPoints.Count >= 2)
            {
                Vector3 origin = trackedEvent.rayPoints[0];
                Vector3 direction = trackedEvent.rayPoints[trackedEvent.rayPoints.Count - 1] - origin;
                if (direction.sqrMagnitude > 0.000001f)
                {
                    ray = new Ray(origin, direction.normalized);
                    return true;
                }
            }

            // Mouse / simulator fallback.
            Camera eventCamera = eventData.pressEventCamera;
            if (eventCamera == null)
                eventCamera = eventData.enterEventCamera;
            if (eventCamera == null)
                eventCamera = Camera.main;

            if (eventCamera != null)
            {
                ray = eventCamera.ScreenPointToRay(eventData.position);
                return true;
            }

            ray = default;
            return false;
        }
    }
}
