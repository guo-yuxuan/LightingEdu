using UnityEngine;
using UnityEngine.UI;

namespace OpenAIRealtime.Vision
{
    /// <summary>
    /// Shows captured camera frames on screen while testing in the Editor. Add this component
    /// to any GameObject and press Play — it auto-creates a fullscreen UI RawImage and
    /// displays the latest explicit capture by default. Live preview can be enabled
    /// for debugging, but it will start the camera source as soon as the app opens.
    ///
    /// If live preview is enabled, it can also show the provider's active source
    /// texture, or open its own webcam when no provider is assigned.
    /// </summary>
    public class WebCamPreview : MonoBehaviour
    {
        [Tooltip("Optional provider used for live preview. Captured still frames can also be received globally from any provider.")]
        [SerializeField] private ImageInputProvider _provider;

        [Tooltip("RawImage to draw on. Leave empty to auto-create a fullscreen overlay.")]
        [SerializeField] private RawImage _target;

        [Tooltip("Show the live provider texture. Leave off if this RawImage should only update after an explicit capture.")]
        [SerializeField] private bool _showLivePreview = false;

        [Tooltip("Update this RawImage when any ImageInputProvider captures a still frame.")]
        [SerializeField] private bool _showCapturedFramesFromAnyProvider = true;

        [Tooltip("Webcam device name for standalone mode (empty = default camera).")]
        [SerializeField] private string _deviceName = "";

        [Tooltip("Show as a small corner preview instead of fullscreen (auto-created UI only).")]
        [SerializeField] private bool _cornerPreview = false;

        private WebCamTexture _ownTexture;
        private AspectRatioFitter _fitter;

        private void OnEnable()
        {
            if (_showCapturedFramesFromAnyProvider)
                ImageInputProvider.AnyStillFrameCaptured += HandleStillFrameCaptured;
            else if (_provider != null)
                _provider.OnStillFrameCaptured += HandleStillFrameCaptured;
        }

        private void OnDisable()
        {
            if (_showCapturedFramesFromAnyProvider)
                ImageInputProvider.AnyStillFrameCaptured -= HandleStillFrameCaptured;
            else if (_provider != null)
                _provider.OnStillFrameCaptured -= HandleStillFrameCaptured;

            if (_ownTexture != null && _ownTexture.isPlaying)
                _ownTexture.Stop();
        }

        private void Start()
        {
            if (_target == null)
                CreateUI();
            else
                _fitter = _target.GetComponent<AspectRatioFitter>();

            if (_provider != null && _provider.LastCapturedTexture != null)
                ShowTexture(_provider.LastCapturedTexture);
        }

        private void Update()
        {
            if (!_showLivePreview) return;

            var texture = GetPreviewTexture();
            if (texture == null || texture.width <= 16 || texture.height <= 16) return; // not ready yet

            ShowTexture(texture);
        }

        private void HandleStillFrameCaptured(Texture2D texture)
        {
            ShowTexture(texture);
        }

        private void ShowTexture(Texture texture)
        {
            if (texture == null || _target == null) return;

            if (_target.texture != texture) _target.texture = texture;

            if (_fitter != null && texture.height > 0)
                _fitter.aspectRatio = (float)texture.width / texture.height;

            if (texture is WebCamTexture cam)
            {
                // WebCamTexture often needs rotation + a vertical flip to display upright.
                _target.rectTransform.localEulerAngles = new Vector3(0, 0, -cam.videoRotationAngle);
                float mirrorY = cam.videoVerticallyMirrored ? -1f : 1f;
                _target.rectTransform.localScale = new Vector3(1f, mirrorY, 1f);
            }
            else
            {
                _target.rectTransform.localEulerAngles = Vector3.zero;
                _target.rectTransform.localScale = Vector3.one;
            }
        }

        private Texture GetPreviewTexture()
        {
            if (_provider != null)
            {
                _provider.StartCurrentSource();          // safe if already running
                return _provider.ActivePreviewTexture;
            }

            if (_ownTexture == null)
            {
                _ownTexture = string.IsNullOrEmpty(_deviceName)
                    ? new WebCamTexture()
                    : new WebCamTexture(_deviceName);
                _ownTexture.Play();
            }
            return _ownTexture;
        }

        private void CreateUI()
        {
#if !UNITY_EDITOR
            // Screen-space overlay canvases do not render inside a VR headset;
            // attach the preview to the world-space canvas so it is visible on device.
            Canvas worldCanvas = FindWorldSpaceCanvas();
            if (worldCanvas != null)
            {
                CreateWorldCanvasPreview(worldCanvas);
                return;
            }
#endif
            var canvasGo = new GameObject("WebCamPreviewCanvas");
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = -100; // behind other UI by default
            canvasGo.AddComponent<CanvasScaler>();
            canvasGo.AddComponent<GraphicRaycaster>();

            var imgGo = new GameObject("WebCamRawImage");
            imgGo.transform.SetParent(canvasGo.transform, false);
            _target = imgGo.AddComponent<RawImage>();
            _fitter = imgGo.AddComponent<AspectRatioFitter>();

            var rt = _target.rectTransform;
            if (_cornerPreview)
            {
                // Fixed-width corner box; the fitter derives the height from the aspect ratio.
                _fitter.aspectMode = AspectRatioFitter.AspectMode.WidthControlsHeight;
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1f, 0f); // bottom-right
                rt.anchoredPosition = new Vector2(-20f, 20f);
                rt.sizeDelta = new Vector2(320f, 240f);
            }
            else
            {
                // Centered + FitInParent letterboxes the feed to fill the screen without distortion.
                _fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(Screen.width, Screen.height);
            }
        }

#if !UNITY_EDITOR
        private static Canvas FindWorldSpaceCanvas()
        {
            foreach (Canvas canvas in FindObjectsOfType<Canvas>())
            {
                if (canvas.isRootCanvas && canvas.renderMode == RenderMode.WorldSpace)
                    return canvas;
            }
            return null;
        }

        private void CreateWorldCanvasPreview(Canvas canvas)
        {
            var canvasRect = (RectTransform)canvas.transform;
            var imgGo = new GameObject("WebCamRawImage", typeof(RectTransform));
            imgGo.layer = canvas.gameObject.layer;
            imgGo.transform.SetParent(canvas.transform, false);

            _target = imgGo.AddComponent<RawImage>();
            _target.raycastTarget = false;
            _fitter = imgGo.AddComponent<AspectRatioFitter>();
            _fitter.aspectMode = AspectRatioFitter.AspectMode.WidthControlsHeight;

            // Bottom-right corner box, sized relative to the canvas.
            var rt = _target.rectTransform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1f, 0f);
            float width = canvasRect.rect.width * 0.25f;
            rt.sizeDelta = new Vector2(width, width * 0.75f);
            rt.anchoredPosition = new Vector2(-width * 0.05f, width * 0.05f);
        }
#endif

        private void OnDestroy()
        {
            if (_ownTexture != null) _ownTexture.Stop();
        }
    }
}
