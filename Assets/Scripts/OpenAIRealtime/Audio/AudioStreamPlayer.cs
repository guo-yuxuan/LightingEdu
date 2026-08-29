using OpenAIRealtime.Protocol;
using UnityEngine;

namespace OpenAIRealtime.Audio
{
    /// <summary>
    /// Plays streamed assistant audio with low latency. Incoming PCM float chunks
    /// (24 kHz mono) are pushed into a thread-safe ring buffer; a streaming
    /// <see cref="AudioClip"/> pulls from it on the audio thread, so playback starts
    /// almost immediately and tolerates jitter. Underruns produce silence.
    ///
    /// Call <see cref="EnqueueSamples"/> from the client's OnAudioDelta, and
    /// <see cref="Flush"/> on barge-in / response cancel to stop mid-utterance.
    /// </summary>
    [RequireComponent(typeof(AudioSource))]
    public class AudioStreamPlayer : MonoBehaviour
    {
        [Tooltip("Ring buffer capacity in seconds of 24 kHz audio. Big enough to hold a whole " +
                 "reply (OpenAI sends faster than realtime) so nothing is dropped.")]
        [SerializeField] private float _bufferSeconds = 60f;

        [Tooltip("Jitter buffer: wait until this many seconds are buffered before (re)starting " +
                 "playback. Bigger = smoother but more latency. Over a proxy/bursty net use 0.4-0.8.")]
        [SerializeField] private float _prebufferSeconds = 0.4f;

        [Tooltip("Log to the Console each time playback runs dry (helps confirm stutter cause).")]
        [SerializeField] private bool _logUnderruns = false;

        private AudioSource _source;

        // Lock-protected ring buffer of float samples.
        private float[] _ring;
        private int _writeIndex;
        private int _readIndex;
        private int _available;
        private readonly object _lock = new object();

        // Jitter buffer state: while draining is false we accumulate silence-out until
        // _prebufferSamples are available, then drain until the buffer empties again.
        private int _prebufferSamples;
        private bool _draining;
        private int _underrunCount;   // incremented on the audio thread
        private int _loggedUnderruns; // main-thread mirror for logging

        /// <summary>Approximate number of buffered samples not yet played.</summary>
        public int BufferedSamples { get { lock (_lock) { return _available; } } }

        private void Awake()
        {
            int sampleRate = RealtimeConstants.AudioSampleRate;
            _ring = new float[Mathf.CeilToInt(sampleRate * _bufferSeconds)];
            _prebufferSamples = Mathf.Max(1, Mathf.CeilToInt(sampleRate * _prebufferSeconds));

            _source = GetComponent<AudioSource>();
            _source.loop = true;
            _source.spatialBlend = 0f; // 2D by default; set to 3D externally if desired.

            // Streaming clip: Unity calls OnPcmRead on the audio thread to pull samples.
            // A moderate length plus an explicit set-position callback makes the loop
            // boundary seamless (our reader serves from the ring regardless of position).
            var clip = AudioClip.Create(
                "RealtimeOutput",
                lengthSamples: sampleRate * 30,
                channels: 1,
                frequency: sampleRate,
                stream: true,
                pcmreadercallback: OnPcmRead,
                pcmsetpositioncallback: OnPcmSetPosition);

            _source.clip = clip;
            _source.Play();
        }

        /// <summary>Pushes decoded mono float samples to the playback buffer.</summary>
        public void EnqueueSamples(float[] samples)
        {
            if (samples == null || samples.Length == 0) return;
            lock (_lock)
            {
                for (int i = 0; i < samples.Length; i++)
                {
                    if (_available >= _ring.Length)
                    {
                        // Overflow: drop oldest sample to keep latency bounded.
                        _readIndex = (_readIndex + 1) % _ring.Length;
                        _available--;
                    }
                    _ring[_writeIndex] = samples[i];
                    _writeIndex = (_writeIndex + 1) % _ring.Length;
                    _available++;
                }
            }
        }

        /// <summary>Drops all buffered audio (use on barge-in / cancel).</summary>
        public void Flush()
        {
            lock (_lock)
            {
                _readIndex = _writeIndex;
                _available = 0;
                _draining = false; // re-buffer before the next utterance
            }
        }

        // Called by Unity when the streaming clip loops/seeks. We stream continuously
        // from the ring buffer and ignore clip position, so this is intentionally empty.
        private void OnPcmSetPosition(int newPosition) { }

        // Runs on the audio thread.
        private void OnPcmRead(float[] data)
        {
            lock (_lock)
            {
                // Hold playback (output silence) until we have a cushion of samples.
                if (!_draining)
                {
                    if (_available >= _prebufferSamples) _draining = true;
                    else { System.Array.Clear(data, 0, data.Length); return; }
                }

                for (int i = 0; i < data.Length; i++)
                {
                    if (_available > 0)
                    {
                        data[i] = _ring[_readIndex];
                        _readIndex = (_readIndex + 1) % _ring.Length;
                        _available--;
                    }
                    else
                    {
                        data[i] = 0f;             // underrun
                        if (_draining)            // count once at the moment it runs dry
                        {
                            _draining = false;    // wait for the cushion to refill before resuming
                            _underrunCount++;
                        }
                    }
                }
            }
        }

        private void Update()
        {
            if (_logUnderruns && _underrunCount != _loggedUnderruns)
            {
                _loggedUnderruns = _underrunCount;
                Debug.LogWarning($"[Player] audio underrun #{_underrunCount} — buffer ran dry mid-reply. " +
                                 "Raise Prebuffer Seconds (e.g. 0.4) or improve network/proxy latency.");
            }
        }
    }
}
