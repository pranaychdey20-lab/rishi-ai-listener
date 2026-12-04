using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Margin
{
    internal sealed class ListeningSession : IDisposable
    {
        private readonly AudioInput pc, microphone;
        public readonly Task Stopped;
        public readonly Task<bool[]> Started;
        private readonly AudioInput[] inputs;
        public string SourceName { get { return pc == null ? "Microphone" : microphone == null ? "PC audio" : "PC audio + mic"; } }
        public double Level { get { return inputs.Max(input => input.Level); } }
        public bool StreamsTranscript { get; private set; }
        public string Partial
        {
            get { return string.Join(" · ", inputs.Select(input => input.Partial).Where(text => text.Length > 0)); }
        }
        public bool HasAudio { get { return inputs.Any(input => input.HasSignal); } }

        public ListeningSession(Library library, Settings settings, Task<SherpaRecognizer> sherpa)
        {
            StreamsTranscript = sherpa != null || settings.LiveParakeet();
            if (!settings.MicrophoneOnly) pc = new AudioInput(library, settings, sherpa, false);
            if (settings.IncludeMicrophone || settings.MicrophoneOnly) microphone = new AudioInput(library, settings, sherpa, true);
            inputs = new[] { pc, microphone }.Where(input => input != null).ToArray();
            Started = Task.WhenAll(inputs.Select(input => input.Started));
            Stopped = WaitForCapture();
        }

        private async Task WaitForCapture()
        {
            if (inputs.Length == 1) { await inputs[0].Captured.ConfigureAwait(false); return; }
            await Task.WhenAny(pc.Captured, microphone.Captured).ConfigureAwait(false);
            Stop();
            await Task.WhenAll(pc.Captured, microphone.Captured).ConfigureAwait(false);
        }

        public void Stop()
        {
            foreach (AudioInput input in inputs) input.Stop();
        }

        public async Task<string> Transcribe(CancellationToken cancellation)
        {
            if (inputs.Length == 1) return await inputs[0].Transcribe(cancellation).ConfigureAwait(false);
            Task<string> computer = pc.Transcribe(cancellation);
            Task<string> room = microphone.Transcribe(cancellation);
            await Task.WhenAll(computer, room).ConfigureAwait(false);
            var sections = new[] { new { Label = "PC audio", Text = computer.Result }, new { Label = "Microphone", Text = room.Result } };
            return string.Join("\n\n", sections.Where(section => !string.IsNullOrWhiteSpace(section.Text)).Select(section => section.Label + ":\n" + section.Text));
        }

        public void Dispose()
        {
            foreach (AudioInput input in inputs) input.Dispose();
        }

        private sealed class AudioInput : IDisposable
        {
            private readonly AudioCapture capture;
            private readonly BlockingCollection<float[]> queue;
            private readonly Task<string> streaming;
            private readonly Whisper whisper;
            private readonly bool parakeet;
            private readonly List<float> heard; // Parakeet live preview: everything heard so far (16 kHz)
            private readonly Task preview;
            private readonly string wave, work;
            private string partial = "";
            public readonly Task<bool> Captured;
            public Task<bool> Started { get { return capture.Started; } }
            public bool HasSignal { get { return Captured.Status == TaskStatus.RanToCompletion && Captured.Result; } }
            public double Level { get { return capture.Level; } }
            public string Partial { get { return Volatile.Read(ref partial); } }

            public AudioInput(Library library, Settings settings, Task<SherpaRecognizer> sherpa, bool microphone)
            {
                work = library.Work;
                bool communications = microphone ? settings.CommunicationsMicrophone : settings.CommunicationsAudio;
                if (sherpa != null)
                {
                    queue = new BlockingCollection<float[]>();
                    capture = new AudioCapture(null, communications, microphone, (audio, count) => queue.Add(audio));
                    streaming = Task.Run(() => LiveTranscript(sherpa));
                }
                else
                {
                    parakeet = settings.Engine() == "Parakeet";
                    whisper = new Whisper();
                    wave = Path.Combine(library.Scratch, Guid.NewGuid().ToString("N") + ".wav");
                    if (settings.LiveParakeet())
                    {
                        // the file is still written for the final, complete transcription; the sound also arrives here as it is heard
                        heard = new List<float>();
                        capture = new AudioCapture(wave, communications, microphone, (audio, count) => { lock (heard) for (int i = 0; i < count; i++) heard.Add(audio[i]); });
                    }
                    else capture = new AudioCapture(wave, communications, microphone);
                }
                Captured = CaptureToEnd();
                if (heard != null) preview = Task.Run(() => LivePreview(library.Scratch));
            }

            /// <summary>Every ~1.5 s, Parakeet reads the last 45 s heard and the live window shows it. Stops when the capture ends.</summary>
            private async Task LivePreview(string scratch)
            {
                int done = 0;
                while (!Captured.IsCompleted)
                {
                    await Task.WhenAny(Captured, Task.Delay(1500)).ConfigureAwait(false);
                    if (Captured.IsCompleted) break;
                    float[] tail;
                    lock (heard)
                    {
                        if (heard.Count < 16000 || heard.Count - done < 8000) continue; // under a second, or nothing new
                        done = heard.Count;
                        int start = Math.Max(0, heard.Count - 45 * 16000);
                        tail = heard.GetRange(start, heard.Count - start).ToArray();
                    }
                    string file = Path.Combine(scratch, Guid.NewGuid().ToString("N") + "-live.wav");
                    try
                    {
                        Parakeet.SaveWave(file, tail);
                        string text = await Parakeet.Transcribe(file, work, CancellationToken.None).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(text)) Volatile.Write(ref partial, text);
                    }
                    catch (Exception error) { if (!(error is IOException) && !(error is InvalidOperationException) && !(error is UnauthorizedAccessException)) throw; }
                    finally { Cli.TryDelete(file); }
                }
            }

            private async Task<bool> CaptureToEnd()
            {
                try { return await capture.Recording.ConfigureAwait(false); }
                finally { if (queue != null) queue.CompleteAdding(); }
            }

            private async Task<string> LiveTranscript(Task<SherpaRecognizer> ready)
            {
                SherpaRecognizer recognizer = await ready.ConfigureAwait(false);
                using (var stream = recognizer.OpenStream())
                {
                    float[] batch = new float[3200];
                    int length = 0;
                    foreach (float[] packet in queue.GetConsumingEnumerable())
                    {
                        int offset = 0;
                        while (offset < packet.Length)
                        {
                            int count = Math.Min(batch.Length - length, packet.Length - offset);
                            Array.Copy(packet, offset, batch, length, count);
                            offset += count;
                            length += count;
                            if (length != batch.Length) continue;
                            Volatile.Write(ref partial, stream.Accept(batch, length));
                            length = 0;
                        }
                    }
                    if (length > 0) stream.Accept(batch, length);
                    return stream.Finish();
                }
            }

            public void Stop() { capture.Stop(); }

            public async Task<string> Transcribe(CancellationToken cancellation)
            {
                if (!await Captured.ConfigureAwait(false)) return "";
                cancellation.ThrowIfCancellationRequested();
                if (streaming != null)
                {
                    var canceled = new TaskCompletionSource<bool>();
                    using (cancellation.Register(() => canceled.TrySetResult(true)))
                    {
                        await Task.WhenAny(streaming, canceled.Task).ConfigureAwait(false);
                        cancellation.ThrowIfCancellationRequested();
                        return await streaming.ConfigureAwait(false);
                    }
                }
                if (preview != null) { try { await preview.ConfigureAwait(false); } catch (Exception) { } } // the last preview finishes first
                if (parakeet) return await Parakeet.Transcribe(wave, work, cancellation).ConfigureAwait(false);
                return await whisper.Transcribe(wave, work, cancellation).ConfigureAwait(false);
            }

            public void Dispose()
            {
                capture.Dispose();
                if (wave != null) Cli.TryDelete(wave);
                if (streaming != null) streaming.ContinueWith(task =>
                {
                    if (task.IsFaulted) GC.KeepAlive(task.Exception);
                    queue.Dispose();
                }, TaskScheduler.Default);
            }
        }
    }
}
