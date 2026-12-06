using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Margin
{
    internal sealed partial class Library
    {
        private static readonly Regex DeckWords = new Regex(@"\b(slides?|presentation|deck|powerpoint)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DeckOverview = new Regex(@"\b(script|slides|deck|list|outline|overview|summary|summari[sz]e|available|all|each|every)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SlideQueryRange = new Regex(@"\bslides?\s+(?<first>\d{1,5})(?:\s*(?:to|through|[-–])\s*(?<last>\d{1,5}))?\b|\b(?<edge>first|last)\s+slide\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SlideMarker = new Regex(@"(?im)^[ \t]*Slide[ \t]+(\d+)[ \t]*\r?$", RegexOptions.Compiled);
        private static readonly Regex SpeakingScript = new Regex(
            @"(?im)^[ \t]*(?:[A-Z]\.\s*)?(?:[\w-]+[ \t]+){0,4}(?:talk|speaking script)[^\r\n]*\r?\n(?<talk>[\s\S]*?)(?=^[ \t]*[A-Z]\.[ \t]+|\z)", RegexOptions.Compiled);
        private static readonly Regex DeclaredSlideCount = new Regex(@"\b(\d{1,5})\s+slides\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DeckBoilerplate = new Regex(@"\b(presentation|slides?|deck|powerpoint|prep\s*note|speaking|script|brief|available|write|show|list|there|pdf|docx|pptx)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Whitespace = new Regex(@"\s+", RegexOptions.Compiled);

        internal static string PresentationContext(Note[] notes, string question, string history)
        {
            if (!DeckWords.IsMatch(question)) return null;
            Match range = SlideQueryRange.Match(question);
            if (!range.Success && !DeckOverview.IsMatch(question)) return null;

            var requested = PresentationTerms(question);
            var prior = PresentationTerms(history);
            var candidates = notes.Select(note => new { Note = note, Slides = PresentationSlides(note),
                Terms = PresentationTerms(Path.GetFileNameWithoutExtension(note.Name).Replace('-', ' ')) })
                .Where(deck => deck.Slides.Length > 0)
                .Select(deck => new { deck.Note, deck.Slides, deck.Terms,
                    Direct = deck.Terms.Count(requested.Contains), Previous = deck.Terms.Count(prior.Contains) })
                .OrderByDescending(deck => deck.Direct).ThenByDescending(deck => deck.Previous)
                .GroupBy(deck => Path.GetFileNameWithoutExtension(deck.Note.Name) + "|" + deck.Slides.Length, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()).ToArray();
            if (candidates.Length == 0) return null;
            var best = candidates[0];
            if (candidates.Length > 1 && best.Direct == candidates[1].Direct && best.Previous == candidates[1].Previous)
                return "Multiple presentation decks match. Ask which deck to use: " +
                    string.Join(", ", candidates.Take(5).Select(deck => deck.Note.Name)) + ".";

            int count = best.Slides.Length;
            int first = 1, last = count;
            if (range.Success)
            {
                if (range.Groups["edge"].Success) first = last = range.Groups["edge"].Value.Equals("last", StringComparison.OrdinalIgnoreCase) ? count : 1;
                else
                {
                    first = int.Parse(range.Groups["first"].Value);
                    last = range.Groups["last"].Success ? int.Parse(range.Groups["last"].Value) : first;
                }
                if (first < 1 || last > count || first > last)
                    return best.Note.Name + " has " + count + " slides. The requested slide or range is outside this deck.";
            }

            var context = new StringBuilder();
            context.Append('[').Append(best.Note.Name).Append(" · actual deck · ").Append(count).AppendLine(" slides]");
            context.AppendLine("The actual deck controls slide count, titles, order, and what appears on slides. Use matching speaking notes for spoken wording. If asked for the slide list, give every requested slide in order, even when the script groups adjacent slides.");
            int slideCount = last - first + 1;
            bool brief = Regex.IsMatch(question, @"\b(brief|short|list|outline|script|available)\b", RegexOptions.IgnoreCase);
            int perSlide = Math.Min(slideCount == 1 ? 3700 : brief ? 460 : 720, 12000 / slideCount);
            for (int i = first; i <= last; i++)
            {
                string text = Whitespace.Replace(best.Slides[i - 1], " ").Trim();
                context.Append("Slide ").Append(i).Append(": ").AppendLine(text.Length == 0 ? "(no selectable text)" : ClipPresentation(text, perSlide));
            }

            if (slideCount > 1 && Regex.IsMatch(question, @"\b(script|talk|speak\w*)\b", RegexOptions.IgnoreCase))
            {
                var prep = notes.Where(note => Path.GetExtension(note.Name).Equals(".docx", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(note.Name).Equals(".md", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(note.Name).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                    .Select(note => new { Note = note, Talk = SpeakingScript.Match(note.Text ?? ""),
                        Declared = DeclaredSlideCount.Match((note.Text ?? "").Substring(0, Math.Min((note.Text ?? "").Length, 800))),
                        Overlap = PresentationTerms((note.Text ?? "").Substring(0, Math.Min((note.Text ?? "").Length, 800))).Count(best.Terms.Contains) })
                    .Where(item => item.Overlap > 0 && item.Talk.Success && SlideQueryRange.IsMatch(item.Talk.Groups["talk"].Value) &&
                        (!item.Declared.Success || int.Parse(item.Declared.Groups[1].Value) == count))
                    .OrderByDescending(item => item.Declared.Success).ThenByDescending(item => item.Overlap).FirstOrDefault();
                if (prep != null)
                    context.AppendLine().Append('[').Append(prep.Note.Name).AppendLine(" · brief speaking notes]")
                        .Append(ClipPresentation(prep.Talk.Groups["talk"].Value.Trim(), 2600));
            }
            return context.ToString().TrimEnd();
        }

        private static HashSet<string> PresentationTerms(string value)
        {
            return SearchTerms(DeckBoilerplate.Replace(value.Replace('_', ' '), " "));
        }

        private static string[] PresentationSlides(Note note)
        {
            string extension = Path.GetExtension(note.Name);
            if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && note.PdfPages != null &&
                DeckWords.IsMatch(Path.GetFileNameWithoutExtension(note.Name).Replace('_', ' ').Replace('-', ' ')))
                return note.PdfPages.OrderBy(page => page.Number).Select(page => page.Text ?? "").ToArray();
            if (!extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase)) return new string[0];
            string text = note.Text ?? "";
            var headings = SlideMarker.Matches(text).Cast<Match>().ToArray();
            return headings.Select((heading, index) => text.Substring(heading.Index + heading.Length,
                (index + 1 < headings.Length ? headings[index + 1].Index : text.Length) - heading.Index - heading.Length).Trim()).ToArray();
        }

        private static string ClipPresentation(string value, int limit)
        {
            if (value.Length <= limit) return value;
            if (limit == 0) return "";
            int at = value.LastIndexOfAny(new[] { ' ', '\n' }, limit - 1);
            return value.Substring(0, at > limit * 3 / 4 ? at : limit).TrimEnd() + "…";
        }
    }
}
