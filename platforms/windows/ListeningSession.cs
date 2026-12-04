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
        public event Action PartialChanged;
        private readonly AudioInput[] inputs;
        public bool UsesNemotron { get; private set; }
        private readonly bool usesParakeet;
        private int speechReleased;
        public string SourceName { get { return pc == null ? "Microphone" : microphone == null ? "PC audio" : "PC audio + mic"; } }
        public double Level { get { return inputs.Max(input => input.Level); } }
        public bool StreamsTranscript { get; private set; }
        public string Partial
        {
            get { return inputs.Length == 1 ? inputs[0].Partial : string.Join(" · ", inputs.Select(input => input.Partial).Where(text => text.Length > 0)); }
        }
        public bool HasAudio { get { return inputs.Any(input => input.HasSignal); } }

        public ListeningSession(Library library, Settings settings, Task<SherpaRecognizer> sherpa)
        {
            UsesNemotron = sherpa != null;
            usesParakeet = settings.Engine() == "Parakeet";
            StreamsTranscript = sherpa != null || settings.LiveParakeet();
            if (!settings.MicrophoneOnly) pc = new AudioInput(library, settings, sherpa, false, OnPartialChanged);
            if (settings.IncludeMicrophone || settings.MicrophoneOnly) microphone = new AudioInput(library, settings, sherpa, true, OnPartialChanged);
            inputs = new[] { pc, microphone }.Where(input => input != null).ToArray();
            Started = Task.WhenAll(inputs.Select(input => input.Started));
            Stopped = WaitForCapture();
        }

        private void OnPartialChanged()
        {
            var changed = PartialChanged;
            if (changed != null) changed();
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

        public async Task ReleaseSpeechAsync()
        {
            if (Interlocked.Exchange(ref speechReleased, 1) != 0) return;
            await Task.WhenAll(inputs.Select(input => input.StopSpeechAsync())).ConfigureAwait(false);
            if (usesParakeet) await Parakeet.MarkIdleAsync().ConfigureAwait(false);
        }

        public void Dispose()
        {
            foreach (AudioInput input in inputs) input.Dispose();
        }

        private sealed class AudioInput : IDisposable
        {
            private readonly AudioCapture capture;
            private readonly CancellationTokenSource stopSpeech = new CancellationTokenSource();
            private readonly BlockingCollection<float[]> queue;
            private readonly Task<string> streaming;
            private readonly Whisper whisper;
            private readonly bool parakeet;
            private readonly LivePreviewAudio heard;
            private readonly Task preview, liveStartup;
            private readonly string wave, work;
            private readonly Action partialChanged;
            private string partial = "";
            public readonly Task<bool> Captured;
            public Task<bool> Started { get { return capture.Started; } }
            public bool HasSignal { get { return Captured.Status == TaskStatus.RanToCompletion && Captured.Result; } }
            public double Level { get { return capture.Level; } }
            public string Partial { get { return Volatile.Read(ref partial); } }

            public AudioInput(Library library, Settings settings, Task<SherpaRecognizer> sherpa, bool microphone, Action partialChanged)
            {
                this.partialChanged = partialChanged;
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
                        heard = new LivePreviewAudio();
                        capture = new AudioCapture(wave, communications, microphone, heard.Append);
                    }
                    else capture = new AudioCapture(wave, communications, microphone, levelQuietSpeech: whisper != null);
                }
                Captured = CaptureToEnd();
                if (heard != null)
                {
                    liveStartup = Task.Run(() => Parakeet.PrepareLive(work, stopSpeech.Token));
                    preview = Task.Run(() => LivePreview(library.Scratch));
                }
            }

            /// <summary>Decode the buffered opening speech as soon as the live worker is ready.</summary>
            private async Task LivePreview(string scratch)
            {
                await liveStartup.ConfigureAwait(false);
                var canceled = Task.Delay(Timeout.Infinite, stopSpeech.Token);
                while (!Captured.IsCompleted && !stopSpeech.IsCancellationRequested)
                {
                    await Task.WhenAny(Captured, canceled, heard.WaitForSpeech()).ConfigureAwait(false);
                    if (Captured.IsCompleted || stopSpeech.IsCancellationRequested) break;
                    float[] tail = heard.Take();
                    if (Captured.IsCompleted || stopSpeech.IsCancellationRequested) break;
                    string file = Path.Combine(scratch, Guid.NewGuid().ToString("N") + "-live.wav");
                    try
                    {
                        Parakeet.SaveWave(file, tail);
                        string text = await Parakeet.Transcribe(file, work, stopSpeech.Token).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(text)) PublishPartial(text);
                    }
                    catch (OperationCanceledException) { if (!stopSpeech.IsCancellationRequested) throw; break; }
                    catch (Exception error) { if (!(error is IOException) && !(error is InvalidOperationException) && !(error is UnauthorizedAccessException)) throw; }
                    finally { Cli.TryDelete(file); }
                    await Task.WhenAny(Captured, Task.Delay(850, stopSpeech.Token)).ConfigureAwait(false);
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
                    float[] batch = new float[1280];
                    int length = 0;
                    foreach (float[] packet in queue.GetConsumingEnumerable(stopSpeech.Token))
                    {
                        int offset = 0;
                        while (offset < packet.Length)
                        {
                            int count = Math.Min(batch.Length - length, packet.Length - offset);
                            Array.Copy(packet, offset, batch, length, count);
                            offset += count;
                            length += count;
                            if (length != batch.Length) continue;
                            PublishPartial(stream.Accept(batch, length));
                            length = 0;
                        }
                    }
                    if (length > 0) stream.Accept(batch, length);
                    return stream.Finish();
                }
            }

            private void PublishPartial(string value)
            {
                if (value == Partial) return;
                Volatile.Write(ref partial, value);
                partialChanged();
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
                if (preview != null)
                {
                    using (cancellation.Register(() => stopSpeech.Cancel()))
                        try { await preview.ConfigureAwait(false); } catch (Exception error) { System.Diagnostics.Trace.WriteLine(error.Message); }
                    cancellation.ThrowIfCancellationRequested();
                }
                if (parakeet) return await Parakeet.Transcribe(wave, work, cancellation).ConfigureAwait(false);
                return await whisper.Transcribe(wave, work, cancellation).ConfigureAwait(false);
            }

            public async Task StopSpeechAsync()
            {
                stopSpeech.Cancel();
                var tasks = new[] { streaming, liveStartup, preview }.Where(task => task != null);
                try { await Task.WhenAll(tasks).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception error) { System.Diagnostics.Trace.WriteLine(error.Message); }
            }

            public void Dispose()
            {
                stopSpeech.Dispose();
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
