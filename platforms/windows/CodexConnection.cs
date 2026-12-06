using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Margin
{
    internal static partial class Providers
    {
        private sealed class CodexConnection : IDisposable
        {
            private static readonly object Gate = new object();
            private static CodexConnection idle;
            private static int generation;
            private readonly int openedGeneration;
            private readonly string executable, directory;
            private readonly bool search;
            private Timer timeout;
            private int nextId, idleVersion;

            public readonly Process Process;
            public readonly StreamWriter Writer;
            public readonly Task<string> Errors;
            public int NextId() { return ++nextId; }

            private CodexConnection(string cli, string work, bool web, int leaseGeneration)
            {
                executable = cli;
                directory = work;
                search = web;
                openedGeneration = leaseGeneration;
                var args = new[] { "app-server", "--listen", "stdio://", "--disable", "shell_tool", "--disable", "plugins", "--disable", "remote_plugin",
                    "-c", "web_search=" + (web ? "\"live\"" : "\"disabled\""), "-c", "mcp_servers={}", "-c", "project_doc_max_bytes=0" };
                Process = Cli.Start(cli, CodexArguments(args), work, CodexEnvironment(work));
                Writer = Cli.Input(Process);
                Errors = Process.StandardError.ReadToEndAsync();
            }

            internal static async Task<CodexConnection> Open(string cli, string work, bool search, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                CodexConnection cached;
                int leaseGeneration;
                lock (Gate)
                {
                    cached = idle;
                    idle = null;
                    leaseGeneration = generation;
                    if (cached != null) cached.timeout.Dispose();
                }
                if (cached != null)
                {
                    if (cached.executable == cli && cached.directory == work && cached.search == search && !cached.Process.HasExited)
                        return cached;
                    cached.Dispose();
                }

                var connection = new CodexConnection(cli, work, search, leaseGeneration);
                try
                {
                    using (token.Register(() => Cli.Kill(connection.Process)))
                    {
                        int id = connection.NextId();
                        await Send(connection.Writer, new { id, method = "initialize", @params = new
                            { clientInfo = new { name = "rishi_study", title = "Rishi", version = "1.0.0" }, capabilities = new { experimentalApi = true } } }).ConfigureAwait(false);
                        await RpcResult(connection.Process, connection.Writer, connection.Errors, id, token).ConfigureAwait(false);
                        await Send(connection.Writer, new { method = "initialized" }).ConfigureAwait(false);
                    }
                    return connection;
                }
                catch { connection.Dispose(); throw; }
            }

            internal void Return()
            {
                CodexConnection previous;
                lock (Gate)
                {
                    if (openedGeneration != generation || Process.HasExited) { Dispose(); return; }
                    previous = idle;
                    idle = this;
                    timeout = new Timer(Expire, ++idleVersion, TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
                }
                if (previous != null) previous.Dispose();
            }

            private void Expire(object version)
            {
                lock (Gate)
                {
                    if (!ReferenceEquals(idle, this) || (int)version != idleVersion) return;
                    idle = null;
                }
                Dispose();
            }

            internal static void Invalidate()
            {
                CodexConnection previous;
                lock (Gate)
                {
                    generation++;
                    previous = idle;
                    idle = null;
                }
                if (previous != null) previous.Dispose();
            }

            public void Dispose()
            {
                if (timeout != null) timeout.Dispose();
                Cli.Kill(Process);
                try { Writer.Dispose(); }
                catch (IOException) { }
                finally { Process.Dispose(); }
            }
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> CodexImageSupport =
            new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        internal static bool? DeclaredVision(AnswerRoute route)
        {
            bool supported;
            return route.Provider == "Codex" && route.Model != null && CodexImageSupport.TryGetValue(route.Model, out supported)
                ? (bool?)supported : null;
        }

        internal static void ClearCodexCatalog() { CodexImageSupport.Clear(); }

        private static System.Collections.Generic.IDictionary<string, string> CodexEnvironment(string work)
        {
            var directory = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(work), "codex-cli"));
            return new System.Collections.Generic.Dictionary<string, string>
            {
                { "CODEX_HOME", directory.FullName },
                { "OPENAI_API_KEY", null },
                { "CODEX_API_KEY", null },
                { "CODEX_ACCESS_TOKEN", null }
            };
        }

        private static System.Collections.Generic.IEnumerable<string> CodexArguments(string[] arguments)
        {
            yield return "-c";
            yield return "cli_auth_credentials_store=\"file\"";
            foreach (string argument in arguments) yield return argument;
        }

        internal static Task<Cli.Result> RunCodexCli(string cli, string[] args, string work, CancellationToken token)
        {
            return Cli.Run(cli, CodexArguments(args), work, null, token, CodexEnvironment(work));
        }

        internal static void ResetCodexConnection() { CodexConnection.Invalidate(); }
    }
}