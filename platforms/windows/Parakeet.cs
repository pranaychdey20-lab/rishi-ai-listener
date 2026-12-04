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
    // A Python worker keeps the model on the GPU; it is stopped after two idle minutes to free the memory.
    internal static class Parakeet
    {
        public static string Folder { get { return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\tools\parakeet")); } }
        private static string Python { get { return Path.Combine(Folder, @"env\Scripts\python.exe"); } }
        public static bool Installed
        {
            get { return File.Exists(Python) && File.Exists(Path.Combine(Folder, "worker.py")) && File.Exists(Path.Combine(Folder, @"model\encoder-model.onnx.data")); }
        }

        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1);
        private static readonly Timer idle = new Timer(state => Stop());
        private static Process child;
        private static StreamWriter input;

        /// <summary>16 kHz mono 16-bit PCM WAV of the given samples.</summary>
        public static void SaveWave(string path, float[] samples)
        {
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + samples.Length * 2);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
                writer.Write(16000); writer.Write(32000); writer.Write((short)2); writer.Write((short)16);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("data")); writer.Write(samples.Length * 2);
                foreach (float sample in samples) writer.Write((short)Math.Max(-32768, Math.Min(32767, sample * 32767)));
            }
        }

        public static Task Warm(string work) { return Run(null, work, CancellationToken.None); }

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
                if (child != null) idle.Change(120000, Timeout.Infinite);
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
            child.Dispose();
            child = null;
            input = null;
        }

        public static void Stop()
        {
            if (!Gate.Wait(0)) return;
            try { Close(); }
            finally { Gate.Release(); }
        }
    }
}
