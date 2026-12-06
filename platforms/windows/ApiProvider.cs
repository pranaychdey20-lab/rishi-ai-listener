using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Margin
{
    internal static class ApiProvider
    {
        private static readonly HttpClient client;
        private static readonly ConcurrentDictionary<string, byte> UnsupportedImages = new ConcurrentDictionary<string, byte>();
        private static readonly ConcurrentDictionary<string, byte> UnsupportedUsage = new ConcurrentDictionary<string, byte>();
        private static readonly ConcurrentDictionary<string, byte> UnsupportedEfforts = new ConcurrentDictionary<string, byte>();

        static ApiProvider()
        {
            // Direct csc builds inherit legacy .NET Framework defaults. These APIs need TLS 1.2.
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = Math.Max(8, ServicePointManager.DefaultConnectionLimit);
            client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        }

        public static bool IsCustom(string provider)
        {
            return provider == "OpenAI-compatible API" || provider == "Anthropic-compatible API";
        }

        public static bool IsApi(string provider)
        {
            return IsCustom(provider) || provider == "OpenAI API" || provider == "Claude API" || provider == "Groq API";
        }

        public static bool SupportsWebSearch(string provider) { return provider == "Claude API" || provider == "OpenAI API"; }
        private static bool Claude(string provider) { return provider == "Claude API" || provider == "Anthropic-compatible API"; }

        internal static Uri Endpoint(string provider, string value)
        {
            if (!IsCustom(provider))
                return new Uri(provider == "Groq API" ? "https://api.groq.com/openai/v1/"
                    : Claude(provider) ? "https://api.anthropic.com/v1/" : "https://api.openai.com/v1/");
            Uri uri;
            if (!Uri.TryCreate((value ?? "").Trim(), UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && (uri.Scheme != Uri.UriSchemeHttp || !uri.IsLoopback)) ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
                throw new InvalidOperationException("Enter an HTTPS API base URL or an HTTP localhost URL, without a key or query.");
            string path = uri.AbsolutePath.TrimEnd('/');
            foreach (string suffix in new[] { "/chat/completions", "/models", "/messages", "/responses" })
                if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    path = path.Substring(0, path.Length - suffix.Length);
                    break;
                }
            return new UriBuilder(uri) { Path = path + "/" }.Uri;
        }

        private static string Credential(string provider, Uri endpoint, string accountId)
        {
            string name = provider == "Groq API" ? "groq" : Claude(provider) ? "anthropic" : "openai";
            if (IsCustom(provider))
            {
                using (var sha = SHA256.Create())
                    name += "-" + Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri)))
                        .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            }
            if (!string.IsNullOrEmpty(accountId))
            {
                Guid parsed;
                if (!Guid.TryParseExact(accountId, "N", out parsed)) throw new InvalidOperationException("Invalid provider account.");
                name += "-" + accountId;
            }
            return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "data", "credentials", name + ".bin"));
        }

        internal static bool HasSavedKey(string provider, Uri endpoint, string accountId = null)
        {
            return File.Exists(Credential(provider, endpoint, accountId));
        }

        public static void SaveKey(string provider, string key, Uri endpoint = null, string accountId = null)
        {
            string file = Credential(provider, endpoint, accountId);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser);
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, protectedBytes);
                if (File.Exists(file)) File.Replace(temporary, file, null);
                else File.Move(temporary, file);
            }
            finally { File.Delete(temporary); }
        }
        public static string ReadKey(string provider, Uri endpoint = null, string accountId = null)
        {
            string file = Credential(provider, endpoint, accountId);
            if (IsCustom(provider) && !File.Exists(file)) return "";
            if (!File.Exists(file)) throw new InvalidOperationException("Add an API key in Settings.");
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser)); }
            catch (CryptographicException) { throw new InvalidOperationException("This API key belongs to another Windows profile. Enter it again in Settings."); }
        }
        private static IEnumerable<object> Objects(object value) { return value as IEnumerable<object> ?? new object[0]; }
        private static object Field(object value, string key)
        {
            var fields = value as IDictionary<string, object>;
            object result;
            return fields != null && fields.TryGetValue(key, out result) ? result : null;
        }
        private static string StringField(object value, string key) { return Field(value, key) as string ?? ""; }
        internal static void DeleteKey(AnswerAccount account)
        {
            Uri endpoint = Endpoint(account.Provider, account.Connection == null ? null : account.Connection.Endpoint);
            File.Delete(Credential(account.Provider, endpoint, account.Id));
        }

        internal static bool IsLimited(Exception error)
        {
            var rejection = error as Rejected;
            return rejection != null && rejection.Limited;
        }

        internal static bool RejectsAccountAuthentication(Exception error)
        {
            var rejected = error as Rejected;
            return rejected != null && rejected.AuthenticationFailed;
        }

        internal static bool IsInvalidModelTest(Exception error, bool vision)
        {
            var rejected = error as Rejected;
            return rejected != null && !rejected.Limited && (vision
                ? rejected.RetryWithoutImages
                : (int)rejected.Status == 400 || (int)rejected.Status == 403 || (int)rejected.Status == 404 || (int)rejected.Status == 422);
        }

        internal static bool IsTemporaryFailure(Exception error)
        {
            var rejected = error as Rejected;
            return rejected != null && ((int)rejected.Status == 502 || (int)rejected.Status == 503 || (int)rejected.Status == 504);
        }

        private static string RejectionMessage(string provider, HttpStatusCode status)
        {
            int code = (int)status;
            if (code == 429) return provider + " rate-limited this model (HTTP 429).";
            if (code == 502 || code == 503 || code == 504)
                return provider + " is temporarily unavailable (HTTP " + code + "). Try again shortly.";
            return provider + " returned HTTP " + code + ". Check the endpoint, key and model access.";
        }

        private sealed class Rejected : InvalidOperationException
        {
            public readonly HttpStatusCode Status;
            public readonly TimeSpan? RetryAfter;
            public readonly bool AuthenticationFailed;
            public readonly bool RetryReasoning, RetryStreaming, RetryUsage, RetryWithoutImages, Limited;
            public Rejected(string provider, HttpStatusCode status, string details, TimeSpan? retryAfter = null)
                : base(RejectionMessage(provider, status))
            {
                Status = status;
                RetryAfter = retryAfter;
                AuthenticationFailed = status == HttpStatusCode.Unauthorized ||
                    details.IndexOf("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    details.IndexOf("API_KEY_SERVICE_BLOCKED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    details.IndexOf("API_KEY_HTTP_REFERRER_BLOCKED", StringComparison.OrdinalIgnoreCase) >= 0;
                Limited = (int)status == 429 || (int)status == 402 ||
                    details.IndexOf("insufficient_quota", StringComparison.OrdinalIgnoreCase) >= 0;
                if ((int)status != 400 && (int)status != 422) return;
                string error = details.ToLowerInvariant();
                RetryReasoning = error.Contains("reasoning") || error.Contains("effort") ||
                    error.Contains("thinking") || error.Contains("budget_tokens") || error.Contains("output_config");
                RetryUsage = error.Contains("stream_options") || error.Contains("include_usage");
                RetryStreaming = error.Contains("stream") && !RetryUsage;
                RetryWithoutImages = (error.Contains("image") || error.Contains("vision") || error.Contains("multimodal")) &&
                    (error.Contains("not support") || error.Contains("unsupported") || error.Contains("only text") ||
                    error.Contains("text-only") || error.Contains("invalid content type") || error.Contains("invalid value"));
            }
        }

        private static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 24000000 }; }

        private static async Task<HttpResponseMessage> Send(string provider, Uri endpoint, bool bearer, string key, string route,
            object payload, CancellationToken token)
        {
            bool claude = Claude(provider);
            if (provider != "Groq API" && !IsCustom(provider) && key.StartsWith("gsk_", StringComparison.Ordinal))
                throw new InvalidOperationException("Select Groq API for a Groq key.");
            using (var request = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, new Uri(endpoint, route)))
            {
                if (claude) request.Headers.Add("anthropic-version", "2023-06-01");
                if (key.Length != 0)
                {
                    if (claude && !bearer) request.Headers.Add("x-api-key", key);
                    else request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
                }
                if (payload != null) request.Content = new StringContent(Json().Serialize(payload), Encoding.UTF8, "application/json");
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return response;
                using (response)
                using (token.Register(response.Dispose))
                {
                    string error = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var retry = response.Headers.RetryAfter;
                    TimeSpan? wait = retry == null ? null : retry.Delta;
                    if (retry != null && retry.Date.HasValue) wait = retry.Date.Value - DateTimeOffset.UtcNow;
                    throw new Rejected(provider, response.StatusCode, error, wait);
                }
            }
        }

        public static Task<string[]> Models(string provider, string key, CancellationToken token)
        {
            return Discover(provider, Endpoint(provider, null), false, key, token);
        }

        public static async Task<string[]> Discover(string provider, Uri endpoint, bool bearer, string key, CancellationToken token)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            string cursor = "";
            do
            {
                string route = "models" + (cursor.Length == 0 ? "" : "?after_id=" + Uri.EscapeDataString(cursor));
                using (var response = await Send(provider, endpoint, bearer, key, route, null, token).ConfigureAwait(false))
                using (token.Register(response.Dispose))
                {
                    var page = Json().DeserializeObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    foreach (var item in Objects(Field(page, "data")))
                    {
                        string id = StringField(item, "id");
                        if (id.Length != 0 && (IsCustom(provider) || Claude(provider) ||
                            (provider == "Groq API" ? GroqAnswerModel(item, id) : TextModel(id)))) ids.Add(id);
                    }
                    cursor = object.Equals(Field(page, "has_more"), true) ? StringField(page, "last_id") : "";
                }
            } while (cursor.Length != 0 && cursors.Add(cursor));
            return ids.OrderByDescending(id => id, StringComparer.Ordinal).ToArray();
        }

        private static bool GroqAnswerModel(object item, string id)
        {
            return !object.Equals(Field(item, "active"), false) &&
                !new[] { "whisper", "transcri", "tts", "orpheus", "guard", "safeguard", "moderation", "embed" }
                    .Any(term => id.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static bool TextModel(string id)
        {
            return (id.StartsWith("gpt-") || id.StartsWith("chatgpt-") || id.StartsWith("ft:gpt-") ||
                (id.Length > 1 && id[0] == 'o' && char.IsDigit(id[1]))) &&
                !new[] { "audio", "realtime", "transcribe", "tts", "image", "moderation", "instruct" }.Any(id.Contains);
        }
        internal static bool CanTryReferenceImages(Settings settings)
        {
            if (!IsApi(settings.Provider)) return true;
            if (string.IsNullOrWhiteSpace(settings.Model)) return false;
            var connection = settings.Connection(settings.Provider);
            try
            {
                var endpoint = Endpoint(settings.Provider, connection == null ? null : connection.Endpoint);
                return !UnsupportedImages.ContainsKey(ReferenceImageKey(settings, endpoint));
            }
            catch (InvalidOperationException) { return false; }
        }

        internal static TimeSpan? ModelTestRetry(Exception error)
        {
            var rejected = error as Rejected;
            if (rejected == null || rejected.Status != (HttpStatusCode)429) return null;
            var delay = rejected.RetryAfter ?? TimeSpan.FromSeconds(2);
            return delay > TimeSpan.FromSeconds(8) ? (TimeSpan?)null :
                delay < TimeSpan.FromMilliseconds(500) ? TimeSpan.FromMilliseconds(500) : delay;
        }

        internal static bool IsGoogleGemini(Settings settings)
        {
            var connection = settings.Connection(settings.Provider);
            Uri endpoint;
            return settings.Provider == "OpenAI-compatible API" && connection != null && !connection.Responses &&
                Uri.TryCreate(connection.Endpoint, UriKind.Absolute, out endpoint) &&
                endpoint.Scheme == Uri.UriSchemeHttps && endpoint.Host.Equals("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase) &&
                endpoint.AbsolutePath.TrimEnd('/').Equals("/v1beta/openai", StringComparison.OrdinalIgnoreCase);
        }

        private static string ReferenceImageKey(Settings settings, Uri endpoint)
        {
            var connection = settings.Connection(settings.Provider);
            bool responses = settings.Provider == "OpenAI API" ||
                (settings.Provider == "OpenAI-compatible API" && connection.Responses);
            return endpoint.AbsoluteUri + "|" + settings.Provider + "|" + responses + "|" + settings.Model;
        }

        public static async Task<string> Answer(Settings settings, string instructions, string prompt, string screenshot,
            Action<string> update, CancellationToken token, DocumentImage[] references = null)
        {
            if (string.IsNullOrWhiteSpace(settings.Model)) throw new InvalidOperationException("Choose an API model in Settings.");
            string provider = settings.Provider;
            var connection = settings.Connection(provider);
            Uri endpoint = Endpoint(provider, connection == null ? null : connection.Endpoint);
            bool bearer = connection != null && connection.Bearer;
            var account = settings.RoutedAccount;
            string key = ReadKey(provider, endpoint, account == null ? null : account.Id);
            bool claude = Claude(provider);
            bool responses = provider == "OpenAI API" || (provider == "OpenAI-compatible API" && connection.Responses);
            string imageKey = ReferenceImageKey(settings, endpoint);
            if (UnsupportedImages.ContainsKey(imageKey)) references = null;
            Func<DocumentImage[], object> userMessage = images =>
            {
                var text = prompt + Providers.ImageReferences(images);
                if (screenshot == null && images == null && !claude && !responses)
                    return new { role = "user", content = text };
                var blocks = new List<object> { new { type = responses ? "input_text" : "text", text } };
                foreach (var path in Providers.ImagePaths(screenshot, images))
                {
                    string media = Providers.ImageMedia(path);
                    string data = Convert.ToBase64String(File.ReadAllBytes(path));
                    if (claude) blocks.Add(new { type = "image", source = new { type = "base64", media_type = media, data } });
                    else if (responses) blocks.Add(new { type = "input_image", image_url = "data:" + media + ";base64," + data });
                    else blocks.Add(new { type = "image_url", image_url = new { url = "data:" + media + ";base64," + data } });
                }
                return new { role = "user", content = blocks };
            };

            bool gemini = IsGoogleGemini(settings);
            string modelId = gemini && settings.Model.StartsWith("models/", StringComparison.Ordinal)
                ? settings.Model.Substring("models/".Length) : settings.Model;
            var payload = new Dictionary<string, object> { { "model", modelId }, { "stream", !settings.BufferedModelProbe } };
            if (!claude && !responses && settings.Measurement != null && settings.Measurement.Benchmark && !settings.BufferedModelProbe && !UnsupportedUsage.ContainsKey(imageKey))
                payload["stream_options"] = new { include_usage = true };
            var user = userMessage(references);
            if (claude)
            {
                payload["max_tokens"] = 4096;
                payload["system"] = instructions;
                payload["messages"] = new[] { user };
                if (settings.Search && SupportsWebSearch(provider))
                    payload["tools"] = new[] { new { type = "web_search_20250305", name = "web_search", max_uses = 3 } };
            }
            else if (responses)
            {
                payload["instructions"] = instructions;
                payload["input"] = new[] { user };
                if (provider == "OpenAI API") payload["store"] = false;
                if (settings.Search && SupportsWebSearch(provider)) payload["tools"] = new[] { new { type = "web_search" } };
            }
            else payload["messages"] = new[] { new { role = "system", content = (object)instructions }, user };

            string effort = settings.Effort();
            string effortKey = endpoint.AbsoluteUri + "|" + provider + "|" + responses + "|" + settings.Model + "|" + effort;
            if (effort != "default" && !UnsupportedEfforts.ContainsKey(effortKey))
            {
                if (claude)
                {
                    string model = settings.Model.ToLowerInvariant();
                    bool legacy = model.StartsWith("claude-3-7") || model.StartsWith("claude-haiku-4-5") ||
                        model.StartsWith("claude-sonnet-4-5") || model.StartsWith("claude-opus-4-5") ||
                        model.StartsWith("claude-sonnet-4-0") || model.StartsWith("claude-opus-4-0") ||
                        model.StartsWith("claude-opus-4-1");
                    if (legacy)
                        payload["thinking"] = new { type = "enabled", budget_tokens = effort == "low" ? 1024 : effort == "medium" ? 2048 : 3072 };
                    else
                    {
                        payload["thinking"] = new { type = "adaptive" };
                        payload["output_config"] = new { effort };
                    }
                }
                else if (responses) payload["reasoning"] = new { effort };
                else payload["reasoning_effort"] = effort;
            }

            string route = claude ? "messages" : responses ? "responses" : "chat/completions";
            while (true)
            {
                try
                {
                    using (var response = await Send(provider, endpoint, bearer, key, route, payload, token).ConfigureAwait(false))
                    using (token.Register(response.Dispose))
                        return await ReadAnswer(response, update, token, settings.Measurement).ConfigureAwait(false);
                }
                catch (Rejected error)
                {
                    // Retry only a rejected request that explicitly cites an optional field.
                    bool changed = error.RetryReasoning && (payload.Remove("thinking") | payload.Remove("output_config") |
                        payload.Remove("reasoning") | payload.Remove("reasoning_effort"));
                    if (changed) UnsupportedEfforts.TryAdd(effortKey, 0);
                    if (error.RetryUsage && payload.Remove("stream_options"))
                    {
                        UnsupportedUsage.TryAdd(imageKey, 0);
                        changed = true;
                    }
                    if (references != null && error.RetryWithoutImages)
                    {
                        references = null;
                        if (screenshot == null) UnsupportedImages.TryAdd(imageKey, 0);
                        payload[responses ? "input" : "messages"] = claude || responses
                            ? new[] { userMessage(null) }
                            : new[] { new { role = "system", content = instructions }, userMessage(null) };
                        changed = true;
                    }
                    if (!claude && !responses && error.RetryStreaming && object.Equals(payload["stream"], true))
                    {
                        payload["stream"] = false;
                        payload.Remove("stream_options");
                        changed = true;
                    }
                    if (!changed) throw;
                }
            }
        }

        internal static async Task<string> ReadAnswer(HttpResponseMessage response, Action<string> update, CancellationToken token, ReplyMeasurement measurement = null)
        {
            var json = Json();
            var contentType = response.Content.Headers.ContentType;
            if (contentType == null || !string.Equals(contentType.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                var reply = json.DeserializeObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                string result = StringField(Field(Objects(Field(reply, "choices")).FirstOrDefault(), "message"), "content");
                if (result.Length == 0)
                    result = string.Join("\n\n", Objects(Field(reply, "content")).Concat(Objects(Field(reply, "output"))
                        .SelectMany(item => Objects(Field(item, "content")))).Select(item => StringField(item, "text")).Where(text => text.Length > 0));
                return RequireAnswer(result);
            }

            var output = new StringBuilder();
            var frame = new StringBuilder();
            var clock = Stopwatch.StartNew();
            bool published = false;
            using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync().ConfigureAwait(false), Encoding.UTF8))
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    string line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line != null && line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        if (frame.Length > 0) frame.Append('\n');
                        frame.Append(line.Substring(5).TrimStart(' '));
                    }
                    if (!string.IsNullOrEmpty(line)) continue;
                    string data = frame.ToString();
                    frame.Clear();
                    if (data == "[DONE]") break;
                    if (data.Length != 0)
                    {
                        var evt = json.DeserializeObject(data);
                        string type = StringField(evt, "type");
                        if (type == "error" || type == "response.failed" || Field(evt, "error") != null)
                        {
                            object error = Field(evt, "error") ?? Field(Field(evt, "response"), "error");
                            string code = StringField(error, "code") + " " + StringField(error, "type");
                            if (code.IndexOf("rate_limit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                code.IndexOf("insufficient_quota", StringComparison.OrdinalIgnoreCase) >= 0)
                                throw new Rejected("The provider", (HttpStatusCode)429, code);
                            throw new InvalidOperationException("The provider ended the answer stream with an error.");
                        }
                        var chatDelta = Field(Objects(Field(evt, "choices")).FirstOrDefault(), "delta");
                        var contentDelta = Field(evt, "delta");
                        if (measurement != null)
                        {
                            if (type.IndexOf("reasoning", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                StringField(contentDelta, "type") == "thinking_delta" ||
                                StringField(chatDelta, "reasoning_content").Length > 0 || StringField(chatDelta, "reasoning").Length > 0)
                                measurement.Reasoning();
                            var usage = Field(evt, "usage") ?? Field(Field(evt, "response"), "usage");
                            if (usage != null)
                            {
                                var details = Field(usage, "output_tokens_details") ?? Field(usage, "completion_tokens_details");
                                measurement.OutputUsage(TokenCount(usage, "output_tokens") ?? TokenCount(usage, "completion_tokens"),
                                    TokenCount(details, "reasoning_tokens"));
                            }
                        }
                        string delta = type == "response.output_text.delta" ? StringField(evt, "delta")
                            : type == "content_block_delta" ? StringField(contentDelta, "text")
                            : StringField(chatDelta, "content");
                        if (delta.Length != 0)
                        {
                            if (measurement != null) measurement.Text(delta);
                            output.Append(delta);
                            if (update != null && (!published || clock.ElapsedMilliseconds >= 60))
                            {
                                update(output.ToString());
                                published = true;
                                clock.Restart();
                            }
                        }
                    }
                    if (line == null) break;
                }
            }
            return RequireAnswer(output.ToString());
        }

        private static long? TokenCount(object data, string field)
        {
            long value;
            return long.TryParse(Convert.ToString(Field(data, field), System.Globalization.CultureInfo.InvariantCulture), out value) && value >= 0
                ? (long?)value : null;
        }

        private static string RequireAnswer(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("The API returned no answer text.");
            return text.Trim();
        }
    }
}
