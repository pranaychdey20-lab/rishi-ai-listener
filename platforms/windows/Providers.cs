using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Margin
{
    internal static class Cli
    {
        internal sealed class Result { public int Code; public string Output, Error; }

        public static string Find(string name)
        {
            var paths = new List<string> { Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "tools", "bin", name + ".exe")) };
            if (name == "codex") return paths.FirstOrDefault(File.Exists);
            if (name == "claude")
            {
                paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin\claude.exe"));
                paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe"));
            }
            foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                string folder = Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"'));
                if (folder.Length == 0) continue;
                paths.Add(Path.Combine(folder, name + ".exe"));
                if (name == "claude") paths.Add(Path.Combine(folder, @"node_modules\@anthropic-ai\claude-code\bin\claude.exe"));
            }
            string executable = paths.FirstOrDefault(File.Exists);
            return executable;
        }

        public static Process Start(string file, IEnumerable<string> args, string work, IDictionary<string, string> environment = null)
        {
            var info = new ProcessStartInfo(file, string.Join(" ", args.Select(Quote)))
            {
                WorkingDirectory = work,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            info.EnvironmentVariables["TEMP"] = work;
            info.EnvironmentVariables["TMP"] = work;
            info.EnvironmentVariables["TMPDIR"] = work;
            if (environment != null)
                foreach (var entry in environment)
                {
                    if (entry.Value == null) info.EnvironmentVariables.Remove(entry.Key);
                    else info.EnvironmentVariables[entry.Key] = entry.Value;
                }
            return Process.Start(info);
        }

        internal static string Quote(string arg)
        {
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char character in arg)
            {
                if (character == '\\') { slashes++; continue; }
                result.Append('\\', character == '"' ? slashes * 2 + 1 : slashes);
                result.Append(character);
                slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }

        public static StreamWriter Input(Process process)
        {
            return new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false), 4096, false) { AutoFlush = true };
        }

        public static async Task<Result> Run(string file, IEnumerable<string> args, string work, string input, CancellationToken cancellation, IDictionary<string, string> environment = null)
        {
            cancellation.ThrowIfCancellationRequested();
            using (Process process = Start(file, args, work, environment))
            using (cancellation.Register(() => Kill(process)))
            {
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> error = process.StandardError.ReadToEndAsync();
                using (StreamWriter writer = Input(process))
                    if (input != null) await writer.WriteAsync(input).ConfigureAwait(false);
                await Task.WhenAll(output, error).ConfigureAwait(false);
                await Task.Run(() => process.WaitForExit()).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                return new Result { Code = process.ExitCode, Output = output.Result, Error = error.Result };
            }
        }

        public static void Kill(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        public static void TryDelete(string file)
        {
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public static string LastLine(string text)
        {
            string line = (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
            return line.Length <= 550 ? line.Trim() : line.Trim().Substring(0, Math.Min(550, line.Trim().Length));
        }
    }

    internal static partial class Providers
    {
        private static readonly string Instructions = ReadInstructions();

        private static string ReadInstructions()
        {
            using (var stream = typeof(Providers).Assembly.GetManifestResourceStream("Margin.AssistantPrompt.txt"))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd().Trim();
        }

        internal static string AnswerInstructions(Settings settings)
        {
            if (settings.ProbeInstructions != null) return settings.ProbeInstructions;
            string preferences = AnswerPreferences(settings).Trim();
            return preferences.Length == 0 ? Instructions : preferences + "\n\n" + Instructions;
        }

        private static string AnswerPreferences(Settings settings)
        {
            string style = string.IsNullOrWhiteSpace(settings.AnswerPrompt) ? "" :
                "\n\nAnswer preferences:\n" + settings.AnswerPrompt.Trim();
            if (settings.NotesWithBackground)
                style += "\nUse documents first and cite them. Label any added background knowledge, even if earlier preferences call for a notes-only answer.";
            return style;
        }

        public static string Prompt(string question, string source, string context, bool web, string earlierQuestions = "", string earlierAnswers = "")
        {
            string request = source == "Screenshot" ? "Answer the question in the screenshot. Identify anything essential that is unreadable."
                : IsAudioSource(source) ? "Answer the transcript’s question. PC audio and microphone sections may use Indian English. Flag unclear terms, numbers, or operators.\n" + question
                : "Question:\n" + question;
            return request + (earlierQuestions.Length == 0 ? "" :
                "\n\nPrior questions (resolve references):\n" + earlierQuestions) + (earlierAnswers.Length == 0 ? "" :
                "\n\nPrior answer excerpts:\n" + earlierAnswers) + (web ? "\nSearch when useful. Keep private notes, transcripts, and answers out of queries."
                : "") + (context.Length == 0 ? "" : "\n\nRelevant document excerpts:\n" + context);
        }

        public static bool IsAudioSource(string source) { return source == "PC audio" || source == "Microphone" || source == "PC audio + mic"; }

        public static async Task<string[]> CodexModels(string work, CancellationToken cancellation)
        {
            string cli = Cli.Find("codex");
            if (cli == null) return new string[0];
            try
            {
                var connection = await CodexConnection.Open(cli, work, false, cancellation).ConfigureAwait(false);
                bool keep = false;
                try
                {
                    var models = new List<string>();
                    using (cancellation.Register(() => Cli.Kill(connection.Process)))
                    {
                        string cursor = null;
                        do
                        {
                            int id = connection.NextId();
                            await Send(connection.Writer, new { id, method = "model/list", @params = new { limit = 100, includeHidden = false, cursor } }).ConfigureAwait(false);
                            var response = await RpcResult(connection.Process, connection.Writer, connection.Errors, id, cancellation).ConfigureAwait(false);
                            foreach (var model in Sequence(Get(response, "data")))
                            {
                                string name = Text(model, "model");
                                if (name.Length == 0) continue;
                                models.Add(name);
                                var modalities = Get(model, "inputModalities");
                                if (modalities != null) CodexImageSupport[name] = Sequence(modalities).Any(item =>
                                    string.Equals(Convert.ToString(item), "image", StringComparison.OrdinalIgnoreCase));
                            }
                            cursor = Text(response, "nextCursor");
                        }
                        while (!string.IsNullOrWhiteSpace(cursor));
                    }
                    keep = !cancellation.IsCancellationRequested;
                    if (models.Count > 0) return models.Distinct().ToArray();
                }
                finally { if (keep) connection.Return(); else connection.Dispose(); }
            }
            catch (InvalidOperationException) { cancellation.ThrowIfCancellationRequested(); }
            catch (IOException) { cancellation.ThrowIfCancellationRequested(); }
            var result = await RunCodexCli(cli, new[] { "debug", "models", "--bundled" }, work, cancellation).ConfigureAwait(false);
            var data = Parse(result.Output);
            return Sequence(Get(data, "models")).Where(model => Text(model, "visibility") == "list")
                .Select(model => Text(model, "slug")).Where(model => model.Length > 0).Distinct().ToArray();
        }

        public static Task<string> Answer(Settings settings, string prompt, string screenshot, string work, Action<string> update, CancellationToken cancellation, DocumentImage[] references = null)
        {
            if (ApiProvider.IsApi(settings.Provider))
                return ApiProvider.Answer(settings, AnswerInstructions(settings), prompt, screenshot, update, cancellation, references);
            bool claude = settings.Provider == "Claude";
            string cli = Cli.Find(claude ? "claude" : "codex");
            if (cli == null) throw new InvalidOperationException(claude ? "Install Claude Code and run claude auth login." : "Install the Codex CLI for Rishi, then sign in from Settings.");
            return claude ? AnswerClaude(cli, settings, prompt + ImageReferences(references), screenshot, work, update, cancellation, references)
                : AnswerCodex(cli, settings, prompt + ImageReferences(references), screenshot, work, update, cancellation, references);
        }

        internal static string ImageReferences(DocumentImage[] references)
        {
            if (references == null || references.Length == 0) return "";
            return "\n\nReference images in attachment order after any screenshot. Use them only if they help answer or clarify the question. Cite the file and page when used:\n" +
                string.Join("\n", references.Select((image, index) => (index + 1) + ". " + image.Label));
        }

        internal static string ImageMedia(string path)
        {
            return Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
        }

        internal static IEnumerable<string> ImagePaths(string screenshot, DocumentImage[] references)
        {
            if (screenshot != null) yield return screenshot;
            if (references != null)
                foreach (var image in references)
                    yield return image.Path;
        }

        private static async Task<string> AnswerClaude(string cli, Settings settings, string prompt, string screenshot, string work, Action<string> update, CancellationToken cancellation, DocumentImage[] references = null)
        {
            var args = new List<string> { "--print", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                "--include-partial-messages", "--no-session-persistence", "--strict-mcp-config", "--setting-sources", "",
                "--disable-slash-commands", "--permission-mode", "dontAsk", "--tools", settings.Search ? "WebSearch,WebFetch" : "",
                "--system-prompt", AnswerInstructions(settings) };
            if (!string.IsNullOrWhiteSpace(settings.Model)) { args.Add("--model"); args.Add(settings.Model.Trim()); }
            if (settings.Effort() != "default") args.AddRange(new[] { "--effort", settings.Effort() });
            if (settings.Search) args.AddRange(new[] { "--allowedTools", "WebSearch,WebFetch" });
            var content = new List<object> { new { type = "text", text = prompt } };
            foreach (var image in ImagePaths(screenshot, references))
            {
                string media = ImageMedia(image);
                content.Add(new { type = "image", source = new { type = "base64", media_type = media, data = Convert.ToBase64String(File.ReadAllBytes(image)) } });
            }
            string request = Json().Serialize(new { type = "user", message = new { role = "user", content = content }, parent_tool_use_id = (string)null, session_id = "" });
            cancellation.ThrowIfCancellationRequested();
            using (Process process = Cli.Start(cli, args, work))
            using (cancellation.Register(() => Cli.Kill(process)))
            {
                Task<string> stderr = process.StandardError.ReadToEndAsync();
                try
                {
                    using (StreamWriter writer = Cli.Input(process)) await writer.WriteLineAsync(request).ConfigureAwait(false);
                    var stream = new StringBuilder();
                    string line;
                    while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        var message = Parse(line);
                        string type = Text(message, "type");
                        var delta = Get(Get(message, "event"), "delta");
                        if (type == "stream_event" && Text(delta, "type") == "text_delta")
                        {
                            string text = Text(delta, "text");
                            if (settings.Measurement != null) settings.Measurement.Text(text);
                            stream.Append(text);
                            update(stream.ToString());
                        }
                        if (type != "result") continue;
                        string last = Text(message, "result");
                        if (Get(message, "is_error") is bool && (bool)Get(message, "is_error"))
                        {
                            if (last.Length == 0) last = string.Join(" ", Sequence(Get(message, "errors")).Select(error => error.ToString()));
                            throw new InvalidOperationException("Claude Code: " + (last.Length > 0 ? last : Text(message, "subtype")));
                        }
                        cancellation.ThrowIfCancellationRequested();
                        if (!string.IsNullOrWhiteSpace(last)) return last.Trim();
                        if (stream.Length > 0) return stream.ToString().Trim();
                    }
                    string diagnostics = await stderr.ConfigureAwait(false);
                    cancellation.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("Claude Code returned no answer. " + Cli.LastLine(diagnostics));
                }
                finally { Cli.Kill(process); }
            }
        }

        private static async Task<string> AnswerCodex(string cli, Settings settings, string prompt, string screenshot, string work, Action<string> update, CancellationToken cancellation, DocumentImage[] references = null)
        {
            var connection = await CodexConnection.Open(cli, work, settings.Search, cancellation).ConfigureAwait(false);
            bool keep = false;
            try
            {
                using (cancellation.Register(() => Cli.Kill(connection.Process)))
                {
                    var process = connection.Process;
                    var writer = connection.Writer;
                    var stderr = connection.Errors;
                    var startOptions = new Dictionary<string, object>
                    {
                        { "cwd", work }, { "approvalPolicy", "never" }, { "sandbox", "read-only" }, { "ephemeral", true },
                        { "baseInstructions", AnswerInstructions(settings) },
                        { "developerInstructions", "" }
                    };
                    if (!string.IsNullOrWhiteSpace(settings.Model)) startOptions["model"] = settings.Model.Trim();
                    int startId = connection.NextId();
                    await Send(writer, new { id = startId, method = "thread/start", @params = startOptions });
                    var start = await RpcResult(process, writer, stderr, startId, cancellation).ConfigureAwait(false);
                    string thread = Text(Get(start, "thread"), "id");
                    var input = new List<object> { new { type = "text", text = prompt, text_elements = new object[0] } };
                    foreach (var image in ImagePaths(screenshot, references)) input.Add(new { type = "localImage", path = image });
                    int turnId = connection.NextId();
                    var turnOptions = new Dictionary<string, object> { { "threadId", thread }, { "input", input } };
                    if (settings.Effort() != "default") turnOptions["effort"] = settings.Effort();
                    await Send(writer, new { id = turnId, method = "turn/start", @params = turnOptions });
                    string final = "", lastMessage = "", activeItem = "";
                    var buffer = new StringBuilder();
                    while (true)
                    {
                        object message = await Next(process, stderr, cancellation).ConfigureAwait(false);
                        if (Get(message, "id") != null)
                        {
                            if (Text(message, "method").Length > 0) await Deny(writer, message);
                            else if (Text(message, "id") == turnId.ToString()) CheckRpcError(message);
                            continue;
                        }
                        var data = Get(message, "params");
                        if (Text(data, "threadId") != thread) continue;
                        switch (Text(message, "method"))
                        {
                            case "item/agentMessage/delta":
                                string itemId = Text(data, "itemId");
                                if (itemId != activeItem) { activeItem = itemId; buffer.Clear(); }
                                string delta = Text(data, "delta");
                                if (settings.Measurement != null) settings.Measurement.Text(delta);
                                buffer.Append(delta);
                                update(buffer.ToString());
                                break;
                            case "item/completed":
                                var item = Get(data, "item");
                                if (Text(item, "type") == "agentMessage")
                                {
                                    lastMessage = Text(item, "text");
                                    if (Text(item, "phase") == "final_answer") final = lastMessage;
                                }
                                break;
                            case "turn/completed":
                                var turn = Get(data, "turn");
                                if (Text(turn, "status") != "completed")
                                {
                                    string error = Text(Get(turn, "error"), "message");
                                    throw new InvalidOperationException("Codex: " + (error.Length > 0 ? error : Text(turn, "status")));
                                }
                                if (string.IsNullOrWhiteSpace(final)) final = lastMessage;
                                if (string.IsNullOrWhiteSpace(final)) throw new InvalidOperationException("Codex returned no answer.");
                                try
                                {
                                    await Send(writer, new { id = connection.NextId(), method = "thread/unsubscribe", @params = new { threadId = thread } }).ConfigureAwait(false);
                                    keep = !cancellation.IsCancellationRequested;
                                }
                                catch (IOException) { }
                                catch (ObjectDisposedException) { }
                                return final.Trim();
                        }
                    }
                }
            }
            finally { if (keep && !cancellation.IsCancellationRequested) connection.Return(); else connection.Dispose(); }
        }

        private static async Task<object> RpcResult(Process process, StreamWriter writer, Task<string> stderr, int id, CancellationToken cancellation)
        {
            while (true)
            {
                var message = await Next(process, stderr, cancellation).ConfigureAwait(false);
                if (Get(message, "id") != null && Text(message, "method").Length > 0) { await Deny(writer, message); continue; }
                if (Text(message, "id") != id.ToString()) continue;
                CheckRpcError(message);
                return Get(message, "result");
            }
        }

        private static void CheckRpcError(object message)
        {
            if (Get(message, "error") != null) throw new InvalidOperationException("Codex: " + Text(Get(message, "error"), "message"));
        }

        private static async Task<object> Next(Process process, Task<string> stderr, CancellationToken cancellation)
        {
            while (true)
            {
                string line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                if (line == null) throw new InvalidOperationException("Codex stopped before answering. " + Cli.LastLine(await stderr.ConfigureAwait(false)));
                object message = Parse(line);
                if (message != null) return message;
            }
        }

        private static Task Send(StreamWriter writer, object message) { return writer.WriteLineAsync(Json().Serialize(message)); }

        private static Task Deny(StreamWriter writer, object message)
        {
            return Send(writer, new { id = Get(message, "id"), error = new { code = -32601, message = "This client only supports answering questions." } });
        }

        private static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 24000000 }; }

        private static object Parse(string line)
        {
            try { return Json().DeserializeObject(line); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static object Get(object value, string key)
        {
            var dictionary = value as IDictionary<string, object>;
            object found;
            return dictionary != null && dictionary.TryGetValue(key, out found) ? found : null;
        }

        private static string Text(object value, string key) { return Convert.ToString(Get(value, key)) ?? ""; }
        private static IEnumerable<object> Sequence(object value) { return value as IEnumerable<object> ?? Enumerable.Empty<object>(); }
    }
}
