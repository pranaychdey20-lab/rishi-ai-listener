using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Margin
{
    internal static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            if (TryRunWorker(args)) return;
            bool openWindow = !args.Contains("--tray");
            bool first;
            using (var instance = new Mutex(true, @"Local\MarginDesktop", out first))
            {
                if (!first)
                {
                    if (openWindow && !StartupActivation.OpenRunningWindow())
                        MessageBox.Show("Rishi is already running. Open it from the notification area, or quit it from the tray and launch it again.",
                            "Rishi", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\data"));
                try
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    using (Stream theme = Assembly.GetExecutingAssembly().GetManifestResourceStream("Margin.Theme.xaml"))
                        app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(theme));
                    var library = new Library(root);
                    Appearance.Apply(library.Preferences.Theme);
                    using (var desktop = new Desktop(library))
                    using (var activation = new StartupActivation(desktop.OpenWorkspace))
                    {
                        if (openWindow) desktop.OpenWorkspace();
                        app.Run();
                    }
                }
                catch (Exception error)
                {
                    try { Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "startup-error.txt"), error.ToString()); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    MessageBox.Show(error.Message, "Could not open Rishi", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                finally { instance.ReleaseMutex(); }
            }
        }

        internal static bool TryRunWorker(string[] args)
        {
            if (args.Length != 3 || args[0] != "--whisper-worker") return false;
            WhisperWorker.Run(args[1], args[2]);
            return true;
        }
    }

    internal sealed class Desktop : IDisposable
    {
        private sealed class Request : IDisposable
        {
            private readonly CancellationTokenSource manual = new CancellationTokenSource();
            public readonly CancellationTokenSource Deadline;
            public bool UserCanceled { get { return manual.IsCancellationRequested; } }
            public CancellationToken Token { get { return Deadline.Token; } }
            public string Stage;
            public ModelReply Main;
            public readonly List<ModelReply> Comparisons = new List<ModelReply>();
            private readonly object cancellationGate = new object();
            private bool disposed;

            public Request(string stage)
            {
                Stage = stage;
                Deadline = CancellationTokenSource.CreateLinkedTokenSource(manual.Token);
                Deadline.CancelAfter(TimeSpan.FromMinutes(3));
            }

            public void Cancel()
            {
                Task.Run(() =>
                {
                    lock (cancellationGate)
                    {
                        if (!disposed) manual.Cancel();
                    }
                });
            }

            public void Dispose()
            {
                lock (cancellationGate)
                {
                    disposed = true;
                    Deadline.Dispose();
                    manual.Dispose();
                }
            }
        }

        private readonly Dispatcher dispatcher = Application.Current.Dispatcher;
        private readonly DispatcherTimer sherpaIdle = new DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(WhisperWorker.IdleMilliseconds) };
        private Task<SherpaRecognizer> sherpa;
        private readonly Library library;
        private readonly Workspace workspace;
        private readonly StickyWindow sticky;
        private readonly ListeningWindow indicator;
        private readonly LiveTranscriptWindow liveTranscript;
        private readonly SpeechTranscriptWindow speechTranscript;
        private readonly ComparisonStrip comparisons;
        private IEnumerable<ModelReply> visibleComparisons = new ModelReply[0];
        private Action<string> shortcutRecorder;
        private TranscriptSelection replacementCapture;
        private Answer shownQuestion;
        private double singleAnswerWidth;
        private int captureGeneration;
        private readonly GlobalKeys keys;
        private readonly DispatcherTimer timer;
        private readonly Dictionary<Window, bool> protectedWindows = new Dictionary<Window, bool>();
        private readonly Forms.NotifyIcon tray;
        private readonly Icon trayIcon;
        private readonly Forms.ToolStripMenuItem trayListen, trayScreen;
        private readonly Stopwatch listenTime = new Stopwatch();
        private ListeningSession recorder;
        private Request request;
        public bool Exiting { get; private set; }
        public bool Listening { get { return recorder != null; } }
        public bool Busy { get { return request != null; } }
        public bool HotkeysActive { get { return keys.Active; } }
        public bool SpeechEngineReady { get { string engine = library.Preferences.Engine(); return engine == "Sherpa-ONNX" ? SherpaRecognizer.Installed : engine == "Parakeet" ? Parakeet.Installed : new Whisper().Ready; } }
        public bool CaptureProtected { get { return protectedWindows.Any(window => window.Key.IsVisible) && protectedWindows.Where(window => window.Key.IsVisible).All(window => window.Value); } }

        public Desktop(Library library)
        {
            this.library = library;
            keys = new GlobalKeys(tap => dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Hotkey(tap))));
            sticky = new StickyWindow(CancelAnswer, OpenAnswers);
            indicator = new ListeningWindow(ToggleListening);
            liveTranscript = new LiveTranscriptWindow();
            speechTranscript = new SpeechTranscriptWindow();
            speechTranscript.Corrected += CorrectTranscript;
            speechTranscript.VoiceShortcut = () => RishiShortcuts.Label(RishiShortcuts.Read(library.Preferences, "replace"));
            comparisons = new ComparisonStrip();
            sticky.HideShortcut = () => RishiShortcuts.Read(library.Preferences, "hideFocused");
            workspace = new Workspace(this, library);
            WatchWindow(workspace);
            WatchWindow(sticky);
            WatchWindow(indicator);
            WatchWindow(liveTranscript);
            WatchWindow(speechTranscript);
            WatchWindow(comparisons);
            sticky.LocationChanged += (sender, args) => PositionComparisons();
            sticky.SizeChanged += (sender, args) => PositionComparisons();
            sticky.IsVisibleChanged += (sender, args) => { if (!sticky.IsVisible) { speechTranscript.Hide(); comparisons.Hide(); } };
            sticky.LocationChanged += (sender, args) => { if (speechTranscript.IsVisible) speechTranscript.Place(sticky); };
            sticky.SizeChanged += (sender, args) => { if (speechTranscript.IsVisible) speechTranscript.Place(sticky); };
            indicator.IsVisibleChanged += (sender, args) => { if (!indicator.IsVisible) liveTranscript.Hide(); };
            foreach (Window overlay in new Window[] { sticky, indicator, liveTranscript, speechTranscript, comparisons })
                overlay.Closing += (sender, args) => { if (!Exiting) { args.Cancel = true; overlay.Hide(); } };

            trayIcon = Icon.ExtractAssociatedIcon(typeof(Desktop).Assembly.Location);
            workspace.Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(trayIcon.Handle,
                Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open Rishi", null, (sender, args) => OpenWorkspace());
            trayListen = new Forms.ToolStripMenuItem("Start listening", null, (sender, args) => ToggleListening());
            trayScreen = new Forms.ToolStripMenuItem("Read screen", null, (sender, args) => CaptureScreen());
            menu.Items.Add(trayListen);
            menu.Items.Add(trayScreen);
            menu.Items.Add("Answers", null, (sender, args) => OpenAnswers());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Quit Rishi", null, (sender, args) => Quit());
            tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "Rishi", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (sender, args) => { if (args.Button == Forms.MouseButtons.Left) OpenWorkspace(); };
            timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(110) };
            timer.Tick += (sender, args) => RefreshOverlays();
            sherpaIdle.Tick += (sender, args) => ReleaseSherpa();
            VoiceModels.FinishPendingDeletes(); // a model deleted while its files were in use
        }

        private Task<SherpaRecognizer> GetSherpa()
        {
            sherpaIdle.Stop();
            if (sherpa == null || sherpa.IsFaulted)
            {
                if (sherpa != null) GC.KeepAlive(sherpa.Exception);
                sherpa = Task.Run(() => new SherpaRecognizer());
            }
            return sherpa;
        }

        private void ReleaseSherpa()
        {
            sherpaIdle.Stop();
            var previous = sherpa;
            sherpa = null;
            if (previous != null) previous.ContinueWith(task =>
            {
                if (task.Status == TaskStatus.RanToCompletion) task.Result.Dispose();
                else if (task.IsFaulted) GC.KeepAlive(task.Exception);
            }, TaskScheduler.Default);
        }

        private void WatchWindow(Window window)
        {
            EventHandler apply = (sender, args) =>
            {
                protectedWindows[window] = Native.ApplyCapturePreference(window, library.Preferences.ExcludeFromCapture);
                workspace.RefreshStatus();
            };
            window.SourceInitialized += apply;
            window.IsVisibleChanged += (sender, args) =>
            {
                if (window.IsVisible) apply(sender, EventArgs.Empty);
            };
        }

        public void RefreshCapturePreference()
        {
            // Release the answer's drawing surface before changing the desktop capture mode.
            sticky.Hide();
            foreach (Window window in protectedWindows.Keys.Where(window => window.IsVisible).ToArray())
                protectedWindows[window] = Native.ApplyCapturePreference(window, library.Preferences.ExcludeFromCapture);
            foreach (Window overlay in new Window[] { indicator, liveTranscript, speechTranscript })
            {
                bool excluded;
                if (library.Preferences.ExcludeFromCapture && protectedWindows.TryGetValue(overlay, out excluded) && !excluded)
                    overlay.Hide();
            }
            workspace.RefreshStatus();
        }

        public void OpenWorkspace()
        {
            if (Exiting) return;
            workspace.Show();
            workspace.Activate();
        }

        private void OpenAnswers()
        {
            if (Exiting) return;
            workspace.Navigate("Answers");
            OpenWorkspace();
        }

        public void RecordShortcut(Action<string> record) { shortcutRecorder = record; }

        private void Hotkey(string tap)
        {
            if (Exiting) return;
            if (shortcutRecorder != null)
            {
                var record = shortcutRecorder;
                shortcutRecorder = null;
                record(tap);
                return;
            }

            var prefs = library.Preferences;
            if (tap == RishiShortcuts.Read(prefs, "listen")) ToggleListening();
            else if (tap == RishiShortcuts.Read(prefs, "screen")) CaptureScreen();
            else if (tap == RishiShortcuts.Read(prefs, "hide")) sticky.Hide();
            else if (tap == RishiShortcuts.Read(prefs, "replace")) ToggleReplacement();
        }

        private void Supersede(bool clearVisuals = true)
        {
            Request previous = request;
            request = null;
            if (previous != null) previous.Cancel();
            if (clearVisuals) ClearComparisons();
        }

        private void ClearComparisons()
        {
            visibleComparisons = new ModelReply[0];
            comparisons.Clear();
            if (singleAnswerWidth > 0)
            {
                sticky.Width = singleAnswerWidth;
                singleAnswerWidth = 0;
            }
        }

        private void PositionComparisons()
        {
            if (!visibleComparisons.Any()) return;
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(RenderComparisons));
        }

        private void RenderComparisons()
        {
            if (Exiting || !sticky.IsVisible || !visibleComparisons.Any()) return;
            if (singleAnswerWidth == 0) singleAnswerWidth = sticky.Width;
            comparisons.Render(sticky, visibleComparisons, library.Preferences.ExcludeFromCapture);
        }

        private void ToggleReplacement()
        {
            if (replacementCapture != null && recorder != null) { recorder.Stop(); return; }
            if (recorder != null || shownQuestion == null) return;
            var selection = speechTranscript.Selection();
            if (selection == null) return;
            Supersede(false);
            Listen(selection);
        }

        private async void CorrectTranscript(string corrected)
        {
            if (shownQuestion == null || recorder != null || Exiting) return;
            Answer original = shownQuestion;
            Supersede();
            await AskCore(original.Source, "Reading corrected transcript…", job => Task.FromResult(corrected), revision: original);
        }

        private void RefreshControls()
        {
            workspace.RefreshStatus();
            trayListen.Text = Listening ? "Stop listening" : "Start listening";
            trayListen.Enabled = true;
            trayScreen.Enabled = !Busy && !Listening;
            tray.Text = Listening ? "Rishi · Listening" : Busy ? "Rishi · Answering" : "Rishi";
            if (Listening || Busy) timer.Start();
            else timer.Stop();
        }

        private void RefreshOverlays()
        {
            if (recorder != null && indicator.IsVisible) indicator.Update(listenTime.Elapsed, recorder.Level);
            if (request != null && sticky.IsVisible && (request.Main != null || request.Comparisons.Count == 0))
            {
                ModelReply reply = request.Main;
                sticky.Display(reply == null ? request.Stage : reply.Label, reply == null ? null : reply.Body ?? reply.Partial, true);
            }
            RenderComparisons();
        }

        public void ToggleListening()
        {
            if (Exiting) return;
            if (recorder != null) { recorder.Stop(); return; }
            Supersede(false);
            shownQuestion = null;
            Listen();
        }

        private async void Listen(TranscriptSelection selection = null)
        {
            if (!SpeechEngineReady) { ShowMessage("Voice setup", "Install the selected speech model in Settings > Voice models (or choose an installed one). Then tap Left Alt again."); return; }
            var settings = library.Preferences.Snapshot();
            var correction = selection == null ? null : shownQuestion;
            replacementCapture = selection;
            if (selection != null) settings.MicrophoneOnly = true;
            var recognizer = settings.Engine() == "Sherpa-ONNX" ? GetSherpa() : null;
            var session = new ListeningSession(library, settings, recognizer);
            recorder = session;
            int capture = ++captureGeneration;
            ClearComparisons();
            int transcriptPending = 0;
            session.PartialChanged += () =>
            {
                if (Interlocked.Exchange(ref transcriptPending, 1) != 0) return;
                dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
                {
                    Interlocked.Exchange(ref transcriptPending, 0);
                    if (recorder == session && liveTranscript.IsVisible) liveTranscript.Update(session.Partial);
                }));
            };
            Exception failure = null;
            try
            {
                if (selection == null) sticky.Hide();
                RefreshControls();
                bool ready = (await session.Started).All(value => value);
                if (ready && !Exiting && !session.Stopped.IsCompleted)
                {
                    listenTime.Restart();
                    indicator.Update(TimeSpan.Zero, 0);
                    indicator.Open(settings.ExcludeFromCapture);
                    if (session.StreamsTranscript && selection == null)
                    {
                        liveTranscript.Update(session.Partial);
                        liveTranscript.Open(indicator, settings.ExcludeFromCapture);
                    }
                }
                await session.Stopped;
                if (!Exiting)
                {
                    if (!session.HasAudio)
                    {
                        await session.ReleaseSpeechAsync();
                        FinishListening();
                        if (selection == null)
                            ShowMessage("No audio captured", "Check Audio source and the selected Windows input or output in Settings. Start speaking when the Listening indicator appears.");
                        else speechTranscript.Report("No clear replacement. Select the text and try again.");
                    }
                    else
                    {
                        FinishListening();
                        if (correction == null)
                            await AskCore(session.SourceName, "Transcribing locally…", job => TranscribeAndRelease(session, job.Token));
                        else
                            await AskCore(correction.Source, "Transcribing replacement…", async job =>
                            {
                                string replacement = await TranscribeAndRelease(session, job.Token);
                                return selection.Replace(replacement);
                            }, revision: correction);
                    }
                }
            }
            catch (Exception error) { failure = error; }
            await session.ReleaseSpeechAsync();
            if (session.UsesNemotron && recorder == null && !Exiting && !sherpaIdle.IsEnabled) sherpaIdle.Start();
            if (recorder == session) recorder = null;
            session.Dispose();
            if (failure != null && capture == captureGeneration && recorder == null && request == null && !Exiting)
            {
                FinishListening();
                if (correction != null)
                    speechTranscript.Report("Replacement failed. Select the text and try again.");
                else ShowMessage("Listening stopped", failure.Message);
            }
        }

        private static async Task<string> TranscribeAndRelease(ListeningSession session, CancellationToken token)
        {
            string transcript = null;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo failure = null;
            try { transcript = await session.Transcribe(token).ConfigureAwait(false); }
            catch (Exception error) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error); }
            await session.ReleaseSpeechAsync().ConfigureAwait(false);
            if (failure != null) failure.Throw();
            if (string.IsNullOrWhiteSpace(transcript)) throw new InvalidOperationException("No clear speech was detected. Capture the spoken question and try again.");
            return transcript;
        }

        private void FinishListening()
        {
            recorder = null;
            replacementCapture = null;
            listenTime.Stop();
            indicator.Hide();
            RefreshControls();
        }

        public async void Ask(string question)
        {
            if (Busy || Listening || Exiting) return;
            Supersede();
            shownQuestion = null;
            await AskCore("Typed", "Preparing an answer…", job => Task.FromResult(question));
        }

        public async void CaptureScreen()
        {
            if (Busy || Listening || Exiting) return;
            Supersede();
            shownQuestion = null;
            Rectangle rectangle = ScreenCapture.Target();
            string path = Path.Combine(library.Scratch, Guid.NewGuid().ToString("N") + ".jpg");
            sticky.Hide();
            workspace.Hide();
            try
            {
                await AskCore("Screenshot", "Reading the screen…", async job =>
                {
                    await Task.Run(() => ScreenCapture.Save(rectangle, path), job.Token);
                    if (Current(job) && !job.UserCanceled) sticky.Open();
                    return await ScreenCapture.ReadText(path, library.Work, job.Token);
                }, path);
            }
            finally { Cli.TryDelete(path); }
        }

        private bool Current(Request job) { return !Exiting && request == job; }

        private async Task AskCore(string source, string stage, Func<Request, Task<string>> prepare, string screenshot = null, Answer revision = null)
        {
            {
                var job = new Request(stage);
                var settings = library.Preferences.Snapshot();
                Note[] notes = library.Notes.ToArray();
                QuestionSession session = revision == null ? library.ActiveSession :
                    library.Sessions.FirstOrDefault(item => item.Id == revision.SessionId) ?? library.ActiveSession;
                bool spoken = Providers.IsAudioSource(source);
                bool reserveTranscript = spoken && revision == null;
                string id = revision == null ? Guid.NewGuid().ToString("N") : revision.Id;
                Answer earlier = library.Answers.FirstOrDefault(item => item.Id == id);
                request = job;
                try
                {
                    Exception failure = null;
                    try
                    {
                        if (revision == null) speechTranscript.Hide();
                        sticky.Display(stage, null, true);
                        if (screenshot == null) sticky.Open(reserveTranscript ? SpeechTranscriptWindow.Space : 0);
                        RefreshControls();
                        string question = await prepare(job);
                        if (!Current(job)) return;
                        if (spoken && revision == null) question = RoboticsVocabulary.Normalize(question);
                        if (spoken)
                        {
                            shownQuestion = new Answer { Id = id, Source = source, Question = question,
                                SessionId = session.Id, Created = revision == null ? DateTime.UtcNow : revision.Created };
                            speechTranscript.Open(sticky, question, library.Preferences.ExcludeFromCapture);
                        }
                        job.Token.ThrowIfCancellationRequested();
                        string local = NotesInventory(question, notes);
                        ModelReply main = null;
                        if (local == null)
                        {
                            string ignore = earlier == null ? "" : earlier.Question;
                            string history = Library.QuestionContext(session, question, ignore);
                            string priorAnswers = settings.IncludeAnswersInContext ? library.AnswerContext(session, question, id) : "";
                            var sources = await Task.Run(() =>
                            {
                                string presentation = Library.PresentationContext(notes, question, history);
                                return new { Text = presentation ?? Library.Context(notes, question, history), Presentation = presentation != null };
                            }, job.Token);
                            if (!Current(job)) return;
                            main = await AnswerWithRoutes(job, settings, source, question, sources.Text, sources.Presentation ? "" : history,
                                sources.Presentation ? "" : priorAnswers, screenshot, notes);
                            if (!Current(job)) return;
                        }
                        string body = local ?? main.Body;
                        var answer = new Answer { Id = id, Created = revision == null ? DateTime.UtcNow : revision.Created, Source = source,
                            Question = source == "Screenshot" ? "Question from screenshot" : question, Body = body,
                            SessionId = session.Id, Provider = local != null ? "Rishi" : main.Route.Provider,
                            Model = local != null ? "Relevant documents" : main.Label };
                        job.Token.ThrowIfCancellationRequested();

                        if (spoken) shownQuestion = answer;
                        sticky.Display(Subtitle(answer), answer.Body, false);
                        if (earlier == null) library.RememberQuestion(session, question);
                        else library.ReviseQuestion(session, earlier.Question, question);
                        library.Add(answer);
                        workspace.NewAnswer(answer);

                        if (job.Comparisons.Count > 0)
                        {
                            await Task.WhenAll(job.Comparisons.Select(reply => reply.Running));
                            if (!Current(job) || job.Token.IsCancellationRequested) return;
                            answer.Comparisons = job.Comparisons.Where(reply => !reply.MovedToMain && reply.Body != null)
                                .Select(reply => new AnswerVariant { ModelLabel = reply.Label, Body = reply.Body }).ToArray();
                            library.Add(answer);
                            sticky.Display(Subtitle(answer), answer.Body, false);
                            RenderComparisons();
                        }
                    }
                    catch (Exception error) { failure = error; }
                    if (failure != null)
                    {
                        if (!Current(job)) return;
                        if (job.Token.IsCancellationRequested)
                            sticky.Display(job.UserCanceled ? "Answer canceled" : "Answer timed out", null, false);
                        else
                        {
                            sticky.Display("Could not complete this answer", failure.Message, false);
                            if (screenshot != null && !File.Exists(screenshot)) sticky.Open();
                            if (job.Comparisons.Count > 0)
                            {
                                job.Main = null;
                                await Task.WhenAll(job.Comparisons.Select(reply => reply.Running));
                                if (!Current(job) || job.Token.IsCancellationRequested) return;
                                sticky.Display("Could not complete this answer", failure.Message, false);
                                RenderComparisons();
                            }
                        }
                    }
                }
                finally
                {
                    if (job.Comparisons.Count > 0)
                    {
                        if (!Current(job) || job.Token.IsCancellationRequested) job.Cancel();
                        DisposeAfterComparisons(job);
                    }
                    else job.Dispose();
                    if (request == job)
                    {
                        request = null;
                        if (!Exiting) RefreshControls();
                    }
                }
            }
        }

        private static void DisposeAfterComparisons(Request job)
        {
            Task.WhenAll(job.Comparisons.Select(reply => reply.Running)).ContinueWith(ignored => job.Dispose(), TaskScheduler.Default);
        }

        private async Task<ModelReply> AnswerWithRoutes(Request job, Settings settings, string source, string question,
            string context, string history, string priorAnswers, string screenshot, Note[] notes)
        {
            var primary = AnswerRoutes.Primary(settings);
            if (string.IsNullOrWhiteSpace(primary.Model))
                throw new InvalidOperationException("Choose a tested model in Settings under Answering models.");
            var chain = AnswerRoutes.Chain(settings, primary);
            var started = new Dictionary<string, ModelReply>();
            var references = new Lazy<Task<DocumentImage[]>>(() => notes.Any(note => note.IsImage || note.PdfPages != null)
                ? Task.Run(() => library.ReferenceImages(notes, question, context, job.Token), job.Token)
                : Task.FromResult(new DocumentImage[0]));
            Func<AnswerRoute, ModelReply> start = route =>
            {
                var reply = new ModelReply(route, AnswerRoutes.Label(settings, route));
                started.Add(route.Key, reply);
                reply.Running = RunReply(job, settings, reply, source, question, context, history, priorAnswers, screenshot, references);
                return reply;
            };

            job.Main = start(primary);
            if (settings.MultipleReplies)
            {
                foreach (AnswerRoute route in chain.Where(item => item.Compare).Take(AnswerRoutes.MaxComparisons))
                    job.Comparisons.Add(start(route));
                visibleComparisons = job.Comparisons;
                RenderComparisons();
            }

            foreach (AnswerRoute route in new[] { primary }.Concat(chain))
            {
                job.Token.ThrowIfCancellationRequested();
                if (!Current(job)) throw new OperationCanceledException();
                ModelReply reply;
                bool reuse = settings.MultipleReplies && started.TryGetValue(route.Key, out reply);
                if (route.Key == primary.Key) reply = job.Main;
                else if (!reuse) reply = start(route);
                else
                {
                    reply = started[route.Key];
                    reply.MovedToMain = true;
                    RenderComparisons();
                }
                job.Main = reply;
                sticky.Display(reply.Label, reply.Body ?? reply.Partial, true);
                await reply.Running;
                if (reply.Body != null) return reply;
                job.Token.ThrowIfCancellationRequested();
                if (reply.Error == null) throw new InvalidOperationException("The model did not return an answer.");
                if (!ApiProvider.IsLimited(reply.Error) && (ApiProvider.IsApi(route.Provider) ||
                    !System.Text.RegularExpressions.Regex.IsMatch(reply.Error.Message, "rate limit|usage limit|quota|credit balance", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                    throw reply.Error;
            }
            throw new InvalidOperationException("The configured models reached their usage limits.");
        }

        private Task RunReply(Request job, Settings settings, ModelReply reply, string source, string question,
            string context, string history, string priorAnswers, string screenshot, Lazy<Task<DocumentImage[]>> references)
        {
            return Task.Run(async () =>
            {
                try
                {
                    job.Token.ThrowIfCancellationRequested();
                    var selected = AnswerRoutes.Resolve(settings, reply.Route);
                    bool web = selected.Search && (!ApiProvider.IsApi(selected.Provider) || ApiProvider.SupportsWebSearch(selected.Provider));
                    var images = ApiProvider.CanTryReferenceImages(selected) && ModelTesting.CanUseVision(settings, reply.Route) ? await references.Value.ConfigureAwait(false) : null;
                    string prompt = Providers.Prompt(question, source, context, web, history, priorAnswers);
                    reply.Body = await Providers.Answer(selected, prompt, screenshot, library.Work, text =>
                    {
                        bool first = reply.Partial == null;
                        reply.Partial = text;
                        if (first)
                            dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                            {
                                if (Current(job) && job.Main == reply && sticky.IsVisible) sticky.Display(reply.Label, reply.Partial, true);
                            }));
                    }, job.Token, images == null || images.Length == 0 ? null : images).ConfigureAwait(false);
                }
                catch (Exception error) { reply.Error = error; }
            });
        }

        internal static string NotesInventory(string question, Note[] notes)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(question.Trim(),
                @"^(?:microphone:\s*|pc audio:\s*)?(?:(?:what|which) (?:documents|files|pdfs|notes) (?:(?:can (?:you|i)|you can|are) )?(?:refer(?:\s+(?:to|from))?|use|loaded|available|imported)(?: (?:right now|now|here))?|list (?:the |my )?(?:imported |available |loaded )?(?:documents|files|pdfs|notes))[?.!]*$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return null;
            return notes.Length == 0 ? "There are no files in Relevant documents." :
                "I can refer to these imported files:\n\n" + string.Join("\n", notes.Select(note => "- " + note.Name));
        }

        private static string Subtitle(Answer answer) { return answer.Source + " · " + (answer.Model != null && answer.Model.Contains(" · ") ? answer.Model : answer.Provider + " · " + answer.Model); }

        public void OpenAnswer(Answer answer)
        {
            if (Busy) { sticky.Open(); return; }
            Supersede();
            shownQuestion = answer;
            speechTranscript.Hide();
            sticky.Display(Subtitle(answer), answer.Body, false);
            bool spoken = Providers.IsAudioSource(answer.Source) && !string.IsNullOrWhiteSpace(answer.Question);
            sticky.Open(spoken ? SpeechTranscriptWindow.Space : 0);
            if (spoken) speechTranscript.Open(sticky, answer.Question, library.Preferences.ExcludeFromCapture);
            visibleComparisons = (answer.Comparisons ?? new AnswerVariant[0]).Select(item =>
                new ModelReply(null, item.ModelLabel) { Body = item.Body }).ToArray();
            RenderComparisons();
        }

        private void ShowMessage(string title, string message)
        {
            sticky.Display(title, message, false);
            sticky.Open();
        }

        private void CancelAnswer() { if (request != null) request.Cancel(); }

        internal async void Quit()
        {
            if (Exiting) return;
            Exiting = true;
            CancelAnswer();
            if (recorder != null) recorder.Stop();
            sticky.Hide();
            indicator.Hide();
            workspace.Hide();
            var stopwatch = Stopwatch.StartNew();
            while ((request != null || recorder != null) && stopwatch.ElapsedMilliseconds < 3000)
                await Task.Delay(45);
            Application.Current.Shutdown();
        }

        public void Dispose()
        {
            ReleaseSherpa();
            Providers.ResetCodexConnection();
            WhisperWorker.Stop();
            Parakeet.Stop();
            timer.Stop();
            keys.Dispose();
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose();
            trayIcon.Dispose();
        }
    }
}
