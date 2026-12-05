using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Margin
{
    internal sealed class ModelReply
    {
        public readonly AnswerRoute Route;
        public readonly string Label;
        public Task Running;
        public volatile string Partial;
        public volatile string Body;
        public volatile Exception Error;
        public bool MovedToMain;

        public ModelReply(AnswerRoute route, string label)
        {
            Route = route;
            Label = label;
        }
    }

    internal sealed class ComparisonStrip : Window
    {
        private sealed class Card
        {
            public Border Frame;
            public TextBlock Status;
            public AnswerView Answer;
            public string LastText;
        }

        private readonly StackPanel cards = new StackPanel { Orientation = Orientation.Horizontal };
        private readonly Dictionary<ModelReply, Card> active = new Dictionary<ModelReply, Card>();

        public ComparisonStrip()
        {
            Title = "Rishi comparison answers";
            View.ConfigureFloatingOverlay(this);
            var scroll = new ScrollViewer { Content = cards, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Content = scroll;
        }

        public void Clear()
        {
            Hide();
            cards.Children.Clear();
            active.Clear();
        }

        public void Render(StickyWindow main, IEnumerable<ModelReply> replies, bool exclude)
        {
            var entries = replies.Where(reply => !reply.MovedToMain).Take(AnswerRoutes.MaxComparisons).ToArray();
            if (!main.IsVisible || entries.Length == 0) { Clear(); return; }

            Rect area = View.WorkArea(main);
            double available = main.Left - area.Left - 8;
            if (available < 170 && main.Width > main.MinWidth)
            {
                double right = main.Left + main.Width;
                main.Width = Math.Max(main.MinWidth, main.Width - (170 - available));
                main.Left = right - main.Width;
                available = main.Left - area.Left - 8;
            }
            if (available < 90 || !View.PrepareFloatingOverlay(this, exclude)) { Hide(); return; }

            foreach (var reply in active.Keys.Where(item => !entries.Contains(item)).ToArray())
            {
                cards.Children.Remove(active[reply].Frame);
                active.Remove(reply);
            }

            double cardWidth = Math.Max(238, Math.Min(main.Width, available / entries.Length - 8));
            double stripWidth = Math.Min(available, (cardWidth + 8) * entries.Length);
            if (Width != stripWidth) Width = stripWidth;
            if (Height != main.Height) Height = main.Height;
            Left = main.Left - stripWidth - 8;
            Top = main.Top;

            foreach (var reply in entries)
            {
                Card card;
                if (!active.TryGetValue(reply, out card))
                {
                    card = MakeCard(reply);
                    active.Add(reply, card);
                    cards.Children.Add(card.Frame);
                }
                card.Frame.Width = cardWidth;
                card.Frame.Height = Math.Max(180, main.Height - (stripWidth < (cardWidth + 8) * entries.Length ? 16 : 0));
                string status = reply.Error != null ? "Could not answer" : reply.Body != null ? "Complete" : "Answering…";
                card.Status.Text = status;
                string text = reply.Body ?? reply.Partial ?? (reply.Error == null ? "" : reply.Error.Message);
                if (card.LastText != text) { card.LastText = text; card.Answer.Render(text); }
            }
            if (!IsVisible) Show();
        }

        private static Card MakeCard(ModelReply reply)
        {
            var root = View.Layout(View.Auto, View.Fill, View.Auto);
            var head = new StackPanel();
            var title = View.Text(reply.Label, 13, "Accent", true);
            title.MaxHeight = 36;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.ToolTip = reply.Label;
            head.Children.Add(title);
            var status = View.Text("Answering…", 11, "Secondary");
            View.Pad(status, 4);
            head.Children.Add(status);
            View.Put(root, head);
            var answer = new AnswerView { ClipToBounds = true, Margin = new Thickness(0, 7, 0, 7) };
            View.Put(root, answer, 1);
            var copy = View.Button("Copy", () =>
            {
                string text = reply.Body ?? reply.Partial;
                if (string.IsNullOrWhiteSpace(text)) return;
                try { Clipboard.SetText(text); }
                catch (System.Runtime.InteropServices.ExternalException) { status.Text = "Clipboard is busy."; }
            }, "Quiet");
            copy.HorizontalAlignment = HorizontalAlignment.Left;
            View.Put(root, copy, 2);
            var frame = View.Card(root, "Note", new Thickness(12, 10, 12, 10), 13);
            frame.Margin = new Thickness(0, 0, 8, 0);
            return new Card { Frame = frame, Status = status, Answer = answer };
        }
    }
}
