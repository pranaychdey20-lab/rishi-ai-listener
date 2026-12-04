using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Margin
{
    // The private pipe retains an already used CUDA model for a bounded idle interval.
    internal static class WhisperWorker
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1);
        private static Process child;
        private static StreamWriter input;
        private static bool unavailable, exiting;
        private static readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        internal const int IdleMilliseconds = 10 * 60 * 1000;
        private static readonly Timer idle = new Timer(Expire);
        private static long idleSince;

        public static async Task<string> Request(string dll, string model, string cache, string work, string wave, CancellationToken cancellation)
        {
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, shutdown.Token))
            {
                CancellationToken token = linked.Token;
                await Gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (unavailable || exiting) return null;
                    idle.Change(Timeout.Infinite, Timeout.Infinite);
                    idleSince = 0;
                    if (child != null && child.HasExited) CloseChild();
                    if (child == null)
                    {
                        child = Cli.Start(typeof(Program).Assembly.Location, new[] { "--whisper-worker", dll, model }, work,
                            new System.Collections.Generic.Dictionary<string, string> { { "CUDA_CACHE_PATH", cache } });
                        child.BeginErrorReadLine();
                        input = Cli.Input(child);
                        if (await Read(token).ConfigureAwait(false) != "READY") throw new IOException("Whisper worker failed to initialize.");
                    }
                    await input.WriteLineAsync(Convert.ToBase64String(Encoding.UTF8.GetBytes(wave))).ConfigureAwait(false);
                    string line = await Read(token).ConfigureAwait(false);
                    if (line == null || !line.StartsWith("OK ", StringComparison.Ordinal)) throw new IOException("Whisper worker did not return a transcript.");
                    return Encoding.UTF8.GetString(Convert.FromBase64String(line.Substring(3)));
                }
                catch (OperationCanceledException) { CloseChild(); throw; }
                catch (Exception error)
                {
                    if (!(error is IOException) && !(error is InvalidOperationException) && !(error is System.ComponentModel.Win32Exception) && !(error is FormatException)) throw;
                    CloseChild();
                    unavailable = true;
                    return null;
                }
                finally
                {
                    if (child != null && !exiting)
                    {
                        idleSince = Stopwatch.GetTimestamp();
                        idle.Change(IdleMilliseconds, Timeout.Infinite);
                    }
                    Gate.Release();
                }
            }
        }

        private static async Task<string> Read(CancellationToken cancellation)
        {
            Process process = child;
            using (cancellation.Register(() => Cli.Kill(process)))
            {
                string result = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                return result;
            }
        }

        private static void CloseChild()
        {
            if (child == null) return;
            Cli.Kill(child);
            if (input != null) try { input.Dispose(); } catch (IOException) { }
            child.WaitForExit(1500);
            child.Dispose();
            child = null;
            input = null;
        }

        private static void Expire(object state)
        {
            if (!Gate.Wait(0)) return;
            try
            {
                if (child == null || idleSince == 0) return;
                long age = (Stopwatch.GetTimestamp() - idleSince) * 1000 / Stopwatch.Frequency;
                if (age >= IdleMilliseconds) CloseChild();
                else idle.Change((int)(IdleMilliseconds - age), Timeout.Infinite);
            }
            finally { Gate.Release(); }
        }

        public static void Release()
        {
            idle.Change(Timeout.Infinite, Timeout.Infinite);
            if (!Gate.Wait(0)) return;
            try { CloseChild(); }
            finally { Gate.Release(); }
        }

        public static void Stop()
        {
            exiting = true;
            shutdown.Cancel();
            Release();
        }

        public static void Run(string dll, string model)
        {
            using (var lines = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8))
            using (var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true })
            {
                IntPtr context = IntPtr.Zero;
                IntPtr language = IntPtr.Zero;
                try
                {
                    if (LoadLibraryEx(dll, IntPtr.Zero, 0x00001100u) == IntPtr.Zero || Marshal.PtrToStringAnsi(Api.whisper_version()) != "1.8.3") return;
                    var contextParams = Api.whisper_context_default_params();
                    contextParams.Gpu = 1;
                    contextParams.Flash = 1;
                    context = Api.whisper_init_from_file_with_params_no_state(Encoding.UTF8.GetBytes(model + "\0"), contextParams);
                    if (context == IntPtr.Zero) return;
                    language = Marshal.StringToHGlobalAnsi("en");
                    IntPtr defaults = Api.whisper_full_default_params_by_ref(0);
                    var parameters = (FullParams)Marshal.PtrToStructure(defaults, typeof(FullParams));
                    Api.whisper_free_params(defaults);
                    parameters.Strategy = 1;
                    parameters.Threads = Math.Max(2, Math.Min(8, Environment.ProcessorCount / 2));
                    parameters.Language = language;
                    parameters.NoTimestamps = 1;
                    parameters.PrintProgress = parameters.PrintTimes = parameters.PrintRealtime = 0;
                    parameters.BeamSize = parameters.BestOf = 5;
                    output.WriteLine("READY");
                    string line;
                    while ((line = lines.ReadLine()) != null)
                    {
                        string wave = Encoding.UTF8.GetString(Convert.FromBase64String(line));
                        float[] samples = ReadWave(wave);
                        IntPtr state = Api.whisper_init_state(context);
                        if (state == IntPtr.Zero) return;
                        try
                        {
                            var options = parameters;
                            if (samples.Length > 30 * 16000)
                            {
                                options.NoTimestamps = 0;
                                options.TextContext = 0;
                            }
                            if (Api.whisper_full_with_state(context, state, options, samples, samples.Length) != 0) return;
                            var text = new StringBuilder();
                            int count = Api.whisper_full_n_segments_from_state(state);
                            for (int i = 0; i < count; i++) text.AppendLine(ReadUtf8(Api.whisper_full_get_segment_text_from_state(state, i)));
                            output.WriteLine("OK " + Convert.ToBase64String(Encoding.UTF8.GetBytes(text.ToString().Trim())));
                        }
                        finally { Api.whisper_free_state(state); }
                    }
                }
                catch (Exception error) { Console.Error.WriteLine(error.Message); }
                finally
                {
                    if (language != IntPtr.Zero) Marshal.FreeHGlobal(language);
                    if (context != IntPtr.Zero) Api.whisper_free(context);
                }
            }
        }

        private static float[] ReadWave(string path)
        {
            using (var input = new BinaryReader(File.OpenRead(path)))
            {
                if (input.ReadUInt32() != 0x46464952u) throw new InvalidDataException("Expected a PCM WAV recording.");
                input.ReadUInt32();
                if (input.ReadUInt32() != 0x45564157u) throw new InvalidDataException("Expected a PCM WAV recording.");
                bool pcm = false;
                while (input.BaseStream.Length - input.BaseStream.Position >= 8)
                {
                    uint type = input.ReadUInt32();
                    int size = input.ReadInt32();
                    long next = input.BaseStream.Position + size + (size & 1);
                    if (size < 0 || next > input.BaseStream.Length) break;
                    if (type == 0x20746d66u && size >= 16)
                    {
                        pcm = input.ReadInt16() == 1 && input.ReadInt16() == 1 && input.ReadInt32() == 16000;
                        if (!pcm) break;
                        input.BaseStream.Position += 6;
                        pcm = input.ReadInt16() == 16;
                    }
                    if (type == 0x61746164u && pcm && size > 0 && size <= 64 * 1024 * 1024 && (size & 1) == 0)
                    {
                        var samples = new float[size / 2];
                        for (int i = 0; i < samples.Length; i++) samples[i] = input.ReadInt16() / 32768f;
                        return samples;
                    }
                    input.BaseStream.Position = next;
                }
                throw new InvalidDataException("Expected a 16 kHz mono PCM recording.");
            }
        }

        private static string ReadUtf8(IntPtr text)
        {
            if (text == IntPtr.Zero) return "";
            int count = 0;
            while (Marshal.ReadByte(text, count) != 0) count++;
            var bytes = new byte[count];
            Marshal.Copy(text, bytes, 0, count);
            return Encoding.UTF8.GetString(bytes);
        }

        // Layout follows whisper.h in the pinned whisper.cpp 1.8.3 CUDA release.
        [StructLayout(LayoutKind.Sequential)] private struct ContextParams
        {
            public byte Gpu, Flash;
            public int Device;
            public byte Dtw;
            public int Preset, Top;
            public UIntPtr HeadsCount;
            public IntPtr Heads;
            public UIntPtr Memory;
        }

        [StructLayout(LayoutKind.Sequential)] private struct FullParams
        {
            public int Strategy, Threads, TextContext, Offset, Duration;
            public byte Translate, NoContext, NoTimestamps, SingleSegment, PrintSpecial, PrintProgress, PrintRealtime, PrintTimes, TokenTimestamps;
            public float TokenThreshold, TokenSumThreshold;
            public int SegmentLength;
            public byte SplitOnWord;
            public int MaxTokens;
            public byte Debug;
            public int AudioContext;
            public byte Diarize;
            public IntPtr SuppressRegex, InitialPrompt;
            public byte CarryPrompt;
            public IntPtr PromptTokens;
            public int PromptTokenCount;
            public IntPtr Language;
            public byte AutoLanguage, SuppressBlank, SuppressNonSpeech;
            public float Temperature, InitialTimestamp, LengthPenalty, TemperatureStep, Entropy, LogProbability, NoSpeech;
            public int BestOf, BeamSize;
            public float Patience;
            public IntPtr SegmentCallback, SegmentData, ProgressCallback, ProgressData, EncoderCallback, EncoderData, AbortCallback, AbortData, LogitsCallback, LogitsData;
            public IntPtr Grammar;
            public UIntPtr GrammarCount, StartRule;
            public float GrammarPenalty;
            public byte Vad;
            public IntPtr VadPath;
            public float VadThreshold;
            public int MinimumSpeech, MinimumSilence;
            public float MaximumSpeech;
            public int SpeechPadding;
            public float SpeechOverlap;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        private static class Api
        {
            private const string Dll = "whisper.dll";
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr whisper_version();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern ContextParams whisper_context_default_params();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr whisper_init_from_file_with_params_no_state(byte[] path, ContextParams config);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr whisper_full_default_params_by_ref(int strategy);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void whisper_free_params(IntPtr config);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr whisper_init_state(IntPtr context);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int whisper_full_with_state(IntPtr context, IntPtr state, FullParams config, [In] float[] samples, int count);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int whisper_full_n_segments_from_state(IntPtr state);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr whisper_full_get_segment_text_from_state(IntPtr state, int index);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void whisper_free_state(IntPtr state);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void whisper_free(IntPtr context);
        }
    }
}
