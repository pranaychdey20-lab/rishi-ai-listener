using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Margin
{
    public sealed class QuestionSession
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public List<string> Questions { get; set; }
    }

    public sealed class QuestionSessionBook
    {
        public string ActiveId { get; set; }
        public List<QuestionSession> Sessions { get; set; }
        public List<string> DeletedIds { get; set; }
        public int LastNumber { get; set; }
    }

    internal sealed partial class Library
    {
        private QuestionSessionBook sessionBook;
        private string SessionPath { get { return Path.Combine(Root, "question-sessions.json"); } }
        public QuestionSession ActiveSession { get { return sessionBook.Sessions.First(s => s.Id == sessionBook.ActiveId); } }
        public QuestionSession[] Sessions { get { return sessionBook.Sessions.ToArray(); } }

        private void LoadSessions()
        {
            sessionBook = Read<QuestionSessionBook>(SessionPath);
            if (sessionBook == null || sessionBook.Sessions == null || sessionBook.Sessions.Count == 0)
            {
                var first = new QuestionSession { Id = Guid.NewGuid().ToString("N"), Name = "Session 1", Questions = new List<string>() };
                SaveSessionBook(first.Id, new List<QuestionSession> { first });
            }
            if (sessionBook.DeletedIds == null) sessionBook.DeletedIds = new List<string>();
            if (!sessionBook.Sessions.Any(s => s.Id == sessionBook.ActiveId))
                sessionBook.ActiveId = sessionBook.Sessions[0].Id;
        }

        public void NewSession()
        {
            int number = NextSessionNumber();
            var session = FreshSession(number);
            SaveSessionBook(session.Id, sessionBook.Sessions.Concat(new[] { session }).ToList(), number: number);
        }

        public void SelectSession(string id)
        {
            if (sessionBook.ActiveId != id && sessionBook.Sessions.Any(s => s.Id == id)) SaveSessionBook(id, sessionBook.Sessions);
        }

        private int NextSessionNumber()
        {
            return sessionBook.Sessions.Select(session =>
            {
                int number;
                return session.Name != null && session.Name.StartsWith("Session ") &&
                    int.TryParse(session.Name.Substring(8), out number) ? number : 0;
            }).Concat(new[] { sessionBook.LastNumber }).Max() + 1;
        }

        private static QuestionSession FreshSession(int number)
        {
            return new QuestionSession { Id = Guid.NewGuid().ToString("N"), Name = "Session " + number, Questions = new List<string>() };
        }

        public void DeleteSession(string id)
        {
            if (!sessionBook.Sessions.Any(session => session.Id == id)) return;
            int number = NextSessionNumber();
            var remaining = sessionBook.Sessions.Where(session => session.Id != id).ToList();
            bool wasLast = remaining.Count == 0;
            if (wasLast) remaining.Add(FreshSession(number));
            string active = id == sessionBook.ActiveId ? remaining.Last().Id : sessionBook.ActiveId;
            SaveSessionBook(active, remaining, sessionBook.DeletedIds.Concat(new[] { id }).ToList(),
                wasLast ? number : number - 1);
            foreach (Answer answer in Answers.Where(answer => answer.SessionId == id).ToArray())
            {
                Answers.Remove(answer);
                DeleteSessionAnswerFile(answer);
            }
        }

        private void DeleteSessionAnswerFile(Answer answer)
        {
            Guid parsedId;
            if (!Guid.TryParseExact(answer.Id, "N", out parsedId)) return;
            try { File.Delete(Path.Combine(Root, "answers", answer.Id + ".json")); }
            catch (IOException error) { System.Diagnostics.Trace.WriteLine(error.Message); }
            catch (UnauthorizedAccessException error) { System.Diagnostics.Trace.WriteLine(error.Message); }
        }

        public void RememberQuestion(QuestionSession session, string question)
        {
            if (string.IsNullOrWhiteSpace(question)) return;
            question = CompactQuestion(question);
            var current = sessionBook.Sessions.FirstOrDefault(item => item.Id == session.Id);
            if (current == null) return;
            var questions = current.Questions ?? new List<string>();
            if (questions.LastOrDefault() == question) return;
            var next = new QuestionSession { Id = session.Id, Name = session.Name, Questions = questions.Concat(new[] { question }).ToList() };
            SaveSessionBook(sessionBook.ActiveId, sessionBook.Sessions.Select(s => s.Id == next.Id ? next : s).ToList());
        }

        public void ReviseQuestion(QuestionSession session, string oldText, string newText)
        {
            var current = sessionBook.Sessions.FirstOrDefault(item => item.Id == session.Id);
            if (current == null || string.IsNullOrWhiteSpace(newText)) return;
            var questions = (current.Questions ?? new List<string>()).ToList();
            int position = questions.LastIndexOf(CompactQuestion(oldText ?? ""));
            if (position < 0) { RememberQuestion(session, newText); return; }
            questions[position] = CompactQuestion(newText);
            var next = new QuestionSession { Id = current.Id, Name = current.Name, Questions = questions };
            SaveSessionBook(sessionBook.ActiveId, sessionBook.Sessions.Select(item => item.Id == next.Id ? next : item).ToList());
        }

        private void SaveSessionBook(string id, List<QuestionSession> sessions, List<string> deleted = null, int? number = null)
        {
            var next = new QuestionSessionBook { ActiveId = id, Sessions = sessions,
                DeletedIds = deleted ?? (sessionBook == null ? new List<string>() : sessionBook.DeletedIds),
                LastNumber = number ?? (sessionBook == null ? 1 : sessionBook.LastNumber) };
            Write(SessionPath, next);
            sessionBook = next;
        }

        public static string QuestionContext(QuestionSession session, string question, string ignored = "")
        {
            if (session.Questions == null || session.Questions.Count == 0) return "";
            var terms = new HashSet<string>(Words.Matches(question.ToLowerInvariant()).Cast<Match>()
                .Select(m => m.Value).Where(w => !StopWords.Contains(w)));
            question = CompactQuestion(question);
            ignored = CompactQuestion(ignored);
            var previous = session.Questions.Select((text, index) => new { Text = text, Index = index,
                Relevance = Words.Matches(text.ToLowerInvariant()).Cast<Match>().Select(m => m.Value).Distinct().Count(terms.Contains) })
                .Where(item => item.Text != question && item.Text != ignored).ToArray();
            var selected = previous.Reverse().Take(2).Concat(previous.Where(item => item.Relevance > 0)
                .OrderByDescending(item => item.Relevance).ThenByDescending(item => item.Index)).Distinct().Take(5).OrderBy(item => item.Index);
            return string.Join("\n", selected.Select(item => "- " + CompactQuestion(item.Text)));
        }

        public string AnswerContext(QuestionSession session, string question, string ignoredId = null)
        {
            return string.Join("\n\n", Answers.Where(answer => answer.SessionId == session.Id
                && answer.Id != ignoredId && answer.Question != question && !string.IsNullOrWhiteSpace(answer.Body))
                .Take(2).Reverse().Select(answer => "Question: " + CompactQuestion(answer.Question ?? "Previous question")
                    + "\nAnswer: " + CompactAnswer(answer.Body)));
        }

        private static string CompactAnswer(string text)
        {
            text = text.Trim();
            if (text.Length <= 900) return text;
            return text.Substring(0, 630) + "\n…\n" + text.Substring(text.Length - 267);
        }

        private static string CompactQuestion(string text)
        {
            text = Regex.Replace(text.Trim(), @"\s+", " ");
            if (text.Length <= 460) return text;
            return text.Substring(0, 160) + " … " + text.Substring(text.Length - 297);
        }
    }
}
