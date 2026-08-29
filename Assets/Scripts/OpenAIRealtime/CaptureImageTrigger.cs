using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace OpenAIRealtime
{
    /// <summary>
    /// Triggers "capture the current frame and send it to the AI" on demand — by key
    /// press or from a UI Button (wire its OnClick to <see cref="SendNow"/>). Works
    /// with both the new Input System and the legacy Input Manager.
    /// </summary>
    public class CaptureImageTrigger : MonoBehaviour
    {
        [SerializeField] private RealtimeConversationController _controller;

        [Tooltip("Optional text sent alongside the image. Leave empty to send just the picture.")]
        [TextArea(1, 4)]
        [SerializeField] private string _prompt = "请用简体中文简要描述你在这张图片中看到的内容。";

        [Tooltip("Ask the model to reply immediately after receiving the image.")]
        [SerializeField] private bool _createResponse = true;

        [Tooltip("Also fire when this key is pressed (in addition to UI Button calls).")]
        [SerializeField] private KeyCode _key = KeyCode.Space;

        private void Awake()
        {
            if (_controller == null) _controller = GetComponent<RealtimeConversationController>();
            if (_controller == null) _controller = FindObjectOfType<RealtimeConversationController>();
        }

        private void Update()
        {
            if (WasKeyPressed()) SendNow();
        }

        /// <summary>Capture the current frame and send it. Hook a UI Button's OnClick here.</summary>
        public void SendNow()
        {
            if (_controller == null)
            {
                Debug.LogWarning("[CaptureImageTrigger] No RealtimeConversationController assigned.");
                return;
            }
            _controller.CaptureAndSendImage(string.IsNullOrEmpty(_prompt) ? null : _prompt, _createResponse);
        }

        private bool WasKeyPressed()
        {
#if ENABLE_INPUT_SYSTEM
            if (Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
                return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
            if (Input.GetKeyDown(_key))
                return true;
#endif
            return false;
        }
    }
}
