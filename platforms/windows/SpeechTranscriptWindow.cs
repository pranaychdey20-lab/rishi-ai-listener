using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Margin
{
    internal sealed class SpeechTranscriptWindow : Window
    {
        public const double Space = 128;
        private readonly TextBox words;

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
            var title = View.Text("Speech transcript", 13, "Accent", true);
            title.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(title);
            View.Put(root, header);
            words = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent, FontSize = 13, Padding = new Thickness(0, 2, 3, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            AutomationProperties.SetName(words, "Recognized speech");
            View.Put(root, words, 1);
            Content = View.Card(root, "Note", new Thickness(15, 5, 12, 9), 14);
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
            words.Text = transcript;
            words.ScrollToHome();
            Place(answer);
            Show();
        }
    }
}
