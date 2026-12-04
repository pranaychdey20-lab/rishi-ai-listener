using System;
using System.Threading.Tasks;

namespace Margin
{
    internal sealed class LivePreviewAudio
    {
        private const int OpeningSamples = 9600, UpdateSamples = 7200, TrailingSamples = 3840;
        // This gate only schedules live previews. The recorder writes every sample to the final WAV.
        internal const float QuietFloor = .0007f;
        private readonly float[] ring = new float[20 * 16000];
        private readonly object gate = new object();
        private long captured, previousEnd, voiceEnd, previousVoice;
        private TaskCompletionSource<bool> ready;

        private bool HasNewSpeech
        {
            get
            {
                return captured >= OpeningSamples &&
                    (voiceEnd > previousVoice && captured - previousEnd >= UpdateSamples ||
                     voiceEnd > 0 && previousEnd < voiceEnd + TrailingSamples && captured >= voiceEnd + TrailingSamples);
            }
        }

        public void Append(float[] samples, int count)
        {
            lock (gate)
            {
                int skip = Math.Max(0, count - ring.Length);
                int start = (int)((captured + skip) % ring.Length);
                int first = Math.Min(count - skip, ring.Length - start);
                Array.Copy(samples, skip, ring, start, first);
                Array.Copy(samples, skip + first, ring, 0, count - skip - first);
                for (int i = count - 1; i >= 0; i--)
                {
                    if (Math.Abs(samples[i]) < QuietFloor) continue;
                    voiceEnd = captured + i + 1;
                    break;
                }
                captured += count;
                if (ready != null && HasNewSpeech)
                {
                    ready.TrySetResult(true);
                    ready = null;
                }
            }
        }

        public Task WaitForSpeech()
        {
            lock (gate)
            {
                if (HasNewSpeech) return Task.FromResult(true);
                if (ready == null) ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                return ready.Task;
            }
        }

        public float[] Take()
        {
            lock (gate)
            {
                int length = (int)Math.Min(captured, ring.Length);
                int start = (int)((captured - length) % ring.Length);
                int first = Math.Min(length, ring.Length - start);
                var audio = new float[length];
                Array.Copy(ring, start, audio, 0, first);
                Array.Copy(ring, 0, audio, first, length - first);
                previousEnd = captured;
                previousVoice = voiceEnd;
                return audio;
            }
        }
    }
}
