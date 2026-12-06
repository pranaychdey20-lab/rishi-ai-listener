using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Media = System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;

namespace Margin
{
    internal static class WindowsUiCheck
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Bounds bounds);
        [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);

        [STAThread]
        public static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, lookup) =>
            {
                string candidate = Path.Combine(args[1], new AssemblyName(lookup.Name).Name + ".dll");
                return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
            };
            string folder = args[0];
            try { Check(folder); File.WriteAllText(Path.Combine(folder, "result.txt"), "PASS"); return 0; }
            catch (Exception error) { File.WriteAllText(Path.Combine(folder, "result.txt"), error.ToString()); return 1; }
        }

        private static void Check(string folder)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using (Stream theme = Assembly.GetExecutingAssembly().GetManifestResourceStream("Margin.Theme.xaml"))
                app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(theme));
            Appearance.Apply("dark");
            Require(ApiProvider.IsApi("Groq API"), "Groq must use the API answer flow.");
            try
            {
                ApiProvider.Models("OpenAI API", "gsk_test_only", System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                throw new Exception("A Groq key was accepted by the OpenAI flow.");
            }
            catch (InvalidOperationException error)
            {
                Require(error.Message.Contains("Select Groq API"), "The wrong provider must be reported before sending the request.");
            }
            var notes = new[] {
                new Note { Name = "Kinematics.pdf", Text = string.Concat(Enumerable.Repeat("Robot kinematics maps joint angles to end-effector position. ", 140)) },
                new Note { Name = "Worked equations.md", Text = "Kinematics also uses the law of cosines to relate the links." },
                new Note { Name = "Coordinate frames.txt", Text = "Kinematics needs a fixed coordinate frame and consistent units." },
                new Note { Name = "Music.pdf", Text = "A concert can be recorded in stereo." }
            };
            string coverage = Library.Context(notes, "Explain robot kinematics from the documents");
            Require(coverage.Contains("Kinematics.pdf") && coverage.Contains("Worked equations.md") &&
                coverage.Contains("Coordinate frames.txt") && !coverage.Contains("Music.pdf") && coverage.Length <= 6500,
                "Relevant excerpts must cover several documents within the context budget.");
            Require(Library.Context(notes, "Calculate compound interest on 2400 at 7 percent").Length == 0,
                "An unrelated document must not be sent for a new calculation.");
            var formulaNote = new Note { Name = "Robot maths.pdf",
                Text = "Module 2: Kinematics\nTopic: Dynamics\nSubtopic: Kinetic energy\n" +
                    string.Concat(Enumerable.Repeat("Joint mechanics and frame definitions. ", 60)) +
                    "\nPage 12\n" + string.Concat(Enumerable.Repeat("Mass and velocity definitions. ", 23)) + "\nKinetic energy formula: E = 0.5 m v squared." };
            string formulaContext = Library.Context(new[] { formulaNote }, "Use the kinetic energy formula");
            Require(formulaContext.Contains("[Robot maths.pdf · page 12 · Module 2: Kinematics › Topic: Dynamics › Subtopic: Kinetic energy]"),
                "A formula found later in a document needs its visible module, topic, subtopic, and page.");
            var lecturePages = new[] {
                new PdfReferencePage { Number = 2, Text = "LECTURE ROADMAP\n3. Lecture 45 — Solving undamped free vibration" },
                new PdfReferencePage { Number = 7, Text = "Old feedback example.\n3. LECTURE 45 — SOLVING UNDAMPED FREE VIBRATION (14:01)\nRemove applied force and damping." },
                new PdfReferencePage { Number = 8, Text = "Divide the remaining equation by mass and try an exponential." },
                new PdfReferencePage { Number = 9, Visual = true, Text = "Use Euler's formula on the two imaginary roots.\nFIG 1 · 03:34 — Board derivation." },
                new PdfReferencePage { Number = 10, Text = "The final solution is the sum of a sine and a cosine.\n4. LECTURE 45 — READING AMPLITUDE AND PHASE (17:56)\nStart of the next section." },
                new PdfReferencePage { Number = 148, Text = "Undamped free vibration eigenproblem for many coordinates." }
            };
            var lecture = new Note { Name = "Robotics.pdf", PdfPages = lecturePages,
                Text = string.Join("\n", lecturePages.Select(page => page.Text)) };
            string lectureContext = Library.Context(new[] { lecture }, "Tell me about solving undamped free vibration and the methods.");
            Require(lectureContext.Contains("pages 7–10") && lectureContext.Contains("try an exponential") &&
                lectureContext.Contains("Euler's formula") && lectureContext.Contains("sum of a sine and a cosine") &&
                !lectureContext.Contains("Old feedback example") && !lectureContext.Contains("Start of the next section") &&
                !lectureContext.Contains("eigenproblem") && !lectureContext.Contains("LECTURE ROADMAP"),
                "A matched lecture topic must use its full section without pulling in the roadmap or neighboring sections.");
            var deck = new Note { Name = "Example_Presentation.pdf", PdfPages = Enumerable.Range(1, 17)
                .Select(i => new PdfReferencePage { Number = i, Text = "Actual topic " + i }).ToArray() };
            var prep = new Note { Name = "Example_PrepNote.docx",
                Text = "Example project. Deck has 17 slides.\nA. Two-minute talk\n[Slide 1] Start the talk.\n[Slide 17] Close the talk.\nB. Slide-by-slide notes" };
            var stale = new Note { Name = "Example_Speaking_Script.docx",
                Text = "Example deck has 15 slides.\nA. Two-minute talk\n[Slide 1] Wrong version.\n[Slide 15] End.\nB. Other notes" };
            var references = new[] { deck, stale, prep };
            string overview = Library.PresentationContext(references, "Write the presentation script in a brief way, then the slides available there.", "Undamped free vibration");
            Require(overview.Contains("17 slides") && Enumerable.Range(1, 17).All(i => overview.Contains("Slide " + i + ": Actual topic " + i)) &&
                overview.Contains("Close the talk.") && !overview.Contains("Wrong version") && !overview.Contains("Undamped"),
                "A whole-deck question must cover every real slide and use only the matching speaking notes.");
            string single = Library.PresentationContext(references, "What is on slide 15?", "");
            Require(single.Contains("Slide 15: Actual topic 15") && !single.Contains("Slide 14:") &&
                Library.PresentationContext(references, "How does the spring oscillate?", "") == null,
                "A single-slide lookup or unrelated question must not include the whole deck.");
            var notesOnly = new Settings { AnswerPrompt = "Use only my notes." };
            string guidance = Providers.AnswerInstructions(notesOnly);
            Require(guidance.Contains("even if the notes lack a worked example") &&
                guidance.Contains("[filename · module › topic › subtopic]") &&
                guidance.Contains("formula, substitutions, calculation steps, and final result") && guidance.Contains("Use only my notes."),
                "The problem-solving guidance must accompany the user's saved answer preferences.");
            var taps = new TapTracker();
            Require(taps.Key(164, true, 10) == null && taps.Key(164, false, 45) == RishiShortcuts.Defaults()["listen"],
                "Left Alt must toggle listening on release.");
            Require(taps.Key(164, true, 80) == null && taps.Key(160, true, 95) == null &&
                taps.Key(160, false, 115) == null && taps.Key(164, false, 130) == RishiShortcuts.Defaults()["replace"],
                "Alt+Shift must emit only the voice-edit gesture.");
            var selection = new TranscriptSelection { Original = "It was past, right?", Start = 7, Length = 4 };
            Require(selection.Replace("last.") == "It was last, right?", "Voice editing must replace only the selected text.");
            var one = new AnswerRoute { AccountId = "one", Provider = "Groq API", Model = "example" };
            var two = new AnswerRoute { AccountId = "two", Provider = "Groq API", Model = "example", Compare = true };
            var three = new AnswerRoute { AccountId = "one", Provider = "Groq API", Model = "other" };
            var routing = new Settings { FallbackRoutes = new[] { one.Snapshot(), two, two.Snapshot(), three }.ToList() };
            Require(AnswerRoutes.Chain(routing, one).Length == 0, "Untested API fallbacks must stay out of the request chain.");
            ModelTesting.Record(routing, two, false, true);
            ModelTesting.Record(routing, three, false, true);
            Require(AnswerRoutes.Chain(routing, one).SequenceEqual(new[] { two, three }),
                "Fallbacks must preserve order, distinguish accounts, and skip duplicate routes.");
            var library = new Library(Path.Combine(folder, "fixture", Guid.NewGuid().ToString("N")));
            var sessionFixture = Path.Combine(folder, "session-fixture", Guid.NewGuid().ToString("N"));
            var history = new Library(sessionFixture);
            var first = history.ActiveSession;
            history.RememberQuestion(first, "What is a robot?");
            Require(Library.QuestionContext(history.ActiveSession, "What are its components?").Contains("What is a robot?"),
                "Follow-up did not receive the prior question.");
            var prior = new Answer { Id = Guid.NewGuid().ToString("N"), SessionId = first.Id,
                Question = "What is a robot?", Body = "Saved response" };
            history.Add(prior);
            Require(!history.Preferences.IncludeAnswersInContext, "Previous answers must be opt-in.");
            var questions = Library.QuestionContext(history.ActiveSession, "What are its components?");
            var excerpts = history.AnswerContext(history.ActiveSession, "What are its components?");
            Require(excerpts.Contains("Saved response"), "The optional answer context did not include this session's answer.");
            Require(!Providers.Prompt("What are its components?", "Typed", "", false, questions).Contains("Saved response")
                && Providers.Prompt("What are its components?", "Typed", "", false, questions, excerpts).Contains("Saved response"),
                "The answer context toggle must control what goes into a provider prompt.");
            history.NewSession();
            Require(history.AnswerContext(history.ActiveSession, "What are its components?").Length == 0,
                "A new session saw an answer from another session.");
            Require(Library.QuestionContext(history.ActiveSession, "What are its components?").Length == 0,
                "A new session saw the previous session's questions.");
            history.SelectSession(first.Id);
            Require(new Library(sessionFixture).ActiveSession.Questions.Count == 1, "Session questions did not survive reload.");
            var another = history.Sessions.Single(session => session.Id != first.Id);
            history.DeleteSession(first.Id);
            var afterDelete = new Library(sessionFixture);
            Require(afterDelete.ActiveSession.Id == another.Id && afterDelete.Answers.Count == 0 &&
                !File.Exists(Path.Combine(sessionFixture, "answers", prior.Id + ".json")),
                "Deleting the active session failed to remove its history or select the remaining session.");
            afterDelete.DeleteSession(another.Id);
            Require(new Library(sessionFixture).Sessions.Length == 1 && afterDelete.ActiveSession.Questions.Count == 0,
                "Deleting the final session must create a fresh session.");
            Require(File.ReadAllText(Path.Combine(sessionFixture, "question-sessions.json")).IndexOf("\"Body\"") < 0,
                "An answer field was saved in the session context.");
            var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
            var backdrop = new Window { WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false, Topmost = true,
                ResizeMode = ResizeMode.NoResize, Background = new Media.SolidColorBrush(Media.Color.FromRgb(18, 106, 125)) };
            new WindowInteropHelper(backdrop).EnsureHandle();
            Rect work = View.WorkArea(backdrop);
            backdrop.Left = work.Left;
            backdrop.Top = work.Top;
            backdrop.Width = work.Width;
            backdrop.Height = work.Height;
            backdrop.Show();
            using (var desktop = new Desktop(library))
            {
                var workspace = (Workspace)typeof(Desktop).GetField("workspace", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(desktop);
                var listener = (ListeningWindow)typeof(Desktop).GetField("indicator", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(desktop);
                var transcript = (LiveTranscriptWindow)typeof(Desktop).GetField("liveTranscript", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(desktop);
                var sticky = (StickyWindow)typeof(Desktop).GetField("sticky", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(desktop);
                workspace.Topmost = true;
                workspace.Show();
                Pump();
                VerifyProtection(workspace);
                workspace.Hide();
                listener.Update(TimeSpan.FromSeconds(14), .46);
                listener.Open(true);
                transcript.Update("Can you help me plan a weekend trip to Japan?");
                transcript.Open(listener, true);
                Pump();
                VerifyProtection(listener);
                VerifyProtection(transcript);
                Bounds bounds, transcriptBounds;
                Require(GetWindowRect(new WindowInteropHelper(listener).Handle, out bounds), "Cannot read listener bounds.");
                Require(GetWindowRect(new WindowInteropHelper(transcript).Handle, out transcriptBounds), "Cannot read transcript bounds.");
                var capsule = (FrameworkElement)listener.Content;
                Require(capsule.ActualWidth >= capsule.ActualHeight * 6, "The listener lost its wide capsule proportions.");
                double scale = (bounds.Right - bounds.Left) / listener.ActualWidth;
                int left = (int)(capsule.Margin.Left * scale), top = (int)(capsule.Margin.Top * scale);
                int cornerX = left + (int)(capsule.ActualHeight * scale / 5), sampleY = top + (int)(capsule.ActualHeight * scale / 15);
                var panel = (FrameworkElement)transcript.Content;
                int panelBottom = transcriptBounds.Bottom - (int)(panel.Margin.Bottom * scale);
                Require(panelBottom < bounds.Top + top, "The transcript must sit above the listener with a visible gap.");
                Require(Math.Abs((bounds.Left + bounds.Right) - (transcriptBounds.Left + transcriptBounds.Right)) <= 4, "The transcript is not centered over the listener.");
                Require(Math.Abs((bounds.Left + bounds.Right) - (area.Left + area.Right)) <= 4, "Listener is not horizontally centered.");
                Require(bounds.Bottom < area.Bottom && area.Bottom - bounds.Bottom < 40, "Listener is not just above the work-area edge.");
                using (Bitmap protectedCapture = Capture(bounds))
                {
                    Color pixel = protectedCapture.GetPixel(protectedCapture.Width / 2, protectedCapture.Height / 2);
                    Require(pixel.B > pixel.R + 55, "The Windows screen capture included the listener.");
                }
                using (Bitmap protectedCapture = Capture(transcriptBounds))
                {
                    Color pixel = protectedCapture.GetPixel(protectedCapture.Width / 2, protectedCapture.Height / 2);
                    Require(pixel.B > pixel.R + 55, "The Windows screen capture included the live transcript.");
                }

                library.Preferences.ExcludeFromCapture = false;
                desktop.RefreshCapturePreference();
                Pump();
                using (Bitmap dark = Capture(bounds))
                {
                    Color corner = dark.GetPixel(cornerX, sampleY), center = dark.GetPixel(dark.Width / 4, sampleY);
                    Require(corner.B > corner.R + 24, "The outer listener corner is square.");
                    Require(center.R >= center.B, "The dark listener did not render.");
                    dark.Save(Path.Combine(folder, "listener-dark.png"));
                }
                using (Bitmap pair = Capture(new Bounds { Left = bounds.Left, Top = transcriptBounds.Top, Right = bounds.Right, Bottom = bounds.Bottom }))
                    pair.Save(Path.Combine(folder, "listener-and-transcript-dark.png"));
                Appearance.Apply("light");
                workspace.Navigate("Settings");
                Pump();
                using (Bitmap light = Capture(bounds))
                {
                    Require(light.GetPixel(light.Width / 4, sampleY).R > 160, "The visible listener did not switch to light.");
                    light.Save(Path.Combine(folder, "listener-light.png"));
                }
                workspace.Navigate("Listen");
                listener.Hide();
                Require(!transcript.IsVisible, "The transcript remained open after listening ended.");
                workspace.Show();
                Pump();
                SaveWorkspace(workspace, folder, true);
                Appearance.Apply("dark");
                Pump();
                SaveWorkspace(workspace, folder, false);
                var current = library.ActiveSession;
                library.Add(new Answer { Id = Guid.NewGuid().ToString("N"), SessionId = current.Id,
                    Source = "Typed", Question = "Visible answer", Body = "Visible response", Created = DateTime.UtcNow });
                library.NewSession();
                workspace.Navigate("Answers");
                Pump();
                var picker = Find<ComboBox>(workspace);
                var toggle = Find<CheckBox>(workspace);
                Require(picker != null && AutomationProperties.GetName(picker) == "Answer session" &&
                    toggle != null && toggle.IsChecked == false, "The session picker and answer context toggle must be in Answers.");
                var chosen = typeof(Workspace).GetField("selectedAnswer", BindingFlags.Instance | BindingFlags.NonPublic);
                Require(chosen.GetValue(workspace) == null, "An empty session showed an answer from another session.");
                picker.SelectedIndex = 0;
                Pump();
                Require(library.ActiveSession.Id == current.Id && ((Answer)chosen.GetValue(workspace)).Question == "Visible answer",
                    "Selecting a session did not show the matching answer.");
                toggle = Find<CheckBox>(workspace);
                toggle.IsChecked = true;
                Require(new Library(library.Root).Preferences.IncludeAnswersInContext, "The answer context toggle was not saved.");
                workspace.Hide();
                library.Preferences.ExcludeFromCapture = true;
                desktop.RefreshCapturePreference();
                sticky.Display("Typed · Demo", "| Operation | Result |\n|---|---|\n| Add | Same |\n\n$$\n\\begin{bmatrix}1&2\\\\3&4\\end{bmatrix}\n$$", false);
                sticky.Open();
                Pump();
                VerifyProtection(sticky);
                var finalTranscript = (SpeechTranscriptWindow)typeof(Desktop).GetField("speechTranscript", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(desktop);
                sticky.Open(SpeechTranscriptWindow.Space);
                finalTranscript.Open(sticky, "How does a robot use direct kinematics?", true);
                Pump();
                VerifyProtection(finalTranscript);
                Require(finalTranscript.Top + finalTranscript.Height < sticky.Top, "The speech transcript must sit above the answer.");
                finalTranscript.Hide();
                var renderer = Find<WebView2CompositionControl>(sticky);
                for (int attempt = 0; attempt < 40 && (renderer == null || renderer.CoreWebView2 == null); attempt++)
                {
                    Pump();
                    renderer = Find<WebView2CompositionControl>(sticky);
                }
                Require(renderer != null && renderer.CoreWebView2 != null, "The rich answer renderer did not start.");
                Appearance.Apply("light");
                Pump();
                var query = renderer.CoreWebView2.ExecuteScriptAsync("[document.documentElement.dataset.theme,document.querySelectorAll('table').length,document.querySelectorAll('.katex-display').length]");
                for (int attempt = 0; attempt < 20 && !query.IsCompleted; attempt++) Pump();
                Require(query.IsCompleted && query.Result == "[\"light\",1,1]", "Light mode, tables, or matrix rendering is missing.");
                Bounds answerBounds;
                Require(GetWindowRect(new WindowInteropHelper(sticky).Handle, out answerBounds), "Cannot read the answer window bounds.");
                library.Preferences.ExcludeFromCapture = false;
                desktop.RefreshCapturePreference();
                Pump();
                Require(!sticky.IsVisible, "The answer overlay stayed on the desktop after changing capture mode.");
                using (Bitmap desktopAfterToggle = Capture(answerBounds))
                {
                    Color pixel = desktopAfterToggle.GetPixel(desktopAfterToggle.Width / 2, desktopAfterToggle.Height / 2);
                    Require(pixel.B > pixel.R + 55, "An answer-sized rectangle remained after changing capture mode.");
                }
                sticky.Open();
                Pump();
                uint affinity;
                Require(GetWindowDisplayAffinity(new WindowInteropHelper(sticky).Handle, out affinity) && affinity == 0,
                    "The reopened answer ignored the new capture setting.");
                library.Preferences.ExcludeFromCapture = true;
                desktop.RefreshCapturePreference();
                sticky.Open();
                Pump();
                VerifyProtection(sticky);
            }
            backdrop.Close();
            app.Shutdown();
        }

        private static Bitmap Capture(Bounds bounds)
        {
            var image = new Bitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
            using (Graphics graphics = Graphics.FromImage(image))
                graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, image.Size);
            return image;
        }

        private static void SaveWorkspace(Window view, string folder, bool light)
        {
            Bounds bounds;
            Require(GetWindowRect(new WindowInteropHelper(view).Handle, out bounds), "Cannot read workspace bounds.");
            using (Bitmap image = Capture(bounds))
            {
                var pixel = image.GetPixel(image.Width * 4 / 5, image.Height * 9 / 10);
                Require(pixel.R >= pixel.B && (light ? pixel.R > 220 : pixel.R < 70), "The workspace palette did not render.");
                image.Save(Path.Combine(folder, "workspace-" + (light ? "light" : "dark") + ".png"));
            }
        }

        private static T Find<T>(DependencyObject current) where T : DependencyObject
        {
            if (current is T) return (T)current;
            for (int index = 0; index < Media.VisualTreeHelper.GetChildrenCount(current); index++)
            {
                T item = Find<T>(Media.VisualTreeHelper.GetChild(current, index));
                if (item != null) return item;
            }
            return null;
        }

        private static void VerifyProtection(Window view)
        {
            uint affinity;
            Require(view.IsVisible && GetWindowDisplayAffinity(new WindowInteropHelper(view).Handle, out affinity) && affinity == 0x11,
                "Windows did not confirm capture exclusion for " + view.Title + ".");
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            timer.Tick += (sender, args) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
            Native.DwmFlush();
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
