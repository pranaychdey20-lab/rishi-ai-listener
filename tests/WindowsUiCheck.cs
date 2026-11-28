using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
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
            var library = new Library(Path.Combine(folder, "fixture"));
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
                workspace.Hide();
                library.Preferences.ExcludeFromCapture = true;
                desktop.RefreshCapturePreference();
                sticky.Display("Typed · Demo", "| Operation | Result |\n|---|---|\n| Add | Same |\n\n$$\n\\begin{bmatrix}1&2\\\\3&4\\end{bmatrix}\n$$", false);
                sticky.Open();
                Pump();
                VerifyProtection(sticky);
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
