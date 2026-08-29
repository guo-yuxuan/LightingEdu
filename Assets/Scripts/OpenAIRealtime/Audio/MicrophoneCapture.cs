using System;
using OpenAIRealtime.Protocol;
using UnityEngine;

namespace OpenAIRealtime.Audio
{
    /// <summary>
    /// Captures microphone audio, downmixes to mono, resamples to 24 kHz and emits
    /// PCM16 byte chunks via <see cref="OnAudioFrame"/>. The controller forwards
    /// these to <c>RealtimeClient.AppendAudio</c>.
    ///
    /// Capture is poll-based in Update (Unity's Microphone API fills a ring buffer);
    /// we track the read position and emit only newly recorded samples.
    /// </summary>
    public class MicrophoneCapture : MonoBehaviour
    {
        [Tooltip("Leave empty to use the system default microphone.")]
        [SerializeField] private string _deviceName = "";

        [Tooltip("Requested capture rate. Resampled to 24 kHz before sending.")]
        [SerializeField] private int _requestedSampleRate = 24000;

        [Tooltip("Length of the internal mic ring buffer, in seconds.")]
        [SerializeField] private int _clipLengthSeconds = 1;

        [Tooltip("Log device info, RMS level and a no-audio watchdog to the Console.")]
        [SerializeField] private bool _verboseLogging = true;

        /// <summary>Fires with a chunk of mono 24 kHz PCM16 bytes whenever new audio is captured.</summary>
        public event Action<byte[]> OnAudioFrame;

        public bool IsCapturing { get; private set; }

        /// <summary>RMS level (0..1) of the most recent captured frame. Useful to verify real audio.</summary>
        public float LastRms { get; private set; }

        private AudioClip _clip;
        private string _activeDevice;
        private int _captureRate;
        private int _lastReadPosition;
        private float[] _readBuffer;

        private float _watchdogTimer;
        private bool _producedAnyAudio;
        private bool _warnedNoAudio;

        public void StartCapture()
        {
            if (IsCapturing) return;

            if (Microphone.devices.Length == 0)
            {
                Debug.LogError("[Mic] No microphone devices found. Plug in a mic / check Windows sound settings.");
                return;
            }

            _activeDevice = string.IsNullOrEmpty(_deviceName) ? null : _deviceName;
            _clip = Microphone.Start(_activeDevice, loop: true, lengthSec: _clipLengthSeconds, frequency: _requestedSampleRate);
            if (_clip == null)
            {
                Debug.LogError("[Mic] Microphone.Start returned null — device may be in use or blocked.");
                return;
            }

            _captureRate = _clip.frequency; // Actual rate the device gave us.
            _lastReadPosition = 0;
            _readBuffer = new float[_clip.samples * _clip.channels];
            _watchdogTimer = 0f;
            _producedAnyAudio = false;
            _warnedNoAudio = false;
            IsCapturing = true;

            if (_verboseLogging)
            {
                string deviceLabel = _activeDevice ?? $"(default) {Microphone.devices[0]}";
                Debug.Log($"[Mic] capturing on '{deviceLabel}' @ {_captureRate}Hz, {_clip.channels}ch. " +
                          $"Available devices: [{string.Join(", ", Microphone.devices)}]");
            }
        }

        public void StopCapture()
        {
            if (!IsCapturing) return;
            string device = string.IsNullOrEmpty(_deviceName) ? null : _deviceName;
            Microphone.End(device);
            IsCapturing = false;
            _clip = null;
        }

        private void Update()
        {
            if (!IsCapturing || _clip == null) return;

            int micPosition = Microphone.GetPosition(_activeDevice);
            if (micPosition < 0) return;

            int channels = _clip.channels;
            int totalSamples = _clip.samples; // per channel

            int newSamples = micPosition - _lastReadPosition;
            if (newSamples < 0) newSamples += totalSamples; // wrapped

            if (newSamples == 0)
            {
                RunNoAudioWatchdog();
                return;
            }

            // Pull the new frames out of the ring buffer (handles wrap-around).
            var frame = new float[newSamples * channels];
            _clip.GetData(_readBuffer, 0);

            for (int i = 0; i < newSamples; i++)
            {
                int srcFrame = (_lastReadPosition + i) % totalSamples;
                for (int c = 0; c < channels; c++)
                    frame[i * channels + c] = _readBuffer[srcFrame * channels + c];
            }
            _lastReadPosition = micPosition;

            var mono = AudioUtils.DownmixToMono(frame, channels);
            LastRms = ComputeRms(mono);
            _producedAnyAudio = true;

            var resampled = AudioUtils.Resample(mono, _captureRate, RealtimeConstants.AudioSampleRate);
            var pcm = AudioUtils.FloatToPcm16(resampled);

            OnAudioFrame?.Invoke(pcm);
        }

        // Warn once if the mic "started" but GetPosition never advances (Windows mic
        // privacy disabled, wrong default device, or device muted in the OS mixer).
        private void RunNoAudioWatchdog()
        {
            if (_producedAnyAudio || _warnedNoAudio) return;
            _watchdogTimer += Time.deltaTime;
            if (_watchdogTimer > 1.5f)
            {
                _warnedNoAudio = true;
                Debug.LogWarning("[Mic] Started but no audio samples after 1.5s. Check: Windows Settings > " +
                                 "Privacy > Microphone (allow desktop apps), the correct default input device, " +
                                 "and that the mic isn't muted in the system mixer.");
            }
        }

        private static float ComputeRms(float[] samples)
        {
            if (samples == null || samples.Length == 0) return 0f;
            double sum = 0;
            for (int i = 0; i < samples.Length; i++) sum += (double)samples[i] * samples[i];
            return (float)Math.Sqrt(sum / samples.Length);
        }

        private void OnDisable() => StopCapture();
    }
}
