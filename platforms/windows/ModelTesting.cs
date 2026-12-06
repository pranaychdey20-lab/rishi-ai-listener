using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Margin
{
    public sealed class ModelTestResult
    {
        public bool Answer { get; set; }
        public bool AnswerTested { get; set; }
        public bool? Vision { get; set; }
        public bool VisionUnsupported { get; set; }
        public long? AnswerMilliseconds { get; set; }
        public long? VisionMilliseconds { get; set; }
        public ReplySample TextTiming { get; set; }
        public ReplySample SpeedTiming { get; set; }
    }

    internal static class ModelTesting
    {
        internal static string AccountKey(Settings settings, AnswerRoute route)
        {
            var account = settings.Accounts.FirstOrDefault(item => item.Id == route.AccountId);
            var connection = account == null ? settings.Connection(route.Provider) : account.Connection;
            return string.Join("|", route.AccountId ?? "", route.Provider,
                connection == null ? "" : connection.Endpoint,
                connection != null && connection.Bearer ? "bearer" : "",
                connection != null && connection.Responses ? "responses" : "");
        }

        internal static string[] CheckedModels(Settings settings, AnswerRoute route)
        {
            Dictionary<string, ModelTestResult> results;
            return settings.ModelTests.TryGetValue(AccountKey(settings, route), out results)
                ? results.Keys.ToArray() : new string[0];
        }

        internal static string[] VerifiedModels(Settings settings, AnswerRoute route)
        {
            Dictionary<string, ModelTestResult> results;
            return settings.ModelTests.TryGetValue(AccountKey(settings, route), out results)
                ? results.Where(pair => pair.Value.Answer).Select(pair => pair.Key).ToArray() : new string[0];
        }

        internal static bool Passed(Settings settings, AnswerRoute route)
        {
            return route.Model != null && Result(settings, route).Answer;
        }

        internal static string Capability(Settings settings, AnswerRoute route)
        {
            var result = Result(settings, route);
            if (result.Vision == true) return "Text+vision";
            if (Providers.DeclaredVision(route) == true) return "Vision listed";
            if (result.VisionUnsupported || Providers.DeclaredVision(route) == false) return "Text";
            return result.Vision == false ? "Vision retry" : "Text verified";
        }

        internal static string VisionStatus(Settings settings, AnswerRoute route)
        {
            var result = Result(settings, route);
            if (result.Vision == true) return "Image test passed";
            if (Providers.DeclaredVision(route) == true)
                return result.Vision == false ? "Codex lists image support · test did not pass" : "Codex lists image support · test pending";
            if (result.VisionUnsupported || Providers.DeclaredVision(route) == false) return "Image input unsupported on this route";
            return result.Vision == false ? "Image test did not pass" : "Image input untested";
        }

        internal static bool CanUseVision(Settings settings, AnswerRoute route)
        {
            var result = Result(settings, route);
            return result.Vision == true || (!result.VisionUnsupported && Providers.DeclaredVision(route) != false);
        }

        internal static bool Eligible(Settings settings, AnswerRoute route)
        {
            return !settings.DisabledCliProviders.Contains(route.Provider) && Passed(settings, route);
        }

        internal static ModelTestResult Result(Settings settings, AnswerRoute route)
        {
            Dictionary<string, ModelTestResult> results;
            ModelTestResult result;
            return settings.ModelTests.TryGetValue(AccountKey(settings, route), out results) && results.TryGetValue(route.Model, out result)
                ? result : new ModelTestResult();
        }

        internal static void Record(Settings settings, AnswerRoute route, bool vision, bool passed, long? elapsedMilliseconds = null, ReplySample sample = null, bool unsupportedVision = false)
        {
            string key = AccountKey(settings, route);
            Dictionary<string, ModelTestResult> results;
            if (!settings.ModelTests.TryGetValue(key, out results)) settings.ModelTests[key] = results = new Dictionary<string, ModelTestResult>();
            var previous = Result(settings, route);
            results[route.Model] = new ModelTestResult
            {
                Answer = vision ? previous.Answer : passed,
                AnswerTested = !vision || previous.AnswerTested,
                Vision = vision ? (bool?)passed : previous.Vision,
                VisionUnsupported = vision ? unsupportedVision : previous.VisionUnsupported,
                AnswerMilliseconds = vision ? previous.AnswerMilliseconds : passed ? elapsedMilliseconds : null,
                VisionMilliseconds = vision ? (passed ? elapsedMilliseconds : null) : previous.VisionMilliseconds,
                TextTiming = vision ? previous.TextTiming : passed ? sample : null,
                SpeedTiming = vision || passed ? previous.SpeedTiming : null
            };
        }

        internal static void RecordBenchmark(Settings settings, AnswerRoute route, ReplySample sample)
        {
            string key = AccountKey(settings, route);
            Dictionary<string, ModelTestResult> results;
            if (!settings.ModelTests.TryGetValue(key, out results)) settings.ModelTests[key] = results = new Dictionary<string, ModelTestResult>();
            var previous = Result(settings, route);
            results[route.Model] = new ModelTestResult { Answer = previous.Answer, AnswerTested = previous.AnswerTested,
                Vision = previous.Vision, VisionUnsupported = previous.VisionUnsupported, AnswerMilliseconds = previous.AnswerMilliseconds,
                VisionMilliseconds = previous.VisionMilliseconds, TextTiming = previous.TextTiming, SpeedTiming = sample };
        }

        internal static string TimingLabel(ModelTestResult result)
        {
            var sample = result.SpeedTiming ?? result.TextTiming;
            if (sample == null) return result.AnswerMilliseconds.HasValue ? FormatLatency(result.AnswerMilliseconds) + " total" : "Untimed";
            return sample.FirstTextMilliseconds.HasValue ? FormatLatency(sample.FirstTextMilliseconds) + " first"
                : FormatLatency(sample.TotalMilliseconds) + " buffered";
        }

        internal static string TimingDetails(ModelTestResult result)
        {
            var sample = result.SpeedTiming ?? result.TextTiming;
            if (sample == null) return TimingLabel(result);
            string details = "Total " + FormatLatency(sample.TotalMilliseconds);
            if (result.SpeedTiming != null && sample.TokensPerSecond.HasValue)
                details += " · ~" + sample.TokensPerSecond.Value.ToString("0") + " tok/s (provider usage)";
            else if (result.SpeedTiming != null && sample.CharactersPerSecond.HasValue)
                details += " · " + sample.CharactersPerSecond.Value.ToString("0") + " chars/s (no token count)";
            if (result.VisionMilliseconds.HasValue) details += " · Vision " + FormatLatency(result.VisionMilliseconds);
            return details;
        }

        internal static async Task<ReplySample> Benchmark(Settings request, string work, CancellationToken cancellation)
        {
            request.ProbeInstructions = "Output only the requested list.";
            request.Measurement = new ReplyMeasurement(benchmark: true);
            string answer = await Providers.Answer(request, "Write 1 through 64 in digits, separated by commas.", null, work,
                ignored => { }, cancellation).ConfigureAwait(false);
            string[] values = Regex.Matches(answer, @"\d+").Cast<Match>().Select(match => match.Value).ToArray();
            if (!values.SequenceEqual(Enumerable.Range(1, 64).Select(number => number.ToString())))
                throw new InvalidOperationException("The model did not complete the speed sample.");
            return request.Measurement.Complete();
        }

        internal static string FormatLatency(long? elapsedMilliseconds)
        {
            if (!elapsedMilliseconds.HasValue) return "Untimed";
            long milliseconds = elapsedMilliseconds.Value;
            return milliseconds < 1000 ? milliseconds.ToString() + " ms" :
                (milliseconds / 1000d).ToString(milliseconds < 10000 ? "0.00" : "0.0") + " s";
        }

        internal static async Task<ReplySample> Probe(Settings request, string scratch, string work, bool vision, CancellationToken cancellation)
        {
            TimeSpan? wait = null;
            bool gemini = ApiProvider.IsGoogleGemini(request);
            request.BufferedModelProbe = gemini && vision;
            if (gemini && !vision)
            {
                using (var streaming = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    streaming.CancelAfter(TimeSpan.FromSeconds(10));
                    try { return await ProbeOnce(request, scratch, work, false, streaming.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { cancellation.ThrowIfCancellationRequested(); }
                    catch (InvalidOperationException error)
                    {
                        if (!streaming.IsCancellationRequested && !ApiProvider.IsTemporaryFailure(error))
                        {
                            wait = ApiProvider.ModelTestRetry(error);
                            if (!wait.HasValue) throw;
                        }
                    }
                }
                request.BufferedModelProbe = true;
            }
            else
            {
                try { return await ProbeOnce(request, scratch, work, vision, cancellation).ConfigureAwait(false); }
                catch (InvalidOperationException error)
                {
                    wait = ApiProvider.ModelTestRetry(error);
                    if (ApiProvider.IsTemporaryFailure(error)) wait = TimeSpan.FromMilliseconds(600);
                    if (!wait.HasValue)
                    {
                        if (ApiProvider.IsApi(request.Provider) || request.Effort() != "low" ||
                            !Regex.IsMatch(error.Message, @"reasoning|effort", RegexOptions.IgnoreCase) ||
                            !Regex.IsMatch(error.Message, @"not support|unsupported|invalid|allowed", RegexOptions.IgnoreCase)) throw;
                        request.RoutedEffort = "default";
                    }
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if (wait.HasValue) await Task.Delay(wait.Value, cancellation).ConfigureAwait(false);
            return await ProbeOnce(request, scratch, work, vision, cancellation).ConfigureAwait(false);
        }

        internal static bool MatchesProbeCode(string body, string code)
        {
            string digits = string.Join(@"[\s,\-]*", code.Select(character => character.ToString()));
            return Regex.IsMatch(body, @"^\s*[`*""']*\s*" + digits + @"\s*[`*""'.!]*\s*$");
        }

        internal static void SaveVisionSample(string image, string code)
        {
            using (var bitmap = new Bitmap(320, 112))
            {
                bitmap.SetResolution(96, 96);
                using (var graphics = Graphics.FromImage(bitmap))
                using (var font = new Font("Segoe UI", 62, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var layout = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    graphics.Clear(Color.White);
                    graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    graphics.DrawString(code, font, Brushes.Black, new RectangleF(0, 0, bitmap.Width, bitmap.Height), layout);
                }
                bitmap.Save(image, ImageFormat.Png);
            }
        }

        private static async Task<ReplySample> ProbeOnce(Settings request, string scratch, string work, bool vision, CancellationToken cancellation)
        {
            const string instruction = "This is an API capability test. Return only the requested characters.";
            var random = new Random(Guid.NewGuid().GetHashCode());
            string code = random.Next(10000, 100000).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string image = null;
            try
            {
                if (vision)
                {
                    image = Path.Combine(scratch, "vision-test-" + Guid.NewGuid().ToString("N") + ".png");
                    SaveVisionSample(image, code);
                }
                string prompt = vision ? "Read the five digits printed in the image. Reply with only those digits."
                    : "Reply with exactly these five digits: " + code;
                request.ProbeInstructions = instruction;
                request.Measurement = new ReplyMeasurement();
                var response = ApiProvider.IsApi(request.Provider)
                    ? ApiProvider.Answer(request, instruction, prompt, image, ignored => { }, cancellation)
                    : Providers.Answer(request, prompt, image, work, ignored => { }, cancellation);
                string body = await response.ConfigureAwait(false);
                return MatchesProbeCode(body, code) ? request.Measurement.Complete() : null;
            }
            finally { if (image != null) Cli.TryDelete(image); }
        }
    }
}