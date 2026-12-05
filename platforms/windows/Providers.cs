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
            return executable ?? (name == "codex" ? FindPackagedCodex() : null);
        }

        private static string FindPackagedCodex()
        {
            const string family = "OpenAI.Codex_2p2nqsd0c76g0";
            const int moreSpace = 122;
            uint count = 0, characters = 0;
            if (GetPackagesByPackageFamily(family, ref count, IntPtr.Zero, ref characters, IntPtr.Zero) != moreSpace || count == 0)
                return null;
            IntPtr names = IntPtr.Zero, buffer = IntPtr.Zero;
            try
            {
                names = System.Runtime.InteropServices.Marshal.AllocHGlobal(checked((int)count * IntPtr.Size));
                buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(checked((int)characters * 2));
                if (GetPackagesByPackageFamily(family, ref count, names, ref characters, buffer) != 0) return null;
                for (int index = 0; index < count; index++)
                {
                    string fullName = System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(names, index * IntPtr.Size));
                    uint length = 0;
                    if (GetPackagePathByFullName(fullName, ref length, null) != moreSpace) continue;
                    var packagePath = new StringBuilder((int)length);
                    if (GetPackagePathByFullName(fullName, ref length, packagePath) != 0) continue;
                    string candidate = Path.Combine(packagePath.ToString(), @"app\resources\codex.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                return null;
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
                System.Runtime.InteropServices.Marshal.FreeHGlobal(names);
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr names, ref uint characters, IntPtr buffer);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetPackagePathByFullName(string fullName, ref uint characters, StringBuilder path);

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
                foreach (var entry in environment) info.EnvironmentVariables[entry.Key] = entry.Value;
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

    internal static class Providers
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
            string style = string.IsNullOrWhiteSpace(settings.AnswerPrompt) ? Instructions
                : Instructions + "\n\nThe user set these preferences for how answers should be written:\n" + settings.AnswerPrompt.Trim();
            return settings.NotesWithBackground ? style +
                "\nUse the lecture notes first. Name the source files. You may add relevant background knowledge beyond the notes and identify it clearly, even if earlier preferences call for a notes-only answer." : style;
        }

        public static string Prompt(string question, string source, string context, bool web, string earlierQuestions = "", string earlierAnswers = "")
        {
            string request = source == "Screenshot" ? "Read the attached screenshot and answer the visible question(s). If something essential is unreadable, say what is missing."
                : IsAudioSource(source) ? "Answer the question in this speech transcript. It may contain separate PC audio and microphone sections or Indian-accented English. If a key number, term or operator is unclear, identify it explicitly. If there is no clear question, say so. Transcript:\n" + question
                : "Question:\n" + question;
            return request + (earlierQuestions.Length == 0 ? "" :
                "\n\nEarlier questions from this session. Use them to resolve references in the current question:\n" + earlierQuestions) + (earlierAnswers.Length == 0 ? "" :
                "\n\nEarlier answer excerpts from this session. Use them as background for this follow-up:\n" + earlierAnswers) + (web ? "\nSearch the web only when useful for a current fact or missing reference. Keep private notes, transcripts and prior answers out of search queries."
                : "\nUse the available context and your knowledge.") + (context.Length == 0 ? "" : "\n\nLecture note excerpts:\n" + context);
        }

        public static bool IsAudioSource(string source) { return source == "PC audio" || source == "Microphone" || source == "PC audio + mic"; }

        public static async Task<string[]> CodexModels(string work, CancellationToken cancellation)
        {
            string cli = Cli.Find("codex");
            if (cli == null) return new string[0];
            var result = await Cli.Run(cli, new[] { "debug", "models", "--bundled" }, work, null, cancellation).ConfigureAwait(false);
            var data = Parse(result.Output);
            return Sequence(Get(data, "models")).Where(model => Text(model, "visibility") == "list")
                .Select(model => Text(model, "slug")).Where(model => model.Length > 0).Distinct().ToArray();
        }

        public static Task<string> Answer(Settings settings, string prompt, string screenshot, string work, Action<string> update, CancellationToken cancellation)
        {
            if (ApiProvider.IsApi(settings.Provider))
                return ApiProvider.Answer(settings, AnswerInstructions(settings), prompt, screenshot, update, cancellation);
            bool claude = settings.Provider == "Claude";
            string cli = Cli.Find(claude ? "claude" : "codex");
            if (cli == null) throw new InvalidOperationException(claude ? "Install Claude Code and run claude auth login." : "Install Codex CLI and run codex login.");
            return claude ? AnswerClaude(cli, settings, prompt, screenshot, work, update, cancellation)
                : AnswerCodex(cli, settings, prompt, screenshot, work, update, cancellation);
        }

        private static async Task<string> AnswerClaude(string cli, Settings settings, string prompt, string screenshot, string work, Action<string> update, CancellationToken cancellation)
        {
            var args = new List<string> { "--print", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                "--include-partial-messages", "--no-session-persistence", "--strict-mcp-config", "--setting-sources", "",
                "--disable-slash-commands", "--permission-mode", "dontAsk", "--tools", settings.Search ? "WebSearch,WebFetch" : "",
                "--system-prompt", AnswerInstructions(settings) };
            if (!string.IsNullOrWhiteSpace(settings.Model)) { args.Add("--model"); args.Add(settings.Model.Trim()); }
            if (settings.Effort() != "default") args.AddRange(new[] { "--effort", settings.Effort() });
            if (settings.Search) args.AddRange(new[] { "--allowedTools", "WebSearch,WebFetch" });
            var content = new List<object> { new { type = "text", text = prompt } };
            if (screenshot != null)
            {
                string media = Path.GetExtension(screenshot).Equals(".jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : "image/png";
                content.Add(new { type = "image", source = new { type = "base64", media_type = media, data = Convert.ToBase64String(File.ReadAllBytes(screenshot)) } });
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
                    string last = "", line;
                    while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        var message = Parse(line);
                        string type = Text(message, "type");
                        var delta = Get(Get(message, "event"), "delta");
                        if (type == "stream_event" && Text(delta, "type") == "text_delta")
                        {
                            stream.Append(Text(delta, "text"));
                            update(stream.ToString());
                        }
                        if (type != "result") continue;
                        last = Text(message, "result");
                        if (Get(message, "is_error") is bool && (bool)Get(message, "is_error"))
                        {
                            if (last.Length == 0) last = string.Join(" ", Sequence(Get(message, "errors")).Select(error => error.ToString()));
                            throw new InvalidOperationException("Claude Code: " + (last.Length > 0 ? last : Text(message, "subtype")));
                        }
                    }
                    string diagnostics = await stderr.ConfigureAwait(false);
                    cancellation.ThrowIfCancellationRequested();
                    if (!string.IsNullOrWhiteSpace(last)) return last.Trim();
                    throw new InvalidOperationException("Claude Code returned no answer. " + Cli.LastLine(diagnostics));
                }
                finally { Cli.Kill(process); }
            }
        }

        private static async Task<string> AnswerCodex(string cli, Settings settings, string prompt, string screenshot, string work, Action<string> update, CancellationToken cancellation)
        {
            var args = new[] { "app-server", "--listen", "stdio://", "--disable", "shell_tool", "--disable", "plugins", "--disable", "remote_plugin",
                "-c", "web_search=" + (settings.Search ? "\"live\"" : "\"disabled\""), "-c", "mcp_servers={}", "-c", "project_doc_max_bytes=0" };
            cancellation.ThrowIfCancellationRequested();
            using (Process process = Cli.Start(cli, args, work))
            using (cancellation.Register(() => Cli.Kill(process)))
            using (StreamWriter writer = Cli.Input(process))
            {
                var stderr = process.StandardError.ReadToEndAsync();
                try
                {
                    await Send(writer, new { id = 1, method = "initialize", @params = new { clientInfo = new { name = "rishi_study", title = "Rishi", version = "1.0.0" }, capabilities = new { experimentalApi = true } } });
                    await RpcResult(process, writer, stderr, 1, cancellation).ConfigureAwait(false);
                    await Send(writer, new { method = "initialized" });
                    var startOptions = new Dictionary<string, object>
                    {
                        { "cwd", work }, { "approvalPolicy", "never" }, { "sandbox", "read-only" }, { "ephemeral", true },
                        { "baseInstructions", Instructions }, { "developerInstructions", AnswerInstructions(settings) }
                    };
                    if (!string.IsNullOrWhiteSpace(settings.Model)) startOptions["model"] = settings.Model.Trim();
                    await Send(writer, new { id = 2, method = "thread/start", @params = startOptions });
                    var start = await RpcResult(process, writer, stderr, 2, cancellation).ConfigureAwait(false);
                    string thread = Text(Get(start, "thread"), "id");
                    var input = new List<object> { new { type = "text", text = prompt, text_elements = new object[0] } };
                    if (screenshot != null) input.Add(new { type = "localImage", path = screenshot });
                    await Send(writer, new { id = 3, method = "turn/start", @params = new { threadId = thread, input = input, effort = settings.Effort() == "default" ? "low" : settings.Effort() } });
                    string final = "", lastMessage = "", activeItem = "";
                    var buffer = new StringBuilder();
                    while (true)
                    {
                        object message = await Next(process, stderr, cancellation).ConfigureAwait(false);
                        if (Get(message, "id") != null)
                        {
                            if (Text(message, "method").Length > 0) await Deny(writer, message);
                            else if (Text(message, "id") == "3") CheckRpcError(message);
                            continue;
                        }
                        var data = Get(message, "params");
                        if (Text(data, "threadId") != thread) continue;
                        switch (Text(message, "method"))
                        {
                            case "item/agentMessage/delta":
                                string itemId = Text(data, "itemId");
                                if (itemId != activeItem) { activeItem = itemId; buffer.Clear(); }
                                buffer.Append(Text(data, "delta"));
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
                                return final.Trim();
                        }
                    }
                }
                finally { Cli.Kill(process); }
            }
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
