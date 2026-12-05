using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Margin
{
    internal sealed partial class Workspace
    {
        private sealed class RouteChoice
        {
            public AnswerRoute Route { get; private set; }
            public string Label { get; private set; }
            public RouteChoice(AnswerRoute route, string label) { Route = route; Label = label; }
        }

        private IEnumerable<AnswerRoute> ConfiguredRoutes()
        {
            var prefs = library.Preferences;
            foreach (var account in prefs.Accounts)
                foreach (string model in account.Models ?? new string[0])
                    yield return new AnswerRoute { AccountId = account.Id, Provider = account.Provider, Model = model };

            var existing = new[]
            {
                new { Provider = "Codex", Models = codexModels.Concat(new[] { prefs.CodexModel }) },
                new { Provider = "Claude", Models = new[] { "haiku", "sonnet", "opus", prefs.ClaudeModel }.AsEnumerable() },
                new { Provider = "OpenAI API", Models = (prefs.OpenAiApiModels ?? new string[0]).AsEnumerable() },
                new { Provider = "Claude API", Models = (prefs.ClaudeApiModels ?? new string[0]).AsEnumerable() },
                new { Provider = "Groq API", Models = (prefs.GroqApiModels ?? new string[0]).AsEnumerable() },
                new { Provider = "OpenAI-compatible API", Models = (prefs.OpenAiCompatible.Models ?? new string[0]).Concat(new[] { prefs.OpenAiCompatible.Model }) },
                new { Provider = "Anthropic-compatible API", Models = (prefs.AnthropicCompatible.Models ?? new string[0]).Concat(new[] { prefs.AnthropicCompatible.Model }) }
            };
            foreach (var source in existing)
                foreach (string model in source.Models.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct())
                    yield return new AnswerRoute { Provider = source.Provider, Model = model };
        }

        private FrameworkElement RoutingSettings()
        {
            Settings prefs = library.Preferences;
            var panel = new StackPanel();
            Action render = null;
            render = () =>
            {
                panel.Children.Clear();
                panel.Children.Add(View.Text("Provider accounts", 15, "Ink", true));
                var accounts = new StackPanel();
                foreach (var item in prefs.Accounts)
                {
                    var account = item;
                    var row = new DockPanel();
                    var edit = View.Button("Edit", () => EditAccount(account, render), "Quiet");
                    var delete = View.Button("Remove", () =>
                    {
                        if (MessageBox.Show(this, "Remove " + account.Name + " and its saved key and routes?",
                            "Remove provider account", MessageBoxButton.OKCancel, MessageBoxImage.Warning,
                            MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                        try { ApiProvider.DeleteKey(account); }
                        catch (Exception error) { MessageBox.Show(this, error.Message, "Could not remove the saved key"); return; }
                        prefs.Accounts.Remove(account);
                        prefs.FallbackRoutes.RemoveAll(route => route.AccountId == account.Id);
                        if (prefs.PrimaryRoute != null && prefs.PrimaryRoute.AccountId == account.Id) prefs.PrimaryRoute = null;
                        StoreSettings();
                        RefreshStatus();
                        render();
                    }, "Quiet");
                    DockPanel.SetDock(delete, Dock.Right);
                    DockPanel.SetDock(edit, Dock.Right);
                    row.Children.Add(delete);
                    row.Children.Add(edit);
                    row.Children.Add(View.Text(account.Name + " · " + account.Provider, 13, "Secondary"));
                    View.Pad(row, 6);
                    accounts.Children.Add(row);
                }
                panel.Children.Add(accounts);
                var create = View.Button("Add API account", () => EditAccount(null, render), "Quiet");
                create.HorizontalAlignment = HorizontalAlignment.Left;
                View.Pad(create, 8);
                panel.Children.Add(create);

                var choices = ConfiguredRoutes().Select(route => new RouteChoice(route, AnswerRoutes.Label(prefs, route))).ToArray();
                var primaryTitle = View.Text("Primary model override", 13, "Ink", true);
                View.Pad(primaryTitle, 14);
                panel.Children.Add(primaryTitle);
                var primaryOptions = new[] { new RouteChoice(null, "Use the provider and model selected above") }.Concat(choices).ToArray();
                var primary = new ComboBox { ItemsSource = primaryOptions, DisplayMemberPath = "Label",
                    SelectedItem = primaryOptions.FirstOrDefault(item => item.Route != null && prefs.PrimaryRoute != null &&
                        item.Route.Key == prefs.PrimaryRoute.Key) ?? primaryOptions[0] };
                AutomationProperties.SetName(primary, "Primary model override");
                View.Pad(primary, 6);
                panel.Children.Add(primary);
                primary.SelectionChanged += (sender, args) =>
                {
                    if (args.AddedItems.Count == 0) return;
                    var choice = (RouteChoice)args.AddedItems[0];
                    prefs.PrimaryRoute = choice.Route == null ? null : choice.Route.Snapshot();
                    StoreSettings();
                    RefreshStatus();
                };

                var title = View.Text("Fallback models", 15, "Ink", true);
                View.Pad(title, 15);
                panel.Children.Add(title);
                var hint = View.Text("When a model reaches a usage limit, Rishi tries this list in order.", 12, "Secondary");
                View.Pad(hint, 4);
                panel.Children.Add(hint);
                var enable = Option("Multiple replies", prefs.MultipleReplies, value => { prefs.MultipleReplies = value; StoreSettings(); render(); });
                View.Pad(enable, 8);
                panel.Children.Add(enable);
                for (int index = 0; index < prefs.FallbackRoutes.Count; index++)
                {
                    int position = index;
                    var route = prefs.FallbackRoutes[index];
                    var row = new StackPanel();
                    var label = View.Text((index + 1) + ". " + AnswerRoutes.Label(prefs, route), 13, "Ink", true);
                    row.Children.Add(label);
                    var actions = new WrapPanel();
                    var up = View.Button("Move up", () => MoveFallback(position, -1, render), "Quiet");
                    var down = View.Button("Move down", () => MoveFallback(position, 1, render), "Quiet");
                    up.IsEnabled = index > 0;
                    down.IsEnabled = index < prefs.FallbackRoutes.Count - 1;
                    actions.Children.Add(up);
                    actions.Children.Add(down);
                    actions.Children.Add(View.Button("Remove", () =>
                    {
                        prefs.FallbackRoutes.RemoveAt(position);
                        StoreSettings();
                        render();
                    }, "Quiet"));
                    if (prefs.MultipleReplies)
                    {
                        var compare = Option("Include in multiple replies", route.Compare, value =>
                        {
                            route.Compare = value;
                            StoreSettings();
                            render();
                        });
                        compare.IsEnabled = route.Compare || prefs.FallbackRoutes.Count(item => item.Compare) < AnswerRoutes.MaxComparisons;
                        compare.Margin = new Thickness(8, 0, 0, 0);
                        actions.Children.Add(compare);
                    }
                    View.Pad(actions, 4);
                    row.Children.Add(actions);
                    View.Pad(row, 9);
                    panel.Children.Add(row);
                }
                var available = choices.Where(choice => !prefs.FallbackRoutes.Any(route => route.Key == choice.Route.Key)).ToArray();
                var select = new ComboBox { ItemsSource = available, DisplayMemberPath = "Label", SelectedIndex = available.Length == 0 ? -1 : 0 };
                AutomationProperties.SetName(select, "Available fallback model");
                View.Pad(select, 9);
                panel.Children.Add(select);
                var add = View.Button("Add fallback model", () =>
                {
                    var choice = select.SelectedItem as RouteChoice;
                    if (choice == null) return;
                    prefs.FallbackRoutes.Add(choice.Route.Snapshot());
                    StoreSettings();
                    render();
                }, "Quiet");
                add.IsEnabled = available.Length > 0;
                add.HorizontalAlignment = HorizontalAlignment.Left;
                View.Pad(add, 6);
                panel.Children.Add(add);
            };
            render();
            return View.Card(panel);
        }

        private void MoveFallback(int from, int delta, Action render)
        {
            var chain = library.Preferences.FallbackRoutes;
            int to = from + delta;
            if (to < 0 || to >= chain.Count) return;
            var route = chain[from];
            chain.RemoveAt(from);
            chain.Insert(to, route);
            StoreSettings();
            render();
        }

        private void EditAccount(AnswerAccount existing, Action refresh)
        {
            var dialog = new Window { Title = existing == null ? "Add API account" : "Edit API account", Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 500, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
            dialog.SourceInitialized += (sender, args) => Native.ApplyCapturePreference(dialog, library.Preferences.ExcludeFromCapture);
            var stack = new StackPanel { Margin = new Thickness(22) };
            dialog.Content = View.Frame(stack, "Paper");
            var provider = new ComboBox { ItemsSource = AnswerRoutes.ApiProviders, SelectedItem = existing == null ? "Groq API" : existing.Provider,
                IsEnabled = existing == null };
            var name = new TextBox { Text = existing == null ? "" : existing.Name, MaxLength = 60 };
            var endpoint = new TextBox { Text = existing == null || existing.Connection == null ? "" : existing.Connection.Endpoint, MaxLength = 2000 };
            var key = new PasswordBox { MaxLength = 512, Padding = new Thickness(8) };
            View.Paint(key, Control.BackgroundProperty, "Field");
            View.Paint(key, Control.ForegroundProperty, "Ink");
            var models = new TextBox { Text = existing == null ? "" : string.Join(", ", existing.Models ?? new string[0]),
                TextWrapping = TextWrapping.Wrap, MaxHeight = 90, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var bearer = Option("Use Bearer authentication", existing != null && existing.Connection != null && existing.Connection.Bearer, ignored => { });
            var responses = Option("Use Responses API", existing != null && existing.Connection != null && existing.Connection.Responses, ignored => { });
            var status = View.Text("", 12, "Secondary");
            StatusField(stack, "Account name", name);
            StatusField(stack, "Provider", provider);
            var urlLabel = StatusField(stack, "API base URL", endpoint);
            stack.Children.Add(bearer);
            stack.Children.Add(responses);
            StatusField(stack, "API key", key);
            StatusField(stack, "Model IDs, separated by commas", models);
            var id = existing == null ? Guid.NewGuid().ToString("N") : existing.Id;

            Action showEndpoint = () =>
            {
                string format = (string)provider.SelectedItem;
                endpoint.Visibility = urlLabel.Visibility = ApiProvider.IsCustom(format) ? Visibility.Visible : Visibility.Collapsed;
                bearer.Visibility = format == "Anthropic-compatible API" ? Visibility.Visible : Visibility.Collapsed;
                responses.Visibility = format == "OpenAI-compatible API" ? Visibility.Visible : Visibility.Collapsed;
            };
            provider.SelectionChanged += (sender, args) => showEndpoint();
            showEndpoint();
            var buttons = new WrapPanel();
            Button fetch = null, save = null;
            fetch = View.Button("Fetch models", async () =>
            {
                fetch.IsEnabled = save.IsEnabled = false;
                status.Text = "Fetching models…";
                try
                {
                    string format = (string)provider.SelectedItem;
                    Uri uri = ApiProvider.Endpoint(format, endpoint.Text);
                    string secret = key.Password.Trim();
                    if (secret.Length == 0 && existing != null) secret = ApiProvider.ReadKey(format, uri, id);
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
                    {
                        var found = await ApiProvider.Discover(format, uri, bearer.IsChecked == true, secret, timeout.Token);
                        if (found.Length == 0) throw new InvalidOperationException("Enter a model ID manually.");
                        models.Text = string.Join(", ", found);
                        status.Text = found.Length + " models available.";
                    }
                }
                catch (Exception error) { status.Text = error.Message; }
                finally { fetch.IsEnabled = save.IsEnabled = true; }
            }, "Quiet");
            save = View.Button("Save account", () =>
            {
                try
                {
                    string format = (string)provider.SelectedItem;
                    string title = name.Text.Trim();
                    string[] modelIds = models.Text.Split(new[] { ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(value => value.Trim()).Where(value => value.Length > 0).Distinct().ToArray();
                    if (title.Length == 0 || modelIds.Length == 0) throw new InvalidOperationException("Enter a name and at least one model ID.");
                    Uri uri = ApiProvider.Endpoint(format, endpoint.Text);
                    string secret = key.Password.Trim();
                    if (secret.Length == 0 && !ApiProvider.IsCustom(format) && existing == null)
                        throw new InvalidOperationException("Enter this account’s API key.");
                    var profile = new AnswerAccount { Id = id, Name = title, Provider = format, Models = modelIds,
                        Connection = ApiProvider.IsCustom(format) ? new ApiConnection
                        {
                            Endpoint = uri.AbsoluteUri, Responses = responses.IsChecked == true, Bearer = bearer.IsChecked == true
                        } : null };
                    if (secret.Length > 0) ApiProvider.SaveKey(format, secret, uri, id);
                    if (existing != null && existing.Connection != null && existing.Connection.Endpoint != uri.AbsoluteUri)
                        ApiProvider.DeleteKey(existing);
                    if (existing != null) library.Preferences.Accounts[library.Preferences.Accounts.IndexOf(existing)] = profile;
                    else library.Preferences.Accounts.Add(profile);
                    library.SaveSettings();
                    refresh();
                    dialog.Close();
                }
                catch (Exception error) { status.Text = error.Message; }
            });
            buttons.Children.Add(fetch);
            save.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(save);
            View.Pad(buttons, 10);
            stack.Children.Add(buttons);
            View.Pad(status, 6);
            stack.Children.Add(status);
            dialog.ShowDialog();
        }

        private static TextBlock StatusField(Panel panel, string name, FrameworkElement control)
        {
            var label = View.Text(name, 13, "Ink", true);
            View.Pad(label, 9);
            View.Pad(control, 4);
            AutomationProperties.SetName(control, name);
            panel.Children.Add(label);
            panel.Children.Add(control);
            return label;
        }

        private FrameworkElement ShortcutSettings()
        {
            var panel = new StackPanel();
            panel.Children.Add(View.Text("Shortcuts", 15, "Ink", true));
            var actions = new Dictionary<string, string>
            {
                { "listen", "Start or stop listening" }, { "screen", "Read screen" },
                { "hide", "Hide answer from any app" }, { "replace", "Dictate a transcript replacement" },
                { "ask", "Ask the typed question" }, { "hideFocused", "Hide the focused answer" }
            };
            var status = View.Text("Press Enter in the transcript to submit a correction.", 12, "Secondary");
            foreach (var item in actions)
            {
                string action = item.Key;
                var row = new DockPanel();
                Button bind = null;
                bind = View.Button(RishiShortcuts.Label(RishiShortcuts.Read(library.Preferences, action)), () =>
                {
                    status.Text = "Press a new shortcut for " + item.Value.ToLowerInvariant() + ".";
                    desktop.RecordShortcut(gesture =>
                    {
                        if (gesture == "27" && action != "hideFocused") { status.Text = "Shortcut editing canceled."; return; }
                        if (!RishiShortcuts.CanBind(action, gesture))
                        {
                            status.Text = "Choose a modifier, a function key, or a key combination.";
                            return;
                        }
                        foreach (string other in actions.Keys.Where(other => other != action))
                            if (RishiShortcuts.Read(library.Preferences, other) == gesture)
                            {
                                status.Text = "That shortcut is already used for " + actions[other].ToLowerInvariant() + ".";
                                return;
                            }
                        library.Preferences.Shortcuts[action] = gesture;
                        StoreSettings();
                        bind.Content = RishiShortcuts.Label(gesture);
                        status.Text = "Shortcut saved.";
                    });
                }, "Quiet");
                DockPanel.SetDock(bind, Dock.Right);
                row.Children.Add(bind);
                row.Children.Add(View.Text(item.Value, 13, "Secondary"));
                View.Pad(row, 7);
                panel.Children.Add(row);
            }
            View.Pad(status, 7);
            panel.Children.Add(status);
            return View.Card(panel);
        }
    }
}
