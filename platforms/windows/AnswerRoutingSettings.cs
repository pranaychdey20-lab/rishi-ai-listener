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
            public string Capability { get; private set; }
            public string Latency { get; private set; }
            public RouteChoice(AnswerRoute route, string label, string capability = null, string latency = null)
            {
                Route = route; Label = label; Capability = capability; Latency = latency;
            }
        }

        private IEnumerable<AnswerRoute> ConfiguredRoutes()
        {
            var prefs = library.Preferences;
            var accounts = prefs.Accounts.Select(account => new AnswerRoute { AccountId = account.Id, Provider = account.Provider })
                .Concat(new[] { new AnswerRoute { Provider = "Codex" }, new AnswerRoute { Provider = "Claude" } })
                .Concat(AnswerRoutes.ApiProviders.Where(provider => !prefs.MigratedApiAccounts.ContainsKey(provider))
                    .Select(provider => new AnswerRoute { Provider = provider }));
            foreach (var account in accounts)
                foreach (string model in ModelTesting.VerifiedModels(prefs, account))
                {
                    var route = account.Snapshot();
                    route.Model = model;
                    if (ModelTesting.Eligible(prefs, route)) yield return route;
                }
        }

        private string ModelCapability(AnswerRoute route)
        {
            return ModelTesting.Capability(library.Preferences, route);
        }

        private static DataTemplate AnswerModelTemplate()
        {
            var row = new FrameworkElementFactory(typeof(DockPanel));
            var timing = new FrameworkElementFactory(typeof(TextBlock), "LatencyLabel");
            timing.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Latency"));
            timing.SetResourceReference(TextBlock.ForegroundProperty, "Secondary");
            timing.SetValue(TextBlock.FontFamilyProperty, new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"));
            timing.SetValue(TextBlock.FontSizeProperty, 11.0);
            timing.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            timing.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
            timing.SetValue(FrameworkElement.WidthProperty, 112.0);
            timing.SetValue(DockPanel.DockProperty, Dock.Right);
            row.AppendChild(timing);
            var badge = new FrameworkElementFactory(typeof(Border), "CapabilityBadge");
            badge.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            badge.SetValue(Border.PaddingProperty, new Thickness(7, 2, 7, 2));
            badge.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 0, 0));
            badge.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            var caption = new FrameworkElementFactory(typeof(TextBlock));
            caption.SetValue(TextBlock.FontSizeProperty, 11.0);
            caption.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            caption.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            caption.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Capability"));
            badge.AppendChild(caption);
            badge.SetValue(DockPanel.DockProperty, Dock.Right);
            badge.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            row.AppendChild(badge);
            var label = new FrameworkElementFactory(typeof(TextBlock));
            label.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Label"));
            label.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            label.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
            label.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            row.AppendChild(label);
            var template = new DataTemplate { VisualTree = row };
            var noCapability = new DataTrigger { Binding = new System.Windows.Data.Binding("Capability"), Value = null };
            noCapability.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "CapabilityBadge"));
            noCapability.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "LatencyLabel"));
            template.Triggers.Add(noCapability);
            return template;
        }

        private static ComboBox ReasoningPicker(bool allowInherit = false)
        {
            var levels = new List<KeyValuePair<string, string>>();
            if (allowInherit) levels.Add(new KeyValuePair<string, string>("", "Provider default"));
            levels.AddRange(new[] { new KeyValuePair<string, string>("default", "Default"),
                new KeyValuePair<string, string>("low", "Low"), new KeyValuePair<string, string>("medium", "Medium"),
                new KeyValuePair<string, string>("high", "High") });
            return new ComboBox { ItemsSource = levels, DisplayMemberPath = "Value", SelectedValuePath = "Key" };
        }

        private static long FirstText(Settings settings, AnswerRoute route)
        {
            var result = ModelTesting.Result(settings, route);
            var sample = result.SpeedTiming ?? result.TextTiming;
            return sample == null ? long.MaxValue : sample.FirstTextMilliseconds ?? long.MaxValue;
        }

        private const double EffortRightInset = 12;

        private static Grid ModelEffortRow(FrameworkElement model, FrameworkElement effort, double borderInset = 0)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = View.Fill });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(EffortRightInset - borderInset) });
            model.VerticalAlignment = VerticalAlignment.Center;
            effort.VerticalAlignment = VerticalAlignment.Center;
            View.Put(row, model);
            View.Put(row, effort, column: 2);
            return row;
        }

        private FrameworkElement RoutingSettings(out Action refresh)
        {
            Settings prefs = library.Preferences;
            var panel = new StackPanel();
            Action render = null;
            render = () =>
            {
                panel.Children.Clear();
                panel.Children.Add(View.Text("Answering models", 19, "Ink", true));
                var timingNote = View.Text("Fastest first · time to first text at Low or provider default", 11, "Secondary");
                View.Pad(timingNote, 4);
                panel.Children.Add(timingNote);
                var template = AnswerModelTemplate();
                var choices = ConfiguredRoutes().OrderBy(route => FirstText(prefs, route))
                    .ThenBy(route => ModelTesting.Result(prefs, route).AnswerMilliseconds ?? long.MaxValue)
                    .ThenBy(route => AnswerRoutes.Label(prefs, route), StringComparer.CurrentCultureIgnoreCase)
                    .Select(route => new RouteChoice(route, AnswerRoutes.Label(prefs, route), ModelCapability(route),
                        ModelTesting.TimingLabel(ModelTesting.Result(prefs, route)))).ToArray();
                var current = AnswerRoutes.Primary(prefs);
                var primaryTitle = View.Text("Main answer model", 13, "Ink", true);
                var reasoningTitle = View.Text("Reasoning", 12, "Secondary", true);
                var titles = ModelEffortRow(primaryTitle, reasoningTitle);
                View.Pad(titles, 13);
                panel.Children.Add(titles);
                var primaryOptions = new[] { new RouteChoice(null, "Choose a tested model") }.Concat(choices).ToArray();
                var primary = new ComboBox { ItemsSource = primaryOptions, ItemTemplate = template,
                    SelectedItem = choices.FirstOrDefault(item => item.Route.Key == current.Key) ?? primaryOptions[0] };
                AutomationProperties.SetName(primary, "Main answer model");
                var mainEffort = ReasoningPicker(allowInherit: true);
                AutomationProperties.SetName(mainEffort, "Main model reasoning");
                mainEffort.SelectedValue = current.Effort ?? "";
                mainEffort.IsEnabled = !string.IsNullOrEmpty(current.Model);
                bool syncingEffort = false;
                var mainRow = ModelEffortRow(primary, mainEffort);
                View.Pad(mainRow, 6);
                panel.Children.Add(mainRow);
                Action refreshFallbackChoices = null;
                primary.SelectionChanged += (sender, args) =>
                {
                    if (args.AddedItems.Count == 0) return;
                    var choice = (RouteChoice)args.AddedItems[0];
                    if (choice.Route != null && (prefs.PrimaryRoute == null || prefs.PrimaryRoute.Key != choice.Route.Key))
                        prefs.PrimaryRoute = choice.Route.Snapshot();
                    syncingEffort = true;
                    mainEffort.SelectedValue = choice.Route == null || prefs.PrimaryRoute == null ? "" : prefs.PrimaryRoute.Effort ?? "";
                    mainEffort.IsEnabled = choice.Route != null;
                    syncingEffort = false;
                    if (refreshFallbackChoices != null) refreshFallbackChoices();
                    StoreSettings();
                    RefreshStatus();
                };
                mainEffort.SelectionChanged += (sender, args) =>
                {
                    var choice = primary.SelectedItem as RouteChoice;
                    if (syncingEffort || args.AddedItems.Count == 0 || choice == null || choice.Route == null) return;
                    var selected = ((KeyValuePair<string, string>)args.AddedItems[0]).Key;
                    prefs.PrimaryRoute = choice.Route.Snapshot();
                    prefs.PrimaryRoute.Effort = selected.Length == 0 ? null : selected;
                    StoreSettings();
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
                var shownFallbacks = prefs.FallbackRoutes.Where(route => ModelTesting.Eligible(prefs, route)).ToArray();
                for (int index = 0; index < shownFallbacks.Length; index++)
                {
                    int position = index;
                    var route = shownFallbacks[index];
                    var row = new StackPanel();
                    var label = new ContentControl { ContentTemplate = template, Margin = new Thickness(11, 0, 28, 0), Content =
                        new RouteChoice(route, (index + 1) + ". " + AnswerRoutes.Label(prefs, route), ModelCapability(route),
                            ModelTesting.TimingLabel(ModelTesting.Result(prefs, route))) };
                    var effort = ReasoningPicker(allowInherit: true);
                    effort.SelectedValue = route.Effort ?? "";
                    AutomationProperties.SetName(effort, "Reasoning effort for " + AnswerRoutes.Label(prefs, route));
                    effort.SelectionChanged += (sender, args) =>
                    {
                        if (args.AddedItems.Count == 0) return;
                        string selected = ((KeyValuePair<string, string>)args.AddedItems[0]).Key;
                        route.Effort = selected.Length == 0 ? null : selected;
                        StoreSettings();
                    };
                    var modelRow = ModelEffortRow(label, effort, borderInset: 1);
                    row.Children.Add(modelRow);
                    var actions = new WrapPanel();
                    var up = View.Button("Move up", () => MoveFallback(route, shownFallbacks[position - 1], render), "Quiet");
                    var down = View.Button("Move down", () => MoveFallback(route, shownFallbacks[position + 1], render), "Quiet");
                    up.IsEnabled = index > 0;
                    down.IsEnabled = index < shownFallbacks.Length - 1;
                    actions.Children.Add(up);
                    actions.Children.Add(down);
                    actions.Children.Add(View.Button("Remove", () =>
                    {
                        prefs.FallbackRoutes.Remove(route);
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
                        compare.IsEnabled = route.Compare || shownFallbacks.Count(item => item.Compare) < AnswerRoutes.MaxComparisons;
                        compare.Margin = new Thickness(8, 0, 0, 0);
                        actions.Children.Add(compare);
                    }
                    View.Pad(actions, 4);
                    row.Children.Add(actions);
                    var fallbackCard = View.Card(row, "Paper", new Thickness(0, 8, 0, 5), 10);
                    View.Pad(fallbackCard, 8);
                    panel.Children.Add(fallbackCard);
                }
                var select = new ComboBox { ItemTemplate = template };
                AutomationProperties.SetName(select, "Available fallback model");
                var fallbackEffort = ReasoningPicker(allowInherit: true);
                fallbackEffort.SelectedValue = "";
                AutomationProperties.SetName(fallbackEffort, "New fallback reasoning");
                var fallbackRow = ModelEffortRow(select, fallbackEffort);
                View.Pad(fallbackRow, 9);
                panel.Children.Add(fallbackRow);
                var add = View.Button("Add fallback model", () =>
                {
                    var choice = select.SelectedItem as RouteChoice;
                    if (choice == null) return;
                    var route = choice.Route.Snapshot();
                    var effort = fallbackEffort.SelectedValue as string;
                    route.Effort = string.IsNullOrEmpty(effort) ? null : effort;
                    prefs.FallbackRoutes.Add(route);
                    StoreSettings();
                    render();
                }, "Quiet");
                refreshFallbackChoices = () =>
                {
                    var active = AnswerRoutes.Primary(prefs);
                    var available = choices.Where(choice => choice.Route.Key != active.Key &&
                        !prefs.FallbackRoutes.Any(route => route.Key == choice.Route.Key)).ToArray();
                    select.ItemsSource = available;
                    select.SelectedIndex = available.Length > 0 ? 0 : -1;
                    select.IsEnabled = fallbackEffort.IsEnabled = add.IsEnabled = available.Length > 0;
                };
                refreshFallbackChoices();
                add.HorizontalAlignment = HorizontalAlignment.Left;
                View.Pad(add, 6);
                panel.Children.Add(add);
            };
            refresh = render;
            render();
            return View.Card(panel);
        }

        private void MoveFallback(AnswerRoute route, AnswerRoute neighbor, Action render)
        {
            var chain = library.Preferences.FallbackRoutes;
            int from = chain.IndexOf(route);
            int to = chain.IndexOf(neighbor);
            if (from < 0 || to < 0) return;
            chain[from] = neighbor;
            chain[to] = route;
            StoreSettings();
            render();
        }

        private void EditAccount(AnswerAccount existing, Action refresh, string preferredProvider = null)
        {
            var dialog = new Window { Title = existing == null ? "Add API account" : "Edit API account", Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 500, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
            dialog.SourceInitialized += (sender, args) => Native.ApplyCapturePreference(dialog, library.Preferences.ExcludeFromCapture);
            var stack = new StackPanel { Margin = new Thickness(22) };
            dialog.Content = View.Frame(stack, "Paper");
            var provider = new ComboBox { ItemsSource = AnswerRoutes.ApiProviders, SelectedItem = existing == null ? preferredProvider ?? "Groq API" : existing.Provider,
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
            var reuse = Option("Use the key previously saved for this URL", false, ignored => { });
            View.Pad(reuse, 6);
            stack.Children.Add(reuse);
            StatusField(stack, "Model IDs, separated by commas", models);
            var id = existing == null ? Guid.NewGuid().ToString("N") : existing.Id;

            Action showEndpoint = () =>
            {
                string format = (string)provider.SelectedItem;
                endpoint.Visibility = urlLabel.Visibility = ApiProvider.IsCustom(format) ? Visibility.Visible : Visibility.Collapsed;
                bearer.Visibility = format == "Anthropic-compatible API" ? Visibility.Visible : Visibility.Collapsed;
                responses.Visibility = format == "OpenAI-compatible API" ? Visibility.Visible : Visibility.Collapsed;
                reuse.Visibility = existing == null && ApiProvider.IsCustom(format) ? Visibility.Visible : Visibility.Collapsed;
            };
            provider.SelectionChanged += (sender, args) => showEndpoint();
            showEndpoint();
            Func<string, Uri, string> recoverKey = (format, uri) =>
            {
                if (reuse.Visibility != Visibility.Visible || reuse.IsChecked != true) return "";
                string saved = ApiProvider.ReadKey(format, uri);
                if (saved.Length == 0) throw new InvalidOperationException("No key was previously saved for this URL. Enter the API key for this account.");
                return saved;
            };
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
                    if (secret.Length == 0) secret = recoverKey(format, uri);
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
                    if (title.Length == 0) throw new InvalidOperationException("Enter an account name.");
                    Uri uri = ApiProvider.Endpoint(format, endpoint.Text);
                    string secret = key.Password.Trim();
                    if (secret.Length == 0) secret = recoverKey(format, uri);
                    if (secret.Length == 0 && !ApiProvider.IsCustom(format) && existing == null)
                        throw new InvalidOperationException("Enter this account’s API key.");
                    var profile = new AnswerAccount { Id = id, Name = title, Provider = format, Models = modelIds,
                        Connection = ApiProvider.IsCustom(format) ? new ApiConnection
                        {
                            Endpoint = uri.AbsoluteUri, Responses = responses.IsChecked == true, Bearer = bearer.IsChecked == true
                        } : null };
                    if (secret.Length > 0)
                    {
                        ApiProvider.SaveKey(format, secret, uri, id);
                        if (existing != null) library.Preferences.ModelTests.Remove(ModelTesting.AccountKey(library.Preferences,
                            new AnswerRoute { Provider = existing.Provider, AccountId = existing.Id }));
                    }
                    if (existing != null && existing.Connection != null && existing.Connection.Endpoint != uri.AbsoluteUri)
                        ApiProvider.DeleteKey(existing);
                    if (existing != null) library.Preferences.Accounts[library.Preferences.Accounts.IndexOf(existing)] = profile;
                    else library.Preferences.Accounts.Add(profile);
                    library.SaveSettings();
                    RefreshStatus();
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
                var label = View.Text(item.Value, 13, "Secondary");
                label.VerticalAlignment = VerticalAlignment.Center;
                label.Margin = new Thickness(0, 0, 12, 0);
                row.Children.Add(label);
                View.Pad(row, 7);
                panel.Children.Add(row);
            }
            View.Pad(status, 7);
            panel.Children.Add(status);
            return View.Card(panel);
        }
    }
}
