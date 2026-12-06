using System;
using System.Diagnostics;

namespace Margin
{
    public sealed class ReplySample
    {
        public long? FirstTextMilliseconds { get; set; }
        public long TotalMilliseconds { get; set; }
        public double? TokensPerSecond { get; set; }
        public double? CharactersPerSecond { get; set; }
        public bool Buffered { get; set; }
    }

    internal sealed class ReplyMeasurement
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private int chunks, characters, firstChunkLength;
        private long? firstText, lastText;
        private long? visibleTokens;
        private bool hiddenReasoning;
        public readonly bool Benchmark;

        public ReplyMeasurement(bool benchmark = false) { Benchmark = benchmark; }

        public void Text(string delta)
        {
            if (string.IsNullOrWhiteSpace(delta)) return;
            long elapsed = clock.ElapsedMilliseconds;
            if (!firstText.HasValue) { firstText = elapsed; firstChunkLength = delta.Length; }
            chunks++;
            characters += delta.Length;
            lastText = elapsed;
        }

        public void Reasoning() { hiddenReasoning = true; }

        public void OutputUsage(long? output, long? reasoning)
        {
            if (output.HasValue && (reasoning.HasValue || !hiddenReasoning))
                visibleTokens = Math.Max(0, output.Value - (reasoning ?? 0));
        }

        public ReplySample Complete()
        {
            var result = new ReplySample { FirstTextMilliseconds = firstText,
                TotalMilliseconds = clock.ElapsedMilliseconds, Buffered = !firstText.HasValue };
            if (chunks < 2 || !lastText.HasValue || lastText.Value <= firstText.Value) return result;
            double seconds = (lastText.Value - firstText.Value) / 1000d;
            result.CharactersPerSecond = (characters - firstChunkLength) / seconds;
            // A gateway may group several tokens into the first chunk. This is an estimate from its usage.
            if (visibleTokens.HasValue && visibleTokens.Value > 1)
                result.TokensPerSecond = (visibleTokens.Value - 1) / seconds;
            return result;
        }
    }
}