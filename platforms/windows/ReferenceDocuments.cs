using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Margin
{
    public sealed class PdfReferencePage
    {
        public int Number { get; set; }
        public string Text { get; set; }
        public bool Visual { get; set; }
    }

    internal sealed class DocumentImage
    {
        public string Path, Label;
    }

    internal sealed partial class Library
    {
        private static readonly Regex VisualQuestion = new Regex(
            @"\b(images?|figures?|diagrams?|charts?|graphs?|photos?|pictures?|scans?|illustrations?|visuals?|boards?|frames?)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PageNumber = new Regex(@"\bpage\s+(\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private string DocumentAsset(Note note, string suffix)
        {
            Guid id;
            if (!Guid.TryParseExact(note.Id, "N", out id)) throw new InvalidDataException("Invalid document ID.");
            return Path.Combine(Root, "notes", id.ToString("N") + suffix);
        }

        private void RemoveDocumentAssets(Note note)
        {
            Guid id;
            if (!Guid.TryParseExact(note.Id, "N", out id)) return;
            foreach (var path in Directory.EnumerateFiles(Path.Combine(Root, "notes"), id.ToString("N") + ".*"))
                if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) Cli.TryDelete(path);
        }

        private async Task<PdfReferencePage[]> ReadPdfPages(string path, CancellationToken cancellation)
        {
            string python = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pdf", "python.exe");
            if (!File.Exists(python))
                throw new InvalidOperationException("PDF import is missing. Open Install Rishi to repair this copy automatically.");
            const string script = @"from pypdf import PdfReader
import json, sys
pages = []
total = 0
for number, page in enumerate(PdfReader(sys.argv[1]).pages, 1):
    text = page.extract_text() or ''
    text = text.replace(chr(0), '').strip()
    total += len(text)
    if total > 1500000:
        print('too-large')
        sys.exit(0)
    resources = page.get('/Resources', {})
    objects = resources.get('/XObject') if isinstance(resources, dict) else resources.get_object().get('/XObject')
    operations = page.get_contents()
    drawn = operations is not None and any(op in (b'S', b's', b'f', b'F', b'f*', b'B', b'B*', b'b', b'b*', b'INLINE IMAGE') for _, op in operations.operations)
    pages.append(dict(Number=number, Text=text, Visual=not text or bool(objects) or drawn))
print(json.dumps(pages, ensure_ascii=False))";
            var result = await Cli.Run(python, new[] { "-I", "-B", "-X", "utf8", "-c", script, path }, Work, null, cancellation);
            if (result.Code != 0) throw new InvalidDataException("Could not index this PDF. Check that it opens and is unlocked.");
            if (result.Output.Trim() == "too-large") throw new InvalidDataException("Split this PDF into smaller documents before importing it.");
            return new JavaScriptSerializer { MaxJsonLength = 10000000 }.Deserialize<PdfReferencePage[]>(result.Output);
        }

        private async Task<string> ReadLegacyWord(string path, CancellationToken cancellation)
        {
            const string script = @"
$word = New-Object -ComObject Word.Application
$originalSecurity = $word.AutomationSecurity
$originalLinks = $word.Options.UpdateLinksAtOpen
$originalAlerts = $word.DisplayAlerts
$document = $null
try {
    $word.AutomationSecurity = 3
    $word.Options.UpdateLinksAtOpen = $false
    $word.DisplayAlerts = 0
    $document = $word.Documents.Open($path, $false, $true, $false)
    $document.Content.Text
} finally {
    try { if ($null -ne $document) { $document.Close(0) } }
    finally {
        $word.AutomationSecurity = $originalSecurity
        $word.Options.UpdateLinksAtOpen = $originalLinks
        $word.DisplayAlerts = $originalAlerts
        $word.Quit(0)
    }
}";
            var result = await RunDocumentScript("$path = " + ScriptLiteral(path) + "\n" + script, cancellation);
            if (result.Code != 0)
                throw new InvalidDataException("Legacy .doc import needs Microsoft Word. You can also save the file as .docx and import it.");
            return result.Output;
        }

        private static string ScriptLiteral(string value) { return "'" + value.Replace("'", "''") + "'"; }

        private Task<Cli.Result> RunDocumentScript(string script, CancellationToken cancellation)
        {
            string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            string header = "$ErrorActionPreference = 'Stop'\n[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)\n";
            return Cli.Run(powershell, new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand",
                Convert.ToBase64String(Encoding.Unicode.GetBytes(header + script)) }, Work, null, cancellation);
        }

        private static void SaveReferenceImage(string source, string destination)
        {
            using (var input = Image.FromFile(source))
            {
                double ratio = Math.Min(1, 1800.0 / Math.Max(input.Width, input.Height));
                using (var copy = new Bitmap(Math.Max(1, (int)(input.Width * ratio)), Math.Max(1, (int)(input.Height * ratio)),
                    PixelFormat.Format24bppRgb))
                {
                    using (var graphics = Graphics.FromImage(copy))
                    {
                        graphics.Clear(Color.White);
                        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        graphics.DrawImage(input, 0, 0, copy.Width, copy.Height);
                    }
                    copy.Save(destination, ImageFormat.Jpeg);
                }
            }
        }

        private async Task<string> RenderReferencePage(Note note, int number, CancellationToken cancellation)
        {
            string target = DocumentAsset(note, ".page-" + number + ".png");
            if (File.Exists(target)) return target;
            string pdf = DocumentAsset(note, ".pdf");
            if (!File.Exists(pdf)) return null;
            string temporary = Path.Combine(Scratch, Guid.NewGuid().ToString("N") + ".png");
            string script = "$path = " + ScriptLiteral(pdf) + "\n$target = " + ScriptLiteral(temporary) +
                "\n$index = " + (number - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + @"
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$null = [Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType=WindowsRuntime]
$null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType=WindowsRuntime]
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation' + [char]96 + '1' } | Select-Object -First 1
$file = [IO.File]::OpenRead($path)
$pdfStream = [System.IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($file)
try {
    $operation = [Windows.Data.Pdf.PdfDocument]::LoadFromStreamAsync($pdfStream)
    $pdf = $asTask.MakeGenericMethod([Windows.Data.Pdf.PdfDocument]).Invoke($null, @($operation)).GetAwaiter().GetResult()
    $page = $pdf.GetPage([uint32]$index)
    $stream = [Windows.Storage.Streams.InMemoryRandomAccessStream]::new()
    try {
        $options = [Windows.Data.Pdf.PdfPageRenderOptions, Windows.Data.Pdf, ContentType=WindowsRuntime]::new()
        $options.DestinationWidth = [uint32]([Math]::Max(1, 1800 * $page.Size.Width / [Math]::Max($page.Size.Width, $page.Size.Height)))
        $options.DestinationHeight = [uint32]([Math]::Max(1, 1800 * $page.Size.Height / [Math]::Max($page.Size.Width, $page.Size.Height)))
        $action = $page.RenderToStreamAsync($stream, $options)
        $waitForAction = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and -not $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' } | Select-Object -First 1
        $waitForAction.Invoke($null, @($action)).GetAwaiter().GetResult()
        $readable = [System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($stream.GetInputStreamAt(0))
        $output = [IO.File]::Create($target)
        try { $readable.CopyTo($output) } finally { $output.Dispose(); $readable.Dispose() }
    } finally { $stream.Dispose(); $page.Dispose() }
} finally { $pdfStream.Dispose(); $file.Dispose() }";
            try
            {
                var result = await RunDocumentScript(script, cancellation).ConfigureAwait(false);
                if (result.Code != 0 || !File.Exists(temporary)) return null;
                if (!File.Exists(pdf)) return null;
                try { File.Move(temporary, target); }
                catch (IOException) { if (!File.Exists(target)) return null; }
                return target;
            }
            finally { Cli.TryDelete(temporary); }
        }

        private sealed class ImageCandidate
        {
            public Note Note;
            public int Page, Score;
        }

        private static readonly Regex ReferenceFiller = new Regex(
            @"\b(pages?|documents?|pdfs?|files?|notes?|explain|define|describe|show|find|compare|look|check|attached|uploaded|relevant|using|based|both|two)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static HashSet<string> SearchTerms(string value)
        {
            return new HashSet<string>(Words.Matches(value.ToLowerInvariant()).Cast<Match>()
                .Select(match => match.Value).Where(word => !StopWords.Contains(word)));
        }

        internal async Task<DocumentImage[]> ReferenceImages(Note[] notes, string question, string textContext, CancellationToken cancellation)
        {
            var pageMatch = PageNumber.Match(question);
            int wantedPage = pageMatch.Success ? int.Parse(pageMatch.Groups[1].Value) : 0;
            bool requested = VisualQuestion.IsMatch(question);
            var terms = SearchTerms(ReferenceFiller.Replace(VisualQuestion.Replace(PageNumber.Replace(question, " "), " "), " "));
            int minimumMatches = Math.Max(1, Math.Min(2, terms.Count));
            bool matchingText = SearchTerms(textContext).Count(terms.Contains) >= minimumMatches;
            Note[] visual = notes.Where(note => note.IsImage || note.PdfPages != null).ToArray();
            Note[] named = visual.Where(note => Regex.IsMatch(question, @"(?<![\p{L}\p{N}])" +
                Regex.Escape(Path.GetFileNameWithoutExtension(note.Name)) + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase)).ToArray();
            if (named.Length > 0) visual = named;
            int pdfCount = visual.Count(note => note.PdfPages != null);
            var candidates = new List<ImageCandidate>();
            var lectureTerms = LectureTopicTerms(question);
            bool wantsLectureBoard = requested || LectureMethod.IsMatch(question);
            foreach (var note in visual)
            {
                bool namedFile = named.Contains(note);
                int title = SearchTerms(Path.GetFileNameWithoutExtension(note.Name)).Count(terms.Contains);
                if (note.IsImage)
                {
                    int recognized = SearchTerms(note.Text ?? "").Count(terms.Contains);
                    if (namedFile || ((requested || !matchingText) && Math.Max(title, recognized) >= minimumMatches))
                        candidates.Add(new ImageCandidate { Note = note, Score = title * 4 + recognized * 3 + (namedFile ? 100 : 0) });
                    continue;
                }
                var lecture = FocusedLecture(note, question, lectureTerms);
                if (lecture != null && wantsLectureBoard)
                {
                    var board = LectureBoard(note, lecture);
                    if (board != null) candidates.Add(board);
                    continue;
                }
                foreach (var page in note.PdfPages)
                {
                    if (wantedPage > 0 && page.Number != wantedPage) continue;
                    bool specified = wantedPage > 0 && (namedFile || pdfCount == 1);
                    if (!page.Visual && !specified) continue;
                    var words = SearchTerms(page.Text);
                    int direct = words.Count(terms.Contains);
                    bool pageMatchIsStrong = direct >= minimumMatches;
                    bool thinText = words.Count < 35;
                    bool scannedMatch = page.Text.Length == 0 && (namedFile || (requested && title >= minimumMatches));
                    bool namedVisual = namedFile && requested && (terms.Count == 0 ||
                        SearchTerms(ReferenceFiller.Replace(VisualQuestion.Replace(Path.GetFileNameWithoutExtension(note.Name), " "), " ")).IsSupersetOf(terms));
                    if (specified || scannedMatch || namedVisual || (pageMatchIsStrong && (requested || thinText)))
                        candidates.Add(new ImageCandidate { Note = note, Page = page.Number,
                            Score = direct * 3 + title + (specified || namedFile ? 100 : 0) });
                }
            }
            int limit = requested && Regex.IsMatch(question, @"\b(compare|both|two)\b", RegexOptions.IgnoreCase) ? 2 : 1;
            var images = new List<DocumentImage>();
            foreach (var pick in candidates.OrderByDescending(candidate => candidate.Score).Take(limit))
            {
                cancellation.ThrowIfCancellationRequested();
                string copy = pick.Page == 0 ? DocumentAsset(pick.Note, ".image.jpg")
                    : await RenderReferencePage(pick.Note, pick.Page, cancellation).ConfigureAwait(false);
                if (copy == null || !File.Exists(copy)) continue;
                images.Add(new DocumentImage { Path = copy, Label = pick.Note.Name + (pick.Page == 0 ? "" : " · page " + pick.Page) });
                if (images.Count == 2) break;
            }
            return images.ToArray();
        }
    }
}