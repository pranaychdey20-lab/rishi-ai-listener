using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Margin
{
    internal sealed partial class Workspace
    {
        private FrameworkElement ProviderSettings(Action refreshAnswers)
        {
            var prefs = library.Preferences;
            var panel = new StackPanel();
            string migrationError = MoveLegacyApiConnections();
            Action refreshApiRows = null, refreshCliRows = null;
            var heading = new DockPanel { LastChildFill = true };
            Button add = null;
            add = View.Button("+  Add AI provider", () =>
            {
                if (prefs.DisabledCliProviders.Count == 0) { EditAccount(null, refreshApiRows); return; }
                var choices = new ContextMenu { PlacementTarget = add, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                var api = new MenuItem { Header = "API account" };
                api.Click += (sender, args) => EditAccount(null, refreshApiRows);
                choices.Items.Add(api);
                foreach (string provider in prefs.DisabledCliProviders.ToArray())
                {
                    string name = provider;
                    var restore = new MenuItem { Header = "Add " + name + " CLI" };
                    restore.Click += (sender, args) =>
                    {
                        prefs.DisabledCliProviders.Remove(name);
                        StoreSettings();
                        refreshCliRows();
                    };
                    choices.Items.Add(restore);
                }
                choices.IsOpen = true;
            }, "Primary");
            add.Tag = "pill";
            DockPanel.SetDock(add, Dock.Right);
            heading.Children.Add(add);
            var title = View.Text("AI providers", 19, "Ink", true);
            title.VerticalAlignment = VerticalAlignment.Center;
            heading.Children.Add(title);
            panel.Children.Add(heading);
            if (migrationError != null) panel.Children.Add(View.Text(migrationError, 12, "Secondary"));
            var commandLine = new StackPanel();
            panel.Children.Add(commandLine);
            refreshCliRows = () =>
            {
                commandLine.Children.Clear();
                foreach (string provider in new[] { "Codex", "Claude" })
                    if (!prefs.DisabledCliProviders.Contains(provider))
                        commandLine.Children.Add(CliProviderCard(provider, refreshAnswers, refreshCliRows));
                refreshAnswers();
                RefreshStatus();
            };
            refreshCliRows();
            var accounts = new StackPanel();
            panel.Children.Add(accounts);
            Action renderAccounts = () =>
            {
                var open = new HashSet<string>(accounts.Children.OfType<Expander>().Where(entry => entry.IsExpanded)
                    .Select(entry => (string)entry.Tag));
                accounts.Children.Clear();
                foreach (var profile in prefs.Accounts)
                {
                    var account = profile;
                    var route = new AnswerRoute { Provider = account.Provider, AccountId = account.Id };
                    var content = new StackPanel();
                    var row = new WrapPanel();
                    Button fetch = null;
                    var fetchStatus = View.Text("", 12, "Secondary");
                    fetchStatus.Visibility = Visibility.Collapsed;
                    fetch = View.Button("Fetch models", async () =>
                    {
                        fetch.IsEnabled = false;
                        fetchStatus.Text = "Fetching models…";
                        fetchStatus.Visibility = Visibility.Visible;
                        try
                        {
                            var connection = account.Connection;
                            var endpoint = ApiProvider.Endpoint(account.Provider, connection == null ? null : connection.Endpoint);
                            string key = ApiProvider.ReadKey(account.Provider, endpoint, account.Id);
                            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
                            {
                                var models = await ApiProvider.Discover(account.Provider, endpoint, connection != null && connection.Bearer, key, timeout.Token);
                                if (models.Length == 0) { fetchStatus.Text = "No models returned. You can add a model ID below."; return; }
                                account.Models = models;
                            }
                            StoreSettings();
                            refreshApiRows();
                        }
                        catch (Exception error) { fetchStatus.Text = error.Message; }
                        finally { fetch.IsEnabled = true; }
                    }, "Quiet");
                    row.Children.Add(fetch);
                    row.Children.Add(View.Button("Edit connection", () => EditAccount(account, refreshApiRows), "Quiet"));
                    row.Children.Add(View.Button("Remove account", () =>
                    {
                        if (MessageBox.Show(this, "Remove " + account.Name + " and its saved API key?",
                            "Remove API account", MessageBoxButton.OKCancel, MessageBoxImage.Warning,
                            MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                        try { ApiProvider.DeleteKey(account); }
                        catch (Exception error) { MessageBox.Show(this, error.Message, "Could not remove the API key"); return; }
                        prefs.ModelTests.Remove(ModelTesting.AccountKey(prefs, route));
                        prefs.Accounts.Remove(account);
                        prefs.FallbackRoutes.RemoveAll(item => item.AccountId == account.Id);
                        if (prefs.PrimaryRoute != null && prefs.PrimaryRoute.AccountId == account.Id) prefs.PrimaryRoute = null;
                        StoreSettings();
                        refreshApiRows();
                    }, "Quiet"));
                    content.Children.Add(row);
                    content.Children.Add(fetchStatus);
                    var expander = ProviderRow(account.Name, account.Provider, content);
                    expander.Tag = account.Id;
                    expander.Expanded += (sender, args) =>
                    {
                        if (!ReferenceEquals(args.Source, expander) || content.Children.Count > 2) return;
                        content.Children.Add(ModelTestsPanel(route, account.Models ?? new string[0], refreshAnswers));
                    };
                    accounts.Children.Add(expander);
                    expander.IsExpanded = open.Contains(account.Id);
                }
            };
            refreshApiRows = () => { renderAccounts(); refreshAnswers(); RefreshStatus(); };
            renderAccounts();
            return View.Card(panel);

        }

        private FrameworkElement CliProviderCard(string provider, Action refreshAnswers, Action refreshProviders)
        {
            bool claude = provider == "Claude";
            string cli = Cli.Find(claude ? "claude" : "codex");
            var content = new StackPanel();
            var status = View.Text("Checking sign-in…", 12, "Secondary");
            var login = new Button { Content = status, Style = (Style)Application.Current.Resources["Quiet"],
                ToolTip = "Open browser sign-in", IsEnabled = false };
            var card = ProviderRow(provider, claude ? "Claude Code" : "Codex CLI · Rishi sign-in", content, login);
            var tools = new WrapPanel();
            var reconnect = View.Button("Sign in again", () => login.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), "Quiet");
            AutomationProperties.SetName(reconnect, "Sign in again to " + provider);
            tools.Children.Add(reconnect);
            var remove = View.Button("Remove provider", () =>
            {
                library.Preferences.DisabledCliProviders.Add(provider);
                if (!claude) Providers.ResetCodexConnection();
                StoreSettings();
                refreshProviders();
            }, "Quiet");
            AutomationProperties.SetName(remove, "Remove " + provider + " provider");
            tools.Children.Add(remove);
            content.Children.Add(tools);
            var result = View.Text("", 12, "Secondary");
            result.Visibility = Visibility.Collapsed;
            content.Children.Add(result);
            var modelHolder = new ContentControl();
            content.Children.Add(modelHolder);
            bool signedIn = false;
            bool signingIn = false;
            Func<bool, Task> populate = null;

            Func<string[], CancellationToken, Task<Cli.Result>> command = (args, token) => claude
                ? Cli.Run(cli, args, library.Work, null, token) : Providers.RunCodexCli(cli, args, library.Work, token);
            Func<Task> refreshStatus = async () =>
            {
                if (cli == null)
                {
                    status.Text = "CLI unavailable";
                    login.IsEnabled = false;
                    return;
                }
                var args = claude ? new[] { "auth", "status", "--json" } : new[] { "login", "status" };
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                {
                    try
                    {
                        var check = await command(args, timeout.Token);
                        signedIn = check.Code == 0 && (!claude ||
                            System.Text.RegularExpressions.Regex.IsMatch(check.Output, @"""loggedIn""\s*:\s*true", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
                    }
                    catch (Exception) { signedIn = false; }
                }
                reconnect.Content = signedIn ? "Sign in again" : "Sign in";
                status.Text = signedIn ? "● Connected" : "Sign in";
                if (signedIn) View.Paint(status, TextBlock.ForegroundProperty, "Ready");
                else View.Paint(status, TextBlock.ForegroundProperty, "Secondary");
                login.ToolTip = signedIn ? "Sign out and reconnect in your browser" : "Connect in your browser";
                AutomationProperties.SetName(login, signedIn ? "Change " + provider + " sign-in" : "Sign in to " + provider);
                login.IsEnabled = reconnect.IsEnabled = !signingIn && !desktop.Exiting;
                if (modelHolder.Content is FrameworkElement) ((FrameworkElement)modelHolder.Content).IsEnabled = signedIn;
            };

            login.Click += async (sender, args) =>
            {
                if (signingIn || cli == null) return;
                signingIn = true;
                login.IsEnabled = reconnect.IsEnabled = remove.IsEnabled = false;
                card.IsExpanded = true;
                result.Visibility = Visibility.Visible;
                result.Text = "Complete sign-in in your browser.";
                if (!claude)
                {
                    Providers.ResetCodexConnection();
                    codexCatalog = null;
                    Providers.ClearCodexCatalog();
                }
                using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
                {
                    try
                    {
                        if (signedIn)
                        {
                            var logout = await command(claude ? new[] { "auth", "logout" } : new[] { "logout" }, timeout.Token);
                            if (logout.Code != 0) throw new InvalidOperationException("The CLI could not sign out. Try again.");
                        }
                        var connected = await command(claude ? new[] { "auth", "login" } : new[] { "login" }, timeout.Token);
                        result.Text = connected.Code == 0 ? "Sign-in complete." : "Sign-in ended without connecting. Try again.";
                    }
                    catch (OperationCanceledException) { result.Text = "Sign-in timed out. Try again."; }
                    catch (Exception error) { result.Text = error.Message; }
                }
                signingIn = false;
                remove.IsEnabled = true;
                await refreshStatus();
                if (!claude && signedIn && populate != null) await populate(false);
            };

            populate = async reload =>
            {
                if (!claude)
                {
                    if (reload || codexCatalog == null) codexCatalog = LoadCodexCatalog();
                    modelHolder.Content = View.Text("Loading the Codex model catalog…", 12, "Secondary");
                    var pending = codexCatalog;
                    await pending;
                    if (!ReferenceEquals(pending, codexCatalog)) return;
                    refreshAnswers();
                }
                if (desktop.Exiting) return;
                string[] models = claude ? new[] { "haiku", "sonnet", "opus", library.Preferences.ClaudeModel }
                    : codexModels.Concat(new[] { library.Preferences.CodexModel }).ToArray();
                var modelPanel = ModelTestsPanel(new AnswerRoute { Provider = provider }, models, refreshAnswers);
                modelPanel.IsEnabled = signedIn;
                modelHolder.Content = modelPanel;
            };
            if (!claude) tools.Children.Insert(0, View.Button("Refresh models", async () => await populate(true), "Quiet"));
            card.Expanded += async (sender, args) =>
            {
                if (!ReferenceEquals(args.Source, card) || modelHolder.Content != null) return;
                await populate(false);
            };
            login.IsEnabled = reconnect.IsEnabled = false;
            CheckProviderStatus(async () =>
            {
                await refreshStatus();
                if (claude || cli == null || desktop.Exiting) return;
                if (codexCatalog == null) codexCatalog = LoadCodexCatalog();
                var pending = codexCatalog;
                await pending;
                if (ReferenceEquals(pending, codexCatalog) && !desktop.Exiting) refreshAnswers();
            });
            return card;
        }

        private static async void CheckProviderStatus(Func<Task> refresh) { await refresh(); }

        private static Expander ProviderRow(string title, string kind, FrameworkElement content, FrameworkElement status = null)
        {
            var header = new DockPanel { LastChildFill = true };
            if (status != null)
            {
                status.VerticalAlignment = VerticalAlignment.Center;
                status.Margin = new Thickness(10, 0, 0, 0);
                DockPanel.SetDock(status, Dock.Right);
                header.Children.Add(status);
            }
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(View.Text(title, 14, "Ink", true));
            if (!title.Equals(kind, StringComparison.OrdinalIgnoreCase))
                labels.Children.Add(View.Text(kind, 11, "Secondary"));
            header.Children.Add(labels);
            var expander = new Expander { Header = header, Content = content,
                Style = (Style)Application.Current.Resources["ProviderExpander"] };
            AutomationProperties.SetName(expander, title);
            View.Pad(expander, 8);
            return expander;
        }

        private string MoveLegacyApiConnections()
        {
            var prefs = library.Preferences;
            string error = null;
            foreach (string provider in AnswerRoutes.ApiProviders)
            {
                if (prefs.MigratedApiAccounts.ContainsKey(provider)) continue;
                var source = new AnswerRoute { Provider = provider };
                var view = AnswerRoutes.Resolve(prefs, source);
                var connection = prefs.Connection(provider);
                if (connection != null && string.IsNullOrWhiteSpace(connection.Endpoint)) continue;
                try
                {
                    var endpoint = ApiProvider.Endpoint(provider, connection == null ? null : connection.Endpoint);
                    bool hasKey = ApiProvider.HasSavedKey(provider, endpoint);
                    var models = view.ApiModels.Concat(ModelTesting.VerifiedModels(prefs, source))
                        .Where(model => !string.IsNullOrWhiteSpace(model)).Distinct().ToArray();
                    if (!hasKey && models.Length == 0 && connection == null) continue;
                    var oldKey = ModelTesting.AccountKey(prefs, source);
                    string name;
                    prefs.ApiAccountNames.TryGetValue(provider, out name);
                    var profile = new AnswerAccount { Id = Guid.NewGuid().ToString("N"), Provider = provider,
                        Name = string.IsNullOrWhiteSpace(name) ? provider : name,
                        Models = models, Connection = connection == null ? null : connection.Snapshot() };
                    if (hasKey)
                        ApiProvider.SaveKey(provider, ApiProvider.ReadKey(provider, endpoint), endpoint, profile.Id);
                    prefs.Accounts.Add(profile);
                    prefs.MigratedApiAccounts.Add(provider, profile.Id);
                    var upgraded = new AnswerRoute { Provider = provider, AccountId = profile.Id };
                    Dictionary<string, ModelTestResult> results;
                    if (prefs.ModelTests.TryGetValue(oldKey, out results))
                        prefs.ModelTests[ModelTesting.AccountKey(prefs, upgraded)] = new Dictionary<string, ModelTestResult>(results);
                    foreach (var route in prefs.FallbackRoutes.Concat(new[] { prefs.PrimaryRoute }))
                        if (route != null && route.Provider == provider && route.AccountId == null) route.AccountId = profile.Id;
                    StoreSettings();
                }
                catch (Exception) { error = "An existing " + provider + " connection couldn’t be moved. Its original settings were retained."; }
            }
            return error;
        }
    }
}