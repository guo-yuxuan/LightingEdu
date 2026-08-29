using System;

namespace OpenAIRealtime.Audio
{
    /// <summary>
    /// PCM conversion + resampling helpers. The Realtime API uses mono, little-endian
    /// 16-bit PCM at 24 kHz; Unity's microphone/audio runs at the device/output rate,
    /// so we convert at the boundaries.
    /// </summary>
    public static class AudioUtils
    {
        /// <summary>Converts float samples in [-1,1] to little-endian PCM16 bytes.</summary>
        public static byte[] FloatToPcm16(float[] samples, int offset, int count)
        {
            var bytes = new byte[count * 2];
            int b = 0;
            for (int i = 0; i < count; i++)
            {
                float f = samples[offset + i];
                if (f > 1f) f = 1f; else if (f < -1f) f = -1f;
                short s = (short)Math.Round(f * 32767f);
                bytes[b++] = (byte)(s & 0xFF);
                bytes[b++] = (byte)((s >> 8) & 0xFF);
            }
            return bytes;
        }

        public static byte[] FloatToPcm16(float[] samples) => FloatToPcm16(samples, 0, samples.Length);

        /// <summary>Converts little-endian PCM16 bytes to float samples in [-1,1].</summary>
        public static float[] Pcm16ToFloat(byte[] pcm)
        {
            int count = pcm.Length / 2;
            var floats = new float[count];
            for (int i = 0; i < count; i++)
            {
                short s = (short)(pcm[i * 2] | (pcm[i * 2 + 1] << 8));
                floats[i] = s / 32768f;
            }
            return floats;
        }

        /// <summary>
        /// Linear resample of a mono float buffer from <paramref name="sourceRate"/> to
        /// <paramref name="targetRate"/>. Adequate for speech; swap for a windowed-sinc
        /// resampler if you need higher fidelity.
        /// </summary>
        public static float[] Resample(float[] input, int sourceRate, int targetRate)
        {
            if (sourceRate == targetRate || input.Length == 0)
                return input;

            double ratio = (double)targetRate / sourceRate;
            int outLength = (int)Math.Floor(input.Length * ratio);
            var output = new float[outLength];

            for (int i = 0; i < outLength; i++)
            {
                double srcPos = i / ratio;
                int idx = (int)srcPos;
                double frac = srcPos - idx;
                float a = input[idx];
                float b = idx + 1 < input.Length ? input[idx + 1] : a;
                output[i] = (float)(a + (b - a) * frac);
            }
            return output;
        }

        /// <summary>Downmixes interleaved multi-channel audio to mono by averaging.</summary>
        public static float[] DownmixToMono(float[] interleaved, int channels)
        {
            if (channels <= 1) return interleaved;
            int frames = interleaved.Length / channels;
            var mono = new float[frames];
            for (int f = 0; f < frames; f++)
            {
                float sum = 0f;
                for (int c = 0; c < channels; c++)
                    sum += interleaved[f * channels + c];
                mono[f] = sum / channels;
            }
            return mono;
        }
    }
}
