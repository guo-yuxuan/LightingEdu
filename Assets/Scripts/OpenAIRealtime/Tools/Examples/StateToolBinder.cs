using OpenAIRealtime.State;
using UnityEngine;

namespace OpenAIRealtime.Tools.Examples
{
    /// <summary>
    /// Drop-in wiring: registers an <see cref="UpdateStateTool"/> (backed by a
    /// <see cref="RealtimeStateStore"/>) on the controller so the model can update
    /// your JSON variables during conversation. No code required — just assign the
    /// two references in the inspector.
    /// </summary>
    public class StateToolBinder : MonoBehaviour
    {
        [SerializeField] private RealtimeConversationController _controller;
        [SerializeField] private RealtimeStateStore _store;

        [Tooltip("Function name the model will call. Keep stable across runs.")]
        [SerializeField] private string _toolName = "update_state";

        private void Awake()
        {
            if (_controller == null) _controller = GetComponent<RealtimeConversationController>();
            if (_controller == null || _store == null)
            {
                Debug.LogError("[StateToolBinder] Assign both the controller and the state store.");
                return;
            }

            // Register before the session is configured (OnBeforeConnect fires in Connect()).
            _controller.OnBeforeConnect += () =>
                _controller.RegisterTool(new UpdateStateTool(_store, _toolName));

            _store.OnStateChanged += s => Debug.Log("[State] " + s.ToString());
        }
    }
}
