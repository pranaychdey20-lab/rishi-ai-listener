using System;
using System.Windows.Input;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Margin
{
    internal sealed class TranscriptSelection
    {
        public string Original;
        public int Start, Length;

        public string Replace(string value)
        {
            string spoken = value.Trim();
            string selected = Original.Substring(Start, Length);
            if (selected.Length > 0 && ".?!".IndexOf(selected[selected.Length - 1]) < 0)
                spoken = spoken.TrimEnd('.', '?', '!');
            return Original.Substring(0, Start) + spoken + Original.Substring(Start + Length);
        }
    }

    internal sealed class SpeechTranscriptWindow : Window
    {
        public const double Space = 128;
        private readonly TextBox words;
        private readonly TextBlock title;
        private string submitted = "";
        public event Action<string> Corrected;
        public Func<string> VoiceShortcut;

        public SpeechTranscriptWindow()
        {
            Title = "Rishi speech transcript";
            Height = Space - 10;
            View.ConfigureFloatingOverlay(this);
            var root = View.Layout(View.Auto, View.Fill);
            var header = new DockPanel();
            var close = View.Close(Hide, "Hide transcript");
            close.MinHeight = 22;
            close.FontSize = 17;
            DockPanel.SetDock(close, Dock.Right);
            header.Children.Add(close);
            title = View.Text("Speech transcript", 13, "Accent", true);
            title.ToolTip = "Select text and type a correction. Press Enter to re-answer.";
            title.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(title);
            View.Put(root, header);
            words = new TextBox { AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent, FontSize = 13, Padding = new Thickness(0, 2, 3, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(words, "Recognized speech");
            words.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                Submit(words.Text);
            };
            View.Put(root, words, 1);
            Content = View.Card(root, "Note", new Thickness(15, 5, 12, 9), 14);
        }

        public void Report(string message) { title.Text = message; }

        public TranscriptSelection Selection()
        {
            if (!IsVisible || words.SelectionLength == 0) return null;
            return new TranscriptSelection { Original = words.Text, Start = words.SelectionStart, Length = words.SelectionLength };
        }

        public void Submit(string value)
        {
            value = (value ?? "").Trim();
            if (value.Length == 0 || value == submitted) return;
            submitted = value;
            words.Text = value;
            var handler = Corrected;
            if (handler != null) handler(value);
        }

        public void Place(StickyWindow answer)
        {
            Width = answer.Width;
            Left = answer.Left;
            Top = answer.Top - Space;
        }

        public void Open(StickyWindow answer, string transcript, bool excludeFromCapture)
        {
            if (!answer.IsVisible || string.IsNullOrWhiteSpace(transcript) || !View.PrepareFloatingOverlay(this, excludeFromCapture)) return;
            if (transcript != submitted) words.Text = transcript;
            submitted = transcript;
            title.Text = "Speech transcript";
            words.ToolTip = "Enter to submit. Select text and press " +
                (VoiceShortcut == null ? "Alt + Shift" : VoiceShortcut()) + " to dictate a replacement.";
            words.ScrollToHome();
            Place(answer);
            Show();
        }
    }
}
