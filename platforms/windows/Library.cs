using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml.Linq;

namespace Margin
{
    public sealed class ApiConnection
    {
        public string Endpoint { get; set; }
        public string Model { get; set; }
        public string[] Models { get; set; }
        public bool Bearer { get; set; }
        public bool Responses { get; set; }

        public ApiConnection Snapshot() { return (ApiConnection)MemberwiseClone(); }
    }

    public sealed class Settings
    {
        public string Provider { get; set; }
        public string CodexModel { get; set; }
        public string ClaudeModel { get; set; }
        public string OpenAiApiModel { get; set; }
        public string ClaudeApiModel { get; set; }
        public string GroqApiModel { get; set; }
        public string[] GroqApiModels { get; set; }
        public string[] OpenAiApiModels { get; set; }
        public string[] ClaudeApiModels { get; set; }
        public ApiConnection OpenAiCompatible { get; set; }
        public ApiConnection AnthropicCompatible { get; set; }
        public Dictionary<string, string> ReasoningEffort { get; set; }
        public Dictionary<string, string> ApiAccountNames { get; set; }
        public Dictionary<string, Dictionary<string, ModelTestResult>> ModelTests { get; set; }
        public Dictionary<string, string> MigratedApiAccounts { get; set; }
        public List<string> DisabledCliProviders { get; set; }
        public List<AnswerAccount> Accounts { get; set; }
        public AnswerRoute PrimaryRoute { get; set; }
        public List<AnswerRoute> FallbackRoutes { get; set; }
        public bool MultipleReplies { get; set; }
        public bool NotesWithBackground { get; set; }
        public Dictionary<string, string> Shortcuts { get; set; }
        internal AnswerAccount RoutedAccount;
        internal string RoutedModel;
        internal string RoutedEffort;
        internal string ProbeInstructions;
        internal bool BufferedModelProbe;
        internal ReplyMeasurement Measurement;
        public bool Search { get; set; }
        public bool ExcludeFromCapture { get; set; }
        public bool CommunicationsAudio { get; set; }
        public bool IncludeMicrophone { get; set; }
        public bool MicrophoneOnly { get; set; }
        public bool CommunicationsMicrophone { get; set; }
        public string TranscriptionEngine { get; set; }
        public bool ParakeetLive { get; set; } // Parakeet: re-read the last seconds while listening and show them live
        public string SherpaModel { get; set; } // the ONNX model: "Nemotron" (live text, Sherpa-ONNX) or "Parakeet" (ONNX Runtime, graphics card)
        /// <summary>What actually transcribes: "Whisper", "Sherpa-ONNX" (Nemotron) or "Parakeet".</summary>
        /// <summary>Parakeet with its live preview on: the listening window shows the words while you speak.</summary>
        public bool LiveParakeet() { return Engine() == "Parakeet" && ParakeetLive && Parakeet.Installed; }
        public string Engine() { return TranscriptionEngine == "ONNX" ? (SherpaModel == "Parakeet" ? "Parakeet" : "Sherpa-ONNX") : TranscriptionEngine; }
        public bool IncludeAnswersInContext { get; set; }
        public string AnswerPrompt { get; set; }
        public string Theme { get; set; }

        public Settings()
        {
            ApiAccountNames = new Dictionary<string, string>();
            ModelTests = new Dictionary<string, Dictionary<string, ModelTestResult>>();
            Accounts = new List<AnswerAccount>();
            MigratedApiAccounts = new Dictionary<string, string>();
            DisabledCliProviders = new List<string>();
            FallbackRoutes = new List<AnswerRoute>();
            Shortcuts = RishiShortcuts.Defaults();
            Provider = "Codex";
            OpenAiCompatible = new ApiConnection();
            AnthropicCompatible = new ApiConnection();
            ReasoningEffort = new Dictionary<string, string>();
            CodexModel = "gpt-6.2-sol";
            ClaudeModel = "haiku";
            ExcludeFromCapture = true;
            TranscriptionEngine = "Whisper";
            SherpaModel = "Nemotron";
            ParakeetLive = true;
            Theme = "dark";
        }

        public ApiConnection Connection(string provider)
        {
            if (RoutedAccount != null && provider == RoutedAccount.Provider) return RoutedAccount.Connection;
            if (provider == "OpenAI-compatible API") return OpenAiCompatible;
            if (provider == "Anthropic-compatible API") return AnthropicCompatible;
            return null;
        }

        public string Effort()
        {
            string value;
            return RoutedEffort ?? (ReasoningEffort.TryGetValue(Provider, out value) ? value : "default");
        }

        public string Model
        {
            get
            {
                if (RoutedModel != null) return RoutedModel;
                var custom = Connection(Provider);
                if (custom != null) return custom.Model;
                return Provider == "Groq API" ? GroqApiModel : Provider == "Claude API" ? ClaudeApiModel :
                    Provider == "OpenAI API" ? OpenAiApiModel : Provider == "Claude" ? ClaudeModel : CodexModel;
            }
        }

        public string[] ApiModels
        {
            get
            {
                var custom = Connection(Provider);
                return (custom != null ? custom.Models : Provider == "Groq API" ? GroqApiModels :
                    Provider == "Claude API" ? ClaudeApiModels : OpenAiApiModels) ?? new string[0];
            }
        }

        internal Settings ShallowSnapshot() { return (Settings)MemberwiseClone(); }

        public Settings Snapshot()
        {
            var copy = (Settings)MemberwiseClone();
            copy.OpenAiCompatible = OpenAiCompatible.Snapshot();
            copy.AnthropicCompatible = AnthropicCompatible.Snapshot();
            copy.ReasoningEffort = new Dictionary<string, string>(ReasoningEffort);
            copy.Shortcuts = new Dictionary<string, string>(Shortcuts);
            copy.ApiAccountNames = new Dictionary<string, string>(ApiAccountNames);
            copy.ModelTests = ModelTests.ToDictionary(entry => entry.Key, entry => new Dictionary<string, ModelTestResult>(entry.Value));
            copy.Accounts = Accounts.Select(account => account.Snapshot()).ToList();
            copy.MigratedApiAccounts = new Dictionary<string, string>(MigratedApiAccounts);
            copy.DisabledCliProviders = DisabledCliProviders.ToList();
            copy.PrimaryRoute = PrimaryRoute == null ? null : PrimaryRoute.Snapshot();
            copy.FallbackRoutes = FallbackRoutes.Select(route => route.Snapshot()).ToList();
            return copy;
        }
    }

    public sealed class Note
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Text { get; set; }
        public bool IsImage { get; set; }
        public PdfReferencePage[] PdfPages { get; set; }
    }

    public sealed class Answer
    {
        public string Id { get; set; }
        public DateTime Created { get; set; }
        public string Source { get; set; }
        public string Question { get; set; }
        public string Body { get; set; }
        public string Provider { get; set; }
        public string Model { get; set; }
        public string SessionId { get; set; }
        public AnswerVariant[] Comparisons { get; set; }
    }

    internal sealed partial class Library
    {
        private const int MaxNoteChars = 1500000;
        private static readonly Regex Words = new Regex(@"[\p{L}\p{N}]{2,}", RegexOptions.Compiled);
        private static readonly HashSet<string> StopWords = new HashSet<string>(
            ("the and of or to in at on this that with you your can explain what how why for are is was were has have does " +
             "from their they them about could should would which when where please tell question solve answer these those").Split(' '));

        public readonly string Root;
        public readonly string Scratch;
        public readonly string Work;
        public readonly List<Note> Notes;
        public readonly List<Answer> Answers;
        public readonly Settings Preferences;

        public Library(string root)
        {
            Root = root;
            Scratch = Directory.CreateDirectory(Path.Combine(Root, "temp")).FullName;
            Work = Directory.CreateDirectory(Path.Combine(Root, "provider")).FullName;
            Directory.CreateDirectory(Path.Combine(Root, "notes"));
            Directory.CreateDirectory(Path.Combine(Root, "answers"));
            Preferences = Read<Settings>(Path.Combine(Root, "settings.json")) ?? new Settings();
            LoadSessions();
            if (Preferences.TranscriptionEngine == "Whisper Base") Preferences.TranscriptionEngine = "Whisper";
            // the engines are "Whisper" and "ONNX" (Nemotron or Parakeet); older settings said "Sherpa-ONNX" or "Parakeet"
            if (Preferences.TranscriptionEngine == "Parakeet") { Preferences.TranscriptionEngine = "ONNX"; Preferences.SherpaModel = "Parakeet"; }
            if (Preferences.TranscriptionEngine == "Sherpa-ONNX") Preferences.TranscriptionEngine = "ONNX";
            if (Preferences.TranscriptionEngine != "ONNX") Preferences.TranscriptionEngine = "Whisper";
            if (Preferences.SherpaModel != "Parakeet") Preferences.SherpaModel = "Nemotron";
            Notes = ReadAll<Note>("notes").OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            Answers = ReadAll<Answer>("answers").OrderByDescending(answer => answer.Created).ToList();
            foreach (Answer answer in Answers.Where(answer => sessionBook.DeletedIds.Contains(answer.SessionId)).ToArray())
            {
                Answers.Remove(answer);
                DeleteSessionAnswerFile(answer);
            }
            foreach (string path in Directory.GetFiles(Scratch))
            {
                try { if (File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-1)) File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = 16000000 }; }

        private static T Read<T>(string path) where T : class
        {
            if (!File.Exists(path)) return null;
            try { return Json().Deserialize<T>(File.ReadAllText(path)); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private IEnumerable<T> ReadAll<T>(string folder) where T : class
        {
            return Directory.GetFiles(Path.Combine(Root, folder), "*.json").Select(Read<T>).Where(item => item != null);
        }

        private static void Write(string path, object value)
        {
            string temporary = path + ".tmp";
            try
            {
                File.WriteAllText(temporary, Json().Serialize(value), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public void SaveSettings() { Write(Path.Combine(Root, "settings.json"), Preferences); }

        public void Add(Note note)
        {
            try { Write(Path.Combine(Root, "notes", note.Id + ".json"), note); }
            catch { RemoveDocumentAssets(note); throw; }
            Notes.Add(note);
            Notes.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
        }

        public void Add(Answer answer)
        {
            Write(Path.Combine(Root, "answers", answer.Id + ".json"), answer);
            int previous = Answers.FindIndex(item => item.Id == answer.Id);
            if (previous < 0) Answers.Insert(0, answer);
            else Answers[previous] = answer;
        }

        public void Remove(Note note)
        {
            File.Delete(Path.Combine(Root, "notes", note.Id + ".json"));
            Notes.Remove(note);
            RemoveDocumentAssets(note);
        }

        public void Remove(Answer answer)
        {
            File.Delete(Path.Combine(Root, "answers", answer.Id + ".json"));
            Answers.Remove(answer);
        }

        public async Task<Note> ReadNote(string path, CancellationToken cancellation)
        {
            if (new FileInfo(path).Length > 35 * 1024 * 1024) throw new InvalidDataException("Choose a file smaller than 35 MB.");
            string extension = Path.GetExtension(path).ToLowerInvariant();
            var note = new Note { Id = Guid.NewGuid().ToString("N"), Name = Path.GetFileName(path) };
            string text;
            try
            {
                switch (extension)
                {
                    case ".docx":
                    case ".pptx":
                        text = await Task.Run(() => ReadOffice(path, extension), cancellation);
                        break;
                    case ".doc":
                        text = await ReadLegacyWord(path, cancellation);
                        break;
                    case ".pdf":
                        note.PdfPages = await ReadPdfPages(path, cancellation);
                        text = string.Join("\n\n", note.PdfPages.Where(page => page.Text.Length > 0)
                            .Select(page => "Page " + page.Number + "\n" + page.Text));
                        File.Copy(path, DocumentAsset(note, ".pdf"));
                        break;
                    case ".png":
                    case ".jpg":
                    case ".jpeg":
                    case ".bmp":
                    case ".tif":
                    case ".tiff":
                        note.IsImage = true;
                        string copy = DocumentAsset(note, ".image.jpg");
                        await Task.Run(() => SaveReferenceImage(path, copy), cancellation);
                        text = await ScreenCapture.ReadText(copy, Work, cancellation);
                        break;
                    case ".txt":
                    case ".md":
                    case ".csv":
                    case ".tsv":
                        text = await Task.Run(() => File.ReadAllText(path), cancellation);
                        break;
                    default: throw new InvalidDataException("This document or image format is not supported.");
                }
                note.Text = (text ?? "").Replace("\0", "").Trim();
                if (note.Text.Length == 0 && !note.IsImage && note.PdfPages == null)
                    throw new InvalidDataException("No text was found in this document.");
                if (note.Text.Length > MaxNoteChars)
                    throw new InvalidDataException("Split this file into smaller documents before importing it.");
                cancellation.ThrowIfCancellationRequested();
                return note;
            }
            catch { RemoveDocumentAssets(note); throw; }
        }

        private static string ReadOffice(string path, string extension)
        {
            using (var input = File.OpenRead(path))
            using (var zip = new ZipArchive(input, ZipArchiveMode.Read))
            {
                var parts = zip.Entries.Where(entry => extension == ".docx"
                    ? entry.FullName == "word/document.xml"
                    : Regex.IsMatch(entry.FullName, @"^ppt/slides/slide\d+\.xml$") || Regex.IsMatch(entry.FullName, @"^ppt/notesSlides/notesSlide\d+\.xml$"));
                parts = parts.OrderBy(entry => SlideNumber(entry.FullName)).ThenByDescending(entry => entry.FullName, StringComparer.Ordinal);
                var text = new StringBuilder();
                XNamespace xmlns = extension == ".docx" ? "http://schemas.openxmlformats.org/wordprocessingml/2006/main" : "http://schemas.openxmlformats.org/drawingml/2006/main";
                int previousSlide = 0;
                foreach (ZipArchiveEntry part in parts)
                {
                    if (part.Length > 16 * 1024 * 1024) throw new InvalidDataException("This document section is too large to import.");
                    int slide = SlideNumber(part.FullName);
                    if (slide != previousSlide) { text.AppendLine("Slide " + slide); previousSlide = slide; }
                    using (var stream = part.Open())
                    {
                        var readerSettings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null };
                        using (var reader = System.Xml.XmlReader.Create(stream, readerSettings))
                            foreach (XElement paragraph in XDocument.Load(reader).Descendants(xmlns + "p"))
                                text.AppendLine(string.Concat(paragraph.Descendants(xmlns + "t").Select(run => run.Value)));
                    }
                    if (text.Length > MaxNoteChars) break;
                }
                return text.ToString();
            }
        }

        private static int SlideNumber(string name)
        {
            Match number = Regex.Match(name, @"(\d+)\.xml$");
            return number.Success ? int.Parse(number.Groups[1].Value) : 0;
        }

        private sealed class Excerpt
        {
            public string Name, Text, Location;
            public int Offset, Score, Index;
        }

        private static readonly Regex ReferenceHeadings = new Regex(
            @"(?im)^[ \t]*(?:Page[ \t]+(?<page>\d+)[ \t]*\r?$|(?<markdown>#{1,6})[ \t]+(?<title>[^\r\n]{1,100})\r?$|" +
            @"(?<section>module|unit|chapter|lecture|section|topic|subtopic)[ \t]*(?:[:–—-][ \t]*|[ \t]+(?:[0-9]+(?:\.[0-9]+)*|[ivxlcdm]+)\b)[^\r\n]{0,90}\r?$)",
            RegexOptions.Compiled);

        private static string ReferenceLocation(string text, int offset)
        {
            string page = "";
            var headings = new string[6];
            for (Match item = ReferenceHeadings.Match(text); item.Success && item.Index <= offset; item = item.NextMatch())
            {
                if (item.Groups["page"].Success) { page = "page " + item.Groups["page"].Value; continue; }
                string section = item.Groups["section"].Value.ToLowerInvariant();
                int level = item.Groups["markdown"].Success ? item.Groups["markdown"].Length - 1
                    : section == "subtopic" ? 2 : section == "topic" || section == "section" ? 1 : 0;
                headings[level] = item.Groups["title"].Success ? item.Groups["title"].Value.Trim() : item.Value.Trim();
                Array.Clear(headings, level + 1, headings.Length - level - 1);
            }
            var source = new List<string>();
            if (page.Length > 0) source.Add(page);
            string trail = string.Join(" › ", headings.Where(title => !string.IsNullOrWhiteSpace(title)).Take(3));
            if (trail.Length > 0) source.Add(trail);
            return source.Count == 0 ? "" : " · " + string.Join(" · ", source);
        }

        public static string Context(Note[] notes, string question, string history = "")
        {
            const int budget = 6500, maxExcerpts = 4, step = 1300, size = 1500;
            var terms = new HashSet<string>(Words.Matches(question.ToLowerInvariant()).Cast<Match>()
                .Select(match => match.Value).Where(word => word.Any(char.IsLetter) && !StopWords.Contains(word)));
            var prior = new HashSet<string>(Words.Matches(history.ToLowerInvariant()).Cast<Match>()
                .Select(match => match.Value).Where(word => word.Any(char.IsLetter) && !StopWords.Contains(word)));
            if (terms.Count == 0 && prior.Count == 0) return "";
            var chunks = new List<Excerpt>();
            var lectureTerms = LectureTopicTerms(question);
            for (int index = 0; index < notes.Length; index++)
            {
                Note note = notes[index];
                var lecture = FocusedLecture(note, question, lectureTerms);
                if (lecture != null)
                {
                    chunks.Add(new Excerpt { Name = note.Name, Text = lecture.Read(), Location = " · " + lecture.Label,
                        Index = index, Score = 1000 + lecture.Terms.Count });
                    continue;
                }
                var nameWords = Words.Matches(Path.GetFileNameWithoutExtension(note.Name).ToLowerInvariant()).Cast<Match>()
                    .Select(match => match.Value).Distinct().Sum(word => terms.Contains(word) ? 4 : prior.Contains(word) ? 1 : 0);
                for (int start = 0; start < note.Text.Length; start += step)
                {
                    int length = Math.Min(size, note.Text.Length - start);
                    string content = note.Text.Substring(start, length);
                    int score = nameWords + Words.Matches(content.ToLowerInvariant()).Cast<Match>()
                        .Select(match => match.Value).Distinct().Sum(word => terms.Contains(word) ? 3 : prior.Contains(word) ? 1 : 0);
                    if (score > 0) chunks.Add(new Excerpt { Name = note.Name, Text = content, Offset = start, Index = index, Score = score });
                    if (start + length == note.Text.Length) break;
                }
            }
            var ranked = chunks.OrderByDescending(c => c.Score).ThenBy(c => c.Offset).ToArray();
            var firstPerDocument = ranked.GroupBy(c => c.Index).Select(group => group.First());
            var selected = new List<string>();
            int used = 0;
            foreach (Excerpt chunk in firstPerDocument.Concat(ranked).Distinct())
            {
                string location = chunk.Location ?? ReferenceLocation(notes[chunk.Index].Text, chunk.Offset);
                string excerpt = "[" + chunk.Name + location + "]\n" + chunk.Text;
                int length = excerpt.Length + (selected.Count == 0 ? 0 : 2);
                if (used + length > budget) continue;
                selected.Add(excerpt);
                used += length;
                if (selected.Count == maxExcerpts) break;
            }
            return string.Join("\n\n", selected);
        }
    }
}
