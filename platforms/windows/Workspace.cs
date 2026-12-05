using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Margin
{
    internal sealed partial class Workspace : Window
    {
        private readonly Library library;
        private readonly Desktop desktop;
        private readonly Dictionary<string, Button> tabs = new Dictionary<string, Button>();
        private readonly ContentControl page = new ContentControl();
        private readonly TextBlock sidebarStatus, headerStatus;
        private string currentPage = "Listen", draft = "", importStatus = "";
        private string[] codexModels = { "gpt-6.2-sol", "gpt-6.2-astra", "gpt-6.1-sol", "gpt-6-luna" };
        private Button listenButton, screenshotButton, askButton, reopenButton;
        private ComboBox modelPicker;
        private TextBox questionInput;
        private TextBlock captureStatus;
        private TextBlock listenButtonCaption;
        private Answer selectedAnswer;
        private bool updatingModels, importing, showEarlierAnswers;

        public Workspace(Desktop desktop, Library library)
        {
            this.desktop = desktop;
            this.library = library;
            Title = "Rishi";
            Width = 1100;
            Height = 758;
            MinWidth = 730;
            MinHeight = 530;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            View.ConfigureWindow(this, true);
            SourceInitialized += (sender, args) =>
            {
                var area = View.WorkArea(this);
                Width = Math.Max(MinWidth, Math.Min(Width, area.Width - 28));
                Height = Math.Max(MinHeight, Math.Min(Height, area.Height - 28));
            };
            var root = View.Layout(new GridLength(52), View.Fill);
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(224) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = View.Fill });

            var rail = View.Paint(View.Layout(View.Fill, View.Auto), Panel.BackgroundProperty, "Night");
            var navigation = new StackPanel { Margin = new Thickness(13, 17, 13, 12), VerticalAlignment = VerticalAlignment.Top };
            var glyphs = new[] { "\uE720", "\uE82D", "\uE8BD", "\uE713" };
            var destinations = new[] { "Listen", "Lecture notes", "Answers", "Settings" };
            for (int index = 0; index < destinations.Length; index++)
            {
                string destination = destinations[index];
                var button = View.Button(destination, () => Navigate(destination), "Quiet");
                var item = new StackPanel { Orientation = Orientation.Horizontal };
                var glyph = View.Text(glyphs[index], 15, "Accent");
                glyph.FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets");
                glyph.Width = 26;
                glyph.VerticalAlignment = VerticalAlignment.Center;
                item.Children.Add(glyph);
                item.Children.Add(new TextBlock { Text = destination, VerticalAlignment = VerticalAlignment.Center });
                button.Content = item;
                AutomationProperties.SetName(button, destination);
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Padding = new Thickness(16, 9, 8, 9);
                button.Margin = new Thickness(0, 0, 0, 4);
                button.MinHeight = 44;
                tabs.Add(destination, button);
                navigation.Children.Add(button);
            }
            navigation.Children.Add(View.Paint(new Border { Height = 1, Margin = new Thickness(3, 10, 3, 0) }, Border.BackgroundProperty, "Edge"));
            View.Put(rail, navigation);
            View.Put(rail, StatusLine(out sidebarStatus, new Thickness(22, 0, 14, 23)), 1);
            View.Put(root, Divider(rail, new Thickness(0, 0, 1, 0)), 1);

            var railHeader = View.Paint(new Border(), Border.BackgroundProperty, "Header");
            View.Draggable(this, railHeader);
            View.Put(root, Divider(railHeader, new Thickness(0, 0, 1, 1)));
            var titleBar = View.Paint(new DockPanel { LastChildFill = true }, Panel.BackgroundProperty, "Header");
            var close = CaptionButton("Close to tray", "M 3,3 L 13,13 M 13,3 L 3,13", () => Hide());
            var maximize = CaptionButton("Maximize", "M 3,3 H 13 V 13 H 3 Z", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            var minimize = CaptionButton("Minimize to tray", "M 3,8 H 13", () => Hide());
            StateChanged += (sender, args) =>
            {
                bool restored = WindowState == WindowState.Maximized;
                ((System.Windows.Shapes.Path)maximize.Content).Data = Geometry.Parse(restored
                    ? "M 5,5 V 2 H 14 V 11 H 11 M 2,5 H 11 V 14 H 2 Z" : "M 3,3 H 13 V 13 H 3 Z");
                AutomationProperties.SetName(maximize, restored ? "Restore" : "Maximize");
            };
            foreach (var button in new[] { close, maximize, minimize })
            {
                DockPanel.SetDock(button, Dock.Right);
                titleBar.Children.Add(button);
            }
            var status = StatusLine(out headerStatus, new Thickness(12, 0, 13, 0));
            DockPanel.SetDock(status, Dock.Right);
            titleBar.Children.Add(status);
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(23, 0, 0, 0), Background = Brushes.Transparent };
            brand.Children.Add(Mark());
            var name = View.Text("Rishi", 22, "Ink", true);
            name.VerticalAlignment = VerticalAlignment.Center;
            name.Margin = new Thickness(9, 0, 0, 0);
            brand.Children.Add(name);
            titleBar.Children.Add(brand);
            View.Draggable(this, brand);
            View.Put(root, Divider(titleBar, new Thickness(0, 0, 0, 1)), 0, 1);
            page.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            page.VerticalContentAlignment = VerticalAlignment.Stretch;
            View.Put(root, page, 1, 1);
            Content = View.Frame(root, "Paper");
            Closing += (sender, args) => { if (!desktop.Exiting) { args.Cancel = true; Hide(); } };
            PreviewKeyDown += (sender, args) => { if (args.Key == Key.Escape) Hide(); };
            Navigate(currentPage);
        }

        private static Button CaptionButton(string name, string geometry, Action click)
        {
            var icon = View.Paint(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(geometry), Width = 16, Height = 16, StrokeThickness = 1.25,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            }, System.Windows.Shapes.Shape.StrokeProperty, "Ink");
            var button = View.Button("", click, "CaptionControl");
            button.Content = icon;
            button.Tag = name == "Close to tray" ? "close" : "";
            AutomationProperties.SetName(button, name);
            return button;
        }

        private static Border Divider(UIElement content, Thickness thickness)
        {
            return View.Paint(new Border { Child = content, BorderThickness = thickness }, Border.BorderBrushProperty, "Edge");
        }

        private static StackPanel StatusLine(out TextBlock label, Thickness margin)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = margin, VerticalAlignment = VerticalAlignment.Center };
            line.Children.Add(View.Paint(new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 7, 0) },
                System.Windows.Shapes.Shape.FillProperty, "Ready"));
            label = View.Text("Ready", 11, "NightLight");
            line.Children.Add(label);
            return line;
        }

        private static StackPanel Mark()
        {
            var mark = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (int height in new[] { 8, 15, 22, 14, 8 })
                mark.Children.Add(View.Paint(new Border { Height = height, Width = 3, Margin = new Thickness(0, 0, 3, 0), CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Center }, Border.BackgroundProperty, "Signal"));
            return mark;
        }

        private bool attemptedModelLoad;

        private async void LoadModels()
        {
            if (attemptedModelLoad) return;
            attemptedModelLoad = true;
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
            {
                try
                {
                    string[] available = await Providers.CodexModels(library.Work, timeout.Token);
                    if (available.Length > 0 && !desktop.Exiting)
                    {
                        codexModels = available;
                        if (modelPicker != null && !modelPicker.IsKeyboardFocusWithin) FillModels();
                    }
                }
                catch (Exception) { /* The editable picker also supports older CLI releases. */ }
            }
        }

        public void Navigate(string destination)
        {
            currentPage = destination;
            foreach (var entry in tabs)
            {
                bool selected = entry.Key == currentPage;
                View.Paint(entry.Value, Control.ForegroundProperty, selected ? "Ink" : "NightLight");
                if (selected)
                {
                    View.Paint(entry.Value, Control.BackgroundProperty, "NightSelected");
                    View.Paint(entry.Value, Control.BorderBrushProperty, "Edge");
                }
                else
                {
                    entry.Value.Background = Brushes.Transparent;
                    entry.Value.BorderBrush = Brushes.Transparent;
                }
            }
            desktop.RecordShortcut(null);
            listenButton = screenshotButton = askButton = reopenButton = null;
            modelPicker = null;
            captureStatus = null;
            switch (destination)
            {
                case "Lecture notes": page.Content = NotesPage(); break;
                case "Answers": page.Content = AnswersPage(); break;
                case "Settings": page.Content = SettingsPage(); LoadModels(); break;
                default: page.Content = ListenPage(); break;
            }
            RefreshStatus();
        }

        public void RefreshStatus()
        {
            headerStatus.Text = sidebarStatus.Text = desktop.Listening ? "Listening" : desktop.Busy ? "Preparing an answer" : "Ready · " + AnswerRoutes.Primary(library.Preferences).Provider;
            if (listenButton != null)
            {
                listenButtonCaption.Text = desktop.Listening ? "Stop listening" : "Start listening";
                AutomationProperties.SetName(listenButton, listenButtonCaption.Text);
                listenButton.IsEnabled = true;
                screenshotButton.IsEnabled = !desktop.Busy && !desktop.Listening;
                askButton.IsEnabled = !desktop.Busy && !desktop.Listening && !string.IsNullOrWhiteSpace(draft);
            }
            if (captureStatus != null)
                captureStatus.Text = !library.Preferences.ExcludeFromCapture ? "Capture exclusion is off."
                    : desktop.CaptureProtected ? "Windows capture exclusion is active. Sharing support varies by capture method."
                    : "Windows could not confirm capture exclusion for this window.";
            if (reopenButton != null) reopenButton.IsEnabled = !desktop.Busy;
        }

        public void NewAnswer(Answer answer)
        {
            if (currentPage != "Answers" || showEarlierAnswers || answer.SessionId != library.ActiveSession.Id) return;
            selectedAnswer = answer;
            Navigate("Answers");
        }

        private static StackPanel Heading(string title, string description)
        {
            var group = new StackPanel();
            var heading = View.Text(title, 34, "Ink", true);
            heading.FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI");
            group.Children.Add(heading);
            var subtitle = View.Text(description, 14, "Secondary");
            View.Pad(subtitle, 6);
            group.Children.Add(subtitle);
            return group;
        }

        private static StackPanel PageStack()
        {
            return new StackPanel { Margin = new Thickness(35, 29, 35, 26) };
        }

        private UIElement ListenPage()
        {
            var stack = PageStack();
            stack.Children.Add(Mark());
            var heading = Heading("Ask Rishi", "Type a question or capture it from audio or your screen.");
            View.Pad(heading, 7);
            stack.Children.Add(heading);
            var composer = new StackPanel();
            composer.Children.Add(View.Text("Your question", 14, "Ink", true));
            questionInput = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 88, MaxHeight = 124,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = draft, Padding = new Thickness(15, 12, 15, 10) };
            var inputFrame = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            var placeholder = View.Text("Type your question here…", 14, "Secondary");
            placeholder.IsHitTestVisible = false;
            placeholder.Margin = new Thickness(16, 13, 0, 0);
            placeholder.Visibility = draft.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            inputFrame.Children.Add(questionInput);
            inputFrame.Children.Add(placeholder);
            AutomationProperties.SetName(questionInput, "Your question");
            questionInput.TextChanged += (sender, args) => { draft = questionInput.Text; placeholder.Visibility = draft.Length == 0 ? Visibility.Visible : Visibility.Collapsed; if (askButton != null) RefreshStatus(); };
            questionInput.PreviewKeyDown += (sender, args) =>
            {
                if (KeyGestureMatches(args, RishiShortcuts.Read(library.Preferences, "ask")) && askButton.IsEnabled)
                {
                    SubmitDraft();
                    args.Handled = true;
                }
            };
            composer.Children.Add(inputFrame);
            var actions = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 11, 0, 0) };
            askButton = View.Button("Ask   →", SubmitDraft, "Primary");
            askButton.MinWidth = 99;
            askButton.Tag = "pill";
            View.Paint(askButton, Control.BackgroundProperty, "Copper");
            DockPanel.SetDock(askButton, Dock.Right);
            actions.Children.Add(askButton);
            string provider = library.Preferences.Provider + " · " + (string.IsNullOrWhiteSpace(library.Preferences.Model) ? "CLI default" : library.Preferences.Model);
            var defaults = View.Text(provider, 12, "Secondary");
            defaults.VerticalAlignment = VerticalAlignment.Center;
            var providerPill = View.Card(defaults, "Paper", new Thickness(12, 5, 12, 5), 16);
            providerPill.VerticalAlignment = VerticalAlignment.Center;
            providerPill.HorizontalAlignment = HorizontalAlignment.Left;
            actions.Children.Add(providerPill);
            composer.Children.Add(actions);
            var composeCard = View.Card(composer, "Surface", new Thickness(20), 16);
            View.Pad(composeCard, 22);
            stack.Children.Add(composeCard);

            var captures = new Grid { Margin = new Thickness(0, 13, 0, 0) };
            captures.ColumnDefinitions.Add(new ColumnDefinition { Width = View.Fill });
            captures.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            captures.ColumnDefinitions.Add(new ColumnDefinition { Width = View.Fill });
            listenButton = View.Button("Start listening", desktop.ToggleListening);
            screenshotButton = View.Button("Read screen", desktop.CaptureScreen);
            listenButtonCaption = View.Text("Start listening", 14, "Ink", true);
            var listenMark = Mark();
            listenMark.LayoutTransform = new ScaleTransform(.74, .74);
            listenButton.Content = ButtonLabel(listenMark, listenButtonCaption);
            screenshotButton.Content = ButtonLabel(Glyph("\uE7F4"), View.Text("Read screen", 14, "Ink", true));
            AutomationProperties.SetName(screenshotButton, "Read screen");
            View.Paint(listenButton, Control.BackgroundProperty, "NightSelected");
            View.Put(captures, CaptureCard("Listen", "Tap again to stop and answer.", RishiShortcuts.Label(RishiShortcuts.Read(library.Preferences, "listen")), "\uE720", listenButton));
            View.Put(captures, CaptureCard("Screenshot", "Read the question on the active display.", RishiShortcuts.Label(RishiShortcuts.Read(library.Preferences, "screen")), "\uE7F4", screenshotButton), 0, 2);
            stack.Children.Add(captures);
            var source = View.Card(AudioSourcePicker(), "Surface", new Thickness(20, 11, 20, 11), 14);
            View.Pad(source, 13);
            stack.Children.Add(source);
            var noteCount = View.Text(library.Notes.Count == 0 ? "Add lecture notes to give your answers context." : library.Notes.Count + (library.Notes.Count == 1 ? " lecture note ready to use." : " lecture notes ready to use."), 12, "Secondary");
            View.Pad(noteCount, 9);
            stack.Children.Add(noteCount);
            if (!desktop.HotkeysActive) { var notice = View.Text("Global shortcuts are unavailable. Use the controls here or in the tray menu.", 12, "Secondary"); View.Pad(notice, 8); stack.Children.Add(notice); }
            return View.Scroll(stack);
        }

        private void SubmitDraft()
        {
            if (desktop.Busy || string.IsNullOrWhiteSpace(draft)) return;
            desktop.Ask(draft.Trim());
        }

        private static Border CaptureCard(string title, string description, string key, string symbol, Button action)
        {
            var content = new StackPanel();
            var head = new DockPanel { LastChildFill = true };
            var shortcut = View.Key(key);
            shortcut.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(shortcut, Dock.Right);
            head.Children.Add(shortcut);
            var glyph = Glyph(symbol);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            var badge = View.Card(glyph, "AccentSoft", new Thickness(0), 20);
            badge.Width = badge.Height = 37;
            badge.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(badge, Dock.Left);
            head.Children.Add(badge);
            var name = View.Text(title, 18, "Ink", true);
            name.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(name);
            content.Children.Add(head);
            var details = View.Text(description, 12, "Secondary");
            View.Pad(details, 7);
            content.Children.Add(details);
            action.Tag = "pill";
            action.MinHeight = 43;
            View.Pad(action, 14);
            content.Children.Add(action);
            return View.Card(content, "Surface", new Thickness(18, 15, 18, 18), 15);
        }

        private static TextBlock Glyph(string symbol)
        {
            var icon = View.Text(symbol, 16, "Accent");
            icon.FontFamily = new FontFamily("Segoe MDL2 Assets");
            icon.VerticalAlignment = VerticalAlignment.Center;
            return icon;
        }

        private static StackPanel ButtonLabel(FrameworkElement icon, TextBlock text)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            icon.Margin = new Thickness(0, 0, 8, 0);
            label.Children.Add(icon);
            label.Children.Add(text);
            return label;
        }

        private UIElement NotesPage()
        {
            var stack = PageStack();
            stack.Children.Add(Heading("Lecture notes", "Imported notes are available for every question on this device."));
            var add = View.Button(importing ? "Importing…" : "Import files", ImportNotes, "Primary");
            add.IsEnabled = !importing;
            add.HorizontalAlignment = HorizontalAlignment.Left;
            View.Pad(add, 19);
            stack.Children.Add(add);
            var formats = View.Text("PDF, Word, PowerPoint, Markdown, plain text, CSV and TSV", 12, "Secondary");
            View.Pad(formats, 8);
            stack.Children.Add(formats);
            if (importStatus.Length > 0)
            {
                var feedback = View.Text(importStatus, 13);
                View.Pad(feedback, 14);
                stack.Children.Add(feedback);
            }
            if (library.Notes.Count == 0)
            {
                var empty = View.Card(View.Text("Import a text-based file to start building your library.", 14, "Secondary"));
                View.Pad(empty, 20);
                stack.Children.Add(empty);
            }
            foreach (Note note in library.Notes)
            {
                Note item = note;
                var row = new DockPanel { LastChildFill = true };
                var remove = View.Button("Remove", () =>
                {
                    try { library.Remove(item); importStatus = "Removed " + item.Name + "."; }
                    catch (Exception error) { importStatus = error.Message; }
                    Navigate("Lecture notes");
                }, "Quiet");
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                var label = View.Text(note.Name, 14, "Ink", true);
                label.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(label);
                var card = View.Card(row, "Surface", new Thickness(13, 7, 8, 7), 8);
                View.Pad(card, 8);
                stack.Children.Add(card);
            }
            return View.Scroll(stack);
        }

        private async void ImportNotes()
        {
            var picker = new OpenFileDialog { Title = "Import lecture notes", Multiselect = true,
                Filter = "Lecture notes|*.pdf;*.docx;*.pptx;*.md;*.txt;*.csv;*.tsv" };
            if (picker.ShowDialog(this) != true) return;
            importing = true;
            importStatus = "";
            Navigate("Lecture notes");
            var reports = new List<string>();
            int count = 0;
            foreach (string file in picker.FileNames)
            {
                try
                {
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35)))
                        library.Add(await library.ReadNote(file, timeout.Token));
                    count++;
                }
                catch (Exception error) { reports.Add(System.IO.Path.GetFileName(file) + " — " + error.Message); }
            }
            importing = false;
            if (count > 0) reports.Insert(0, "Imported " + count + (count == 1 ? " file." : " files."));
            importStatus = string.Join("\n", reports);
            if (currentPage == "Lecture notes") Navigate(currentPage);
        }

        private UIElement AnswersPage()
        {
            var root = View.Layout(View.Auto, View.Auto, View.Fill);
            root.Margin = new Thickness(29, 9, 28, 24);
            View.Put(root, Heading("Answers", "Find past answers and choose a session for your next question."));

            QuestionSession[] sessions = library.Sessions;
            var sessionIds = new HashSet<string>(sessions.Select(session => session.Id));
            var earlier = library.Answers.Where(answer => !sessionIds.Contains(answer.SessionId)).ToArray();
            if (earlier.Length == 0) showEarlierAnswers = false;
            var choices = sessions.Select(session => new KeyValuePair<string, string>(session.Id, session.Name)).ToList();
            if (earlier.Length > 0) choices.Add(new KeyValuePair<string, string>("", "Earlier answers"));

            var toolbar = new WrapPanel { Margin = new Thickness(0, 15, 0, 0) };
            var picker = new ComboBox { Width = 154, ItemsSource = choices, DisplayMemberPath = "Value",
                SelectedValuePath = "Key", SelectedValue = showEarlierAnswers ? "" : library.ActiveSession.Id,
                Margin = new Thickness(0, 0, 8, 6) };
            AutomationProperties.SetName(picker, "Answer session");
            picker.SelectionChanged += (sender, args) =>
            {
                if (args.AddedItems.Count == 0) return;
                string id = ((KeyValuePair<string, string>)args.AddedItems[0]).Key;
                try
                {
                    if (id.Length > 0) library.SelectSession(id);
                    showEarlierAnswers = id.Length == 0;
                    Navigate("Answers");
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, error.Message, "Could not switch sessions");
                    Navigate("Answers");
                }
            };
            toolbar.Children.Add(picker);
            var create = View.Button("New session", () =>
            {
                try { library.NewSession(); showEarlierAnswers = false; Navigate("Answers"); }
                catch (Exception error) { MessageBox.Show(this, error.Message, "Could not create session"); }
            });
            create.Margin = new Thickness(0, 0, 15, 6);
            toolbar.Children.Add(create);
            if (!showEarlierAnswers)
            {
                var removeSession = View.Button("Delete session", () =>
                {
                    if (desktop.Busy || desktop.Listening)
                    {
                        MessageBox.Show(this, "Finish your current question before deleting a session.", "Delete session");
                        return;
                    }
                    QuestionSession session = library.ActiveSession;
                    if (MessageBox.Show(this, "Delete " + session.Name + " and its saved questions and answers?", "Delete session",
                        MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                    if (desktop.Busy || desktop.Listening) return;
                    try { library.DeleteSession(session.Id); selectedAnswer = null; Navigate("Answers"); }
                    catch (Exception error) { MessageBox.Show(this, error.Message, "Could not delete session"); }
                }, "Quiet");
                removeSession.Margin = new Thickness(0, 0, 15, 6);
                toolbar.Children.Add(removeSession);
            }
            var include = Option("Include past answers in context", library.Preferences.IncludeAnswersInContext, enabled =>
            {
                library.Preferences.IncludeAnswersInContext = enabled;
                StoreSettings();
            });
            include.ToolTip = "Send short excerpts from this session’s recent answers along with its previous questions.";
            include.Margin = new Thickness(0, 0, 0, 6);
            include.VerticalAlignment = VerticalAlignment.Center;
            toolbar.Children.Add(include);
            View.Put(root, toolbar, 1);

            var answers = showEarlierAnswers ? earlier : library.Answers.Where(answer => answer.SessionId == library.ActiveSession.Id).ToArray();
            if (answers.Length == 0)
            {
                selectedAnswer = null;
                var placeholder = View.Card(View.Text("Completed answers in this session will appear here.", 14, "Secondary"));
                placeholder.VerticalAlignment = VerticalAlignment.Top;
                View.Pad(placeholder, 13);
                View.Put(root, placeholder, 2);
                return root;
            }
            if (selectedAnswer == null || !answers.Contains(selectedAnswer)) selectedAnswer = answers[0];
            var split = new Grid { Margin = new Thickness(0, 22, 0, 0) };
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 140 });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            var list = new StackPanel { Margin = new Thickness(0, 0, 5, 0) };
            var detail = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
            var buttons = new List<Button>();
            foreach (Answer answer in answers)
            {
                Answer item = answer;
                var summary = new StackPanel();
                var name = View.Text(AnswerName(answer), 13, "Ink", true);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.MaxHeight = 39;
                summary.Children.Add(name);
                var time = View.Text(answer.Source + " · " + answer.Created.ToLocalTime().ToString("MMM d, h:mm tt"), 11, "Secondary");
                View.Pad(time, 2);
                summary.Children.Add(time);
                Button button = null;
                button = View.Button("", () =>
                {
                    selectedAnswer = item;
                    foreach (Button entry in buttons) View.Paint(entry, Control.BackgroundProperty, entry == button ? "AccentSoft" : "Surface");
                    detail.Content = AnswerDetail(item);
                });
                button.Content = summary;
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                View.Paint(button, Control.BackgroundProperty, answer == selectedAnswer ? "AccentSoft" : "Surface");
                View.Pad(button, list.Children.Count == 0 ? 0 : 6);
                buttons.Add(button);
                list.Children.Add(button);
            }
            detail.Content = AnswerDetail(selectedAnswer);
            View.Put(split, View.Scroll(list));
            View.Put(split, detail, 0, 2);
            View.Put(root, split, 2);
            return root;
        }

        private static string AnswerName(Answer answer)
        {
            string label = answer.Question ?? "";
            if (answer.Source == "Screenshot" && !string.IsNullOrWhiteSpace(answer.Body))
                label = answer.Body.Split('\n')[0].Trim(' ', '#', '*', '`', '\r');
            label = System.Text.RegularExpressions.Regex.Replace(label, @"\s+", " ").Trim();
            if (label.Length == 0) label = answer.Source;
            return label.Length > 94 ? label.Substring(0, 93) + "…" : label;
        }

        private UIElement AnswerDetail(Answer item)
        {
            var grid = View.Layout(View.Auto, View.Fill, View.Auto);
            var caption = View.Text(item.Provider + " · " + item.Model, 12, "Secondary");
            caption.Margin = new Thickness(0, 0, 0, 8);
            View.Put(grid, caption);
            var body = new AnswerView();
            body.Render(item.Body);
            View.Put(grid, body, 1);
            if (item.Comparisons != null && item.Comparisons.Length > 0)
            {
                var picks = new ComboBox { Margin = new Thickness(0, 5, 0, 0),
                    ItemsSource = new[] { "Main answer" }.Concat(item.Comparisons.Select(reply => reply.ModelLabel)).ToArray(), SelectedIndex = 0 };
                AutomationProperties.SetName(picks, "Saved model reply");
                picks.SelectionChanged += (sender, args) =>
                {
                    if (picks.SelectedIndex < 0) return;
                    body.Render(picks.SelectedIndex == 0 ? item.Body : item.Comparisons[picks.SelectedIndex - 1].Body);
                };
                var header = new StackPanel();
                grid.Children.Remove(caption);
                header.Children.Add(caption);
                header.Children.Add(picks);
                View.Put(grid, header);
            }
            var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 9, 0, 0) };
            reopenButton = View.Button("Open sticky note", () => desktop.OpenAnswer(item));
            reopenButton.IsEnabled = !desktop.Busy;
            footer.Children.Add(reopenButton);
            var delete = View.Button("Delete", () =>
            {
                if (MessageBox.Show(this, "Delete this answer from history?", "Delete answer", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                try { library.Remove(item); Navigate("Answers"); }
                catch (Exception error) { MessageBox.Show(this, error.Message, "Could not delete answer", MessageBoxButton.OK, MessageBoxImage.Error); }
            }, "Quiet");
            DockPanel.SetDock(delete, Dock.Right);
            footer.Children.Add(delete);
            View.Put(grid, footer, 2);
            if (Providers.IsAudioSource(item.Source) && !string.IsNullOrWhiteSpace(item.Question))
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = View.Auto });
                var edit = View.Button("Review transcript", () =>
                {
                    draft = item.Question;
                    Navigate("Listen");
                    questionInput.Focus();
                }, "Quiet");
                edit.HorizontalAlignment = HorizontalAlignment.Left;
                View.Pad(edit, 4);
                View.Put(grid, edit, 3);
            }
            return View.Card(grid, "Surface", new Thickness(12));
        }

        private UIElement SettingsPage()
        {
            var stack = PageStack();
            stack.Children.Add(Heading("Settings", "Choose the model and how Rishi captures audio and screen content."));
            var updates = new StackPanel();
            var updateStatus = View.Text("Installed version " + ReleaseUpdates.InstalledVersion, 12, "Secondary");
            Button checkForUpdates = null;
            checkForUpdates = View.Button("Check for updates", async () =>
            {
                checkForUpdates.IsEnabled = false;
                updateStatus.Text = "Checking GitHub…";
                try
                {
                    var release = await ReleaseUpdates.Check();
                    if (release == null) { updateStatus.Text = "Rishi is up to date."; return; }
                    updateStatus.Text = release.tag_name + " is available.";
                    if (MessageBox.Show(this, "Download and install " + release.tag_name + "? Rishi will reopen when setup finishes.",
                        "Update Rishi", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                    if (desktop.Busy || desktop.Listening) { updateStatus.Text = "Finish the current question before updating."; return; }
                    updateStatus.Text = "Downloading the installer…";
                    string script = await ReleaseUpdates.Download(release);
                    if (desktop.Busy || desktop.Listening) { updateStatus.Text = "Finish the current question before updating."; return; }
                    ReleaseUpdates.Launch(script, release.tag_name);
                    desktop.Quit();
                }
                catch (Exception error) { updateStatus.Text = "Could not update Rishi. " + error.Message; }
                finally { checkForUpdates.IsEnabled = true; }
            });
            checkForUpdates.HorizontalAlignment = HorizontalAlignment.Left;
            updates.Children.Add(checkForUpdates);
            View.Pad(updateStatus, 7);
            updates.Children.Add(updateStatus);
            var updateCard = View.Card(updates);
            View.Pad(updateCard, 12);
            stack.Children.Add(updateCard);

            var appearance = new DockPanel();
            var themeLabel = View.Text("Appearance", 15, "Ink", true);
            themeLabel.VerticalAlignment = VerticalAlignment.Center;
            appearance.Children.Add(themeLabel);
            var theme = new ComboBox { ItemsSource = new[] { "Dark", "Light" }, SelectedIndex = Appearance.Theme == "light" ? 1 : 0,
                Width = 145, HorizontalAlignment = HorizontalAlignment.Right };
            AutomationProperties.SetName(theme, "Appearance");
            theme.SelectionChanged += (sender, args) =>
            {
                library.Preferences.Theme = theme.SelectedIndex == 1 ? "light" : "dark";
                StoreSettings();
                Appearance.Apply(library.Preferences.Theme);
            };
            appearance.Children.Add(theme);
            var appearanceCard = View.Card(appearance);
            View.Pad(appearanceCard, 18);
            stack.Children.Add(appearanceCard);
            var prompt = new StackPanel();
            prompt.Children.Add(View.Text("Answer prompt", 16, "Ink", true));
            var promptHint = View.Text("Applies to future answers from typing, audio and screenshots.", 12, "Secondary");
            View.Pad(promptHint, 4);
            prompt.Children.Add(promptHint);
            var editor = new TextBox { Text = library.Preferences.AnswerPrompt ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                MinHeight = 92, MaxHeight = 180, MaxLength = 6000, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                ToolTip = "Example: Use simple Indian English. Keep technical terms when they are needed for the topic." };
            AutomationProperties.SetName(editor, "Answer prompt");
            var promptEditor = new Grid();
            View.Pad(promptEditor, 9);
            promptEditor.Children.Add(editor);
            var example = View.Text("Example: Use simple Indian English. Keep technical terms where they’re needed.", 13, "Secondary");
            example.Margin = new Thickness(11, 8, 11, 0);
            example.IsHitTestVisible = false;
            example.Visibility = editor.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            promptEditor.Children.Add(example);
            prompt.Children.Add(promptEditor);
            var promptActions = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 9, 0, 0) };
            var saved = View.Text("", 12, "Secondary");
            saved.VerticalAlignment = VerticalAlignment.Center;
            var savePrompt = View.Button("Save prompt", () =>
            {
                string previous = library.Preferences.AnswerPrompt;
                library.Preferences.AnswerPrompt = editor.Text.Trim();
                try { library.SaveSettings(); saved.Text = "Saved"; }
                catch (Exception error) { library.Preferences.AnswerPrompt = previous; saved.Text = "Could not save the prompt. " + error.Message; }
            }, "Primary");
            DockPanel.SetDock(savePrompt, Dock.Right);
            promptActions.Children.Add(savePrompt);
            promptActions.Children.Add(saved);
            editor.TextChanged += (sender, args) => { saved.Text = ""; example.Visibility = editor.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
            prompt.Children.Add(promptActions);
            var promptCard = View.Card(prompt);
            View.Pad(promptCard, 19);
            stack.Children.Add(promptCard);
            var model = new StackPanel();
            model.Children.Add(View.Text("Answer provider", 15, "Ink", true));
            var picker = new ComboBox { ItemsSource = new[] { "Codex", "Claude", "OpenAI API", "Claude API", "Groq API", "OpenAI-compatible API", "Anthropic-compatible API" }, SelectedItem = library.Preferences.Provider };
            AutomationProperties.SetName(picker, "Answer provider");
            View.Pad(picker, 7);
            model.Children.Add(picker);
            var modelLabel = View.Text("Model", 13, "Ink", true);
            View.Pad(modelLabel, 11);
            model.Children.Add(modelLabel);
            modelPicker = new ComboBox { IsEditable = true, IsTextSearchEnabled = false };
            AutomationProperties.SetName(modelPicker, "Model identifier");
            View.Pad(modelPicker, 6);
            model.Children.Add(modelPicker);
            FillModels();
            modelPicker.SelectionChanged += (sender, args) =>
            {
                if (!updatingModels && modelPicker.SelectedItem is string) SaveModel((string)modelPicker.SelectedItem);
            };
            modelPicker.LostKeyboardFocus += (sender, args) =>
            {
                if (!updatingModels && modelPicker != null && modelPicker.IsEditable && !modelPicker.IsKeyboardFocusWithin) SaveModel(modelPicker.Text);
            };
            modelPicker.KeyUp += (sender, args) => { if (args.Key == Key.Enter && modelPicker.IsEditable) SaveModel(modelPicker.Text); };
            var accountStatus = View.Text("", 12, "Secondary");
            var account = new WrapPanel();
            var signIn = View.Button("", () =>
            {
                try
                {
                    bool claude = library.Preferences.Provider == "Claude";
                    string cli = Cli.Find(claude ? "claude" : "codex");
                    if (cli == null) throw new InvalidOperationException("Run the Rishi installer to add the provider CLI.");
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(cli, claude ? "auth login" : "login")
                    { UseShellExecute = true, WorkingDirectory = library.Work });
                    accountStatus.Text = "Complete sign-in in your browser. Rishi will use that login on the next request.";
                }
                catch (Exception error) { accountStatus.Text = error.Message; }
            });
            account.Children.Add(signIn);
            var key = new PasswordBox { Width = 240, MaxLength = 512, Padding = new Thickness(8), Margin = new Thickness(0, 0, 8, 0) };
            View.Paint(key, Control.BackgroundProperty, "Field");
            View.Paint(key, Control.ForegroundProperty, "Ink");
            View.Paint(key, Control.BorderBrushProperty, "Edge");
            AutomationProperties.SetName(key, "API key");
            account.Children.Add(key);
            var endpointPanel = new StackPanel();
            var endpointLabel = View.Text("API base URL", 13, "Ink", true);
            View.Pad(endpointLabel, 11);
            endpointPanel.Children.Add(endpointLabel);
            var endpointBox = new TextBox { MaxLength = 2048, Padding = new Thickness(8) };
            AutomationProperties.SetName(endpointBox, "API base URL");
            View.Pad(endpointBox, 6);
            endpointPanel.Children.Add(endpointBox);
            var endpointHint = View.Text("Include the version path from your provider, such as /v1.", 12, "Secondary");
            View.Pad(endpointHint, 5);
            endpointPanel.Children.Add(endpointHint);
            var bearer = Option("Use Bearer authentication", false, ignored => { });
            View.Pad(bearer, 7);
            endpointPanel.Children.Add(bearer);
            var responsesApi = Option("Use Responses API", false, ignored => { });
            View.Pad(responsesApi, 7);
            endpointPanel.Children.Add(responsesApi);
            model.Children.Add(endpointPanel);

            var reasoningPanel = new StackPanel();
            var reasoningLabel = View.Text("Reasoning effort", 13, "Ink", true);
            View.Pad(reasoningLabel, 11);
            reasoningPanel.Children.Add(reasoningLabel);
            var effort = new ComboBox
            {
                ItemsSource = new[] { new KeyValuePair<string, string>("default", "Default"),
                    new KeyValuePair<string, string>("low", "Low"), new KeyValuePair<string, string>("medium", "Medium"),
                    new KeyValuePair<string, string>("high", "High") },
                DisplayMemberPath = "Value", SelectedValuePath = "Key"
            };
            AutomationProperties.SetName(effort, "Reasoning effort");
            View.Pad(effort, 6);
            reasoningPanel.Children.Add(effort);
            var reasoningHint = View.Text("Use Low on reasoning models for shorter waits. Higher effort can take longer.", 12, "Secondary");
            View.Pad(reasoningHint, 5);
            reasoningPanel.Children.Add(reasoningHint);
            model.Children.Add(reasoningPanel);
            bool loadingEffort = false;
            effort.SelectionChanged += (sender, args) =>
            {
                if (loadingEffort || args.AddedItems.Count == 0) return;
                library.Preferences.ReasoningEffort[library.Preferences.Provider] = ((KeyValuePair<string, string>)args.AddedItems[0]).Key;
                StoreSettings();
            };

            Button refresh = null, saveEndpoint = null;
            Func<bool, Task> configure = async discover =>
            {
                var prefs = library.Preferences;
                string provider = prefs.Provider;
                if (!ApiProvider.IsApi(provider)) return;
                var custom = prefs.Connection(provider);
                string value = key.Password.Trim();
                bool useBearer = custom != null && bearer.IsChecked == true;
                bool useResponses = provider == "OpenAI-compatible API" && (responsesApi.IsChecked == true ||
                    endpointBox.Text.Trim().TrimEnd('/').EndsWith("/responses", StringComparison.OrdinalIgnoreCase));
                refresh.IsEnabled = saveEndpoint.IsEnabled = false;
                if (discover) accountStatus.Text = "Fetching models…";
                try
                {
                    var endpoint = ApiProvider.Endpoint(provider, custom == null ? null : endpointBox.Text);
                    string[] models = null;
                    if (discover)
                    {
                        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
                            models = await ApiProvider.Discover(provider, endpoint, useBearer,
                                value.Length == 0 ? ApiProvider.ReadKey(provider, endpoint) : value, timeout.Token);
                        if (models.Length == 0) throw new InvalidOperationException("No models were returned. Save the endpoint and enter a model ID if you have one.");
                    }
                    if (value.Length > 0) ApiProvider.SaveKey(provider, value, endpoint);
                    if (custom != null)
                    {
                        if (custom.Endpoint != endpoint.AbsoluteUri && models == null) custom.Models = null;
                        custom.Endpoint = endpoint.AbsoluteUri;
                        custom.Bearer = useBearer;
                        custom.Responses = useResponses;
                        if (models != null)
                        {
                            custom.Models = models;
                            if (!models.Contains(custom.Model)) custom.Model = models[0];
                        }
                    }
                    else if (provider == "Groq API")
                    {
                        prefs.GroqApiModels = models;
                        if (!models.Contains(prefs.GroqApiModel)) prefs.GroqApiModel = models[0];
                    }
                    else if (provider == "Claude API")
                    {
                        prefs.ClaudeApiModels = models;
                        if (!models.Contains(prefs.ClaudeApiModel)) prefs.ClaudeApiModel = models[0];
                    }
                    else
                    {
                        prefs.OpenAiApiModels = models;
                        if (!models.Contains(prefs.OpenAiApiModel)) prefs.OpenAiApiModel = models[0];
                    }
                    StoreSettings();
                    if (provider == prefs.Provider)
                    {
                        key.Clear();
                        if (custom != null)
                        {
                            endpointBox.Text = custom.Endpoint;
                            responsesApi.IsChecked = useResponses;
                        }
                        if (modelPicker != null) FillModels();
                        accountStatus.Text = discover ? models.Length + " models available." : "Endpoint saved. Choose or enter a model ID.";
                    }
                }
                catch (OperationCanceledException) { if (provider == prefs.Provider) accountStatus.Text = "The model request timed out. Try again."; }
                catch (System.Net.Http.HttpRequestException) { if (provider == prefs.Provider) accountStatus.Text = "Could not reach the API endpoint. Check the URL and network."; }
                catch (Exception error) { if (provider == prefs.Provider) accountStatus.Text = error.Message; }
                finally { refresh.IsEnabled = saveEndpoint.IsEnabled = true; }
            };
            refresh = View.Button("Fetch models", async () => await configure(true));
            saveEndpoint = View.Button("Save endpoint", async () => await configure(false), "Quiet");
            saveEndpoint.Margin = new Thickness(7, 0, 0, 0);
            account.Children.Add(refresh);
            account.Children.Add(saveEndpoint);
            Action showAccount = () =>
            {
                var prefs = library.Preferences;
                string provider = prefs.Provider;
                var custom = prefs.Connection(provider);
                bool api = ApiProvider.IsApi(provider);
                key.Visibility = refresh.Visibility = api ? Visibility.Visible : Visibility.Collapsed;
                endpointPanel.Visibility = saveEndpoint.Visibility = custom != null ? Visibility.Visible : Visibility.Collapsed;
                bearer.Visibility = provider == "Anthropic-compatible API" ? Visibility.Visible : Visibility.Collapsed;
                bearer.IsChecked = custom != null && custom.Bearer;
                responsesApi.Visibility = provider == "OpenAI-compatible API" ? Visibility.Visible : Visibility.Collapsed;
                responsesApi.IsChecked = custom != null && custom.Responses;
                endpointBox.Text = custom == null ? "" : custom.Endpoint ?? "";
                signIn.Visibility = api ? Visibility.Collapsed : Visibility.Visible;
                signIn.Content = provider == "Claude" ? "Sign in to Claude" : "Sign in to ChatGPT";
                loadingEffort = true;
                effort.SelectedValue = prefs.Effort();
                loadingEffort = false;
                key.Clear();
                accountStatus.Text = custom != null ? "Keys are optional for local servers. If model discovery is unavailable, save the endpoint and type the model ID."
                    : api ? "Enter your API key and fetch models, or leave it blank to use your saved key." : "";
            };
            picker.SelectionChanged += (sender, args) =>
            {
                library.Preferences.Provider = (string)picker.SelectedItem;
                StoreSettings();
                FillModels();
                showAccount();
                RefreshStatus();
            };
            showAccount();
            View.Pad(account, 10);
            View.Pad(accountStatus, 6);
            model.Children.Add(account);
            model.Children.Add(accountStatus);
            var modelsCard = View.Card(model);
            View.Pad(modelsCard, 12);
            stack.Children.Add(modelsCard);
            var routes = RoutingSettings();
            View.Pad(routes, 12);
            stack.Children.Add(routes);
            var shortcuts = ShortcutSettings();
            View.Pad(shortcuts, 12);
            stack.Children.Add(shortcuts);

            var capture = new StackPanel();
            capture.Children.Add(Option("Notes first, with background knowledge", library.Preferences.NotesWithBackground,
                enabled => { library.Preferences.NotesWithBackground = enabled; StoreSettings(); }));
            capture.Children.Add(Option("Enable web search", library.Preferences.Search, enabled => { library.Preferences.Search = enabled; StoreSettings(); }));
            var exclude = Option("Exclude Rishi windows from screen capture", library.Preferences.ExcludeFromCapture, enabled =>
            {
                library.Preferences.ExcludeFromCapture = enabled;
                StoreSettings();
                desktop.RefreshCapturePreference();
            });
            View.Pad(exclude, 10);
            capture.Children.Add(exclude);
            captureStatus = View.Text("", 12, "Secondary");
            View.Pad(captureStatus, 4);
            capture.Children.Add(captureStatus);
            var audio = View.Text("Audio output", 13, "Ink", true);
            View.Pad(audio, 13);
            capture.Children.Add(audio);
            var output = new ComboBox { ItemsSource = new[] { "Default Windows output", "Default communications output" },
                SelectedIndex = library.Preferences.CommunicationsAudio ? 1 : 0 };
            AutomationProperties.SetName(output, "Audio output");
            output.SelectionChanged += (sender, args) => { library.Preferences.CommunicationsAudio = output.SelectedIndex == 1; StoreSettings(); };
            View.Pad(output, 6);
            capture.Children.Add(output);
            var source = AudioSourcePicker();
            View.Pad(source, 10);
            capture.Children.Add(source);
            var microphone = new ComboBox { ItemsSource = new[] { "Default Windows microphone", "Default communications microphone" },
                SelectedIndex = library.Preferences.CommunicationsMicrophone ? 1 : 0 };
            AutomationProperties.SetName(microphone, "Microphone device");
            microphone.SelectionChanged += (sender, args) => { library.Preferences.CommunicationsMicrophone = microphone.SelectedIndex == 1; StoreSettings(); };
            View.Pad(microphone, 8);
            capture.Children.Add(microphone);
            var transcriberLabel = View.Text("Transcription engine", 13, "Ink", true);
            View.Pad(transcriberLabel, 13);
            capture.Children.Add(transcriberLabel);
            var transcriber = new ComboBox { ItemsSource = new[] { new KeyValuePair<string, string>("Whisper", "Whisper (whisper.cpp)"), new KeyValuePair<string, string>("ONNX", "ONNX models: Nemotron or Parakeet") },
                DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = library.Preferences.TranscriptionEngine };
            AutomationProperties.SetName(transcriber, "Transcription engine");
            View.Pad(transcriber, 6);
            capture.Children.Add(transcriber);
            var engineState = View.Text(EngineDescription(), 12, "Secondary");
            View.Pad(engineState, 7);
            capture.Children.Add(engineState);
            var modelList = new ContentControl();
            View.Pad(modelList, 4);
            capture.Children.Add(modelList);
            // the live-words switch belongs to Parakeet: shown only while Parakeet is the chosen model
            var live = Option("Show live words while listening (Parakeet re-reads the last seconds; best on an NVIDIA GPU)", library.Preferences.ParakeetLive,
                enabled => { library.Preferences.ParakeetLive = enabled; StoreSettings(); engineState.Text = EngineDescription(); });
            View.Pad(live, 8);
            Action showLive = () => live.Visibility = library.Preferences.Engine() == "Parakeet" ? Visibility.Visible : Visibility.Collapsed;
            Action showModels = () =>
            {
                modelList.Content = VoiceModels.List(this, library.Preferences.TranscriptionEngine,
                    () => library.Preferences.TranscriptionEngine == "Whisper" ? "Whisper" : library.Preferences.SherpaModel,
                    chosen => { if (chosen != "Whisper") library.Preferences.SherpaModel = chosen; StoreSettings(); engineState.Text = EngineDescription(); showLive(); },
                    () => { engineState.Text = EngineDescription(); });
                showLive();
            };
            capture.Children.Add(live);
            showModels();
            transcriber.SelectionChanged += (sender, args) =>
            {
                library.Preferences.TranscriptionEngine = (string)transcriber.SelectedValue;
                StoreSettings();
                engineState.Text = EngineDescription();
                showModels();
            };
            var captureCard = View.Card(capture);
            View.Pad(captureCard, 11);
            stack.Children.Add(captureCard);
            return View.Scroll(stack);
        }

        private string EngineDescription()
        {
            if (!desktop.SpeechEngineReady) return "The selected model is not installed: install it below, or pick an installed one.";
            if (library.Preferences.Engine() == "Parakeet") return library.Preferences.ParakeetLive ? "Parakeet shows the words while you listen, then reads the whole question on your graphics card." : "Parakeet transcribes English on your graphics card (ONNX Runtime), about 3x faster than Whisper.";
            if (library.Preferences.Engine() == "Sherpa-ONNX") return SherpaRecognizer.HasNemotron ? "Nemotron streams English text while you listen." : "Zipformer streams English text while you listen.";
            return new Whisper().UsesCudaBuild ? "Uses Whisper Large v3 Turbo with NVIDIA acceleration when available." : "Uses Whisper Large v3 Turbo when installed.";
        }

        private DockPanel AudioSourcePicker()
        {
            var row = new DockPanel();
            var label = View.Text("Audio source", 13, "Ink", true);
            var sourceLabel = ButtonLabel(Glyph("\uE720"), label);
            sourceLabel.MinWidth = 162;
            row.Children.Add(sourceLabel);
            var source = new ComboBox { ItemsSource = new[] { "PC audio only", "Microphone only", "PC audio and microphone" },
                SelectedIndex = library.Preferences.MicrophoneOnly ? 1 : library.Preferences.IncludeMicrophone ? 2 : 0 };
            AutomationProperties.SetName(source, "Audio source");
            source.SelectionChanged += (sender, args) =>
            {
                library.Preferences.MicrophoneOnly = source.SelectedIndex == 1;
                library.Preferences.IncludeMicrophone = source.SelectedIndex == 2;
                StoreSettings();
            };
            row.Children.Add(source);
            return row;
        }

        private static CheckBox Option(string caption, bool value, Action<bool> changed)
        {
            var check = new CheckBox { Content = caption, IsChecked = value,
                Style = (Style)Application.Current.Resources["Switch"], VerticalContentAlignment = VerticalAlignment.Center };
            check.Checked += (sender, args) => changed(true);
            check.Unchecked += (sender, args) => changed(false);
            return check;
        }

        private void FillModels()
        {
            updatingModels = true;
            var prefs = library.Preferences;
            modelPicker.IsEditable = !ApiProvider.IsApi(prefs.Provider) || ApiProvider.IsCustom(prefs.Provider);
            modelPicker.ItemsSource = ApiProvider.IsApi(prefs.Provider) ? prefs.ApiModels : prefs.Provider == "Claude" ? new[] { "haiku", "sonnet", "opus" } : codexModels;
            modelPicker.SelectedItem = prefs.Model;
            if (modelPicker.IsEditable) modelPicker.Text = prefs.Model ?? "";
            updatingModels = false;
        }

        private void SaveModel(string text)
        {
            string value = (text ?? "").Trim();
            if (value == library.Preferences.Model) return;
            var custom = library.Preferences.Connection(library.Preferences.Provider);
            if (custom != null) custom.Model = value;
            else if (library.Preferences.Provider == "OpenAI API") library.Preferences.OpenAiApiModel = value;
            else if (library.Preferences.Provider == "Claude API") library.Preferences.ClaudeApiModel = value;
            else if (library.Preferences.Provider == "Groq API") library.Preferences.GroqApiModel = value;
            else if (library.Preferences.Provider == "Claude") library.Preferences.ClaudeModel = value;
            else library.Preferences.CodexModel = value;
            StoreSettings();
        }

        internal static bool KeyGestureMatches(KeyEventArgs args, string chord)
        {
            Key key = args.Key == Key.System ? args.SystemKey : args.Key;
            var modifiers = Keyboard.Modifiers;
            var keys = new List<int> { KeyInterop.VirtualKeyFromKey(key) };
            if ((modifiers & ModifierKeys.Control) != 0) keys.Add(17);
            if ((modifiers & ModifierKeys.Shift) != 0) keys.Add(16);
            if ((modifiers & ModifierKeys.Alt) != 0) keys.Add(Keyboard.IsKeyDown(Key.RightAlt) ? 165 : 164);
            return RishiShortcuts.Chord(keys) == chord;
        }

        private void StoreSettings()
        {
            try { library.SaveSettings(); }
            catch (Exception error) { MessageBox.Show(this, error.Message, "Could not save settings", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
    }
}
