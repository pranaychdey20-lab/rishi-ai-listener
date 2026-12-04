using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace Margin
{
    internal static class ScreenCapture
    {
        public static Rectangle Target()
        {
            IntPtr window = Native.GetForegroundWindow();
            return (window == IntPtr.Zero ? Forms.Screen.FromPoint(Forms.Cursor.Position) : Forms.Screen.FromHandle(window)).Bounds;
        }

        public static void Save(Rectangle rectangle, string path)
        {
            Native.DwmFlush();
            using (var screenshot = new Bitmap(rectangle.Width, rectangle.Height, PixelFormat.Format24bppRgb))
            {
                using (Graphics graphics = Graphics.FromImage(screenshot))
                    graphics.CopyFromScreen(rectangle.Location, Point.Empty, rectangle.Size, CopyPixelOperation.SourceCopy);
                double scale = Math.Min(1, 3072.0 / Math.Max(screenshot.Width, screenshot.Height));
                var codec = ImageCodecInfo.GetImageEncoders().First(encoder => encoder.FormatID == ImageFormat.Jpeg.Guid);
                using (var quality = new EncoderParameters(1))
                {
                    quality.Param[0] = new EncoderParameter(Encoder.Quality, 93L);
                    if (scale >= 1) screenshot.Save(path, codec, quality);
                    else
                        using (var resized = new Bitmap((int)(screenshot.Width * scale), (int)(screenshot.Height * scale), PixelFormat.Format24bppRgb))
                        {
                            using (Graphics graphics = Graphics.FromImage(resized))
                            {
                                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                                graphics.DrawImage(screenshot, 0, 0, resized.Width, resized.Height);
                            }
                            resized.Save(path, codec, quality);
                        }
                }
            }
        }

        public static async Task<string> ReadText(string image, string work, CancellationToken cancellation)
        {
            string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            string script = @"
$ErrorActionPreference = 'Stop'
$path = '" + image.Replace("'", "''") + @"'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
$null = [Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
$null = [Windows.Media.Ocr.OcrEngine, Windows.Media.Ocr, ContentType=WindowsRuntime]
$null = [Windows.Media.Ocr.OcrResult, Windows.Media.Ocr, ContentType=WindowsRuntime]
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
function Get-Result($operation, [Type]$type) {
    $task = $asTask.MakeGenericMethod($type).Invoke($null, @($operation))
    $task.GetAwaiter().GetResult()
}
$engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
if ($null -eq $engine) {
    $language = [Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages | Where-Object LanguageTag -Like 'en-*' | Select-Object -First 1
    if ($null -ne $language) { $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($language) }
}
if ($null -eq $engine) { exit 0 }
$file = [IO.File]::OpenRead($path)
$stream = [System.IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($file)
try {
    $decoder = Get-Result ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
    $ratio = [Math]::Min(1.0, [Windows.Media.Ocr.OcrEngine]::MaxImageDimension / [Math]::Max($decoder.PixelWidth, $decoder.PixelHeight))
    $transform = [Windows.Graphics.Imaging.BitmapTransform, Windows.Graphics.Imaging, ContentType=WindowsRuntime]::new()
    $transform.ScaledWidth = [uint32]($decoder.PixelWidth * $ratio)
    $transform.ScaledHeight = [uint32]($decoder.PixelHeight * $ratio)
    $operation = $decoder.GetSoftwareBitmapAsync([Windows.Graphics.Imaging.BitmapPixelFormat]::Bgra8, [Windows.Graphics.Imaging.BitmapAlphaMode]::Premultiplied, $transform, [Windows.Graphics.Imaging.ExifOrientationMode]::IgnoreExifOrientation, [Windows.Graphics.Imaging.ColorManagementMode]::DoNotColorManage)
    $bitmap = Get-Result $operation ([Windows.Graphics.Imaging.SoftwareBitmap])
    try { $result = Get-Result ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult]); $result.Text }
    finally { $bitmap.Dispose() }
} finally { $stream.Dispose(); $file.Dispose() }
";
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(7));
                try
                {
                    var result = await Cli.Run(powershell, new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)) }, work, null, timeout.Token);
                    return result.Code == 0 ? result.Output.Trim() : "";
                }
                catch (OperationCanceledException) { cancellation.ThrowIfCancellationRequested(); return ""; }
            }
        }
    }

    internal sealed class Whisper
    {
        private readonly string executable, cudaExecutable, model;
        public bool Ready { get { return (executable != null || cudaExecutable != null) && model != null; } }
        public bool UsesCudaBuild { get { return cudaExecutable != null; } }
        private string WorkerLibrary
        {
            get
            {
                return cudaExecutable != null && model != null && Path.GetFileName(model) == "ggml-large-v3-turbo-q5_0.bin"
                    ? Path.Combine(Path.GetDirectoryName(cudaExecutable), "whisper.dll") : null;
            }
        }

        public Whisper()
        {
            string bundled = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\tools\whisper"));
            string cpu = Path.Combine(bundled, @"Release\whisper-cli.exe");
            executable = File.Exists(cpu) ? cpu : Cli.Find("whisper-cli");
            string cuda = Path.Combine(bundled, @"cuda\Release\whisper-cli.exe");
            if (File.Exists(cuda)) cudaExecutable = cuda;
            string configuredModel = Environment.GetEnvironmentVariable("MARGIN_WHISPER_MODEL");
            string turbo = Path.Combine(bundled, "ggml-large-v3-turbo-q5_0.bin");
            model = new[] { configuredModel, turbo, Path.Combine(bundled, "ggml-small.en-q5_1.bin"), Path.Combine(bundled, "ggml-tiny.en.bin") }
                .FirstOrDefault(path => path != null && File.Exists(path));
        }

        public async Task<string> Transcribe(string wave, string work, CancellationToken cancellation)
        {
            if (!Ready) throw new InvalidOperationException("Run Setup-Voice.ps1 to enable local transcription.");
            // Timestamp decoding without segment-to-segment prompt history prevents repeated phrases on long recordings.
            bool longRecording = new FileInfo(wave).Length > 44 + 30 * 32000;
            string dll = WorkerLibrary;
            if (new FileInfo(wave).Length <= 64L * 1024 * 1024 && dll != null && File.Exists(dll))
            {
                string cached = await WhisperWorker.Request(dll, Path.GetFullPath(model), Cache(work), work, wave, cancellation).ConfigureAwait(false);
                if (cached != null) return Clean(cached);
            }
            string output = Path.ChangeExtension(wave, null);
            try
            {
                var args = new System.Collections.Generic.List<string> { "-m", Path.GetFullPath(model), "-f", wave, "-l", "en", "-t",
                    Math.Max(2, Math.Min(8, Environment.ProcessorCount / 2)).ToString(), "-np", "-otxt", "-of", output };
                if (longRecording) args.AddRange(new[] { "-mc", "0" });
                else args.Add("-nt");
                Cli.Result result = null;
                if (cudaExecutable != null)
                {
                    try
                    {
                        var environment = new System.Collections.Generic.Dictionary<string, string> { { "CUDA_CACHE_PATH", Cache(work) } };
                        result = await Cli.Run(cudaExecutable, args, work, null, cancellation, environment).ConfigureAwait(false);
                    }
                    catch (System.ComponentModel.Win32Exception) { if (executable == null) throw; }
                }
                if ((result == null || result.Code != 0 || !File.Exists(output + ".txt")) && executable != null)
                {
                    Cli.TryDelete(output + ".txt");
                    result = await Cli.Run(executable, args, work, null, cancellation).ConfigureAwait(false);
                }
                if (result.Code != 0 || !File.Exists(output + ".txt"))
                    throw new InvalidOperationException("Whisper could not transcribe the recording. " + Cli.LastLine(result.Error));
                string transcript = File.ReadAllText(output + ".txt").Trim();
                return Clean(transcript);
            }
            finally { Cli.TryDelete(output + ".txt"); }
        }

        private static string Cache(string work) { return Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(work), "cuda-cache")).FullName; }

        private static string Clean(string text)
        {
            return System.Text.RegularExpressions.Regex.Replace(text, @"\[[^\]]*\]|\([^)]*(blank audio|silence|music)[^)]*\)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
        }
    }

    internal sealed class AudioCapture : IDisposable
    {
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly TaskCompletionSource<bool> startedCapture = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile int level;
        public readonly Task<bool> Recording;
        public Task<bool> Started { get { return startedCapture.Task; } }
        public double Level { get { return level / 1000.0; } }

        public AudioCapture(string path, bool communications, bool microphone = false, Action<float[], int> samples = null,
            bool levelQuietSpeech = false)
        {
            CancellationToken token = stop.Token;
            Recording = Task.Run(() => Record(path, communications, microphone, samples, levelQuietSpeech, token));
        }

        public void Stop() { stop.Cancel(); }
        public void Dispose() { stop.Cancel(); stop.Dispose(); }

        private bool Record(string path, bool communications, bool microphone, Action<float[], int> samples, bool levelQuietSpeech, CancellationToken cancellation)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr format = IntPtr.Zero;
            bool started = false;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                enumerator.GetDefaultAudioEndpoint(microphone ? 1 : 0, communications ? 2 : 0, out device);
                Guid clientId = typeof(IAudioClient).GUID;
                object instance;
                device.Activate(ref clientId, 23, IntPtr.Zero, out instance);
                client = (IAudioClient)instance;
                client.GetMixFormat(out format);
                // Count quiet microphone packets as audio without dropping or changing any live samples.
                var converter = new WaveConverter(format, microphone ? LivePreviewAudio.QuietFloor : .002);
                client.Initialize(0, microphone ? 0u : 0x00020000u, 10000000, 0, format, IntPtr.Zero);
                Guid captureId = typeof(IAudioCaptureClient).GUID;
                client.GetService(ref captureId, out instance);
                capture = (IAudioCaptureClient)instance;
                using (var output = path == null ? null : new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)))
                {
                    if (output != null) WriteHeader(output, 0);
                    client.Start();
                    started = true;
                    startedCapture.TrySetResult(true);
                    var elapsed = Stopwatch.StartNew();
                    long endsAt = long.MaxValue;
                    bool stopping = false;
                    while (elapsed.ElapsedMilliseconds < endsAt)
                    {
                        if (!stopping && cancellation.IsCancellationRequested)
                        {
                            endsAt = elapsed.ElapsedMilliseconds + 240;
                            stopping = true;
                        }
                        uint next;
                        double peak = 0;
                        capture.GetNextPacketSize(out next);
                        while (next != 0)
                        {
                            IntPtr buffer;
                            uint frames, flags;
                            ulong position, timestamp;
                            capture.GetBuffer(out buffer, out frames, out flags, out position, out timestamp);
                            try { peak = Math.Max(peak, converter.Write(buffer, (int)frames, (flags & 2) != 0, output, samples)); }
                            finally { capture.ReleaseBuffer(frames); }
                            capture.GetNextPacketSize(out next);
                        }
                        level = Math.Max((int)(peak * 1000), level * 9 / 10);
                        Thread.Sleep(20);
                    }
                    if (output != null)
                    {
                        int dataLength = checked((int)output.BaseStream.Length - 44);
                        if (microphone && converter.HasSignal)
                            RaiseQuietMicrophone(output.BaseStream, dataLength, converter.Peak, levelQuietSpeech);
                        output.BaseStream.Position = 0;
                        WriteHeader(output, dataLength);
                    }
                    return converter.HasSignal;
                }
            }
            catch (COMException error)
            {
                string deviceError = microphone ? "Windows could not open the selected microphone. Check your Windows sound input and microphone privacy settings."
                    : "Windows could not capture the selected output. Check the speakers or change Audio output in Settings.";
                throw new InvalidOperationException(deviceError + " (0x" + error.ErrorCode.ToString("X8") + ")", error);
            }
            finally
            {
                startedCapture.TrySetResult(false);
                if (started) try { client.Stop(); } catch (COMException) { }
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
                foreach (object value in new object[] { capture, client, device, enumerator })
                    if (value != null) Marshal.ReleaseComObject(value);
                level = 0;
            }
        }

        internal static void RaiseQuietMicrophone(Stream wave, int length, double peak, bool levelQuietSpeech)
        {
            // Whisper benefits from levelling quiet phrases individually. For a normal-volume
            // recording, keep the existing whole-file gain and leave loud recordings alone.
            bool quiet = levelQuietSpeech && peak < .35;
            double gain = quiet ? 1 : Math.Min(8, .6 / peak);
            if (gain <= 1 && !quiet || length <= 0) return;
            var buffer = new byte[quiet ? 2 * 1280 : 16384];
            wave.Position = 44;
            while (length > 0)
            {
                int size = Math.Min(length, buffer.Length);
                int read = 0;
                while (read < size)
                {
                    int next = wave.Read(buffer, read, size - read);
                    if (next == 0) throw new EndOfStreamException("The microphone recording was incomplete.");
                    read += next;
                }
                if (quiet)
                {
                    int blockPeak = 0;
                    for (int offset = 0; offset < size; offset += 2)
                        blockPeak = Math.Max(blockPeak, Math.Abs(ReadPcm16(buffer, offset)));
                    if (blockPeak >= .00035 * 32768)
                    {
                        double target = Math.Max(1, Math.Min(12, .19 * 32768 / blockPeak));
                        gain = Math.Min(target, gain + .7 * (target - gain));
                    }
                }
                for (int offset = 0; offset < size; offset += 2)
                {
                    int sample = ReadPcm16(buffer, offset);
                    int raised = (int)Math.Max(short.MinValue, Math.Min(short.MaxValue, Math.Round(sample * gain)));
                    buffer[offset] = (byte)raised;
                    buffer[offset + 1] = (byte)(raised >> 8);
                }
                wave.Position -= size;
                wave.Write(buffer, 0, size);
                length -= size;
            }
        }

        private static int ReadPcm16(byte[] buffer, int offset)
        {
            return (short)(buffer[offset] | buffer[offset + 1] << 8);
        }

        internal static void WriteHeader(BinaryWriter writer, int dataLength)
        {
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(dataLength + 36);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(16000);
            writer.Write(32000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(dataLength);
        }

        internal sealed class WaveConverter
        {
            private byte[] inputBuffer, pcmBuffer;
            private readonly double signalFloor;
            private readonly int channels, rate, alignment, bytesPerSample;
            private readonly bool floating;
            private long phase;
            private int count;
            private double sum;
            public bool HasSignal { get; private set; }
            public double Peak { get; private set; }

            public WaveConverter(IntPtr format, double signalFloor = .002)
            {
                this.signalFloor = signalFloor;
                int tag = (ushort)Marshal.ReadInt16(format);
                channels = Marshal.ReadInt16(format, 2);
                rate = Marshal.ReadInt32(format, 4);
                alignment = Marshal.ReadInt16(format, 12);
                bytesPerSample = Marshal.ReadInt16(format, 14) / 8;
                if (tag == 0xFFFE) tag = Marshal.ReadInt32(format, 24);
                floating = tag == 3;
                if ((tag != 1 && !floating) || (floating && bytesPerSample != 4) || bytesPerSample < 2 || bytesPerSample > 4 || rate < 16000 || channels < 1 || alignment < channels * bytesPerSample)
                    throw new InvalidOperationException("The selected audio output uses an unsupported format.");
            }

            public double Write(IntPtr data, int frames, bool silent, BinaryWriter writer, Action<float[], int> samples)
            {
                int length = checked(frames * alignment);
                if (!silent)
                {
                    if (inputBuffer == null || inputBuffer.Length < length) inputBuffer = new byte[length];
                    Marshal.Copy(data, inputBuffer, 0, length);
                }
                byte[] buffer = inputBuffer;
                int outputCount = (int)((phase + (long)frames * 16000) / rate);
                if (writer != null && (pcmBuffer == null || pcmBuffer.Length < 2 * outputCount)) pcmBuffer = new byte[2 * outputCount];
                float[] converted = samples == null ? null : new float[outputCount];
                int offsetOut = 0;
                double peak = 0;
                for (int frame = 0; frame < frames; frame++)
                {
                    double sample = 0;
                    if (!silent)
                        for (int channel = 0; channel < channels; channel++)
                        {
                            int offset = frame * alignment + channel * bytesPerSample;
                            if (floating) sample += BitConverter.ToSingle(buffer, offset);
                            else if (bytesPerSample == 2) sample += BitConverter.ToInt16(buffer, offset) / 32768.0;
                            else if (bytesPerSample == 3)
                                sample += (buffer[offset] | buffer[offset + 1] << 8 | (sbyte)buffer[offset + 2] << 16) / 8388608.0;
                            else sample += BitConverter.ToInt32(buffer, offset) / 2147483648.0;
                        }
                    sample /= channels;
                    if (double.IsNaN(sample) || double.IsInfinity(sample)) sample = 0;
                    peak = Math.Max(peak, Math.Min(1, Math.Abs(sample)));
                    sum += sample;
                    count++;
                    phase += 16000;
                    if (phase >= rate)
                    {
                        double average = Math.Max(-1, Math.Min(1, sum / count));
                        if (writer != null)
                        {
                            short pcm = (short)(average * 32767);
                            pcmBuffer[2 * offsetOut] = (byte)pcm;
                            pcmBuffer[2 * offsetOut + 1] = (byte)(pcm >> 8);
                        }
                        if (converted != null) converted[offsetOut] = (float)average;
                        offsetOut++;
                        phase -= rate;
                        sum = 0;
                        count = 0;
                    }
                }
                if (writer != null && offsetOut > 0) writer.Write(pcmBuffer, 0, offsetOut * 2);
                if (converted != null && offsetOut > 0) samples(converted, offsetOut);
                if (peak > signalFloor) HasSignal = true;
                Peak = Math.Max(Peak, peak);
                return peak;
            }
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        private interface IMMDeviceEnumerator
        {
            void EnumAudioEndpoints(int flow, uint mask, out IntPtr devices);
            void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        private interface IMMDevice
        {
            void Activate(ref Guid id, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
        private interface IAudioClient
        {
            void Initialize(int mode, uint flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
            void GetBufferSize(out uint frames);
            void GetStreamLatency(out long latency);
            void GetCurrentPadding(out uint frames);
            void IsFormatSupported(int mode, IntPtr format, out IntPtr closest);
            void GetMixFormat(out IntPtr format);
            void GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
            void Start();
            void Stop();
            void Reset();
            void SetEventHandle(IntPtr handle);
            void GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
        private interface IAudioCaptureClient
        {
            void GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong timestamp);
            void ReleaseBuffer(uint frames);
            void GetNextPacketSize(out uint frames);
        }
    }
}
