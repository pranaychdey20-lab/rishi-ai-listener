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
            if (!sessionBook.Sessions.Any(s => s.Id == sessionBook.ActiveId))
                sessionBook.ActiveId = sessionBook.Sessions[0].Id;
        }

        public void NewSession()
        {
            var session = new QuestionSession { Id = Guid.NewGuid().ToString("N"), Name = "Session " + (sessionBook.Sessions.Count + 1),
                Questions = new List<string>() };
            SaveSessionBook(session.Id, sessionBook.Sessions.Concat(new[] { session }).ToList());
        }

        public void SelectSession(string id)
        {
            if (sessionBook.ActiveId != id && sessionBook.Sessions.Any(s => s.Id == id)) SaveSessionBook(id, sessionBook.Sessions);
        }

        public void RememberQuestion(QuestionSession session, string question)
        {
            if (string.IsNullOrWhiteSpace(question)) return;
            question = CompactQuestion(question);
            var questions = session.Questions ?? new List<string>();
            if (questions.LastOrDefault() == question) return;
            var next = new QuestionSession { Id = session.Id, Name = session.Name, Questions = questions.Concat(new[] { question }).ToList() };
            SaveSessionBook(sessionBook.ActiveId, sessionBook.Sessions.Select(s => s.Id == next.Id ? next : s).ToList());
        }

        private void SaveSessionBook(string id, List<QuestionSession> sessions)
        {
            var next = new QuestionSessionBook { ActiveId = id, Sessions = sessions };
            Write(SessionPath, next);
            sessionBook = next;
        }

        public static string QuestionContext(QuestionSession session, string question)
        {
            if (session.Questions == null || session.Questions.Count == 0) return "";
            var terms = new HashSet<string>(Words.Matches(question.ToLowerInvariant()).Cast<Match>()
                .Select(m => m.Value).Where(w => !StopWords.Contains(w)));
            question = CompactQuestion(question);
            var previous = session.Questions.Select((text, index) => new { Text = text, Index = index,
                Relevance = Words.Matches(text.ToLowerInvariant()).Cast<Match>().Select(m => m.Value).Distinct().Count(terms.Contains) })
                .Where(item => item.Text != question).ToArray();
            var selected = previous.Reverse().Take(2).Concat(previous.Where(item => item.Relevance > 0)
                .OrderByDescending(item => item.Relevance).ThenByDescending(item => item.Index)).Distinct().Take(5).OrderBy(item => item.Index);
            return string.Join("\n", selected.Select(item => "- " + CompactQuestion(item.Text)));
        }

        public string AnswerContext(QuestionSession session, string question)
        {
            return string.Join("\n\n", Answers.Where(answer => answer.SessionId == session.Id
                && answer.Question != question && !string.IsNullOrWhiteSpace(answer.Body))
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
