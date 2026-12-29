// From Passenger 72381699e src/Passenger.App/Endpoints/HttpFile.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words. Left out: criteria (# @expect), the requests written for ASP.NET routes and the lines HttpFileEdit
// changes. Wayfarer's own: # @timeout and # @no-redirect as IntelliJ IDEA writes them, which lines a request is on, and
// the most of a file that is read.
using System.Globalization;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>A request written in an .http or .rest file: its method, URL, headers and body as written, <c>{{variables}}</c>
/// still in them (<see cref="HttpVariables"/> fills them as it is sent). Lines count from 0: <see cref="Line"/> is its
/// request line's, and it reaches from <see cref="From"/> (its separator, or its comments) to <see cref="To"/>.</summary>
public sealed record HttpFileRequest(string File, int Line, string Name, string Method, string Url,
    IReadOnlyList<KeyValuePair<string, string>> Headers, string Body)
{
    public int From { get; init; } = Line;

    public int To { get; init; } = Line;

    /// <summary>Each header's line, in <see cref="Headers"/>' order.</summary>
    public IReadOnlyList<int> HeaderLines { get; init; } = [];

    /// <summary>How long it waits, where <c># @timeout</c> says; null for the usual.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Whether a redirect is followed: not where <c># @no-redirect</c> says so.</summary>
    public bool FollowsRedirects { get; init; } = true;

    /// <summary>What a mark or a row calls it: its name, else its method and URL, any secret written out in it masked.</summary>
    public string Title => Name.Length > 0 ? Name : RequestSecrets.Shown($"{Method} {Url}");
}

/// <summary>A line of an .http or .rest file that does not read as what it says: its line and the columns of what does not
/// read, from 0, and why.</summary>
public sealed record HttpFileProblem(int Line, int Column, int Length, string Why);

/// <summary>An .http or .rest file read: its requests in order and the variables it sets (<c>@host = localhost</c>). What
/// the file cannot mean (a block with no request line) is passed over.</summary>
public sealed record HttpFile(string Path, IReadOnlyDictionary<string, string> Variables, IReadOnlyList<HttpFileRequest> Requests)
{
    /// <summary>The most of a file read, in characters: a longer one has no requests, so that a dump named .http holds
    /// nothing up as it is typed in.</summary>
    public const int MostRead = 4 * 1024 * 1024;

    /// <summary>The longest a request may be given to wait.</summary>
    public static readonly TimeSpan LongestTimeout = TimeSpan.FromHours(1);

    public IReadOnlyList<HttpFileProblem> Problems { get; init; } = [];

    /// <summary>Whether a file is one of HTTP requests, by its extension.</summary>
    public static bool Is(string path) => Passenger.Core.PathNames.HasExtension(path, [".http", ".rest"]);

    /// <summary>The methods offered by name, QUERY (RFC 9110's safe method with a body) among them.</summary>
    public static readonly IReadOnlyList<string> Methods = ["GET", "POST", "PUT", "PATCH", "DELETE", "QUERY", "HEAD", "OPTIONS", "TRACE"];

    /// <summary>A request line's first word read as its method: one of <see cref="Methods"/> in any case, as that one is
    /// named, or another written as a method is (capitals and hyphens: PROPFIND) as written; null for no method.</summary>
    public static string? MethodOf(string word) =>
        Methods.FirstOrDefault(m => m.Equals(word, StringComparison.OrdinalIgnoreCase))
        ?? (word is [>= 'A' and <= 'Z', ..] && word.All(c => char.IsAsciiLetterUpper(c) || c == '-') ? word : null);

    /// <summary>The request a line is on: the one whose block holds it; null between and before them.</summary>
    public HttpFileRequest? At(int line) => Requests.FirstOrDefault(r => r.From <= line && line <= r.To);

    public static HttpFile Parse(string path, string text)
    {
        Dictionary<string, string> variables = new(StringComparer.Ordinal);
        List<HttpFileRequest> requests = [];
        List<HttpFileProblem> problems = [];
        if (text.Length > MostRead)
        {
            return new HttpFile(path, variables, requests)
            {
                Problems = [new HttpFileProblem(0, 0, 0, $"This file is too long to read requests from ({Passenger.Core.Sizes.Said(MostRead)} at most)")],
            };
        }
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        int start = 0;
        string separatorName = string.Empty;
        for (int i = 0; i <= lines.Length; i++)
        {
            if (i == lines.Length || lines[i].StartsWith("###", StringComparison.Ordinal))
            {
                if (Block(path, lines, start, i, separatorName, variables, problems) is { } request)
                {
                    requests.Add(request with { From = Math.Max(0, start - 1), To = i - 1 });
                }
                if (i < lines.Length)
                {
                    separatorName = lines[i].Trim('#', ' ', '\t');
                    start = i + 1;
                }
            }
        }
        return new HttpFile(path, variables, requests) { Problems = problems };
    }

    /// <summary>One block between separators: comments, tags and variables, the request line and the URL's continuation
    /// lines, headers up to a blank line, then the body, less any response handler after it.</summary>
    private static HttpFileRequest? Block(string path, string[] lines, int from, int to, string name, Dictionary<string, string> variables,
        List<HttpFileProblem> problems)
    {
        TimeSpan? timeout = null;
        bool follows = true;
        int i = from;
        for (; i < to; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0)
            {
                continue;
            }
            if (Comment(line) is { } comment)
            {
                if (Tagged(comment, "@name") is { } named)
                {
                    name = named;
                }
                else if (Tagged(comment, "@no-redirect") is not null)
                {
                    follows = false;
                }
                else if (Tagged(comment, "@timeout") is { } waits)
                {
                    timeout = TimeoutOf(waits);
                    if (timeout is null)
                    {
                        problems.Add(new HttpFileProblem(i, lines[i].TrimEnd().Length - waits.Length, waits.Length,
                            "A timeout is a number of seconds, or one with ms, s or m after it, up to an hour"));
                    }
                }
                continue;
            }
            if (line.StartsWith('@') && line.IndexOf('=') is > 1 and int equals)
            {
                variables[line[1..equals].Trim()] = line[(equals + 1)..].Trim();
                continue;
            }
            break;
        }
        if (i >= to)
        {
            return null;
        }
        int requestLine = i;
        (string method, string url) = RequestLine(lines[i].Trim());
        i++;
        // A long URL goes on over lines that start with whitespace and a ? or &.
        for (; i < to && lines[i].Length > 0 && char.IsWhiteSpace(lines[i][0]) && lines[i].TrimStart() is ['?' or '&', ..] more; i++)
        {
            url += more.Trim();
        }
        if (url.LastIndexOf(' ') is >= 0 and var version && url.AsSpan(version + 1).StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase))
        {
            // The version ends the last of those lines.
            url = url[..version].TrimEnd();
        }
        List<KeyValuePair<string, string>> headers = [];
        List<int> headerLines = [];
        for (; i < to && lines[i].Trim().Length > 0; i++)
        {
            string line = lines[i].Trim();
            if (Comment(line) is not null)
            {
                continue;
            }
            int colon = line.IndexOf(':');
            if (colon > 0)
            {
                headers.Add(new(line[..colon].Trim(), line[(colon + 1)..].Trim()));
                headerLines.Add(i);
            }
            else
            {
                problems.Add(new HttpFileProblem(i, lines[i].IndexOf(line, StringComparison.Ordinal), line.Length, "A header is written as Name: value, and a blank line comes before the body"));
            }
        }
        List<string> body = [];
        bool script = false;
        for (i++; i < to; i++)
        {
            string line = lines[i];
            string trimmed = line.Trim();
            if (script)
            {
                script = !trimmed.EndsWith("%}", StringComparison.Ordinal);
                continue;
            }
            // A response handler (> {% … %} or > file.js) and a response reference (<> file) are no part of the body.
            if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed.StartsWith(">{%", StringComparison.Ordinal) || trimmed.StartsWith("<> ", StringComparison.Ordinal))
            {
                script = trimmed.Contains("{%", StringComparison.Ordinal) && !trimmed.EndsWith("%}", StringComparison.Ordinal);
                continue;
            }
            body.Add(line);
        }
        while (body.Count > 0 && body[^1].Trim().Length == 0)
        {
            body.RemoveAt(body.Count - 1);
        }
        return new HttpFileRequest(path, requestLine, name, method, url, headers, string.Join("\n", body))
        {
            HeaderLines = headerLines,
            Timeout = timeout,
            FollowsRedirects = follows,
        };
    }

    /// <summary>"POST https://x/y HTTP/1.1", or a URL alone, which is a GET.</summary>
    internal static (string Method, string Url) RequestLine(string line)
    {
        string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int first = 0;
        string method = "GET";
        if (parts.Length > 1 && MethodOf(parts[0]) is { } written)
        {
            method = written;
            first = 1;
        }
        int last = parts.Length;
        if (last - first > 1 && parts[^1].StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase))
        {
            last--;
        }
        return (method, string.Join(" ", parts[first..last]));
    }

    /// <summary>A <c># @timeout</c>'s time: seconds, or a number with ms, s or m; null for none that may be waited.</summary>
    private static TimeSpan? TimeoutOf(string written)
    {
        string number = written.TrimEnd('m', 's', ' ');
        double each = written[number.Length..].Trim() switch { "" or "s" => 1000, "ms" => 1, "m" => 60_000, _ => 0 };
        return double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double given)
            && given * each is >= 1 and var ms && ms <= LongestTimeout.TotalMilliseconds ? TimeSpan.FromMilliseconds(ms) : null;
    }

    internal static string? Comment(string line) =>
        line.StartsWith('#') ? line[1..].Trim() : line.StartsWith("//", StringComparison.Ordinal) ? line[2..].Trim() : null;

    private static string? Tagged(string comment, string tag) =>
        comment.StartsWith(tag, StringComparison.Ordinal) && (comment.Length == tag.Length || char.IsWhiteSpace(comment[tag.Length]))
            ? comment[tag.Length..].Trim()
            : null;
}
