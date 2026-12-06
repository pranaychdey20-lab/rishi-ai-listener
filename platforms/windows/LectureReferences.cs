using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Margin
{
    internal sealed partial class Library
    {
        private static readonly Regex LectureHeading = new Regex(
            @"^[ \t]*(?:\d+\.[ \t]+)?(?<lecture>Lecture[ \t]+\d+)[ \t]*[—–:-][ \t]*(?<topic>[^()\r\n]+(?:\r?\n[^\r\n()]{1,100})?)[ \t]*\(\d{1,2}:\d{2}(?::\d{2})?\)[ \t]*\r?$",
            RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex CompareTopics = new Regex(
            @"\b(compare|versus|vs)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LectureMethod = new Regex(
            @"\b(how|solv\w*|deriv\w*|methods?|steps?|boards?|frames?|work(?:ed|ing)?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex FigureCaption = new Regex(
            @"\bfig(?:ure)?\.?[ \t]*\d+[ \t]*[·.:\-—–]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly ConditionalWeakTable<Note, LectureSection[]> LectureIndex = new ConditionalWeakTable<Note, LectureSection[]>();

        private sealed class LectureSection
        {
            public string Lecture, Title;
            public HashSet<string> Terms;
            public readonly List<LecturePassage> Passages = new List<LecturePassage>();

            public string Label
            {
                get
                {
                    int first = Passages[0].Page.Number, last = Passages[Passages.Count - 1].Page.Number;
                    return Lecture + " › " + Title + " · " + (first == last ? "page " + first : "pages " + first + "–" + last);
                }
            }

            public string Read()
            {
                const int budget = 3900;
                var passages = new List<string>();
                int used = 0;
                foreach (var passage in Passages)
                {
                    string label = "[page " + passage.Page.Number + "]\n";
                    int remaining = budget - used - label.Length - 2;
                    if (remaining < 80) break;
                    string text = passage.Text;
                    if (text.Length > remaining)
                    {
                        int end = text.LastIndexOfAny(new[] { ' ', '\n' }, remaining - 1);
                        text = text.Substring(0, end > remaining - 100 ? end : remaining) + "…";
                    }
                    passages.Add(label + text);
                    used += label.Length + text.Length + 2;
                }
                return string.Join("\n\n", passages);
            }
        }

        private sealed class LecturePassage
        {
            public PdfReferencePage Page;
            public string Text;
        }

        private static HashSet<string> LectureTopicTerms(string text)
        {
            var result = SearchTerms(text);
            result.ExceptWith(new[] { "solving", "solve", "reading", "finding", "calculating", "deriving", "methods", "method" });
            return result;
        }

        private static LectureSection[] IndexLectures(Note note)
        {
            var sections = new List<LectureSection>();
            LectureSection current = null;
            foreach (var page in note.PdfPages ?? new PdfReferencePage[0])
            {
                string text = page.Text ?? "";
                int offset = 0;
                foreach (Match heading in LectureHeading.Matches(text))
                {
                    AddPassage(current, page, text, offset, heading.Index);
                    string title = Regex.Replace(heading.Groups["topic"].Value.Trim(), @"\s+", " ");
                    current = new LectureSection { Lecture = heading.Groups["lecture"].Value, Title = title, Terms = LectureTopicTerms(title) };
                    sections.Add(current);
                    offset = heading.Index + heading.Length;
                }
                AddPassage(current, page, text, offset, text.Length);
            }
            return sections.Where(section => section.Passages.Count > 0).ToArray();
        }

        private static void AddPassage(LectureSection section, PdfReferencePage page, string text, int start, int end)
        {
            if (section == null || start >= end) return;
            string excerpt = text.Substring(start, end - start).Trim();
            if (excerpt.Length > 0) section.Passages.Add(new LecturePassage { Page = page, Text = excerpt });
        }

        private static LectureSection FocusedLecture(Note note, string question, HashSet<string> terms)
        {
            if (note.PdfPages == null || terms.Count < 2 || PageNumber.IsMatch(question) || CompareTopics.IsMatch(question)) return null;
            return LectureIndex.GetValue(note, IndexLectures)
                .Where(section => section.Terms.Count > 1 && terms.IsSupersetOf(section.Terms))
                .OrderByDescending(section => section.Terms.Count).FirstOrDefault();
        }

        private static ImageCandidate LectureBoard(Note note, LectureSection section)
        {
            var board = section.Passages.FirstOrDefault(part => part.Page.Visual && FigureCaption.IsMatch(part.Text));
            return board == null ? null : new ImageCandidate { Note = note, Page = board.Page.Number, Score = 1000 + section.Terms.Count };
        }
    }
}
