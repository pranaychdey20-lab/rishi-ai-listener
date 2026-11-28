using System;
using System.Collections.Generic;
using System.IO;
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
        private static readonly HttpClient client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        public static bool IsApi(string provider) { return provider == "OpenAI API" || provider == "Claude API"; }
        private static bool Claude(string provider) { return provider == "Claude API"; }
        private static string Credential(string provider)
        {
            return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "data", "credentials",
                Claude(provider) ? "anthropic.bin" : "openai.bin"));
        }
        public static void SaveKey(string provider, string key)
        {
            string file = Credential(provider);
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
        public static string ReadKey(string provider)
        {
            string file = Credential(provider);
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
        private static async Task<object> Request(string provider, string key, string route, object payload, CancellationToken token)
        {
            bool claude = Claude(provider);
            var json = new JavaScriptSerializer { MaxJsonLength = 24000000 };
            using (var request = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post,
                (claude ? "https://api.anthropic.com/v1/" : "https://api.openai.com/v1/") + route))
            {
                if (claude)
                {
                    request.Headers.Add("x-api-key", key);
                    request.Headers.Add("anthropic-version", "2023-06-01");
                }
                else request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
                if (payload != null) request.Content = new StringContent(json.Serialize(payload), Encoding.UTF8, "application/json");
                using (var response = await client.SendAsync(request, token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException(provider + " returned HTTP " + (int)response.StatusCode + ". Check the key, model access, and billing.");
                    return json.DeserializeObject(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
        }
        public static async Task<string[]> Models(string provider, string key, CancellationToken token)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            string cursor = "";
            do
            {
                var page = await Request(provider, key, "models" + (cursor.Length == 0 ? "" : "?after_id=" + Uri.EscapeDataString(cursor)), null, token).ConfigureAwait(false);
                foreach (var item in Objects(Field(page, "data")))
                {
                    string id = StringField(item, "id");
                    if (id.Length != 0 && (Claude(provider) || TextModel(id))) ids.Add(id);
                }
                string next = object.Equals(Field(page, "has_more"), true) ? StringField(page, "last_id") : "";
                if (cursor == next) break;
                cursor = next;
            } while (cursor.Length != 0);
            return ids.OrderByDescending(id => id, StringComparer.Ordinal).ToArray();
        }
        private static bool TextModel(string id)
        {
            return (id.StartsWith("gpt-") || id.StartsWith("chatgpt-") || id.StartsWith("ft:gpt-") ||
                (id.Length > 1 && id[0] == 'o' && char.IsDigit(id[1]))) &&
                !new[] { "audio", "realtime", "transcribe", "tts", "image", "moderation", "instruct" }.Any(id.Contains);
        }
        public static async Task<string> Answer(Settings settings, string instructions, string prompt, string screenshot, CancellationToken token)
        {
            if (string.IsNullOrWhiteSpace(settings.Model)) throw new InvalidOperationException("Choose an API model in Settings.");
            bool claude = Claude(settings.Provider);
            var blocks = new List<object> { new { type = claude ? "text" : "input_text", text = prompt } };
            if (screenshot != null)
            {
                string type = Path.GetExtension(screenshot).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                string data = Convert.ToBase64String(File.ReadAllBytes(screenshot));
                if (claude) blocks.Add(new { type = "image", source = new { type = "base64", media_type = type, data } });
                else blocks.Add(new { type = "input_image", image_url = "data:" + type + ";base64," + data });
            }
            var request = new Dictionary<string, object> { { "model", settings.Model } };
            var messages = new[] { new { role = "user", content = blocks } };
            if (claude)
            {
                request["max_tokens"] = 4096; request["system"] = instructions; request["messages"] = messages;
                if (settings.Search) request["tools"] = new[] { new { type = "web_search_20250305", name = "web_search", max_uses = 3 } };
            }
            else
            {
                request["instructions"] = instructions; request["input"] = messages; request["store"] = false;
                if (settings.Search) request["tools"] = new[] { new { type = "web_search" } };
            }
            var reply = await Request(settings.Provider, ReadKey(settings.Provider), claude ? "messages" : "responses", request, token).ConfigureAwait(false);
            var content = claude ? Objects(Field(reply, "content")) : Objects(Field(reply, "output")).SelectMany(item => Objects(Field(item, "content")));
            string result = string.Join("\n\n", content.Select(item => StringField(item, "text")).Where(value => value.Length > 0));
            if (result.Length == 0) throw new InvalidOperationException("The API returned no answer text.");
            return result;
        }
    }
}
