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
        private sealed class ModelCheckRow
        {
            public string Model { get; set; }
            public string Status { get; set; }
            public string ResponseTime { get; set; }
            public string TimingDetails { get; set; }
            public string Details { get; set; }
            public long? Milliseconds { get; set; }
            public long? TotalMilliseconds { get; set; }
        }

        private FrameworkElement ModelTestsPanel(AnswerRoute account, string[] discovered, Action refresh)
        {
            var prefs = library.Preferences;
            var candidates = discovered.Concat(ModelTesting.CheckedModels(prefs, account))
                .Where(model => !string.IsNullOrWhiteSpace(model)).Distinct().ToList();
            var panel = new StackPanel { Margin = new Thickness(1, 3, 1, 0) };
            var timings = View.Text("Last text response · tested at Low or provider default", 11, "Secondary");
            View.Pad(timings, 5);
            panel.Children.Add(timings);
            var list = new ListBox
            {
                SelectionMode = SelectionMode.Multiple, BorderThickness = new Thickness(0),
                ItemTemplate = (DataTemplate)Application.Current.Resources["ModelTestRow"],
                ItemContainerStyle = (Style)Application.Current.Resources["ModelTestItem"]
            };
            AutomationProperties.SetName(list, "Models for " + AnswerRoutes.AccountLabel(prefs, account));
            View.Paint(list, Control.BackgroundProperty, "Field");
            View.Paint(list, Control.ForegroundProperty, "Ink");
            View.Paint(list, Control.BorderBrushProperty, "Edge");
            var listFrame = View.Card(list, "Field", new Thickness(2), 8);
            View.Pad(listFrame, 6);
            panel.Children.Add(listFrame);
            TextBlock selectCount = View.Text("", 11, "Secondary");
            View.Pad(selectCount, 6);
            panel.Children.Add(selectCount);
            Action selectionStatus = () => selectCount.Text = list.SelectedItems.Count + " selected · " + list.Items.Count + " models";
            list.SelectionChanged += (sender, args) => selectionStatus();
            var manualRow = new DockPanel();
            var manual = new TextBox();
            AutomationProperties.SetName(manual, "Model ID to add");
            var buttons = new WrapPanel();
            var status = View.Text("", 12, "Secondary");
            var problems = new Dictionary<string, string>();
            CancellationTokenSource batch = null;
            panel.Unloaded += (sender, args) => { if (batch != null) batch.Cancel(); };

            Action display = () =>
            {
                var selected = new HashSet<string>(list.SelectedItems.Cast<ModelCheckRow>().Select(item => item.Model));
                list.ItemsSource = candidates.Select(model =>
                {
                    var route = account.Snapshot();
                    route.Model = model;
                    var result = ModelTesting.Result(prefs, route);
                    string capability = result.Answer ? ModelTesting.Capability(prefs, route) :
                        result.AnswerTested ? "Failed" : "Untested";
                    string problem;
                    problems.TryGetValue(model, out problem);
                    if (problem != null && !result.Answer) capability = "Check again";
                    var sample = result.SpeedTiming ?? result.TextTiming;
                    string visionStatus = result.Answer ? ModelTesting.VisionStatus(prefs, route) : null;
                    string timingDetails = string.Join(" · ", new[] { sample == null ? null : ModelTesting.TimingDetails(result), problem ?? visionStatus }
                        .Where(detail => detail != null));
                    string fullStatus = capability + (ModelTesting.Eligible(prefs, route) ? " · Shown" : "");
                    return new ModelCheckRow { Model = model, Status = fullStatus,
                        Milliseconds = sample == null ? null : sample.FirstTextMilliseconds,
                        TotalMilliseconds = sample == null ? result.AnswerMilliseconds : sample.TotalMilliseconds,
                        ResponseTime = result.Answer || sample != null ? ModelTesting.TimingLabel(result) : "—",
                        TimingDetails = timingDetails.Length == 0 ? null : timingDetails,
                        Details = model + " · " + fullStatus + (timingDetails.Length == 0 ? "" : " · " + timingDetails) };
                }).OrderBy(row => row.Milliseconds ?? long.MaxValue)
                    .ThenBy(row => row.TotalMilliseconds ?? long.MaxValue)
                    .ThenBy(row => row.Model, StringComparer.CurrentCultureIgnoreCase).ToArray();
                list.Height = Math.Min(220, Math.Max(45, list.Items.Cast<ModelCheckRow>().Sum(row => row.TimingDetails == null ? 33 : 49) + 4));
                foreach (ModelCheckRow item in list.Items)
                    if (selected.Contains(item.Model)) list.SelectedItems.Add(item);
                selectionStatus();
            };

            var add = View.Button("Add model ID", () =>
            {
                string model = manual.Text.Trim();
                if (model.Length == 0) return;
                if (!candidates.Contains(model)) candidates.Add(model);
                display();
                list.SelectedItems.Clear();
                list.SelectedItems.Add(list.Items.Cast<ModelCheckRow>().First(item => item.Model == model));
                manual.Clear();
            }, "Quiet");
            DockPanel.SetDock(add, Dock.Right);
            manualRow.Children.Add(add);
            manualRow.Children.Add(manual);
            manualRow.Visibility = Visibility.Collapsed;
            var manualSection = View.Button("Enter model ID", () =>
            {
                manualRow.Visibility = manualRow.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                if (manualRow.Visibility == Visibility.Visible) manual.Focus();
            }, "Quiet");
            manualSection.HorizontalAlignment = HorizontalAlignment.Left;
            View.Pad(manualSection, 3);

            Button textTest = null, all = null, speed = null, stop = null;
            Func<bool, bool, Task> run = async (everyModel, measureSpeed) =>
            {
                if (batch != null) return;
                var wanted = everyModel ? candidates.ToArray() : list.SelectedItems.Cast<ModelCheckRow>().Select(row => row.Model).ToArray();
                if (wanted.Length == 0) { status.Text = "Choose at least one model."; return; }
                var snapshot = prefs.Snapshot();
                var active = new CancellationTokenSource();
                batch = active;
                int completed = 0;
                bool authenticationFailed = false;
                int rateLimited = 0;
                int batchSize = measureSpeed || ApiProvider.IsGoogleGemini(AnswerRoutes.Resolve(snapshot, account)) ? 1 : 2;
                textTest.IsEnabled = all.IsEnabled = speed.IsEnabled = list.IsEnabled = add.IsEnabled = false;
                stop.Visibility = Visibility.Visible;
                stop.IsEnabled = true;
                Func<AnswerRoute, bool, Task<bool?>> probe = async (route, vision) =>
                {
                    var request = AnswerRoutes.Resolve(snapshot, route);
                    request.AnswerPrompt = "";
                    request.Search = false;
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(active.Token))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(ApiProvider.IsGoogleGemini(request) && !measureSpeed ? 30 : 20));
                        try
                        {
                            if (measureSpeed)
                            {
                                var speedSample = await ModelTesting.Benchmark(request, library.Work, timeout.Token);
                                active.Token.ThrowIfCancellationRequested();
                                ModelTesting.RecordBenchmark(prefs, route, speedSample);
                                return true;
                            }
                            var sample = await ModelTesting.Probe(request, library.Scratch, library.Work, vision, timeout.Token);
                            bool success = sample != null;
                            active.Token.ThrowIfCancellationRequested();
                            ModelTesting.Record(prefs, route, vision, success, sample == null ? (long?)null : sample.TotalMilliseconds, sample);
                            return success;
                        }
                        catch (OperationCanceledException)
                        {
                            active.Token.ThrowIfCancellationRequested();
                            problems[route.Model] = (measureSpeed ? "Speed test" : vision ? "Vision test" : "Text test") + " timed out";
                        }
                        catch (Exception error)
                        {
                            active.Token.ThrowIfCancellationRequested();
                            if (ApiProvider.RejectsAccountAuthentication(error)) authenticationFailed = true;
                            if (ApiProvider.IsLimited(error)) rateLimited++;
                            if (!measureSpeed && ApiProvider.IsInvalidModelTest(error, vision))
                            {
                                if (!authenticationFailed) ModelTesting.Record(prefs, route, vision, false, unsupportedVision: vision);
                                return false;
                            }
                            problems[route.Model] = (measureSpeed ? "Speed test" : vision ? "Vision test" : "Text test") + " · " + error.Message;
                        }
                    }
                    return null;
                };

                try
                {
                    for (int offset = 0; offset < wanted.Length && !authenticationFailed; offset += batchSize)
                    {
                        active.Token.ThrowIfCancellationRequested();
                        var group = wanted.Skip(offset).Take(batchSize).ToArray();
                        status.Text = "Testing " + (offset + 1) + "–" + (offset + group.Length) + " of " + wanted.Length + "…";
                        await Task.WhenAll(group.Select(async model =>
                        {
                            problems.Remove(model);
                            var route = account.Snapshot();
                            route.Model = model;
                            route.Effort = "low";
                            bool knownText = ModelTesting.Passed(snapshot, route);
                            if (knownText && !everyModel && !measureSpeed)
                            {
                                await probe(route, true);
                                display();
                                if (!authenticationFailed) await probe(route, false);
                                return;
                            }
                            bool? textPassed = await probe(route, false);
                            if (measureSpeed || authenticationFailed) return;
                            if (textPassed == true || (textPassed == null && knownText))
                            {
                                string textProblem;
                                problems.TryGetValue(model, out textProblem);
                                problems.Remove(model);
                                bool? visionPassed = await probe(route, true);
                                if (visionPassed == false && textProblem != null) problems[model] = textProblem;
                            }
                        }));
                        completed += group.Length;
                        display();
                    }
                    status.Text = authenticationFailed ? "The account’s API key was rejected. Check the connection and try again."
                        : measureSpeed ? "Speed check finished. First text, total time, and available generation rates are shown above."
                         : "Checked " + completed + " of " + wanted.Length + "." + (rateLimited == 0 ? "" : " " + rateLimited +
                            " checks hit usage limits. See model rows for details.") + " Passing models are available in Answering models.";
                }
                catch (OperationCanceledException) { status.Text = "Stopped after " + completed + " of " + wanted.Length + " models."; }
                catch (Exception error) { status.Text = error.Message; }
                finally
                {
                    batch = null;
                    active.Dispose();
                    StoreSettings();
                    refresh();
                    display();
                    textTest.IsEnabled = all.IsEnabled = speed.IsEnabled = list.IsEnabled = add.IsEnabled = true;
                    stop.IsEnabled = false;
                    stop.Visibility = Visibility.Collapsed;
                }
            };

            textTest = View.Button("Test selected", async () => await run(false, false), "Primary");
            all = View.Button("Test all models", async () => await run(true, false));
            speed = View.Button("Measure speed", async () => await run(false, true));
            stop = View.Button("Stop", () => { if (batch != null) batch.Cancel(); }, "Quiet");
            stop.IsEnabled = false;
            stop.Visibility = Visibility.Collapsed;
            foreach (var button in new[] { textTest, all, speed, stop })
            {
                button.Margin = new Thickness(0, 0, 7, 4);
                buttons.Children.Add(button);
            }
            View.Pad(buttons, 6);
            panel.Children.Add(buttons);
            panel.Children.Add(status);
            panel.Children.Add(manualSection);
            panel.Children.Add(manualRow);
            display();
            return panel;
        }
    }
}