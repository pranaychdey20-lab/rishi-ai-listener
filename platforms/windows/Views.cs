using System;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Forms = System.Windows.Forms;

namespace Margin
{
    internal static class View
    {
        public static Brush Color(string key) { return (Brush)Application.Current.Resources[key]; }

        public static T Paint<T>(T element, DependencyProperty property, string key) where T : FrameworkElement
        {
            element.SetResourceReference(property, key);
            return element;
        }

        public static TextBlock Text(string value, double size = 14, string color = "Ink", bool strong = false)
        {
            return Paint(new TextBlock { Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap,
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal }, TextBlock.ForegroundProperty, color);
        }

        public static Button Button(string label, Action click, string style = "Action")
        {
            var button = new Button { Content = label, Style = (Style)Application.Current.Resources[style] };
            button.Click += (sender, args) => click();
            return button;
        }

        public static Button Close(Action click, string name = "Hide window")
        {
            var button = Button("×", click, "Quiet");
            button.FontSize = 21;
            button.Width = 34;
            button.ToolTip = name;
            AutomationProperties.SetName(button, name);
            return button;
        }

        public static Border Card(UIElement child, string background = "Surface", Thickness? padding = null, double radius = 12)
        {
            var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(radius),
                Padding = padding ?? new Thickness(16), Child = child, SnapsToDevicePixels = true };
            Paint(frame, Border.BorderBrushProperty, "Edge");
            return Paint(frame, Border.BackgroundProperty, background);
        }

        public static void Pad(FrameworkElement item, double top) { item.Margin = new Thickness(0, top, 0, 0); }
        public static Grid Layout(params GridLength[] rows)
        {
            var grid = new Grid();
            foreach (GridLength length in rows) grid.RowDefinitions.Add(new RowDefinition { Height = length });
            return grid;
        }

        public static void Put(Grid grid, UIElement element, int row = 0, int column = 0)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        public static readonly GridLength Auto = GridLength.Auto;
        public static readonly GridLength Fill = new GridLength(1, GridUnitType.Star);

        public static ScrollViewer Scroll(UIElement element)
        {
            return new ScrollViewer { Content = element, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly };
        }

        public static Border Key(string combination)
        {
            var text = Text(combination, 11, "Secondary", true);
            return Card(text, "Paper", new Thickness(8, 3, 8, 4), 6);
        }

        public static void ConfigureWindow(Window window, bool resize, string edge = "Edge", bool glass = true)
        {
            window.ShowInTaskbar = false;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = resize ? ResizeMode.CanResize : ResizeMode.NoResize;
            var chrome = new WindowChrome { CaptionHeight = 0, CornerRadius = new CornerRadius(13),
                ResizeBorderThickness = new Thickness(resize ? 5 : 0), GlassFrameThickness = new Thickness(glass ? 1 : 0), UseAeroCaptionButtons = false };
            WindowChrome.SetWindowChrome(window, chrome);
            window.SourceInitialized += (sender, args) =>
            {
                var handle = new WindowInteropHelper(window).Handle;
                if (!Native.RoundFrame(handle))
                {
                    chrome.GlassFrameThickness = new Thickness(0);
                    return;
                }
                Action update = () => Native.ColorFrame(handle, ((SolidColorBrush)Color(edge)).Color);
                update();
                Appearance.Changed += update;
                window.Closed += (closed, ignored) => Appearance.Changed -= update;
            };
        }

        public static Border Frame(UIElement child, string background)
        {
            return Paint(new Border { Child = child }, Border.BackgroundProperty, background);
        }

        public static void ConfigureFloatingOverlay(Window window)
        {
            window.Topmost = true;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStyle = WindowStyle.None;
            window.ResizeMode = ResizeMode.NoResize;
            window.AllowsTransparency = true;
            window.Background = Brushes.Transparent;
            window.UseLayoutRounding = false;
        }

        public static bool PrepareFloatingOverlay(Window window, bool excludeFromCapture)
        {
            new WindowInteropHelper(window).EnsureHandle();
            return Native.ApplyCapturePreference(window, excludeFromCapture) || !excludeFromCapture;
        }

        public static void Draggable(Window window, FrameworkElement element)
        {
            element.MouseLeftButtonDown += (sender, args) =>
            {
                Point origin = args.GetPosition(window);
                if (origin.Y > 5) window.DragMove();
            };
        }

        public static Rect WorkArea(Window window)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
            var source = handle == IntPtr.Zero ? null : HwndSource.FromHwnd(handle);
            Matrix transform = source != null && source.CompositionTarget != null ? source.CompositionTarget.TransformFromDevice : Matrix.Identity;
            return new Rect(transform.Transform(new Point(area.Left, area.Top)), transform.Transform(new Point(area.Right, area.Bottom)));
        }
    }

    internal sealed class PlainAnswerView : FlowDocumentScrollViewer
    {
        private static readonly Regex InlinePattern = new Regex(@"\[([^\]\r\n]+)\]\((https?://[^\s\)]+)\)|\*\*([^*]+)\*\*|`([^`]+)`|https?://[^\s<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public PlainAnswerView()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            IsToolBarVisible = false;
            IsSelectionEnabled = true;
            Background = Brushes.Transparent;
            FocusVisualStyle = null;
            AutomationProperties.SetName(this, "Answer text");
        }

        public void Render(string markdown)
        {
            var document = new FlowDocument { PagePadding = new Thickness(0, 4, 8, 4), FontSize = 14,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                LineHeight = 22, ColumnWidth = double.PositiveInfinity };
            document.SetResourceReference(FlowDocument.ForegroundProperty, "Ink");
            bool code = false;
            foreach (string original in (markdown ?? "").Replace("\r", "").Split('\n'))
            {
                string line = original.TrimEnd();
                if (line.TrimStart().StartsWith("```")) { code = !code; continue; }
                if (line.Length == 0) continue;
                var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, code ? 0 : 9) };
                if (code)
                {
                    paragraph.FontFamily = new FontFamily("Consolas");
                    paragraph.FontSize = 13;
                    paragraph.SetResourceReference(Paragraph.BackgroundProperty, "AccentSoft");
                    paragraph.Inlines.Add(line.Replace("\t", "    "));
                }
                else
                {
                    Match heading = Regex.Match(line, @"^\s*#{1,6}\s+(.+)$");
                    if (heading.Success)
                    {
                        paragraph.FontWeight = FontWeights.SemiBold;
                        paragraph.FontSize = 17;
                        paragraph.Margin = new Thickness(0, 6, 0, 8);
                        line = heading.Groups[1].Value;
                    }
                    line = Regex.Replace(line, @"^(\s*)[-*+]\s+", "$1•  ");
                    AppendInline(paragraph, line);
                }
                document.Blocks.Add(paragraph);
            }
            Document = document;
        }

        private static void AppendInline(Paragraph paragraph, string text)
        {
            int position = 0;
            foreach (Match match in InlinePattern.Matches(text))
            {
                if (position < match.Index) paragraph.Inlines.Add(text.Substring(position, match.Index - position));
                if (match.Groups[3].Success) paragraph.Inlines.Add(new Bold(new Run(match.Groups[3].Value)));
                else if (match.Groups[4].Success) paragraph.Inlines.Add(new Run(match.Groups[4].Value) { FontFamily = new FontFamily("Consolas") });
                else
                {
                    bool markdownLink = match.Groups[1].Success;
                    string url = markdownLink ? match.Groups[2].Value : match.Value.TrimEnd('.', ',', ';', ')', ']');
                    Uri uri;
                    if (Uri.TryCreate(url, UriKind.Absolute, out uri) && (uri.Scheme == "https" || uri.Scheme == "http"))
                    {
                        var link = new Hyperlink(new Run(markdownLink ? match.Groups[1].Value : url)) { NavigateUri = uri, ToolTip = url };
                        link.SetResourceReference(Hyperlink.ForegroundProperty, "Accent");
                        link.RequestNavigate += (sender, args) =>
                        {
                            try { Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true }); }
                            catch (System.ComponentModel.Win32Exception) { }
                            args.Handled = true;
                        };
                        paragraph.Inlines.Add(link);
                        if (!markdownLink && url.Length < match.Value.Length) paragraph.Inlines.Add(match.Value.Substring(url.Length));
                    }
                    else paragraph.Inlines.Add(match.Value);
                }
                position = match.Index + match.Length;
            }
            if (position < text.Length) paragraph.Inlines.Add(text.Substring(position));
        }
    }

    internal sealed class StickyWindow : Window
    {
        private readonly TextBlock status;
        private readonly AnswerView answer = new AnswerView();
        private readonly Button copy, cancel;
        private string fullText;
        public Func<string> HideShortcut;

        public StickyWindow(Action cancelRequest, Action openAnswers)
        {
            Title = "Rishi answer";
            Width = 495;
            Height = 426;
            MinWidth = 320;
            MinHeight = 260;
            ShowActivated = false;
            Topmost = true;
            View.ConfigureWindow(this, true, glass: false);
            var root = View.Layout(View.Auto, View.Auto, View.Fill, View.Auto);
            root.Margin = new Thickness(15, 8, 15, 12);
            var head = new DockPanel { LastChildFill = true, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 0, 6) };
            var close = View.Close(() => Hide(), "Hide answer");
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            var title = View.Text("✧  Rishi", 18, "Ink", true);
            title.Margin = new Thickness(4, 0, 11, 0);
            title.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(title, Dock.Left);
            head.Children.Add(title);
            status = View.Text("", 11, "Accent");
            status.TextWrapping = TextWrapping.NoWrap;
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            var badge = View.Card(status, "AccentSoft", new Thickness(8, 4, 8, 4), 12);
            badge.HorizontalAlignment = HorizontalAlignment.Left;
            badge.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(badge);
            View.Draggable(this, head);
            View.Put(root, head);
            View.Put(root, View.Paint(new Border { Height = 1 }, Border.BackgroundProperty, "Edge"), 1);
            answer.ClipToBounds = true;
            answer.Margin = new Thickness(1, 7, 0, 0);
            View.Put(root, answer, 2);
            var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 10, 0, 0) };
            close.ToolTip = "Hide answer";
            var open = View.Button("Open Answers", () => { Hide(); openAnswers(); });
            DockPanel.SetDock(open, Dock.Right);
            footer.Children.Add(open);
            copy = View.Button("Copy", CopyAnswer);
            copy.Margin = new Thickness(0, 0, 7, 0);
            DockPanel.SetDock(copy, Dock.Right);
            footer.Children.Add(copy);
            cancel = View.Button("Cancel", cancelRequest, "Quiet");
            DockPanel.SetDock(cancel, Dock.Right);
            footer.Children.Add(cancel);
            View.Put(root, footer, 3);
            Content = View.Frame(root, "Note");
            PreviewKeyDown += (sender, args) => { if (Workspace.KeyGestureMatches(args, HideShortcut == null ? "27" : HideShortcut())) Hide(); };
        }

        public void Display(string subtitle, string body, bool busy)
        {
            status.Text = subtitle;
            if (body != fullText) answer.Render(body);
            fullText = body;
            copy.IsEnabled = !string.IsNullOrWhiteSpace(body);
            cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        public void Open(double reserveAbove = 0)
        {
            if (IsVisible && reserveAbove == 0) return;
            new WindowInteropHelper(this).EnsureHandle();
            var work = View.WorkArea(this);
            Width = Math.Min(Width, work.Width - 30);
            Height = Math.Min(Height, Math.Max(MinHeight, work.Height - 30 - reserveAbove));
            Left = Math.Max(work.Left, work.Right - Width - 20);
            Top = Math.Max(work.Top + reserveAbove, work.Bottom - Height - 22);
            Show();
        }

        private void CopyAnswer()
        {
            if (string.IsNullOrWhiteSpace(fullText)) return;
            try { Clipboard.SetText(fullText); }
            catch (System.Runtime.InteropServices.ExternalException) { status.Text = "Clipboard is busy. Try Copy again."; }
        }
    }

    internal sealed class ListeningWindow : Window
    {
        private const double CapsuleWidth = 500, CapsuleHeight = 74;
        private static readonly Thickness ShadowSpace = new Thickness(26, 20, 26, 25);
        private readonly Border[] bars = new Border[57];
        private readonly double[] profile = new double[57];

        public ListeningWindow(Action stop)
        {
            Title = "Rishi listening";
            Width = CapsuleWidth + ShadowSpace.Left + ShadowSpace.Right;
            Height = CapsuleHeight + ShadowSpace.Top + ShadowSpace.Bottom;
            View.ConfigureFloatingOverlay(this);

            var waveform = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (int index = 0; index < bars.Length; index++)
            {
                double x = index - 28;
                profile[index] = Bell(x - 1, 10) + .58 * Bell(x + 11, 8) + .49 * Bell(x - 14, 9) + .08 * Bell(x, 240);
                bars[index] = new Border { Width = 3.7, Height = 3, CornerRadius = new CornerRadius(2),
                    Margin = new Thickness(1.55, 0, 1.55, 0), VerticalAlignment = VerticalAlignment.Center,
                    Opacity = Math.Min(1, .12 + .86 * Math.Sqrt(profile[index]) + .23 * Bell(x, 290)) };
                View.Paint(bars[index], Border.BackgroundProperty, x > 9 ? "ListenerRose" : "ListenerWave");
                waveform.Children.Add(bars[index]);
            }
            waveform.Effect = new System.Windows.Media.Effects.DropShadowEffect
                { Color = Color.FromRgb(255, 142, 91), ShadowDepth = 0, BlurRadius = 17, Opacity = .62 };

            var caption = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = new System.Windows.Shapes.Ellipse { Width = 5, Height = 5, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 1, 6, 0), Effect = new System.Windows.Media.Effects.DropShadowEffect
                    { Color = Color.FromRgb(255, 146, 111), ShadowDepth = 0, BlurRadius = 8, Opacity = .72 } };
            View.Paint(dot, System.Windows.Shapes.Shape.FillProperty, "ListenerText");
            caption.Children.Add(dot);
            caption.Children.Add(View.Text("Listening", 12, "ListenerText"));
            var button = View.Button("", stop, "Quiet");
            button.Content = caption;
            button.MinHeight = 0;
            button.FontWeight = FontWeights.Normal;
            button.Padding = new Thickness(8, 0, 8, 0);
            button.HorizontalAlignment = HorizontalAlignment.Center;
            button.VerticalAlignment = VerticalAlignment.Top;
            AutomationProperties.SetName(button, "Stop listening");

            var panel = View.Layout(new GridLength(50), View.Fill);
            View.Put(panel, new Viewbox { MaxWidth = 388, Margin = new Thickness(25, 7, 25, 0), StretchDirection = StretchDirection.DownOnly,
                VerticalAlignment = VerticalAlignment.Center, Child = waveform });
            View.Put(panel, button, 1);
            var glow = new RadialGradientBrush { Center = new Point(.51, .45), GradientOrigin = new Point(.51, .45), RadiusX = .42, RadiusY = .67 };
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(49, 255, 134, 78), 0));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 134, 78), 1));
            var radius = new CornerRadius(CapsuleHeight / 2);
            var surface = new Border { Background = glow, CornerRadius = radius, Child = panel };
            var frame = new Border { Margin = ShadowSpace, BorderThickness = new Thickness(1.2), CornerRadius = radius, Child = surface,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                    { Color = Color.FromRgb(23, 12, 17), Direction = 270, ShadowDepth = 8, BlurRadius = 22, Opacity = .58 } };
            View.Paint(frame, Border.BackgroundProperty, "ListenerFill");
            View.Paint(frame, Border.BorderBrushProperty, "ListenerStroke");
            Content = frame;
            Update(TimeSpan.Zero, 0);
        }

        private static double Bell(double distance, double spread) { return Math.Exp(-distance * distance / spread); }

        public void Update(TimeSpan time, double level)
        {
            double strength = Math.Min(1, level * 4);
            for (int index = 0; index < bars.Length; index++)
            {
                double variation = SystemParameters.ClientAreaAnimation ? .93 + .07 * Math.Sin(index * .48 + time.TotalSeconds * 8) : 1;
                bars[index].Height = 3 + (25 + 11 * strength) * profile[index] * variation;
            }
        }

        public Rect CapsuleBounds
        {
            get { return new Rect(Left + ShadowSpace.Left, Top + ShadowSpace.Top,
                Width - ShadowSpace.Left - ShadowSpace.Right, CapsuleHeight); }
        }

        public void Open(bool excludeFromCapture)
        {
            if (!View.PrepareFloatingOverlay(this, excludeFromCapture)) return;
            var work = View.WorkArea(this);
            Width = Math.Min(CapsuleWidth + ShadowSpace.Left + ShadowSpace.Right, work.Width - 12);
            Left = work.Left + (work.Width - Width) / 2;
            Top = work.Bottom - Height - 3;
            Show();
        }
    }

    internal sealed class LiveTranscriptWindow : Window
    {
        private static readonly Thickness ShadowSpace = new Thickness(17, 9, 17, 14);
        private readonly TextBlock words;

        public LiveTranscriptWindow()
        {
            Title = "Rishi live transcript";
            Height = 64 + ShadowSpace.Top + ShadowSpace.Bottom;
            View.ConfigureFloatingOverlay(this);

            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            var icon = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0) };
            foreach (var height in new[] { 4, 7, 11, 7, 4 })
                icon.Children.Add(View.Paint(new Border { Width = 1.2, Height = height, CornerRadius = new CornerRadius(1),
                    Margin = new Thickness(.75, 0, .75, 0), VerticalAlignment = VerticalAlignment.Center }, Border.BackgroundProperty, "ListenerText"));
            header.Children.Add(icon);
            header.Children.Add(View.Text("Live transcript", 11, "Secondary"));

            words = View.Text("", 15);
            words.FontStyle = FontStyles.Italic;
            words.TextWrapping = TextWrapping.NoWrap;
            words.TextTrimming = TextTrimming.CharacterEllipsis;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(23, 0, 23, 0) };
            text.Children.Add(header);
            text.Children.Add(words);

            var layers = new Grid { Margin = ShadowSpace };
            var glass = View.Paint(new Border { CornerRadius = new CornerRadius(17), BorderThickness = new Thickness(1), Opacity = .93,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                    { Color = Color.FromRgb(192, 116, 96), BlurRadius = 13, ShadowDepth = 0, Opacity = .27 }
            }, Border.BackgroundProperty, "TranscriptFill");
            View.Paint(glass, Border.BorderBrushProperty, "TranscriptStroke");
            layers.Children.Add(glass);
            layers.Children.Add(text);
            Content = layers;
        }

        public void Update(string transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript)) transcript = "Waiting for speech…";
            else if (transcript.Length > 65)
            {
                int cut = transcript.IndexOf(' ', transcript.Length - 65);
                if (cut >= 0 && cut < transcript.Length - 16) transcript = "…" + transcript.Substring(cut + 1);
            }
            if (words.Text != transcript) words.Text = transcript;
        }

        public void Open(ListeningWindow listener, bool excludeFromCapture)
        {
            if (!listener.IsVisible || !View.PrepareFloatingOverlay(this, excludeFromCapture)) return;
            Rect capsule = listener.CapsuleBounds;
            Width = capsule.Width - 12 + ShadowSpace.Left + ShadowSpace.Right;
            Left = capsule.Left + (capsule.Width - Width) / 2;
            Top = capsule.Top - 8 - Height + ShadowSpace.Bottom;
            Show();
        }
    }
}
