using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Margin
{
    // NVIDIA Parakeet TDT 0.6B v2 (English) through ONNX Runtime DirectML, set up by Setup-Voice.ps1 -Engine Parakeet.
    // Keep the previously used worker resident until its transcription idle lease expires.
    internal static class Parakeet
    {
        public static string Folder { get { return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\tools\parakeet")); } }
        private static string Python { get { return Path.Combine(Folder, @"env\Scripts\python.exe"); } }
        public static bool Installed
        {
            get { return File.Exists(Python) && File.Exists(Path.Combine(Folder, "worker.py")) && File.Exists(Path.Combine(Folder, @"model\encoder-model.onnx.data")); }
        }

        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1);
        private static readonly Timer idle = new Timer(Expire);
        private static long idleSince;
        private static Process child;
        private static StreamWriter input;

        /// <summary>16 kHz mono 16-bit PCM WAV of the given samples.</summary>
        public static void SaveWave(string path, float[] samples)
        {
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                var body = new byte[samples.Length * 2];
                for (int i = 0; i < samples.Length; i++)
                {
                    short sample = (short)Math.Max(-32768, Math.Min(32767, samples[i] * 32767));
                    body[2 * i] = (byte)sample;
                    body[2 * i + 1] = (byte)(sample >> 8);
                }
                AudioCapture.WriteHeader(writer, body.Length);
                writer.Write(body);
            }
        }

        public static Task PrepareLive(string work, CancellationToken cancellation) { return Run(null, work, cancellation); }

        public static async Task<string> Transcribe(string wave, string work, CancellationToken cancellation)
        {
            if (!Installed) throw new InvalidOperationException("Install Parakeet in Settings > Voice models.");
            return await Run(wave, work, cancellation).ConfigureAwait(false);
        }

        private static async Task<string> Run(string wave, string work, CancellationToken cancellation)
        {
            if (!Installed) return null;
            await Gate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                idle.Change(Timeout.Infinite, Timeout.Infinite);
                idleSince = 0;
                if (child != null && child.HasExited) Close();
                if (child == null)
                {
                    child = Cli.Start(Python, new[] { Path.Combine(Folder, "worker.py"), Path.Combine(Folder, "model") }, work);
                    child.ErrorDataReceived += (sender, args) => { };
                    child.BeginErrorReadLine();
                    input = Cli.Input(child);
                    string ready = await Read(cancellation).ConfigureAwait(false);
                    if (ready == null || !ready.StartsWith("READY", StringComparison.Ordinal)) { Close(); throw new IOException("Parakeet did not start."); }
                }
                if (wave == null) return null;
                await input.WriteLineAsync(new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "wav", wave } })).ConfigureAwait(false);
                string line = await Read(cancellation).ConfigureAwait(false);
                if (line == null) { Close(); throw new IOException("Parakeet stopped."); }
                var reply = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(line);
                if (reply.ContainsKey("error")) throw new IOException("Parakeet: " + reply["error"]);
                var segments = ((System.Collections.ArrayList)reply["segments"]).Cast<Dictionary<string, object>>();
                return string.Join(" ", segments.Select(segment => Convert.ToString(segment["text"]).Trim()).Where(text => text.Length > 0));
            }
            catch (OperationCanceledException) { Close(); throw; }
            finally
            {
                Gate.Release();
            }
        }

        private static async Task<string> Read(CancellationToken cancellation)
        {
            Process process = child;
            using (cancellation.Register(() => Cli.Kill(process)))
            {
                string line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                return line;
            }
        }

        private static void Close()
        {
            if (child == null) return;
            Cli.Kill(child);
            try { if (input != null) input.Dispose(); } catch (IOException) { }
            child.WaitForExit(1500);
            child.Dispose();
            child = null;
            input = null;
        }

        public static async Task MarkIdleAsync()
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (child == null) return;
                idleSince = Stopwatch.GetTimestamp();
                idle.Change(WhisperWorker.IdleMilliseconds, Timeout.Infinite);
            }
            finally { Gate.Release(); }
        }

        private static void Expire(object state)
        {
            if (!Gate.Wait(0)) return;
            try
            {
                if (child == null || idleSince == 0) return;
                long age = (Stopwatch.GetTimestamp() - idleSince) * 1000 / Stopwatch.Frequency;
                if (age >= WhisperWorker.IdleMilliseconds) Close();
                else idle.Change((int)(WhisperWorker.IdleMilliseconds - age), Timeout.Infinite);
            }
            finally { Gate.Release(); }
        }

        public static void Stop()
        {
            idle.Change(Timeout.Infinite, Timeout.Infinite);
            if (!Gate.Wait(0)) return;
            try { Close(); }
            finally { Gate.Release(); }
        }
    }
}
