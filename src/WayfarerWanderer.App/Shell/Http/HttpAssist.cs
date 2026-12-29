// From Passenger 72381699e src/Passenger.App/CSharp/HttpAssist.cs, MIT (notices/Passenger/LICENSE): completion between an
// .http file's braces. Wayfarer's own: methods and header names, a variable's hover, and the marks. Left out: going between
// a request and its route.
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>The editor's help in an .http or .rest file. Between braces it offers the file's requests by name, its variables
/// and its environments' (never their values), and a request variable's parts in turn: <c>response</c> or <c>request</c>,
/// <c>body</c> or <c>headers</c>, then the headers and top members its request's last exchange had. It offers a request's
/// methods and header names, says where a variable is set, and marks what a line does wrong and a secret typed out.</summary>
/// <param name="folder">The open folder, up to which environment files are looked for.</param>
/// <param name="sentOf">The last exchange of each named request of a file; asked for on the window's thread.</param>
/// <param name="typed">The open environment files' unsaved text; asked for on the window's thread.</param>
internal sealed class HttpAssist(Func<string?> folder, Func<string, IReadOnlyDictionary<string, SentExchange>> sentOf, Func<IReadOnlyDictionary<string, string>> typed) : IFileAssist
{
    // The protocol's numbers for an item's kind.
    private const int Field = 5, Variable = 6, Property = 10, Value = 12, Keyword = 14, Reference = 18;

    private static readonly string[] HeaderNames =
    [
        "Accept", "Accept-Encoding", "Accept-Language", "Authorization", "Cache-Control", "Content-Encoding", "Content-Type", "Cookie", "If-Match",
        "If-Modified-Since", "If-None-Match", "Origin", "Referer", "User-Agent", "X-Request-ID",
    ];

    private static readonly string[] MediaTypes =
        ["application/json", "application/xml", "application/x-www-form-urlencoded", "multipart/form-data; boundary=boundary", "text/plain"];

    private static readonly (string Name, string Said)[] Made =
    [
        ("$uuid", "A new UUID each time."), ("$timestamp", "The time now, in seconds since 1970."), ("$isoTimestamp", "The time now, in ISO 8601."),
        ("$randomInt", "A number from 0 to 999."), ("$processEnv ", "A variable of your own environment, by its name. You are asked before it is sent."),
    ];

    public bool Owns(string path) => HttpFile.Is(path);

    public string WordCharacters => "-_$*.[]'\"/@";

    public (int Start, int End)? Spot(string text, int caret)
    {
        (string line, int lineStart) = LineAt(text, caret);
        string before = line[..(caret - lineStart)];
        if (Braces(before) is { } start)
        {
            int part = PartOf(before[start..], text);
            int end = caret;
            while (end < text.Length && text[end] is not ('}' or '\n' or '\r' or ' ' or '\t'))
            {
                end++;
            }
            return (lineStart + start + part, end);
        }
        if (InHead(text, lineStart) && !before.TrimStart().Contains(' ') && before.All(c => char.IsLetter(c) || c is '-' or ' '))
        {
            return (lineStart + before.Length - before.TrimStart().Length, caret);
        }
        return InHead(text, lineStart) && MediaTypeSpot(before) is { } value ? (lineStart + value, caret) : null;
    }

    public bool Opens(string text, int caret, char typed)
    {
        (string line, int lineStart) = LineAt(text, caret);
        string before = line[..(caret - lineStart)];
        return Braces(before) is { } start
            // Opened by the second brace, by the dot that ends a part, or by a name's first character after the braces.
            ? typed is '{' or '.' || (before.Length - start == 1 && !char.IsWhiteSpace(typed))
            : Spot(text, caret) is { } spot && (caret - spot.Start == 1 || (typed == ' ' && MediaTypeSpot(before) is not null));
    }

    public async Task<IReadOnlyList<AssistItem>> ItemsAsync(string path, string text, int caret, CancellationToken cancel)
    {
        (string line, int lineStart) = LineAt(text, caret);
        string before = line[..(caret - lineStart)];
        if (Braces(before) is not { } start)
        {
            if (MediaTypeSpot(before) is not null)
            {
                return [.. MediaTypes.Select(t => new AssistItem(t, Value, null, "A body's or an answer's type."))];
            }
            return AfterRequestLine(text, lineStart)
                ? [.. HeaderNames.Select(h => new AssistItem(h, Property, null, "A header of the request.") { Insert = line[(caret - lineStart)..].TrimStart().StartsWith(':') ? h : h + ": " })]
                : [.. HttpFile.Methods.Select(m => new AssistItem(m, Keyword, null, "Begins a request: the method, then its URL.") { Insert = m + " " })];
        }
        string? root = folder();
        IReadOnlyDictionary<string, SentExchange> sent = sentOf(path);
        IReadOnlyDictionary<string, string> open = typed();
        string written = before[start..];
        int end = caret;
        while (end < text.Length && text[end] is not ('}' or '\n' or '\r' or ' ' or '\t'))
        {
            end++;
        }
        string closing = "}}"[Math.Min(2, text.AsSpan(end).Length - text.AsSpan(end).TrimStart('}').Length)..];
        // Off the window's thread: the environments' names are read from their files.
        return await BackgroundWork.Run(() => Between(written, HttpFile.Parse(path, text), root is null ? [] : HttpVariables.EnvironmentNames(path, root, open), sent, closing), cancel);
    }

    /// <summary>What completes a reference written so far between braces.</summary>
    private static List<AssistItem> Between(string written, HttpFile file, IReadOnlyList<(string Name, string File)> environment,
        IReadOnlyDictionary<string, SentExchange> sent, string closing)
    {
        List<AssistItem> items = [];
        HttpFileRequest[] named = [.. file.Requests.Where(r => r.Name.Length > 0).DistinctBy(r => r.Name, StringComparer.Ordinal)];
        string? request = named.Select(r => r.Name).Where(n => written.StartsWith(n + ".", StringComparison.Ordinal)).MaxBy(n => n.Length);
        if (request is null)
        {
            foreach (string variable in file.Variables.Keys)
            {
                Add(variable, Variable, null, "Set in this file.");
            }
            foreach ((string name, string set) in environment.Where(v => !file.Variables.ContainsKey(v.Name)).DistinctBy(v => v.Name))
            {
                Add(name, Variable, Path.GetFileName(set), $"Set by an environment in {Path.GetFileName(set)}.");
            }
            foreach (HttpFileRequest each in named)
            {
                Add(each.Name, Reference, RequestSecrets.Shown($"{each.Method} {each.Url}"), "A request of this file: goes on to what it sent or was answered.", goesOn: true);
            }
            foreach ((string name, string said) in Made)
            {
                items.Add(new AssistItem(name.Trim(), Keyword, null, said) { Insert = name.EndsWith(' ') ? name : name + closing });
            }
            return items;
        }
        string[] parts = written[(request.Length + 1)..].Split('.', 3);
        if (parts.Length == 1)
        {
            Add("response", Keyword, null, "What the request was last answered.", goesOn: true);
            Add("request", Keyword, null, "What the request last sent.", goesOn: true);
        }
        else if (parts[0] is "response" or "request" && parts.Length == 2)
        {
            Add("body", Keyword, null, "The whole body, or a part of it by its path.", goesOn: true);
            Add("headers", Keyword, null, "A header by its name.", goesOn: true);
        }
        else if (parts[0] is "response" or "request" && sent.GetValueOrDefault(request) is var exchange)
        {
            bool answer = parts[0] == "response";
            if (parts[1] == "headers")
            {
                IEnumerable<string> headers = exchange is null ? [] : answer ? exchange.Answer.Headers.Select(h => h.Key) : exchange.Call.Headers.Select(h => h.Name);
                foreach (string header in headers.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    Add(header, Property, null, "A header it had when last sent.");
                }
            }
            else if (parts[1] == "body")
            {
                Add("*", Value, null, "The whole body.");
                foreach (string path in exchange is null || (answer && exchange.Answer.LetGo) ? [] : RequestVariables.TopPaths(answer ? exchange.Answer.Text() : exchange.Call.WrittenBody))
                {
                    Add(path, Field, null, "A member the body had when last sent.");
                }
            }
        }
        return items;

        void Add(string label, int kind, string? detail, string said, bool goesOn = false) =>
            items.Add(new AssistItem(label, kind, detail, said) { Insert = label + (goesOn ? "." : closing) });
    }

    /// <summary>What a variable under the pointer is and where it is set; its value only where it is no secret.</summary>
    public async Task<string?> HoverAsync(string path, TextSnapshot text, bool modified, int offset, CancellationToken cancel)
    {
        string all = text.ToString();
        (string line, int lineStart) = LineAt(all, offset);
        int at = offset - lineStart;
        int open = at + 1 < line.Length && line.AsSpan(at).StartsWith("{{", StringComparison.Ordinal) ? at : line.LastIndexOf("{{", Math.Min(at, line.Length - 1 < 0 ? 0 : line.Length - 1), StringComparison.Ordinal);
        int close = open < 0 ? -1 : line.IndexOf("}}", open, StringComparison.Ordinal);
        if (close < 0 || close + 2 <= at)
        {
            return null;
        }
        string name = line[(open + 2)..close].Trim();
        string? root = folder();
        IReadOnlyDictionary<string, string> unsaved = typed();
        return await BackgroundWork.Run(() =>
        {
            HttpFile file = HttpFile.Parse(path, all);
            if (file.Variables.TryGetValue(name, out string? value))
            {
                return $"`{name}`, set in this file{(RequestSecrets.Named(name) || RequestSecrets.WrittenOut(name, value) ? string.Empty : $" to `{TextCuts.To(value.Replace('`', '\''), 200)}`")}";
            }
            string[] set = root is null ? [] : [.. HttpVariables.EnvironmentNames(path, root, unsaved).Where(v => v.Name == name).Select(v => $"`{Path.GetFileName(v.File)}`").Distinct()];
            if (set.Length > 0)
            {
                return $"`{name}`, set by the environments of {string.Join(" and ", set)}";
            }
            string known = name.StartsWith("$env.", StringComparison.Ordinal) ? "$processEnv " : name is "$guid" or "$random.uuid" ? "$uuid" : name;
            return Made.FirstOrDefault(m => known.StartsWith(m.Name, StringComparison.Ordinal)) is { Name: not null } made ? $"`{name}`: {made.Said}"
                : RequestVariables.Read(name, [.. file.Requests.Select(r => r.Name).Where(n => n.Length > 0)]) is { } reference
                    ? $"`{name}`: taken from what `{reference.Request}` {(reference.Response ? "was last answered" : "last sent")}" : null;
        }, cancel);
    }

    /// <summary>What a line of the file does wrong, and each secret typed out in it.</summary>
    public Task<IReadOnlyList<Marker>> MarksAsync(string path, TextSnapshot text, CancellationToken cancel) => BackgroundWork.Run<IReadOnlyList<Marker>>(() =>
    {
        HttpFile file = HttpFile.Parse(path, text.ToString());
        List<Marker> marks = [];
        foreach (HttpFileProblem problem in file.Problems.Where(p => p.Line < text.LineCount))
        {
            int start = text.GetLineStart(problem.Line) + problem.Column;
            marks.Add(new Marker(TextRange.FromBounds(start, Math.Min(text.Length, start + problem.Length)), MarkerKind.Warning, problem.Why));
        }
        const string Typed = "This secret is written in the file, which may be committed: keep it in " + HttpVariables.PrivateFile + " and name it here in braces";
        for (int i = 0; i < text.LineCount; i++)
        {
            cancel.ThrowIfCancellationRequested();
            string line = LineOf(i);
            if (line.TrimStart().StartsWith('@') && line.IndexOf('=') is > 1 and var equals && line[..equals].Trim()[1..].Trim() is var variable
                && file.Variables.ContainsKey(variable) && RequestSecrets.WrittenOut(variable, line[(equals + 1)..].Trim()))
            {
                Mark(i, line, equals + 1);
            }
        }
        foreach (HttpFileRequest request in file.Requests)
        {
            string line = LineOf(request.Line);
            if (RequestSecrets.Shown(request.Url) != request.Url && line.IndexOf(request.Url, StringComparison.Ordinal) is >= 0 and var url)
            {
                Mark(request.Line, line, url);
            }
            foreach (int at in request.HeaderLines)
            {
                string header = LineOf(at);
                if (header.IndexOf(':') is > 0 and var colon && RequestSecrets.WrittenOut(header[..colon].Trim(), header[(colon + 1)..].Trim()))
                {
                    Mark(at, header, colon + 1);
                }
            }
        }
        return marks;

        string LineOf(int at)
        {
            int start = text.GetLineStart(at);
            return text.GetText(start, (at + 1 < text.LineCount ? text.GetLineStart(at + 1) : text.Length) - start).TrimEnd('\r', '\n');
        }

        void Mark(int at, string line, int from)
        {
            string value = line[from..];
            int start = text.GetLineStart(at) + from + value.Length - value.TrimStart().Length;
            marks.Add(new Marker(TextRange.FromBounds(start, text.GetLineStart(at) + line.TrimEnd().Length), MarkerKind.Warning, Typed));
        }
    }, cancel);

    private static (string Line, int Start) LineAt(string text, int caret)
    {
        int start = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        int end = text.IndexOf('\n', caret);
        return (text[start..(end < 0 ? text.Length : end)].TrimEnd('\r').PadRight(caret - start), start);
    }

    /// <summary>Where a reference between braces begins in the line up to the caret (after <c>{{</c> and any spaces); null
    /// where the caret is between no braces.</summary>
    private static int? Braces(string before)
    {
        int open = before.LastIndexOf("{{", StringComparison.Ordinal);
        if (open < 0 || before.IndexOf("}}", open, StringComparison.Ordinal) >= 0)
        {
            return null;
        }
        int start = open + 2;
        while (start < before.Length && before[start] == ' ')
        {
            start++;
        }
        return start;
    }

    /// <summary>Where the part being written begins in a reference: a request variable's parts are written one at a time, each
    /// after a dot, and a body's path is one part whatever dots it has.</summary>
    private static int PartOf(string written, string text)
    {
        if (!written.Contains('.')
            || HttpFile.Parse("_.http", text).Requests.Select(r => r.Name).Where(n => n.Length > 0 && written.StartsWith(n + ".", StringComparison.Ordinal)).MaxBy(n => n.Length) is not { } request)
        {
            return 0;
        }
        int at = request.Length + 1;
        for (int dots = 0; dots < 2 && written.IndexOf('.', at) is >= 0 and var dot; dots++)
        {
            at = dot + 1;
        }
        return at;
    }

    private static int? MediaTypeSpot(string before)
    {
        int colon = before.IndexOf(':');
        if (colon < 0 || before[..colon].Trim().ToLowerInvariant() is not ("content-type" or "accept"))
        {
            return null;
        }
        int start = colon + 1;
        while (start < before.Length && before[start] == ' ')
        {
            start++;
        }
        return before.AsSpan(start).Contains(' ') ? null : start;
    }

    /// <summary>Whether a line is where a request line or a header goes: no blank line parts it from the request line over it,
    /// or no request has begun since the last <c>###</c>.</summary>
    private static bool InHead(string text, int lineStart) => HeadOf(text, lineStart) is not null;

    private static bool AfterRequestLine(string text, int lineStart) => HeadOf(text, lineStart) == true;

    /// <summary>True among a request's headers, false where its request line goes, null in its body.</summary>
    private static bool? HeadOf(string text, int lineStart)
    {
        bool blank = false;
        int end = lineStart;
        while (end > 0)
        {
            int start = end - 1 == 0 ? 0 : text.LastIndexOf('\n', end - 2) + 1;
            ReadOnlySpan<char> line = text.AsSpan(start, end - start).Trim();
            end = start;
            if (line.StartsWith("###"))
            {
                return false;
            }
            if (line.IsEmpty)
            {
                blank = true;
            }
            else if (line[0] is not ('#' or '@') && !line.StartsWith("//") && (HttpFile.MethodOf(line.ToString().Split(' ')[0]) is not null || line.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
            {
                return blank ? null : true;
            }
        }
        return false;
    }
}
