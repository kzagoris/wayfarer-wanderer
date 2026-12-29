// From Passenger 72381699e src/Passenger.App/Endpoints/EndpointClient.cs, MIT (notices/Passenger/LICENSE): an answer, its
// body as it reads best and the name it is saved under. Wayfarer's own: XML indented, the body worked out for the view as it
// comes, off the window's thread, and its bytes let go of where many are held.
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Previews;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>A certificate a server showed that this computer does not trust: whose it is, who gave it, its fingerprint, and
/// what is wrong with it.</summary>
public sealed record RefusedCertificate(string Origin, string Fingerprint, string Subject, string Issuer, string Why);

/// <summary>What came back, or why nothing did (<see cref="Error"/>).</summary>
public sealed record HttpAnswer
{
    /// <summary>The most of a body shown, in characters.</summary>
    public const int MostShown = 256 * 1024;

    public int Status { get; init; }

    public string Reason { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    /// <summary>The response's headers and its content's.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    /// <summary>The body as it came, its bytes as read: what a save writes, a binary one's whole.</summary>
    public byte[] Bytes { get; init; } = [];

    /// <summary>How many bytes were read, once they are let go of too.</summary>
    public long Size { get; init; }

    /// <summary>The address that answered, the last a redirect led to.</summary>
    public Uri? Url { get; init; }

    /// <summary>Whether the body is only the start of a longer one.</summary>
    public bool Cut { get; init; }

    /// <summary>Whether its body is no longer held, others having come since.</summary>
    public bool LetGo { get; init; }

    /// <summary>What the person should know of how it came (a redirect followed without the request's headers, or not
    /// followed), one line each.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public TimeSpan Elapsed { get; init; }

    public string? Error { get; init; }

    /// <summary>Whether it was stopped before an answer came.</summary>
    public bool Stopped { get; init; }

    /// <summary>The certificate it came to nothing for, which the person may trust for that server.</summary>
    public RefusedCertificate? Certificate { get; init; }

    /// <summary>The body as it is shown, and the name of a file its language colours; worked out as the answer comes.</summary>
    public string Pretty { get; init; } = string.Empty;

    public string PrettyAs { get; init; } = "body.txt";

    public bool Succeeded => Error is null && Status is > 0 and < 400;

    public string? ContentType => Header("Content-Type");

    private string? Header(string name) => Headers.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

    private string? MediaType => ContentType is { } said && MediaTypeHeaderValue.TryParse(said, out MediaTypeHeaderValue? parsed) ? parsed.MediaType : null;

    /// <summary>Whether the body is bytes and no text, shown as its type and size alone.</summary>
    private bool IsBinary => FileText.LooksBinary(Bytes) && FileText.Bom(Bytes) is null;

    /// <summary>The body as text, as a browser reads one: in the encoding the byte order mark it starts with says, else in its
    /// type's charset, else UTF-8.</summary>
    public string Text()
    {
        if (FileText.Bom(Bytes) is null && ContentType is { } said && MediaTypeHeaderValue.TryParse(said, out MediaTypeHeaderValue? type) && type.CharSet is { Length: > 0 } charset)
        {
            try
            {
                return Encoding.GetEncoding(charset.Trim('"')).GetString(Bytes);
            }
            catch (ArgumentException)
            {
                // A charset nobody knows: read as any other text.
            }
        }
        return FileText.Decoded(Bytes);
    }

    /// <summary>The answer with its body made ready to be shown: JSON and XML indented, a longer one's start as it came, saying
    /// how much more there is; a binary one its type and size alone. Any thread.</summary>
    internal HttpAnswer Shown()
    {
        if (Bytes.Length == 0)
        {
            return this;
        }
        if (IsBinary)
        {
            return this with { Pretty = $"A binary body ({MediaType ?? "application/octet-stream"}, {Sizes.Said(Size)}). Save Response Body writes it to a file as it came." };
        }
        string body = Text();
        string start = body.AsSpan(0, Math.Min(body.Length, 256)).TrimStart().ToString();
        string language = start.StartsWith('{') || start.StartsWith('[') || MediaType?.EndsWith("json", StringComparison.OrdinalIgnoreCase) == true ? "body.json"
            : MediaType?.Contains("html", StringComparison.OrdinalIgnoreCase) == true ? "body.html"
            : start.StartsWith('<') ? "body.xml" : "body.txt";
        if (body.Length > MostShown)
        {
            string shown = TextCuts.To(body, MostShown, string.Empty);
            return this with { Pretty = $"{shown}\n… {body.Length - shown.Length:N0} more characters not shown", PrettyAs = language };
        }
        string? indented = language switch { "body.json" => Json(body), "body.xml" => Xml(body), _ => null };
        // Indenting may multiply a body of nothing but brackets many times over.
        return this with { Pretty = indented is { Length: <= 4 * MostShown } ? indented : body, PrettyAs = language };
    }

    private static string? Json(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return JsonSerializer.Serialize(document.RootElement, Indented);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The deepest XML indented, as deep as JSON is read: writing it goes a call deeper for each level, and an
    /// answer's levels are the server's to choose.</summary>
    private const int DeepestXml = 64;

    private static string? Xml(string body)
    {
        try
        {
            XmlReaderSettings settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using (XmlReader levels = XmlReader.Create(new StringReader(body), settings))
            {
                while (levels.Read())
                {
                    if (levels.Depth > DeepestXml)
                    {
                        return null;
                    }
                }
            }
            using XmlReader reader = XmlReader.Create(new StringReader(body), settings);
            XDocument document = XDocument.Load(reader);
            return document.Declaration is { } declared ? $"{declared}\n{document}" : document.ToString();
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The name its body is offered to be saved under: the one its Content-Disposition gives, else its address's last
    /// part, else "response", with the extension its type has where the name has none.</summary>
    public string FileName
    {
        get
        {
            string last = Url is { } address ? Uri.UnescapeDataString(address.Segments[^1]).Trim('/') : string.Empty;
            string given = (Disposed() ?? last).TrimEnd('.', ' ');
            string named = given.Length == 0 ? "response" : FileNames.Safe(given);
            return Path.HasExtension(named) ? named : named + Extension;
        }
    }

    /// <summary>The file name a Content-Disposition header gives, its folders left out; null without one.</summary>
    private string? Disposed()
    {
        if (Header("Content-Disposition") is not { } header || !ContentDispositionHeaderValue.TryParse(header, out ContentDispositionHeaderValue? disposition))
        {
            return null;
        }
        string? name = (disposition.FileNameStar ?? disposition.FileName)?.Trim().Trim('"').Replace('\\', '/');
        name = name?[(name.LastIndexOf('/') + 1)..].Trim();
        return name is { Length: > 0 } ? name : null;
    }

    private string Extension => MediaType is not { } type ? IsBinary ? ".bin" : ".txt"
        : type.EndsWith("+json", StringComparison.OrdinalIgnoreCase) ? ".json"
        : type.EndsWith("+xml", StringComparison.OrdinalIgnoreCase) ? ".xml"
        : Extensions.FirstOrDefault(e => ServedPage.TypeOf(e).Split(';')[0].Equals(type, StringComparison.OrdinalIgnoreCase))
            ?? (type.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ? ".txt" : ".bin");

    /// <summary>The extensions a saved body is named with, each the first of its type.</summary>
    private static readonly string[] Extensions =
        [".json", ".xml", ".html", ".css", ".js", ".txt", ".csv", ".svg", ".png", ".jpg", ".gif", ".webp", ".pdf", ".wasm", ".woff2", ".mp4", ".webm", ".mp3", ".wav"];
}
