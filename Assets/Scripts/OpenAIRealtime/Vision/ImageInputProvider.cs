using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace OpenAIRealtime.Vision
{
    public enum ImageSource
    {
        /// <summary>Render a Unity Camera to a texture (in-scene "vision").</summary>
        Camera,
        /// <summary>Capture from a physical webcam via WebCamTexture.</summary>
        WebCam,
        /// <summary>Capture whatever is assigned to <see cref="ExternalTexture"/>.</summary>
        ExternalTexture,
        /// <summary>Capture Quest passthrough camera frames from MRUK's PassthroughCameraAccess.</summary>
        PassthroughCameraAccess,
    }

    /// <summary>
    /// Produces JPEG frames for the Realtime API's image input. Supports scene camera,
    /// WebCamTexture, MRUK PassthroughCameraAccess, or any Texture you assign.
    ///
    /// Frames are downscaled to <see cref="_maxDimension"/> to keep payloads small;
    /// the Realtime API does not need full-res images for visual grounding.
    /// </summary>
    public class ImageInputProvider : MonoBehaviour
    {
        [Header("Source")]
        [SerializeField] private ImageSource _source = ImageSource.Camera;
        [SerializeField] private Camera _camera;
        [SerializeField] private Texture _externalTexture;
        [SerializeField] private string _webCamDeviceName = "";
        [Tooltip("Resolution to request from the webcam. Quest passthrough cameras stream 1280x960; " +
                 "requesting an unsupported size can open a camera that never delivers frames (black image).")]
        [SerializeField] private int _requestedWebCamWidth = 1280;
        [SerializeField] private int _requestedWebCamHeight = 960;
        [Tooltip("Optional MRUK PassthroughCameraAccess component. This is typed as MonoBehaviour so the project still compiles before MRUK is imported.")]
        [SerializeField] private MonoBehaviour _passthroughCameraAccess;

        [Header("Encoding")]
        [Tooltip("Longest edge of the captured image, in pixels. Frame is scaled to fit.")]
        [SerializeField] private int _maxDimension = 768;
        [Range(1, 100)]
        [SerializeField] private int _jpegQuality = 75;

        [Header("Streaming (optional)")]
        [Tooltip("If > 0, automatically emit frames at this interval (seconds).")]
        [SerializeField] private float _autoStreamInterval = 0f;

        [Header("Diagnostics")]
        [Tooltip("Log one concise line for each explicit still capture.")]
        [SerializeField] private bool _logCaptureStatus = true;
        [Tooltip("Write the last explicit still capture to Application.persistentDataPath for device debugging.")]
        [SerializeField] private bool _saveLastCaptureForDebug = false;
        [SerializeField] private string _debugCaptureFileName = "last_realtime_capture.jpg";
        [Tooltip("When a passthrough still is effectively black, wait for a newer frame instead of sending it.")]
        [SerializeField] private bool _retryNearBlackPassthroughFrames = true;
        [Range(0f, 0.05f)]
        [SerializeField] private float _nearBlackLumaThreshold = 0.01f;
        [Tooltip("When a passthrough still matches the last accepted passthrough capture fingerprint, keep waiting for a different frame. Leave off for teaching flows where a static scene is still a valid current image.")]
        [SerializeField] private bool _retryDuplicatePassthroughFrames = false;
        [Tooltip("How long to wait for PassthroughCameraAccess to report a newer frame before treating the stream as stale.")]
        [SerializeField] private float _passthroughCurrentFrameFallbackSeconds = 2f;
        [Tooltip("If enabled, a stale PassthroughCameraAccess texture may still be saved. Leave disabled for teaching flows; otherwise an old capture can be re-encoded as a new file.")]
        [SerializeField] private bool _allowStalePassthroughFrameFallback = false;

        /// <summary>Raised with encoded JPEG bytes when auto-streaming is enabled.</summary>
        public event Action<byte[]> OnFrame;
        public event Action<Texture2D> OnStillFrameCaptured;
        public static event Action<Texture2D> AnyStillFrameCaptured;
        /// <summary>Raised for the exact accepted still frame after JPEG encoding.</summary>
        public event Action<ImageCaptureMetadata> OnCaptureMetadataCreated;

        public Texture ExternalTexture { get => _externalTexture; set => _externalTexture = value; }
        public Camera Camera { get => _camera; set => _camera = value; }
        public Texture2D LastCapturedTexture { get; private set; }
        public ImageCaptureMetadata LastCaptureMetadata { get; private set; }
        public string DebugCaptureFilePath => _saveLastCaptureForDebug ? DebugCapturePath() : null;
        public string DebugCaptureStatusFilePath => _saveLastCaptureForDebug ? DebugCaptureStatusPath() : null;

        /// <summary>The live WebCamTexture when using the WebCam source (null until started). Use for on-screen preview.</summary>
        public WebCamTexture ActiveWebCamTexture => _webCamTexture;

        /// <summary>The active source texture, suitable for on-screen preview.</summary>
        public Texture ActivePreviewTexture
        {
            get
            {
                return _source switch
                {
                    ImageSource.WebCam => _webCamTexture,
                    ImageSource.ExternalTexture => _externalTexture,
                    ImageSource.PassthroughCameraAccess => TryGetPassthroughCameraTexture(out var texture, out _, out _)
                        ? texture
                        : null,
                    _ => null,
                };
            }
        }

        /// <summary>Current source enum (read-only).</summary>
        public ImageSource Source => _source;

        /// <summary>
        /// Switches this provider to a deterministic external image. Useful for
        /// desktop replay of a capture workflow that normally uses Quest passthrough.
        /// </summary>
        public void UseExternalTexture(Texture texture)
        {
            ReleaseSharedWebCam();
            _externalTexture = texture;
            _source = ImageSource.ExternalTexture;
        }

        private WebCamTexture _webCamTexture;
        private RenderTexture _cameraRt;
        private Texture2D _readback;
        private Texture2D _webCamReadback;
        private Texture2D _passthroughCpuReadback;
        private Texture2D _passthroughCpuScaledReadback;
        private int _webCamFramesSeen;
        private float _streamTimer;
        private float _nextPlayAttemptTime;
        private float _playStartedTime;
        private bool _loggedMissingPassthroughCameraAccess;

        private static string s_lastLoggedDeviceList;
        private const string PassthroughCameraAccessTypeName = "Meta.XR.PassthroughCameraAccess";
        private static ulong s_lastAcceptedPassthroughFingerprint;
        private static long s_captureSequence;

        // Multiple providers in the scene (LightingDesign capture + Realtime vision)
        // can resolve to the same physical camera. Android allows only one client per
        // camera — a second WebCamTexture on the same device silently fails to play —
        // so instances are shared and ref-counted instead of opened twice.
        //
        // The shared entry also carries recovery state: on Quest a camera can open,
        // report isPlaying=true, and still never deliver a frame (unsupported mode,
        // stale session after an app pause). Recovery destroys the texture and
        // recreates it, stepping through resolution/device combinations.
        private sealed class SharedWebCam
        {
            public WebCamTexture Texture;
            public int RefCount;
            public int Attempt;
            public float LastRestartTime;
            public bool GaveUp;
            public string PreferredDevice = "";
            public int RequestedWidth = 1280;
            public int RequestedHeight = 960;
        }

        private static readonly Dictionary<string, SharedWebCam> s_sharedWebCams =
            new Dictionary<string, SharedWebCam>();

        private SharedWebCam _sharedWebCam;
        private string _sharedWebCamKey;

        private void OnEnable()
        {
            if (_autoStreamInterval > 0f)
                StartCurrentSource();
        }

        private void OnDisable()
        {
            ReleaseSharedWebCam();
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused || _source != ImageSource.WebCam || _sharedWebCam == null) return;

            // Known Quest issue: after an app pause (headset off, permission dialog,
            // Meta menu) the existing WebCamTexture may "resume" but deliver black
            // frames forever. Re-playing is not enough — destroy and recreate it.
            if (_sharedWebCam.GaveUp)
            {
                // The user may have just changed permissions in Settings (which
                // pauses the app) — give the ladder a fresh chance.
                _sharedWebCam.GaveUp = false;
                _sharedWebCam.Attempt = 0;
            }
            RestartSharedWebCam(_sharedWebCam, advanceConfig: false, reason: "App resumed");
            SyncFromShared();
        }

        private void Update()
        {
            if (_source == ImageSource.WebCam && _sharedWebCam != null)
            {
                // The shared texture may have been recreated by a recovery restart.
                if (!ReferenceEquals(_webCamTexture, _sharedWebCam.Texture))
                    SyncFromShared();

                var wct = _webCamTexture;
                if (wct != null)
                {
                    if (wct.didUpdateThisFrame)
                    {
                        if (_webCamFramesSeen == 0)
                            Debug.Log($"[ImageInputProvider] Camera delivering frames: '{wct.deviceName}' " +
                                      $"at {wct.width}x{wct.height}.");
                        _webCamFramesSeen++;
                    }
                    else if (_webCamFramesSeen == 0 && wct.isPlaying && !_sharedWebCam.GaveUp &&
                             Time.unscaledTime - _playStartedTime > 4f &&
                             Time.unscaledTime - _sharedWebCam.LastRestartTime > 4f)
                    {
                        RestartSharedWebCam(_sharedWebCam, advanceConfig: true,
                            reason: $"Camera '{wct.deviceName}' playing at {wct.width}x{wct.height} " +
                                    "delivered no frames for 4s");
                    }
                }
            }

            if (_autoStreamInterval <= 0f) return;
            _streamTimer += Time.deltaTime;
            if (_streamTimer >= _autoStreamInterval)
            {
                _streamTimer = 0f;
                var jpeg = CaptureJpegInternal(logOnFailure: true, publishCapturedFrame: false);
                if (jpeg != null) OnFrame?.Invoke(jpeg);
            }
        }

        public void StartWebCam()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Quest passthrough cameras (Horizon OS v74+, Quest 3/3S) are gated
            // behind runtime permission. Without it the device list is empty
            // and captures stay black. StartWebCam re-runs once permission is granted.
            if (!HasCameraPermissions())
            {
                RequestCameraPermissions();
                return;
            }
#endif
            // WebCamPreview calls this every frame by design; keep the running path
            // silent and rate-limit actual (re)start attempts so a camera that is
            // still opening is not hammered with Play() calls.
            if (_webCamTexture != null && _webCamTexture.isPlaying) return;
            if (Time.unscaledTime < _nextPlayAttemptTime) return;
            _nextPlayAttemptTime = Time.unscaledTime + 2f;

            var devices = WebCamTexture.devices;
            LogDeviceListIfChanged(devices);

            if (_webCamTexture == null)
            {
                string device = string.IsNullOrEmpty(_webCamDeviceName) ? null : _webCamDeviceName;
                if (device != null && !devices.Any(d => d.name == device))
                {
                    Debug.LogWarning($"[ImageInputProvider] Webcam '{device}' not found on this device; " +
                                     "falling back to the default camera.");
                    device = null;
                }
                AcquireSharedWebCam(device ?? "");
            }

            if (_webCamTexture != null && !_webCamTexture.isPlaying)
            {
                _webCamTexture.Play();
                _playStartedTime = Time.unscaledTime;
            }
        }

        public void StartCurrentSource()
        {
            if (_source == ImageSource.WebCam)
                StartWebCam();
            else if (_source == ImageSource.PassthroughCameraAccess)
                StartPassthroughCameraAccess();
        }

        public void StartPassthroughCameraAccess()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!HasCameraPermissions())
            {
                RequestCameraPermissions();
                return;
            }
#endif
            var cameraAccess = ResolvePassthroughCameraAccess();
            if (cameraAccess == null)
            {
                if (!_loggedMissingPassthroughCameraAccess)
                {
                    _loggedMissingPassthroughCameraAccess = true;
                    Debug.LogWarning("[ImageInputProvider] Source is PassthroughCameraAccess, but no MRUK " +
                                     "PassthroughCameraAccess component is assigned or present in the scene.");
                }
                return;
            }

            if (!cameraAccess.enabled)
                cameraAccess.enabled = true;
        }

        private void RestartPassthroughCameraAccess(MonoBehaviour cameraAccess)
        {
            if (cameraAccess == null)
                return;

            try
            {
                cameraAccess.enabled = false;
                cameraAccess.enabled = true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ImageInputProvider] Failed to restart PassthroughCameraAccess: {ex.Message}");
            }
        }

        private static void LogDeviceListIfChanged(WebCamDevice[] devices)
        {
            string names = devices.Length == 0
                ? "(none)"
                : string.Join(", ", devices.Select(d => d.name));
            if (names == s_lastLoggedDeviceList) return;
            s_lastLoggedDeviceList = names;

            if (devices.Length == 0)
                Debug.LogWarning("[ImageInputProvider] No webcam devices found. On Quest, passthrough " +
                                 "camera access needs Horizon OS v74+ (Quest 3/3S) and the Headset Camera " +
                                 "permission granted to this app.");
            else
                Debug.Log($"[ImageInputProvider] Webcam devices: {names}");
        }

        private void AcquireSharedWebCam(string deviceKey)
        {
            if (_sharedWebCam != null) return;

            if (!s_sharedWebCams.TryGetValue(deviceKey, out var shared))
            {
                shared = new SharedWebCam
                {
                    PreferredDevice = deviceKey,
                    RequestedWidth = _requestedWebCamWidth,
                    RequestedHeight = _requestedWebCamHeight,
                };
                s_sharedWebCams[deviceKey] = shared;
                CreateSharedTexture(shared);
            }

            shared.RefCount++;
            _sharedWebCam = shared;
            _sharedWebCamKey = deviceKey;
            SyncFromShared();
        }

        private void SyncFromShared()
        {
            _webCamTexture = _sharedWebCam?.Texture;
            _webCamFramesSeen = 0;
            _playStartedTime = Time.unscaledTime;
        }

        /// <summary>
        /// Creates and plays the shared camera using the config selected by
        /// <see cref="SharedWebCam.Attempt"/>: the requested resolution and preferred
        /// device first, then other known passthrough modes, then other devices.
        /// </summary>
        private static void CreateSharedTexture(SharedWebCam shared)
        {
            var devices = WebCamTexture.devices;

            var modes = new List<(int w, int h)> { (shared.RequestedWidth, shared.RequestedHeight) };
            foreach (var mode in new[] { (1280, 960), (800, 600), (640, 480) })
                if (!modes.Contains(mode)) modes.Add(mode);

            var deviceNames = new List<string>();
            if (shared.PreferredDevice.Length > 0 && devices.Any(d => d.name == shared.PreferredDevice))
                deviceNames.Add(shared.PreferredDevice);
            foreach (var device in devices)
                if (!deviceNames.Contains(device.name)) deviceNames.Add(device.name);

            int deviceCount = Mathf.Max(1, deviceNames.Count);
            int maxAttempts = modes.Count * deviceCount;

            if (shared.Attempt >= maxAttempts)
            {
                shared.GaveUp = true;
                Debug.LogError("[ImageInputProvider] Tried every camera/resolution combination and no frames " +
                               "arrived. The OS is not delivering camera frames to this app — check the " +
                               "Headset Camera permission under Settings > Privacy & Safety > App Permissions " +
                               "and confirm Horizon OS v74+, then restart the app.");
                return;
            }

            var selectedMode = modes[shared.Attempt % modes.Count];
            string selectedDevice = deviceNames.Count > 0
                ? deviceNames[(shared.Attempt / modes.Count) % deviceCount]
                : null;

            shared.Texture = selectedDevice != null
                ? new WebCamTexture(selectedDevice, selectedMode.w, selectedMode.h)
                : new WebCamTexture(selectedMode.w, selectedMode.h);
            shared.Texture.Play();
            shared.LastRestartTime = Time.unscaledTime;

            Debug.Log($"[ImageInputProvider] Camera attempt {shared.Attempt + 1}/{maxAttempts}: " +
                      $"device='{selectedDevice ?? "(default)"}', requested {selectedMode.w}x{selectedMode.h}.");
        }

        private static void RestartSharedWebCam(SharedWebCam shared, bool advanceConfig, string reason)
        {
            if (shared == null || shared.GaveUp) return;
            if (Time.unscaledTime - shared.LastRestartTime < 1f) return; // both providers react to the same event

            var old = shared.Texture;
            if (old != null)
            {
                if (old.isPlaying) old.Stop();
                Destroy(old);
                shared.Texture = null;
            }

            if (advanceConfig) shared.Attempt++;
            Debug.LogWarning($"[ImageInputProvider] {reason} — recreating the camera.");
            CreateSharedTexture(shared);
        }

        private void ReleaseSharedWebCam()
        {
            if (_sharedWebCam == null) return;

            _sharedWebCam.RefCount--;
            if (_sharedWebCam.RefCount <= 0)
            {
                if (_sharedWebCam.Texture != null)
                {
                    if (_sharedWebCam.Texture.isPlaying) _sharedWebCam.Texture.Stop();
                    Destroy(_sharedWebCam.Texture);
                }
                s_sharedWebCams.Remove(_sharedWebCamKey);
            }

            _sharedWebCam = null;
            _sharedWebCamKey = null;
            _webCamTexture = null;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private const string HeadsetCameraPermission = "horizonos.permission.HEADSET_CAMERA";
        private bool _requestingPermissions;

        private static bool HasCameraPermissions()
        {
            return Permission.HasUserAuthorizedPermission(HeadsetCameraPermission) ||
                   Permission.HasUserAuthorizedPermission(Permission.Camera);
        }

        private void RequestCameraPermissions()
        {
            if (_requestingPermissions) return;
            _requestingPermissions = true;
            Debug.Log("[ImageInputProvider] Requesting headset passthrough camera permission...");

            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += _ => OnPermissionResult();
            callbacks.PermissionDenied += name =>
            {
                Debug.LogWarning($"[ImageInputProvider] Permission denied: {name}. Passthrough capture " +
                                 "will not work until it is enabled in Settings > Apps > Permissions.");
                OnPermissionResult();
            };
            Permission.RequestUserPermissions(new[] { HeadsetCameraPermission }, callbacks);
        }

        private void OnPermissionResult()
        {
            _requestingPermissions = false;
            if (HasCameraPermissions())
            {
                Debug.Log("[ImageInputProvider] Camera permissions granted. Starting camera source.");
                StartCurrentSource();
            }
        }
#endif

        /// <summary>Captures the current frame and encodes it as JPEG. Returns null on failure.</summary>
        public byte[] CaptureJpeg()
        {
            return CaptureJpegInternal(logOnFailure: true);
        }

        /// <summary>
        /// Starts the webcam if needed and waits briefly for the first real frame before encoding.
        /// Quest camera permission dialogs and camera warm-up can take a few frames after Play().
        /// </summary>
        public async Task<byte[]> CaptureJpegWhenReadyAsync(
            float timeoutSeconds = 8f,
            CancellationToken cancellationToken = default)
        {
            DeleteDebugCaptureIfEnabled();
            WriteDebugCaptureStatus($"started: {DateTime.Now:O}; source={_source}");

            try
            {
                if (_source == ImageSource.PassthroughCameraAccess)
                    return await CapturePassthroughCameraAccessJpegWhenReadyAsync(timeoutSeconds, cancellationToken);

                if (_source != ImageSource.WebCam)
                    return CaptureJpeg();

                StartCurrentSource();

                float deadline = Time.realtimeSinceStartup + Mathf.Max(0.1f, timeoutSeconds);
                while (Time.realtimeSinceStartup < deadline)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var jpeg = CaptureJpegInternal(logOnFailure: false);
                    if (jpeg != null && jpeg.Length > 0)
                        return jpeg;

                    await Task.Yield();
                }

                string status = $"等待相机画面超时。{DescribeSource()}";
                WriteDebugCaptureStatus($"failed: {status}");
                Debug.LogWarning($"[ImageInputProvider] {status}");
                return null;
            }
            catch (OperationCanceledException)
            {
                WriteDebugCaptureStatus($"cancelled: {DateTime.Now:O}; source={_source}");
                throw;
            }
        }

        private byte[] CaptureJpegInternal(bool logOnFailure, bool publishCapturedFrame = true)
        {
            if (_source == ImageSource.WebCam &&
                (_webCamTexture == null || !_webCamTexture.isPlaying))
            {
                // Camera lost (app pause, device contention) or never started;
                // try to recover so the next capture attempt succeeds.
                if (logOnFailure)
                    Debug.LogWarning("[ImageInputProvider] Webcam is not running; attempting to (re)start it.");
                StartWebCam();
            }

            Texture2D tex = _source switch
            {
                ImageSource.Camera => CaptureCamera(),
                ImageSource.WebCam => CaptureWebCam(logOnFailure),
                ImageSource.ExternalTexture => CaptureTexture(_externalTexture),
                ImageSource.PassthroughCameraAccess => CapturePassthroughCameraAccess(logOnFailure),
                _ => null,
            };

            if (tex == null)
            {
                if (logOnFailure)
                    Debug.LogWarning($"[ImageInputProvider] 拍摄未返回画面。{DescribeSource()}");
                return null;
            }

            return EncodeCapturedFrame(tex, publishCapturedFrame, _source.ToString());
        }

        /// <summary>Human-readable state of the configured source, for error messages.</summary>
        public string DescribeSource()
        {
            switch (_source)
            {
                case ImageSource.Camera:
                    var cam = _camera != null ? _camera : Camera.main;
                    return cam == null
                        ? "图片来源为场景相机，但未指定相机，且不存在 Camera.main。"
                        : $"图片来源为场景相机“{cam.name}”（{cam.pixelWidth}×{cam.pixelHeight}）。";

                case ImageSource.WebCam:
                    if (_webCamTexture == null)
                        return $"图片来源为网络摄像头，但摄像头尚未启动。" +
                               $"应用可见 {WebCamTexture.devices.Length} 个摄像头设备。";
                    return $"图片来源为网络摄像头“{_webCamTexture.deviceName}”：播放状态={_webCamTexture.isPlaying}，" +
                           $"尺寸={_webCamTexture.width}×{_webCamTexture.height}。" +
                           (!_webCamTexture.isPlaying
                                ? "（相机已打开但没有传输画面，可能因应用暂停或相机被占用。系统刚刚尝试重启，请稍后再次拍摄。）"
                                : _webCamTexture.width <= 16
                                    ? "（尚未收到画面，相机仍在启动中，请稍后重试。如持续出现，请检查头戴设备相机权限。）"
                                    : "（相机状态正常；如仍无法拍摄，请再重试一次。）");

                case ImageSource.ExternalTexture:
                    return _externalTexture == null
                        ? "图片来源为外部图片，但尚未指定图片。"
                        : $"图片来源为外部图片（{_externalTexture.width}×{_externalTexture.height}）。";

                case ImageSource.PassthroughCameraAccess:
                    return DescribePassthroughCameraAccess();

                default:
                    return $"未知图片来源“{_source}”。";
            }
        }

        private Texture2D CaptureCamera()
        {
            var cam = _camera != null ? _camera : Camera.main;
            if (cam == null)
            {
                Debug.LogWarning("[ImageInputProvider] No camera assigned and no Camera.main found.");
                return null;
            }

            GetScaledSize(cam.pixelWidth, cam.pixelHeight, out int w, out int h);

            if (_cameraRt == null || _cameraRt.width != w || _cameraRt.height != h)
            {
                if (_cameraRt != null) _cameraRt.Release();
                _cameraRt = new RenderTexture(w, h, 24);
            }

            var prevTarget = cam.targetTexture;
            var prevActive = RenderTexture.active;

            cam.targetTexture = _cameraRt;
            cam.Render();

            RenderTexture.active = _cameraRt;
            EnsureReadback(w, h);
            _readback.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            _readback.Apply();

            cam.targetTexture = prevTarget;
            RenderTexture.active = prevActive;

            return _readback;
        }

        private Texture2D CaptureWebCam(bool logOnWaiting = true)
        {
            var wct = _webCamTexture;
            if (wct == null || !wct.isPlaying || wct.width <= 16) return null;

            if (_webCamFramesSeen == 0 && !wct.didUpdateThisFrame)
            {
                if (logOnWaiting)
                    Debug.LogWarning("[ImageInputProvider] Webcam is playing but no frame has arrived yet; " +
                                     "retry in a moment.");
                return null;
            }

            // The camera feed is an external Android surface texture; GPU readback
            // (Blit + ReadPixels) from it returns black on Quest. Copy the pixels on
            // the CPU instead — the path Meta's passthrough camera samples use —
            // then downscale through the regular texture path.
            if (_webCamReadback == null ||
                _webCamReadback.width != wct.width || _webCamReadback.height != wct.height)
            {
                if (_webCamReadback != null) Destroy(_webCamReadback);
                _webCamReadback = new Texture2D(wct.width, wct.height, TextureFormat.RGBA32, false);
            }

            _webCamReadback.SetPixels32(wct.GetPixels32());
            _webCamReadback.Apply();

            return CaptureTexture(_webCamReadback);
        }

        private Texture2D CapturePassthroughCameraAccess(bool logOnWaiting = true)
        {
            StartPassthroughCameraAccess();

            if (!TryGetPassthroughCameraTexture(out var texture, out bool isPlaying, out string status))
            {
                if (logOnWaiting)
                    Debug.LogWarning($"[ImageInputProvider] PassthroughCameraAccess is not ready. {status}");
                return null;
            }

            if (!isPlaying)
            {
                if (logOnWaiting)
                    Debug.LogWarning($"[ImageInputProvider] PassthroughCameraAccess texture exists but is not playing yet. {status}");
                return null;
            }

            return CaptureTexture(texture);
        }

        private async Task<byte[]> CapturePassthroughCameraAccessJpegWhenReadyAsync(
            float timeoutSeconds,
            CancellationToken cancellationToken)
        {
            StartPassthroughCameraAccess();

            int requestedAtFrame = Time.frameCount;
            var cameraAccess = ResolvePassthroughCameraAccess();
            DateTime requestedAfterTimestamp = GetDateTimeProperty(cameraAccess, "Timestamp", default);
            float deadline = Time.realtimeSinceStartup + Mathf.Max(0.1f, timeoutSeconds);
            float allowCurrentFrameAt = Time.realtimeSinceStartup + Mathf.Max(0f, _passthroughCurrentFrameFallbackSeconds);
            string lastStatus = "透视相机尚未生成画面。";
            bool loggedCurrentFrameFallback = false;
            bool savedRejectedDebugFrame = false;
            bool restartedStalePassthrough = false;

            while (Time.realtimeSinceStartup < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                StartPassthroughCameraAccess();
                cameraAccess = ResolvePassthroughCameraAccess();
                if (TryGetPassthroughCameraTexture(cameraAccess, out var texture, out bool isPlaying, out lastStatus) && isPlaying)
                {
                    bool hasFreshFrame = HasPassthroughFrameArrivedAfterRequest(
                        cameraAccess,
                        requestedAtFrame,
                        requestedAfterTimestamp);
                    if (!hasFreshFrame)
                    {
                        lastStatus = "本次拍摄请求开始后，透视相机尚未生成新画面。";
                        if (Time.realtimeSinceStartup < allowCurrentFrameAt)
                        {
                            await Task.Yield();
                            continue;
                        }

                        if (!_allowStalePassthroughFrameFallback)
                        {
                            if (!restartedStalePassthrough)
                            {
                                restartedStalePassthrough = true;
                                if (_logCaptureStatus)
                                    Debug.LogWarning("[ImageInputProvider] PassthroughCameraAccess did not produce a newer frame; restarting the camera access instead of saving a stale texture.");

                                RestartPassthroughCameraAccess(cameraAccess);
                                requestedAtFrame = Time.frameCount;
                                cameraAccess = ResolvePassthroughCameraAccess();
                                requestedAfterTimestamp = GetDateTimeProperty(cameraAccess, "Timestamp", default);
                                allowCurrentFrameAt = Time.realtimeSinceStartup + Mathf.Max(0f, _passthroughCurrentFrameFallbackSeconds);
                                await Task.Yield();
                                continue;
                            }

                                lastStatus = "透视相机重启后仍未生成新画面，因此不会保存过期画面。";
                            await Task.Yield();
                            continue;
                        }

                        if (_logCaptureStatus && !loggedCurrentFrameFallback)
                        {
                            Debug.LogWarning($"[ImageInputProvider] PassthroughCameraAccess did not expose a newer-frame flag within {_passthroughCurrentFrameFallbackSeconds:F1}s; falling back to the currently available texture. Capture will continue.");
                            loggedCurrentFrameFallback = true;
                        }
                    }

                    await WaitForEndOfFrameAsync(cancellationToken);

                    // Snapshot pose/intrinsics before the asynchronous GPU readback.
                    // The readback may finish on a later Unity frame, by which time
                    // PassthroughCameraAccess can already expose a newer camera pose.
                    ImageCaptureMetadata metadataSnapshot = CaptureSpatialMetadataSnapshot(cameraAccess);
                    var frame = await CapturePassthroughTextureWithReadbackAsync(cameraAccess, texture, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (frame != null)
                    {
                        if (IsNearBlack(frame))
                        {
                            lastStatus = "透视相机读取到近乎全黑的画面，正在等待新画面。";
                            if (_logCaptureStatus)
                                Debug.LogWarning($"[ImageInputProvider] {lastStatus} avgLuma={EstimateAverageLuma(frame):F3}.");
                            if (!savedRejectedDebugFrame)
                            {
                                SaveRejectedDebugCapture(frame, lastStatus);
                                savedRejectedDebugFrame = true;
                            }
                            MarkRejectedPassthroughFrame(cameraAccess, ref requestedAtFrame, ref requestedAfterTimestamp);
                            await Task.Yield();
                            continue;
                        }

                        ulong fingerprint = ComputeFrameFingerprint(frame);
                        if (IsDuplicatePassthroughFrame(fingerprint))
                        {
                            lastStatus = "透视相机返回了与上次拍摄相同的静止画面，正在等待新画面。";
                            if (_logCaptureStatus)
                                Debug.LogWarning($"[ImageInputProvider] {lastStatus} fingerprint=0x{fingerprint:X16}.");
                            if (!savedRejectedDebugFrame)
                            {
                                SaveRejectedDebugCapture(frame, lastStatus);
                                savedRejectedDebugFrame = true;
                            }
                            MarkRejectedPassthroughFrame(cameraAccess, ref requestedAtFrame, ref requestedAfterTimestamp);
                            await Task.Yield();
                            continue;
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        s_lastAcceptedPassthroughFingerprint = fingerprint;
                        return EncodeCapturedFrame(
                            frame,
                            publishCapturedFrame: true,
                            sourceLabel: "PassthroughCameraAccess",
                            metadataSnapshot: metadataSnapshot);
                    }

                    lastStatus = "透视相机没有返回可读取的 Texture2D。";
                }

                await Task.Yield();
            }

            WriteDebugCaptureStatus($"failed: {lastStatus}");
            Debug.LogWarning($"[ImageInputProvider] Timed out waiting for a passthrough camera frame. {lastStatus}");
            return null;
        }

        private static void MarkRejectedPassthroughFrame(
            MonoBehaviour cameraAccess,
            ref int requestedAtFrame,
            ref DateTime requestedAfterTimestamp)
        {
            requestedAtFrame = Time.frameCount;
            var timestamp = GetDateTimeProperty(cameraAccess, "Timestamp", requestedAfterTimestamp);
            if (timestamp != default)
                requestedAfterTimestamp = timestamp;
        }

        private static bool HasPassthroughFrameArrivedAfterRequest(
            MonoBehaviour cameraAccess,
            int requestedAtFrame,
            DateTime requestedAfterTimestamp)
        {
            if (cameraAccess == null || Time.frameCount <= requestedAtFrame)
                return false;

            var timestamp = GetDateTimeProperty(cameraAccess, "Timestamp", default);
            if (timestamp != default && (requestedAfterTimestamp == default || timestamp > requestedAfterTimestamp))
                return true;

            return GetBoolProperty(cameraAccess, "IsUpdatedThisFrame", false);
        }

        private async Task<Texture2D> CapturePassthroughTextureWithReadbackAsync(
            MonoBehaviour cameraAccess,
            Texture source,
            CancellationToken cancellationToken)
        {
            if (source == null || source.width <= 16 || source.height <= 16)
                return null;

            var cpuFrameFirst = CapturePassthroughWithCpuColors(cameraAccess, source);
            if (cpuFrameFirst != null && !IsNearBlack(cpuFrameFirst))
                return cpuFrameFirst;

            AsyncGPUReadbackRequest request;
            try
            {
                request = AsyncGPUReadback.Request(source, 0, TextureFormat.RGBA32);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ImageInputProvider] AsyncGPUReadback could not start for PassthroughCameraAccess: {ex.Message}. Trying blit fallback.");
                return CapturePassthroughWithCpuColors(cameraAccess, source) ?? CaptureTexture(source);
            }

            // A readback normally completes within a few frames. On device it can
            // fail to ever flip `done` (Vulkan + externally-updated camera texture);
            // an unbounded wait here would wedge this capture AND every later one,
            // so force completion after a short grace period instead.
            float readbackDeadline = Time.realtimeSinceStartup + 1f;
            while (!request.done)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Time.realtimeSinceStartup > readbackDeadline)
                {
                    Debug.LogWarning("[ImageInputProvider] AsyncGPUReadback did not complete within 1s; " +
                                     "forcing WaitForCompletion().");
                    request.WaitForCompletion();
                    break;
                }
                await Task.Yield();
            }

            if (request.hasError)
            {
                Debug.LogWarning("[ImageInputProvider] AsyncGPUReadback failed while reading PassthroughCameraAccess. Trying blit fallback.");
                return CapturePassthroughWithCpuColors(cameraAccess, source) ?? CaptureTexture(source);
            }

            if (_passthroughCpuReadback == null ||
                _passthroughCpuReadback.width != source.width ||
                _passthroughCpuReadback.height != source.height)
            {
                if (_passthroughCpuReadback != null) Destroy(_passthroughCpuReadback);
                _passthroughCpuReadback = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
            }

            try
            {
                _passthroughCpuReadback.SetPixelData(request.GetData<Color32>(), 0);
                _passthroughCpuReadback.Apply(false);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ImageInputProvider] AsyncGPUReadback data copy failed: {ex.Message}. Trying blit fallback.");
                return CapturePassthroughWithCpuColors(cameraAccess, source) ?? CaptureTexture(source);
            }

            var frame = CaptureTexture(_passthroughCpuReadback);
            if (!IsNearBlack(frame))
                return frame;

            var cpuFrame = CapturePassthroughWithCpuColors(cameraAccess, source);
            return cpuFrame != null && !IsNearBlack(cpuFrame) ? cpuFrame : frame;
        }

        private Task WaitForEndOfFrameAsync(CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource<bool>();
            StartCoroutine(CompleteAtEndOfFrame(tcs, cancellationToken));
            return tcs.Task;
        }

        private IEnumerator CompleteAtEndOfFrame(TaskCompletionSource<bool> tcs, CancellationToken cancellationToken)
        {
            yield return new WaitForEndOfFrame();
            if (cancellationToken.IsCancellationRequested)
                tcs.TrySetCanceled();
            else
                tcs.TrySetResult(true);
        }

        private Texture2D CapturePassthroughWithCpuColors(MonoBehaviour cameraAccess, Texture source)
        {
            if (cameraAccess == null || source == null || source.width <= 16 || source.height <= 16)
                return null;

            try
            {
                MethodInfo getColors = cameraAccess.GetType().GetMethod(
                    "GetColors",
                    BindingFlags.Instance | BindingFlags.Public,
                    binder: null,
                    types: Type.EmptyTypes,
                    modifiers: null);
                if (getColors == null)
                    return null;

                object colorsObject = getColors.Invoke(cameraAccess, null);
                if (!(colorsObject is NativeArray<Color32> colors) || !colors.IsCreated)
                    return null;

                int width = source.width;
                int height = source.height;
                int pixelCount = width * height;
                if (pixelCount <= 0 || colors.Length < pixelCount)
                    return null;

                var pixels = new Color32[pixelCount];
                for (int i = 0; i < pixelCount; i++)
                    pixels[i] = colors[i];

                return CaptureCpuPixels(pixels, width, height);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ImageInputProvider] PassthroughCameraAccess.GetColors() fallback failed: {ex.Message}");
                return null;
            }
        }

        private Texture2D CaptureCpuPixels(Color32[] pixels, int srcW, int srcH)
        {
            if (pixels == null || pixels.Length == 0 || srcW <= 0 || srcH <= 0)
                return null;

            GetScaledSize(srcW, srcH, out int dstW, out int dstH);
            if (_passthroughCpuScaledReadback == null ||
                _passthroughCpuScaledReadback.width != dstW ||
                _passthroughCpuScaledReadback.height != dstH)
            {
                if (_passthroughCpuScaledReadback != null) Destroy(_passthroughCpuScaledReadback);
                _passthroughCpuScaledReadback = new Texture2D(dstW, dstH, TextureFormat.RGBA32, false);
            }

            var scaled = new Color32[dstW * dstH];
            for (int y = 0; y < dstH; y++)
            {
                int srcY = Mathf.Clamp((int)((y + 0.5f) * srcH / dstH), 0, srcH - 1);
                int srcRow = srcY * srcW;
                int dstRow = y * dstW;
                for (int x = 0; x < dstW; x++)
                {
                    int srcX = Mathf.Clamp((int)((x + 0.5f) * srcW / dstW), 0, srcW - 1);
                    scaled[dstRow + x] = pixels[srcRow + srcX];
                }
            }

            _passthroughCpuScaledReadback.SetPixels32(scaled);
            _passthroughCpuScaledReadback.Apply(false);
            return _passthroughCpuScaledReadback;
        }

        private string DescribePassthroughCameraAccess()
        {
            var cameraAccess = ResolvePassthroughCameraAccess();
            if (cameraAccess == null)
            {
                return "图片来源为透视相机，但场景中没有指定或找到 MRUK PassthroughCameraAccess 组件。";
            }

            TryGetPassthroughCameraTexture(out var texture, out bool isPlaying, out string status);
            string textureSize = texture == null ? "无" : $"{texture.width}×{texture.height}";
            return $"图片来源为透视相机“{cameraAccess.name}”：已启用={cameraAccess.enabled}，" +
                   $"正在播放={isPlaying}，画面尺寸={textureSize}。{status}";
        }

        private MonoBehaviour ResolvePassthroughCameraAccess()
        {
            if (IsPassthroughCameraAccess(_passthroughCameraAccess))
                return _passthroughCameraAccess;

#if UNITY_2023_1_OR_NEWER
            var behaviours = FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None);
#else
            var behaviours = FindObjectsOfType<MonoBehaviour>();
#endif
            foreach (var behaviour in behaviours)
            {
                if (IsPassthroughCameraAccess(behaviour))
                {
                    _passthroughCameraAccess = behaviour;
                    _loggedMissingPassthroughCameraAccess = false;
                    return behaviour;
                }
            }

            return null;
        }

        private static bool IsPassthroughCameraAccess(MonoBehaviour behaviour)
        {
            if (behaviour == null) return false;
            Type type = behaviour.GetType();
            return type.FullName == PassthroughCameraAccessTypeName ||
                   type.Name == "PassthroughCameraAccess";
        }

        private static bool TryGetPassthroughCameraTexture(
            MonoBehaviour cameraAccess,
            out Texture texture,
            out bool isPlaying,
            out string status)
        {
            texture = null;
            isPlaying = false;

            if (cameraAccess == null)
            {
                status = "未找到 PassthroughCameraAccess 组件。";
                return false;
            }

            try
            {
                Type type = cameraAccess.GetType();
                isPlaying = GetBoolProperty(cameraAccess, "IsPlaying", false);

                MethodInfo getTexture = type.GetMethod(
                    "GetTexture",
                    BindingFlags.Instance | BindingFlags.Public,
                    binder: null,
                    types: Type.EmptyTypes,
                    modifiers: null);

                if (getTexture == null)
                {
                status = $"组件“{type.FullName}”没有公开的 GetTexture() 方法。";
                    return false;
                }

                texture = getTexture.Invoke(cameraAccess, null) as Texture;
                if (texture == null)
                {
                status = $"GetTexture() 返回空值；已启用={cameraAccess.enabled}，正在播放={isPlaying}。";
                    return false;
                }

                if (texture.width <= 16 || texture.height <= 16)
                {
                status = $"GetTexture() 返回占位画面 {texture.width}×{texture.height}；" +
                         $"已启用={cameraAccess.enabled}，正在播放={isPlaying}。";
                    return false;
                }

            status = $"GetTexture() 返回 {texture.width}×{texture.height}；" +
                     $"已启用={cameraAccess.enabled}，正在播放={isPlaying}。";
                return true;
            }
            catch (Exception ex)
            {
                status = $"反射调用失败：{ex.GetType().Name}：{ex.Message}";
                return false;
            }
        }

        private bool TryGetPassthroughCameraTexture(out Texture texture, out bool isPlaying, out string status)
        {
            return TryGetPassthroughCameraTexture(
                ResolvePassthroughCameraAccess(),
                out texture,
                out isPlaying,
                out status);
        }

        private static bool GetBoolProperty(MonoBehaviour component, string propertyName, bool fallback)
        {
            if (component == null) return fallback;

            PropertyInfo property = component.GetType().GetProperty(
                propertyName,
                BindingFlags.Instance | BindingFlags.Public);

            if (property == null || property.PropertyType != typeof(bool))
                return fallback;

            return (bool)property.GetValue(component);
        }

        private static DateTime GetDateTimeProperty(MonoBehaviour component, string propertyName, DateTime fallback)
        {
            if (component == null) return fallback;

            PropertyInfo property = component.GetType().GetProperty(
                propertyName,
                BindingFlags.Instance | BindingFlags.Public);

            if (property == null || property.PropertyType != typeof(DateTime))
                return fallback;

            return (DateTime)property.GetValue(component);
        }

        /// <summary>Returns metadata only when it belongs to this exact JPEG array.</summary>
        public ImageCaptureMetadata GetMetadataForJpeg(byte[] jpeg)
        {
            var metadata = LastCaptureMetadata;
            return metadata != null && ReferenceEquals(metadata.EncodedBytes, jpeg) ? metadata : null;
        }

        private ImageCaptureMetadata CaptureSpatialMetadataSnapshot(MonoBehaviour cameraAccess = null)
        {
            if (_source != ImageSource.PassthroughCameraAccess)
                return null;

            cameraAccess ??= ResolvePassthroughCameraAccess();
            if (cameraAccess == null || !GetBoolProperty(cameraAccess, "IsPlaying", false))
                return null;

            try
            {
                Type type = cameraAccess.GetType();
                MethodInfo getCameraPose = type.GetMethod(
                    "GetCameraPose",
                    BindingFlags.Instance | BindingFlags.Public,
                    binder: null,
                    types: Type.EmptyTypes,
                    modifiers: null);
                PropertyInfo resolutionProperty = type.GetProperty(
                    "CurrentResolution",
                    BindingFlags.Instance | BindingFlags.Public);
                PropertyInfo intrinsicsProperty = type.GetProperty(
                    "Intrinsics",
                    BindingFlags.Instance | BindingFlags.Public);

                if (getCameraPose == null || getCameraPose.ReturnType != typeof(Pose) ||
                    resolutionProperty == null || resolutionProperty.PropertyType != typeof(Vector2Int) ||
                    intrinsicsProperty == null)
                {
                    return null;
                }

                Pose pose = (Pose)getCameraPose.Invoke(cameraAccess, null);
                Vector2Int cameraResolution = (Vector2Int)resolutionProperty.GetValue(cameraAccess);
                object intrinsics = intrinsicsProperty.GetValue(cameraAccess);
                if (intrinsics == null || pose.rotation == default || cameraResolution.x <= 0 || cameraResolution.y <= 0)
                    return null;

                Vector2 focalLength = GetMemberValue(intrinsics, "FocalLength", Vector2.zero);
                Vector2 principalPoint = GetMemberValue(intrinsics, "PrincipalPoint", Vector2.zero);
                Vector2Int sensorResolution = GetMemberValue(intrinsics, "SensorResolution", Vector2Int.zero);
                if (focalLength.x <= 0f || focalLength.y <= 0f ||
                    sensorResolution.x <= 0 || sensorResolution.y <= 0)
                {
                    return null;
                }

                return new ImageCaptureMetadata
                {
                    CameraTimestamp = GetDateTimeProperty(cameraAccess, "Timestamp", DateTime.UtcNow),
                    CameraPose = pose,
                    FocalLength = focalLength,
                    PrincipalPoint = principalPoint,
                    SensorResolution = sensorResolution,
                    CameraResolution = cameraResolution,
                    CreatedRealtime = Time.realtimeSinceStartup,
                    HasSpatialPose = true,
                };
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ImageInputProvider] Could not capture passthrough frame metadata: {ex.Message}");
                return null;
            }
        }

        private static T GetMemberValue<T>(object target, string name, T fallback)
        {
            if (target == null) return fallback;
            Type type = target.GetType();
            FieldInfo field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public);
            if (field != null && field.FieldType == typeof(T))
                return (T)field.GetValue(target);

            PropertyInfo property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (property != null && property.PropertyType == typeof(T))
                return (T)property.GetValue(target);

            return fallback;
        }

        private Texture2D CaptureTexture(Texture source)
        {
            if (source == null) return null;
            if (source is WebCamTexture wct && (!wct.isPlaying || wct.width <= 16))
                return null; // webcam not ready yet

            GetScaledSize(source.width, source.height, out int w, out int h);

            var tmp = RenderTexture.GetTemporary(w, h, 0);
            var prevActive = RenderTexture.active;
            Graphics.Blit(source, tmp);
            RenderTexture.active = tmp;

            EnsureReadback(w, h);
            _readback.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            _readback.Apply();

            RenderTexture.active = prevActive;
            RenderTexture.ReleaseTemporary(tmp);
            return _readback;
        }

        private void EnsureReadback(int w, int h)
        {
            if (_readback == null || _readback.width != w || _readback.height != h)
                _readback = new Texture2D(w, h, TextureFormat.RGB24, false);
        }

        private byte[] EncodeCapturedFrame(
            Texture2D texture,
            bool publishCapturedFrame,
            string sourceLabel,
            ImageCaptureMetadata metadataSnapshot = null)
        {
            if (texture == null) return null;

            var jpeg = texture.EncodeToJPG(_jpegQuality);
            if (!publishCapturedFrame)
                return jpeg;

            PublishCapturedTexture(texture);
            LastCaptureMetadata = metadataSnapshot ?? CaptureSpatialMetadataSnapshot();
            if (LastCaptureMetadata != null)
            {
                long sequence = Interlocked.Increment(ref s_captureSequence);
                LastCaptureMetadata.CaptureId = $"capture-{sequence:D5}";
                LastCaptureMetadata.EncodedImageSize = new Vector2Int(texture.width, texture.height);
                LastCaptureMetadata.EncodedBytes = jpeg;
                OnCaptureMetadataCreated?.Invoke(LastCaptureMetadata);
            }

            string savedPath = SaveDebugCapture(jpeg);
            if (_logCaptureStatus)
            {
                float averageLuma = EstimateAverageLuma(texture);
                string lumaSuffix = float.IsNaN(averageLuma) ? "" : $", avgLuma={averageLuma:F2}";
                string savedSuffix = string.IsNullOrEmpty(savedPath) ? "" : $" saved='{savedPath}'";
                Debug.Log($"[ImageInputProvider] Captured {sourceLabel} {texture.width}x{texture.height}, JPEG {jpeg.Length / 1024f:F1} KB{lumaSuffix}.{savedSuffix}");
            }

            return jpeg;
        }

        private string SaveDebugCapture(byte[] jpeg)
        {
            if (!_saveLastCaptureForDebug || jpeg == null || jpeg.Length == 0)
                return null;

            try
            {
                string path = DebugCapturePath();
                File.WriteAllBytes(path, jpeg);
                WriteDebugCaptureStatus($"saved: {path}");
                return path;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ImageInputProvider] Failed to save debug capture: {ex.Message}");
                return null;
            }
        }

        private void DeleteDebugCaptureIfEnabled()
        {
            if (!_saveLastCaptureForDebug)
                return;

            try
            {
                string path = DebugCapturePath();
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
                string rejectedPath = DebugCapturePath("_rejected");
                if (!string.IsNullOrEmpty(rejectedPath) && File.Exists(rejectedPath))
                    File.Delete(rejectedPath);
                string statusPath = DebugCaptureStatusPath();
                if (!string.IsNullOrEmpty(statusPath) && File.Exists(statusPath))
                    File.Delete(statusPath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ImageInputProvider] Failed to clear previous debug capture: {ex.Message}");
            }
        }

        private string DebugCapturePath(string suffix = null)
        {
            string fileName = string.IsNullOrWhiteSpace(_debugCaptureFileName)
                ? "last_realtime_capture.jpg"
                : Path.GetFileName(_debugCaptureFileName.Trim());
            if (string.IsNullOrEmpty(Path.GetExtension(fileName)))
                fileName += ".jpg";

            if (!string.IsNullOrEmpty(suffix))
            {
                string extension = Path.GetExtension(fileName);
                string stem = Path.GetFileNameWithoutExtension(fileName);
                fileName = stem + suffix + extension;
            }

            return Path.Combine(Application.persistentDataPath, fileName);
        }

        private string DebugCaptureStatusPath()
        {
            string fileName = string.IsNullOrWhiteSpace(_debugCaptureFileName)
                ? "last_realtime_capture.jpg"
                : Path.GetFileName(_debugCaptureFileName.Trim());
            string stem = Path.GetFileNameWithoutExtension(fileName);
            if (string.IsNullOrEmpty(stem))
                stem = "last_realtime_capture";
            return Path.Combine(Application.persistentDataPath, stem + "_status.txt");
        }

        private void SaveRejectedDebugCapture(Texture2D texture, string reason)
        {
            if (!_saveLastCaptureForDebug || texture == null)
                return;

            try
            {
                string path = DebugCapturePath("_rejected");
                File.WriteAllBytes(path, texture.EncodeToJPG(_jpegQuality));
                WriteDebugCaptureStatus($"rejected: {reason}; saved: {path}");
                if (_logCaptureStatus)
                    Debug.LogWarning($"[ImageInputProvider] Saved rejected debug capture '{path}' ({reason}).");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ImageInputProvider] Failed to save rejected debug capture: {ex.Message}");
            }
        }

        private void WriteDebugCaptureStatus(string status)
        {
            if (!_saveLastCaptureForDebug)
                return;

            try
            {
                File.WriteAllText(DebugCaptureStatusPath(), status ?? "");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ImageInputProvider] Failed to write debug capture status: {ex.Message}");
            }
        }

        private static float EstimateAverageLuma(Texture2D texture)
        {
            try
            {
                var pixels = texture.GetPixels32();
                if (pixels == null || pixels.Length == 0)
                    return float.NaN;

                int step = Mathf.Max(1, pixels.Length / 4096);
                long sum = 0;
                int count = 0;
                for (int i = 0; i < pixels.Length; i += step)
                {
                    Color32 p = pixels[i];
                    sum += (p.r * 299 + p.g * 587 + p.b * 114) / 1000;
                    count++;
                }

                return count > 0 ? sum / (255f * count) : float.NaN;
            }
            catch
            {
                return float.NaN;
            }
        }

        private bool IsNearBlack(Texture2D texture)
        {
            if (!_retryNearBlackPassthroughFrames || texture == null)
                return false;

            float averageLuma = EstimateAverageLuma(texture);
            return !float.IsNaN(averageLuma) && averageLuma <= _nearBlackLumaThreshold;
        }

        private bool IsDuplicatePassthroughFrame(ulong fingerprint)
        {
            return _retryDuplicatePassthroughFrames &&
                   fingerprint != 0 &&
                   s_lastAcceptedPassthroughFingerprint != 0 &&
                   fingerprint == s_lastAcceptedPassthroughFingerprint;
        }

        private static ulong ComputeFrameFingerprint(Texture2D texture)
        {
            if (texture == null) return 0;

            try
            {
                var pixels = texture.GetPixels32();
                if (pixels == null || pixels.Length == 0)
                    return 0;

                const ulong offset = 14695981039346656037UL;
                const ulong prime = 1099511628211UL;
                ulong hash = offset;

                void Mix(byte value)
                {
                    hash ^= value;
                    hash *= prime;
                }

                Mix((byte)(texture.width & 0xFF));
                Mix((byte)((texture.width >> 8) & 0xFF));
                Mix((byte)(texture.height & 0xFF));
                Mix((byte)((texture.height >> 8) & 0xFF));

                int step = Mathf.Max(1, pixels.Length / 4096);
                for (int i = 0; i < pixels.Length; i += step)
                {
                    Color32 p = pixels[i];
                    Mix(p.r);
                    Mix(p.g);
                    Mix(p.b);
                    Mix(p.a);
                }

                return hash == 0 ? 1 : hash;
            }
            catch
            {
                return 0;
            }
        }

        private void PublishCapturedTexture(Texture2D texture)
        {
            if (texture == null) return;
            LastCapturedTexture = texture;
            OnStillFrameCaptured?.Invoke(texture);
            AnyStillFrameCaptured?.Invoke(texture);
        }

        private void GetScaledSize(int srcW, int srcH, out int w, out int h)
        {
            if (srcW <= 0 || srcH <= 0) { w = h = _maxDimension; return; }
            float scale = Mathf.Min(1f, _maxDimension / (float)Mathf.Max(srcW, srcH));
            w = Mathf.Max(1, Mathf.RoundToInt(srcW * scale));
            h = Mathf.Max(1, Mathf.RoundToInt(srcH * scale));
        }

        private void OnDestroy()
        {
            if (_cameraRt != null) _cameraRt.Release();
            if (_webCamReadback != null) Destroy(_webCamReadback);
            if (_passthroughCpuReadback != null) Destroy(_passthroughCpuReadback);
            if (_passthroughCpuScaledReadback != null) Destroy(_passthroughCpuScaledReadback);
            ReleaseSharedWebCam();
        }
    }
}
