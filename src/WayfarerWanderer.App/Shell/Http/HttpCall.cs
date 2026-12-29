// From Passenger 72381699e src/Passenger.App/Endpoints/EndpointClient.cs, MIT (notices/Passenger/LICENSE): a request made
// ready to send. Wayfarer's own: what it shows with its secrets masked, files among a multipart body's parts, a file outside
// the folder refused rather than asked about, Basic credentials encoded, and a URL's own sent as a header.
using System.Text;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>A header of a request: as it is sent, and as it is shown.</summary>
public sealed record HttpCallHeader(string Name, string Value, string Shown);

/// <summary>A piece of a body: text, or a file of the folder read as the request is sent.</summary>
public sealed record HttpBodyPiece(string Text, string? File = null)
{
    /// <summary>The file as the request names it, any secret in it masked.</summary>
    public string Shown { get; init; } = string.Empty;
}

/// <summary>A request ready to send: every variable filled in, what it takes from the person's environment, and its words
/// for a list or the log, each secret in them dots.</summary>
public sealed partial record HttpCall
{
    public required string Method { get; init; }

    public required Uri Url { get; init; }

    public required string ShownUrl { get; init; }

    /// <summary>The request's name, else its method and URL as shown.</summary>
    public required string Title { get; init; }

    /// <summary>The .http file it is written in, its name there (empty for none) and its line.</summary>
    public required string File { get; init; }

    public required string Name { get; init; }

    public int Line { get; init; }

    /// <summary>The open folder, which every file it names must be in.</summary>
    public required string Root { get; init; }

    public IReadOnlyList<HttpCallHeader> Headers { get; init; } = [];

    public IReadOnlyList<HttpBodyPiece> Body { get; init; } = [];

    /// <summary>The body as written, its variables filled in and a file in it by its line.</summary>
    public string WrittenBody { get; init; } = string.Empty;

    public string ShownBody { get; init; } = string.Empty;

    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    public bool FollowsRedirects { get; init; } = true;

    /// <summary>The variables of the person's environment that go in it, those not set among them.</summary>
    public IReadOnlyList<string> Environment { get; init; } = [];

    public IReadOnlyList<string> Unset { get; init; } = [];

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Where it goes, as a question or an answer to it names the place: scheme, host and port.</summary>
    public string Origin => OriginOf(Url);

    internal static string OriginOf(Uri url) => $"{url.Scheme}://{url.Host}:{url.Port}";

    /// <summary>A request of a file made ready in an environment's variables and its file's requests' last exchanges, or why
    /// it cannot be sent. Reads no file, so it runs anywhere.</summary>
    public static (HttpCall? Call, string? Problem) Prepare(HttpFileRequest request, IReadOnlyDictionary<string, HttpVariable> variables, string root,
        FileRequests? requests = null)
    {
        HttpVariables.Filling filling = new() { Requests = requests ?? FileRequests.None };
        Filled Fill(string text) => HttpVariables.Resolve(text, variables, filling);

        Filled url = Fill(request.Url);
        List<(string Name, Filled Value)> headers = [.. request.Headers.Select(h => (Fill(h.Key).Value.Trim(), Fill(h.Value)))];
        string contentType = headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value.Value ?? string.Empty;
        bool multipart = MultipartBody.BoundaryOf(contentType) is not null;

        // The lines that name files are those written in the file, so a value (an earlier answer's) can never name one.
        string marker = $"\u0001{Guid.NewGuid():N}\u0001";
        List<string> files = [];
        string written = request.Body;
        if (multipart || !written.Trim().Contains('\n'))
        {
            written = FileLine().Replace(written, line =>
            {
                files.Add(line.Groups["path"].Value.Trim());
                return marker;
            });
        }
        Filled body = Fill(written);
        List<Filled> named = [.. files.Select(Fill)];
        if (filling.Overflowed)
        {
            return (null, $"The request's variables fill in more than {Sizes.Said(HttpVariables.MostFilledIn)}: does one name another over and over?");
        }
        if (filling.Unresolved.Count > 0)
        {
            string first = filling.Unresolved.First();
            return (null, $"No value for {string.Join(", ", filling.Unresolved.Select(u => "{{" + u + "}}"))}: choose an environment, or set it in the file (@{first} = …) or in {HttpVariables.PublicFile}");
        }
        if (filling.Unread is [(string unread, string why), ..])
        {
            return (null, $"No value for {unread}: {why}");
        }
        if (filling.Unsent is [(string unsent, string before), ..])
        {
            return (null, $"No value for {unsent}: send {before} first");
        }
        if (FilledFileLine().Match(request.Body) is { Success: true } filled && (multipart || filled.Index == request.Body.Length - request.Body.TrimStart().Length))
        {
            return (null, "Variables inside a body's file (<@) are not filled in: write < before its path to send it as it is");
        }

        string sentUrl = url.Value.Trim();
        string shownUrl = url.Shown.Trim();
        if (!Scheme().IsMatch(sentUrl))
        {
            (sentUrl, shownUrl) = ("http://" + sentUrl, "http://" + shownUrl);
        }
        shownUrl = RequestSecrets.Shown(shownUrl);
        if (!Uri.TryCreate(sentUrl, UriKind.Absolute, out Uri? address) || address.Scheme is not ("http" or "https") || address.Host.Length == 0)
        {
            return (null, $"\"{shownUrl}\" is no http or https URL");
        }

        List<HttpCallHeader> sent = [];
        foreach ((string name, Filled value) in headers)
        {
            if (value.Value.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0 || !Token().IsMatch(name))
            {
                return (null, $"The header {RequestSecrets.Shown(TextCuts.To(name.ReplaceLineEndings(" "), 60))} cannot be sent: its name or value holds a character no header may");
            }
            string given = name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase)
                ? Encoded(value.Value) : value.Value;
            sent.Add(new HttpCallHeader(name, given, RequestSecrets.Header(name, value.Shown)));
        }
        if (address.UserInfo.Length > 0)
        {
            // .NET sends none of a URL's credentials: they go as every HTTP client sends them, in a header.
            if (!sent.Any(h => h.Name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)))
            {
                string[] user = address.UserInfo.Split(':', 2);
                sent.Add(new HttpCallHeader("Authorization", Basic(Uri.UnescapeDataString(user[0]), Uri.UnescapeDataString(user.ElementAtOrDefault(1) ?? string.Empty)), ContainerSecrets.Masked));
            }
            address = new UriBuilder(address) { UserName = string.Empty, Password = string.Empty }.Uri;
        }

        string framed = multipart ? MultipartBody.Framed(body.Value, contentType)
            : contentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ? body.Value.Replace("\n", string.Empty, StringComparison.Ordinal) : body.Value;
        List<HttpBodyPiece> pieces = [];
        string[] texts = framed.Split(marker);
        string folder = Path.GetDirectoryName(request.File)!;
        for (int i = 0; i < texts.Length; i++)
        {
            if (i > 0)
            {
                string fileName = named[i - 1].Value;
                if (fileName.Trim().Length == 0 || fileName.Contains('\0'))
                {
                    return (null, $"The body's file \"{named[i - 1].Shown}\" is no path");
                }
                string path = Path.GetFullPath(fileName, folder);
                if (!PathNames.IsUnder(PathNames.Canonical(path), PathNames.Canonical(root)))
                {
                    return (null, $"The body's file {named[i - 1].Shown} is outside the open folder, so it is not sent");
                }
                pieces.Add(new HttpBodyPiece(string.Empty, path) { Shown = named[i - 1].Shown });
            }
            if (texts[i].Length > 0 && (multipart || files.Count == 0))
            {
                pieces.Add(new HttpBodyPiece(texts[i]));
            }
        }
        return (new HttpCall
        {
            Method = request.Method,
            Url = address,
            ShownUrl = shownUrl,
            Title = request.Name.Length > 0 ? request.Name : $"{request.Method} {shownUrl}",
            File = request.File,
            Name = request.Name,
            Line = request.Line,
            Root = root,
            Headers = sent,
            Body = pieces,
            WrittenBody = WithFiles(body.Value, f => f.Value),
            ShownBody = RequestSecrets.Shown(WithFiles(body.Shown, f => f.Shown)),
            Timeout = request.Timeout ?? DefaultTimeout,
            FollowsRedirects = request.FollowsRedirects,
            Environment = [.. filling.Environment],
            Unset = [.. filling.Unset],
        }, null);

        string WithFiles(string text, Func<Filled, string> name)
        {
            int at = 0;
            return string.Concat(text.Split(marker).Select((part, i) => i == 0 ? part : $"< {name(named[at++])}{part}"));
        }
    }

    /// <summary>An Authorization of a user and a password written plainly (<c>Basic ada lovelace</c>, <c>Basic ada:lovelace</c>)
    /// encoded as it is sent; any other as it is.</summary>
    private static string Encoded(string value) =>
        PlainBasic().Match(value) is { Success: true } plain ? Basic(plain.Groups["user"].Value, plain.Groups["password"].Value) : value;

    private static string Basic(string user, string password) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));

    [GeneratedRegex(@"^Basic\s+(?<user>[^\s:]+)(?:\s*:|\s+)\s*(?<password>\S.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlainBasic();

    /// <summary>A line of a body that is a file: <c>&lt; ./picture.png</c>.</summary>
    [GeneratedRegex(@"^[ \t]*<[ \t]+(?<path>[^\r\n]+)", RegexOptions.Multiline)]
    private static partial Regex FileLine();

    /// <summary>A line of a body that is a file with variables of its own to fill in: <c>&lt;@ ./order.json</c>.</summary>
    [GeneratedRegex(@"^[ \t]*<@", RegexOptions.Multiline)]
    private static partial Regex FilledFileLine();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*://")]
    private static partial Regex Scheme();

    /// <summary>A header's name, as RFC 9110 has one.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9!#$%&'*+.^_`|~\-]+$")]
    private static partial Regex Token();
}
