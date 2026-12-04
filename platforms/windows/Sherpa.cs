using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Margin
{
    internal sealed class SherpaRecognizer : IDisposable
    {
        private static readonly string Folder = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\tools\sherpa"));
        private static readonly string[] Models = { "encoder.onnx", "decoder.onnx", "joiner.onnx", "tokens.txt" };
        private static readonly string[] NemotronModels = { "encoder.int8.onnx", "decoder.int8.onnx", "joiner.int8.onnx", "tokens.txt" };
        private static readonly string NemotronRoot = Path.Combine(Folder, "nemotron");
        private static readonly string NemotronModel = Path.Combine(NemotronRoot, "sherpa-onnx-nemotron-speech-streaming-en-0.6b-560ms-int8-2026-04-25");
        private static readonly Lazy<string> NemotronRuntime = new Lazy<string>(() => FindRuntime(Path.Combine(NemotronRoot, "sherpa-onnx-v2.0.3-win-x64-shared-MT-Release-no-tts")));
        private static readonly Lazy<string> Runtime = new Lazy<string>(() => HasNemotron ? NemotronRuntime.Value : FindRuntime(Path.Combine(Folder, "runtime")));
        private static readonly Lazy<IntPtr> Module = new Lazy<IntPtr>(LoadRuntime);
        private readonly object gate = new object();
        private readonly bool usesEndpoints;
        private IntPtr recognizer;
        private int streams;
        private bool disposeRequested;

        public static bool HasNemotron { get { return NemotronRuntime.Value != null && NemotronModels.All(file => File.Exists(Path.Combine(NemotronModel, file))); } }
        public static bool Installed { get { return HasNemotron || (Runtime.Value != null && Models.All(file => File.Exists(Path.Combine(Folder, "model", file)))); } }

        private static string FindRuntime(string folder)
        {
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "sherpa-onnx-c-api.dll", SearchOption.AllDirectories).FirstOrDefault() : null;
        }

        public SherpaRecognizer(string decodingMethod = null, int threads = 0)
        {
            if (!Installed) throw new InvalidOperationException("Run Setup-Voice.ps1 -Engine Sherpa to download local streaming transcription.");
            if (Module.Value == IntPtr.Zero) throw new InvalidOperationException("The local Sherpa-ONNX runtime did not load.");
            bool nemotron = HasNemotron;
            usesEndpoints = !nemotron;
            decodingMethod = decodingMethod ?? (nemotron ? "modified_beam_search" : "greedy_search");
            if (threads == 0) threads = nemotron ? 4 : 2;
            if (Marshal.PtrToStringAnsi(Api.SherpaOnnxGetVersionStr()) != (nemotron ? "2.0.3" : "1.12.28"))
                throw new InvalidOperationException("Sherpa-ONNX version differs from the version downloaded by Setup-Voice.ps1.");
            var strings = new List<IntPtr>();
            try
            {
                string modelPath = nemotron ? NemotronModel : Path.Combine(Folder, "model");
                var paths = (nemotron ? NemotronModels : Models).Select(file => Utf8(Path.Combine(modelPath, file), strings)).ToArray();
                var config = new RecognizerConfig
                {
                    SampleRate = 16000, FeatureDimensions = 80,
                    Model = new ModelConfig { Encoder = paths[0], Decoder = paths[1], Joiner = paths[2], Tokens = paths[3], Threads = threads,
                        Provider = Utf8("cpu", strings), ModelType = nemotron ? IntPtr.Zero : Utf8("zipformer2", strings) },
                    DecodingMethod = Utf8(decodingMethod, strings), MaximumPaths = 4, EnableEndpoint = usesEndpoints ? 1 : 0,
                    TrailingSilence = 2.4f, TrailingSpeechSilence = 1.2f, MaximumUtterance = 30f
                };
                recognizer = Api.SherpaOnnxCreateOnlineRecognizer(ref config);
                if (recognizer == IntPtr.Zero) throw new InvalidOperationException("Sherpa-ONNX could not open the streaming speech model.");
            }
            finally { foreach (IntPtr value in strings) Marshal.FreeHGlobal(value); }
        }

        private static IntPtr LoadRuntime()
        {
            if (Runtime.Value == null) return IntPtr.Zero;
            IntPtr handle = LoadLibraryEx(Runtime.Value, IntPtr.Zero, 0x00000100u | 0x00001000u);
            if (handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            return handle;
        }

        private static IntPtr Utf8(string value, List<IntPtr> buffers)
        {
            byte[] data = Encoding.UTF8.GetBytes(value + "\0");
            IntPtr pointer = Marshal.AllocHGlobal(data.Length);
            buffers.Add(pointer);
            Marshal.Copy(data, 0, pointer, data.Length);
            return pointer;
        }

        public Stream OpenStream()
        {
            lock (gate)
            {
                if (disposeRequested) throw new ObjectDisposedException("SherpaRecognizer");
                var stream = new Stream(this, Api.SherpaOnnxCreateOnlineStream(recognizer));
                streams++;
                return stream;
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposeRequested = true;
                ReleaseIfUnused();
            }
        }

        private void ReleaseIfUnused()
        {
            if (!disposeRequested || streams != 0 || recognizer == IntPtr.Zero) return;
            Api.SherpaOnnxDestroyOnlineRecognizer(recognizer);
            recognizer = IntPtr.Zero;
        }

        internal sealed class Stream : IDisposable
        {
            private static readonly float[] Tail = new float[9600];
            private readonly SherpaRecognizer owner;
            private readonly StringBuilder completed = new StringBuilder();
            private IntPtr stream;
            private string partial = "";

            public Stream(SherpaRecognizer owner, IntPtr stream)
            {
                this.owner = owner;
                this.stream = stream;
                if (stream == IntPtr.Zero) throw new InvalidOperationException("Sherpa-ONNX could not start a transcription stream.");
            }

            public string Accept(float[] samples, int count, int rate = 16000)
            {
                lock (owner.gate)
                {
                    Api.SherpaOnnxOnlineStreamAcceptWaveform(stream, rate, samples, count);
                    if (!Decode()) return partial;
                    string current = Text();
                    if (!owner.usesEndpoints) return partial = current;
                    if (Api.SherpaOnnxOnlineStreamIsEndpoint(owner.recognizer, stream) != 0)
                    {
                        if (current.Length > 0) completed.AppendLine(current);
                        Api.SherpaOnnxOnlineStreamReset(owner.recognizer, stream);
                        current = "";
                    }
                    return partial = completed.ToString() + current;
                }
            }

            public string Finish()
            {
                lock (owner.gate)
                {
                    Api.SherpaOnnxOnlineStreamAcceptWaveform(stream, 16000, Tail, Tail.Length);
                    Api.SherpaOnnxOnlineStreamInputFinished(stream);
                    Decode();
                    return (completed.ToString() + Text()).Trim();
                }
            }

            private bool Decode()
            {
                if (Api.SherpaOnnxIsOnlineStreamReady(owner.recognizer, stream) == 0) return false;
                do { Api.SherpaOnnxDecodeOnlineStream(owner.recognizer, stream); }
                while (Api.SherpaOnnxIsOnlineStreamReady(owner.recognizer, stream) != 0);
                return true;
            }

            private string Text()
            {
                IntPtr result = Api.SherpaOnnxGetOnlineStreamResult(owner.recognizer, stream);
                if (result == IntPtr.Zero) return "";
                try
                {
                    IntPtr text = Marshal.ReadIntPtr(result);
                    if (text == IntPtr.Zero) return "";
                    int length = 0;
                    while (Marshal.ReadByte(text, length) != 0) length++;
                    byte[] bytes = new byte[length];
                    Marshal.Copy(text, bytes, 0, length);
                    return Encoding.UTF8.GetString(bytes).Trim();
                }
                finally { Api.SherpaOnnxDestroyOnlineRecognizerResult(result); }
            }

            public void Dispose()
            {
                lock (owner.gate)
                {
                    if (stream == IntPtr.Zero) return;
                    Api.SherpaOnnxDestroyOnlineStream(stream);
                    stream = IntPtr.Zero;
                    owner.streams--;
                    owner.ReleaseIfUnused();
                }
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        // Field order is shared by the pinned 1.12.28 and 2.0.3 C ABIs.
        [StructLayout(LayoutKind.Sequential)]
        private struct ModelConfig
        {
            public IntPtr Encoder, Decoder, Joiner, ParaformerEncoder, ParaformerDecoder, ZipformerCtc, Tokens;
            public int Threads;
            public IntPtr Provider;
            public int Debug;
            public IntPtr ModelType, ModelingUnit, BpeVocab, TokensBuffer;
            public int TokensBufferSize;
            public IntPtr NemoCtc, ToneCtc;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FstConfig { public IntPtr Graph; public int MaximumActive; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RecognizerConfig
        {
            public int SampleRate, FeatureDimensions;
            public ModelConfig Model;
            public IntPtr DecodingMethod;
            public int MaximumPaths, EnableEndpoint;
            public float TrailingSilence, TrailingSpeechSilence, MaximumUtterance;
            public IntPtr HotwordsFile;
            public float HotwordsScore;
            public FstConfig Fst;
            public IntPtr RuleFsts, RuleFars;
            public float BlankPenalty;
            public IntPtr HotwordsBuffer;
            public int HotwordsBufferSize;
            public IntPtr DictionaryDirectory, Lexicon, ReplacementRules;
        }

        private static class Api
        {
            private const string Dll = "sherpa-onnx-c-api.dll";
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr SherpaOnnxGetVersionStr();
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr SherpaOnnxCreateOnlineRecognizer(ref RecognizerConfig config);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void SherpaOnnxDestroyOnlineRecognizer(IntPtr recognizer);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr SherpaOnnxCreateOnlineStream(IntPtr recognizer);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void SherpaOnnxDestroyOnlineStream(IntPtr stream);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void SherpaOnnxOnlineStreamAcceptWaveform(IntPtr stream, int sampleRate, [In] float[] samples, int count);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int SherpaOnnxIsOnlineStreamReady(IntPtr recognizer, IntPtr stream);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void SherpaOnnxDecodeOnlineStream(IntPtr recognizer, IntPtr stream);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern IntPtr SherpaOnnxGetOnlineStreamResult(IntPtr recognizer, IntPtr stream);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void SherpaOnnxDestroyOnlineRecognizerResult(IntPtr result);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void SherpaOnnxOnlineStreamInputFinished(IntPtr stream);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern int SherpaOnnxOnlineStreamIsEndpoint(IntPtr recognizer, IntPtr stream);
            [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] internal static extern void SherpaOnnxOnlineStreamReset(IntPtr recognizer, IntPtr stream);
        }
    }
}
