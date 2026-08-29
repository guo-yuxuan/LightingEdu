using UnityEngine;

namespace SpatialGuidance.UI
{
    /// <summary>Rotates only the spatial parameter card; its world position is unchanged.</summary>
    public sealed class WorldSpaceBillboard : MonoBehaviour
    {
        [SerializeField] private UnityEngine.Camera _viewerCamera;

        public void SetViewer(UnityEngine.Camera viewerCamera)
        {
            _viewerCamera = viewerCamera;
        }

        private void LateUpdate()
        {
            if (_viewerCamera == null)
                _viewerCamera = UnityEngine.Camera.main;
            if (_viewerCamera == null)
                return;

            Vector3 awayFromViewer = transform.position - _viewerCamera.transform.position;
            if (awayFromViewer.sqrMagnitude > 0.0001f)
                transform.rotation = Quaternion.LookRotation(awayFromViewer.normalized, Vector3.up);
        }
    }
}
