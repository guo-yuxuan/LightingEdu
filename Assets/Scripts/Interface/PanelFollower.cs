using UnityEngine;

namespace LightingUI
{
    /// <summary>
    /// Keeps a world-space canvas panel anchored to the user's view (left/right/top/bottom)
    /// with optional billboarding, using a lazy-follow deadzone for comfort.
    /// Following pauses when the panel is dragged manually (see <see cref="PanelDragBar"/>)
    /// and resumes via <see cref="ResumeFollowing"/>, e.g. hooked to a button.
    /// </summary>
    public class PanelFollower : MonoBehaviour
    {
        public enum FollowAnchor
        {
            Left,
            Right,
            Top,
            Bottom
        }

        public enum AnchorFrame
        {
            /// <summary>Anchor directions are captured once when following (re)starts and stay fixed in the world; the panel follows the user's position only.</summary>
            World,
            /// <summary>Anchor directions turn with the user's head, keeping the panel in view at their left/right/top/bottom (gaze tag-along).</summary>
            UserYaw
        }

        [Header("Target")]
        [Tooltip("The transform the panel follows, normally the main camera (user's head). Uses Camera.main when left empty.")]
        [SerializeField] private Transform _head;

        [Header("Position")]
        [Tooltip("World: anchor directions are captured when following (re)starts and stay fixed, so the panel follows the user's position but ignores head rotation. UserYaw: the anchor swings around as the user turns so the panel always stays in view.")]
        [SerializeField] private AnchorFrame _anchorFrame = AnchorFrame.World;
        [Tooltip("Which side of the user the panel is anchored to.")]
        [SerializeField] private FollowAnchor _anchor = FollowAnchor.Left;
        [Tooltip("Distance in metres from the head to the panel.")]
        [SerializeField, Min(0.1f)] private float _distance = 1.0f;
        [Tooltip("How far the panel sits from the view centre, in metres. Sideways for Left/Right, vertical for Top/Bottom.")]
        [SerializeField] private float _anchorOffset = 0.4f;
        [Tooltip("Extra offset for fine tuning, in head-relative space (X = right, Y = up, Z = forward).")]
        [SerializeField] private Vector3 _additionalOffset = Vector3.zero;

        [Header("Orientation")]
        [Tooltip("Rotate the panel every frame so it faces the user, even while position following is paused.")]
        [SerializeField] private bool _faceUser = true;
        [Tooltip("Keep the panel perfectly vertical instead of tilting toward the user's eye height.")]
        [SerializeField] private bool _keepUpright;

        [Header("Movement")]
        [Tooltip("The panel starts moving once its anchor point has drifted this many metres away (lazy follow). 0 = follow continuously.")]
        [SerializeField, Min(0f)] private float _activationDistance = 0.35f;
        [Tooltip("Approximate time in seconds for the panel to catch up with its anchor point.")]
        [SerializeField, Min(0.01f)] private float _positionSmoothTime = 0.3f;
        [Tooltip("How quickly the panel turns toward its target orientation.")]
        [SerializeField, Min(0f)] private float _rotationSpeed = 6f;
        [Tooltip("Place the panel at its anchor position immediately when the scene starts.")]
        [SerializeField] private bool _snapOnStart = true;
        [Tooltip("When ResumeFollowing() is called, teleport back instantly instead of gliding.")]
        [SerializeField] private bool _instantResume;
        [Tooltip("Stop following automatically when something else moves the panel — an XR grab, a UI drag, or another script. Call ResumeFollowing() to bring it back.")]
        [SerializeField] private bool _pauseWhenMovedExternally = true;

        private const float RestDistance = 0.01f;
        private const float ExternalMoveTolerance = 0.001f;

        private bool _isFollowing = true;
        private bool _isMoving;
        private bool _pendingStartSnap;
        private bool _warnedNoHead;
        private bool _hasWorldFrame;
        private Quaternion _worldFrame = Quaternion.identity;
        private bool _hasLastAppliedPosition;
        private Vector3 _lastAppliedPosition;
        private Vector3 _velocity;

        /// <summary>Whether the panel is currently following the user.</summary>
        public bool IsFollowing => _isFollowing;

        /// <summary>Anchor side, changeable at runtime.</summary>
        public FollowAnchor Anchor
        {
            get => _anchor;
            set => _anchor = value;
        }

        /// <summary>How the anchor directions are derived. Switching modes re-captures the world frame.</summary>
        public AnchorFrame AnchorFrameMode
        {
            get => _anchorFrame;
            set
            {
                _anchorFrame = value;
                _hasWorldFrame = false;
            }
        }

        /// <summary>Whether the panel billboards toward the user.</summary>
        public bool FaceUser
        {
            get => _faceUser;
            set => _faceUser = value;
        }

        private void Start()
        {
            _pendingStartSnap = _snapOnStart;
        }

        private void OnEnable()
        {
            // Forgive any repositioning that happened while the panel was inactive.
            _hasLastAppliedPosition = false;
        }

        private void LateUpdate()
        {
            if (!TryGetHead(out Transform head))
                return;

            if (_pendingStartSnap)
            {
                _pendingStartSnap = false;
                SnapToAnchor();
                return;
            }

            DetectExternalMove();

            if (_isFollowing)
                FollowPosition(head);

            UpdateRotation(head);

            _lastAppliedPosition = transform.position;
            _hasLastAppliedPosition = true;
        }

        /// <summary>
        /// If another system moved the panel since our last update — an XR grab,
        /// a UI drag, another script — treat it as a manual drag and stop following.
        /// </summary>
        private void DetectExternalMove()
        {
            if (!_pauseWhenMovedExternally || !_isFollowing || !_hasLastAppliedPosition)
                return;

            if ((transform.position - _lastAppliedPosition).sqrMagnitude >
                ExternalMoveTolerance * ExternalMoveTolerance)
            {
                StopFollowing();
            }
        }

        /// <summary>
        /// Stops following, e.g. because the user dragged the panel somewhere.
        /// The panel stays where it is; billboarding continues if Face User is enabled.
        /// </summary>
        public void StopFollowing()
        {
            _isFollowing = false;
            _isMoving = false;
            _velocity = Vector3.zero;
        }

        /// <summary>
        /// Resumes following and brings the panel back to its anchor position.
        /// Hook this to a button. Glides smoothly unless Instant Resume is enabled.
        /// </summary>
        public void ResumeFollowing()
        {
            _isFollowing = true;
            _hasWorldFrame = false; // re-capture the sides around wherever the user faces now
            if (_instantResume)
                SnapToAnchor();
            else
                _isMoving = true;
        }

        /// <summary>Instantly places the panel at its anchor position and orientation.</summary>
        public void SnapToAnchor()
        {
            if (!TryGetHead(out Transform head))
                return;

            _hasWorldFrame = false; // re-capture the sides around wherever the user faces now
            Vector3 position = ComputeAnchorPosition(head);
            transform.SetPositionAndRotation(position, ComputeTargetRotation(head, position));
            _velocity = Vector3.zero;
            _isMoving = false;
            _lastAppliedPosition = transform.position;
            _hasLastAppliedPosition = true;
        }

        private void FollowPosition(Transform head)
        {
            Vector3 target = ComputeAnchorPosition(head);
            float distanceToTarget = Vector3.Distance(transform.position, target);

            if (!_isMoving && distanceToTarget > Mathf.Max(_activationDistance, RestDistance))
                _isMoving = true;

            if (!_isMoving)
                return;

            transform.position = Vector3.SmoothDamp(transform.position, target, ref _velocity, _positionSmoothTime);

            if (distanceToTarget <= RestDistance)
            {
                _isMoving = false;
                _velocity = Vector3.zero;
            }
        }

        private void UpdateRotation(Transform head)
        {
            // Without billboarding the panel only re-orients while it is being repositioned,
            // so a parked or dragged panel keeps whatever orientation it was left with.
            if (!_faceUser && (!_isFollowing || !_isMoving))
                return;

            Quaternion target = ComputeTargetRotation(head, transform.position);
            float t = 1f - Mathf.Exp(-_rotationSpeed * Time.deltaTime);
            transform.rotation = Quaternion.Slerp(transform.rotation, target, t);
        }

        private Quaternion ComputeTargetRotation(Transform head, Vector3 panelPosition)
        {
            if (_faceUser)
            {
                // Canvas forward must point away from the viewer for the UI to face them.
                Vector3 toPanel = panelPosition - head.position;
                if (_keepUpright)
                    toPanel.y = 0f;
                if (toPanel.sqrMagnitude > 0.0001f)
                    return Quaternion.LookRotation(toPanel.normalized, Vector3.up);
            }

            return GetAnchorFrame(head);
        }

        private Vector3 ComputeAnchorPosition(Transform head)
        {
            Quaternion frame = GetAnchorFrame(head);

            Vector3 offsetDirection;
            switch (_anchor)
            {
                case FollowAnchor.Left:
                    offsetDirection = frame * Vector3.left;
                    break;
                case FollowAnchor.Right:
                    offsetDirection = frame * Vector3.right;
                    break;
                case FollowAnchor.Top:
                    offsetDirection = Vector3.up;
                    break;
                case FollowAnchor.Bottom:
                    offsetDirection = Vector3.down;
                    break;
                default:
                    offsetDirection = Vector3.zero;
                    break;
            }

            return head.position
                   + frame * Vector3.forward * _distance
                   + offsetDirection * _anchorOffset
                   + frame * _additionalOffset;
        }

        private Quaternion GetAnchorFrame(Transform head)
        {
            if (_anchorFrame == AnchorFrame.UserYaw)
                return Quaternion.LookRotation(GetYawForward(head), Vector3.up);

            // World mode: capture the user's facing direction once and keep using it,
            // so the panel keeps its side relative to the user instead of chasing their gaze.
            if (!_hasWorldFrame)
            {
                _worldFrame = Quaternion.LookRotation(GetYawForward(head), Vector3.up);
                _hasWorldFrame = true;
            }

            return _worldFrame;
        }

        private static Vector3 GetYawForward(Transform head)
        {
            Vector3 forward = head.forward;
            forward.y = 0f;

            if (forward.sqrMagnitude < 0.0001f)
            {
                // Looking straight up or down: derive the facing direction from head.up instead.
                forward = head.forward.y >= 0f ? -head.up : head.up;
                forward.y = 0f;
                if (forward.sqrMagnitude < 0.0001f)
                    forward = Vector3.forward;
            }

            return forward.normalized;
        }

        private bool TryGetHead(out Transform head)
        {
            if (_head != null && _head.IsChildOf(transform))
            {
                // Following a target that moves with the panel can never produce motion.
                Debug.LogError(
                    $"[PanelFollower] '{name}': Head is set to the panel itself (or one of its children). " +
                    "Assign the user's camera instead. Falling back to Camera.main.", this);
                _head = null;
            }

            if (_head == null)
            {
                Camera mainCamera = Camera.main;
                if (mainCamera != null)
                {
                    _head = mainCamera.transform;
                }
                else if (!_warnedNoHead)
                {
                    _warnedNoHead = true;
                    Debug.LogWarning(
                        $"[PanelFollower] '{name}': No Head assigned and no camera tagged MainCamera found. " +
                        "The panel will not follow until one is available.", this);
                }
            }

            head = _head;
            return head != null;
        }
    }
}
