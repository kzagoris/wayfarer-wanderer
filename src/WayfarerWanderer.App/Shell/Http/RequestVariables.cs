// From Passenger 72381699e src/Passenger.App/Endpoints/RequestVariables.cs, MIT (notices/Passenger/LICENSE), with the paths
// of Expectation.cs (JsonPaths here): English literals in place of Words.
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.XPath;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>A named request's last exchange, as its request variables read it: what it went with, and the answer.</summary>
public sealed record SentExchange(HttpCall Call, HttpAnswer Answer);

/// <summary>An .http file's request names (<c># @name</c>, or a <c>###</c> line's) and the last exchange of each the folder's
/// session has had, which the file's request variables read.</summary>
public sealed record FileRequests(IReadOnlyList<string> Named, IReadOnlyDictionary<string, SentExchange> Sent)
{
    public static readonly FileRequests None = new([], new Dictionary<string, SentExchange>(StringComparer.Ordinal));
}

/// <summary>A request variable, as Visual Studio's and VS Code's .http files write one (<c>{{login.response.body.$.token}}</c>):
/// a value taken from the last exchange of the file's request so named, its <c>response</c> or its <c>request</c> as sent,
/// of that its <c>body</c> (<c>*</c> for the whole, a JSONPath as <see cref="JsonPaths"/> reads one, else an XPath) or a
/// header of its <c>headers</c>, by name in any case.</summary>
public static partial class RequestVariables
{
    /// <summary>A request variable read: the request it names, whether of its answer or of what it sent, of the body or the
    /// headers, and the body's path or the header's name.</summary>
    public sealed record Reference(string Request, bool Response, bool Body, string Part)
    {
        /// <summary>The characters between the names of a JSONPath or an XPath.</summary>
        private static readonly char[] PathMarks = ['$', '.', '[', ']', '\'', '"', '/', '@', '*', '(', ')', '=', ':', ' '];

        /// <summary>Whether what it takes is a secret: a request, a header or a name in its body's path is named as one.</summary>
        public bool IsSecret => RequestSecrets.Named(Request) || (!Body && RequestSecrets.Named(Part))
            || Part.Split(PathMarks, StringSplitOptions.RemoveEmptyEntries).Any(RequestSecrets.Named);
    }

    /// <summary>A reference as written between its braces read as a request variable of one of the file's requests, the
    /// longest name it begins with; null where it is none.</summary>
    public static Reference? Read(string written, IReadOnlyList<string> named)
    {
        Reference? read = null;
        foreach (string name in named)
        {
            if (name.Length == 0 || name.Length <= (read?.Request.Length ?? 0) || written.Length <= name.Length || written[name.Length] != '.'
                || !written.StartsWith(name, StringComparison.Ordinal))
            {
                continue;
            }
            Match parts = Parts().Match(written, name.Length + 1);
            if (parts.Success && parts.Groups["part"].Value.Trim() is { Length: > 0 } part)
            {
                read = new Reference(name, parts.Groups["whose"].Value == "response", parts.Groups["what"].Value == "body", part);
            }
        }
        return read;
    }

    /// <summary>The value a request variable takes from its request's last exchange, or why it takes none.</summary>
    public static (string? Value, string? Why) ValueOf(Reference reference, SentExchange exchange)
    {
        (string request, string part) = (reference.Request, reference.Part);
        if (!reference.Body)
        {
            string[] values = [.. (reference.Response ? exchange.Answer.Headers : exchange.Call.Headers.Select(h => new KeyValuePair<string, string>(h.Name, h.Value)))
                .Where(h => h.Key.Equals(part, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value)];
            return values.Length > 0 ? (string.Join(", ", values), null)
                : (null, reference.Response ? $"the last answer of {request} has no {part} header" : $"{request} was last sent with no {part} header");
        }
        if (reference.Response && exchange.Answer.LetGo)
        {
            return (null, $"the last answer of {request} was let go of to save memory: send it again");
        }
        if (reference.Response && exchange.Answer.Cut)
        {
            return (null, $"the last answer of {request} was read only in part");
        }
        string body = reference.Response ? exchange.Answer.Text() : exchange.Call.WrittenBody;
        if (part == "*")
        {
            return (body, null);
        }
        string nothing = reference.Response ? $"the last answer of {request} has nothing at {part}" : $"what {request} last sent has nothing at {part}";
        if (!part.StartsWith('$'))
        {
            return XPathText(body, part, nothing);
        }
        if (!JsonPaths.Is(part))
        {
            return (null, $"\"{part}\" is no path: each step is a .name, an [index] or a [\"name\"], as $.items[0].name");
        }
        return JsonPaths.Text(body, part) switch
        {
            (false, _) => (null, "the body is no JSON"),
            (true, { } found) => (found, null),
            _ => (null, nothing),
        };
    }

    /// <summary>The value a request variable written between braces takes in a request being filled in; null where it takes
    /// none, which the filling keeps with why.</summary>
    internal static Filled? Fill(string written, Reference reference, HttpVariables.Filling filling)
    {
        if (!filling.Requests.Sent.TryGetValue(reference.Request, out SentExchange? exchange))
        {
            filling.Unsent.Add((written, reference.Request));
            return null;
        }
        (string? value, string? why) = ValueOf(reference, exchange);
        if (value is null)
        {
            filling.Unread.Add((written, why!));
            return null;
        }
        return reference.IsSecret || TakesMasked(reference, exchange.Call) ? HttpVariables.Hidden(value) : Filled.Plain(value);
    }

    /// <summary>Whether what it takes of a request sent held a secret there: one stays a secret wherever it goes on to.</summary>
    private static bool TakesMasked(Reference reference, HttpCall sent) => !reference.Response && (reference.Body ? sent.ShownBody != sent.WrittenBody
        : sent.Headers.Any(h => h.Name.Equals(reference.Part, StringComparison.OrdinalIgnoreCase) && h.Shown != h.Value));

    /// <summary>The paths of a JSON body's top members as a request variable writes them (<c>$.token</c>, <c>$["a.b"]</c>);
    /// none for a body that is no JSON object.</summary>
    public static IReadOnlyList<string> TopPaths(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind != JsonValueKind.Object ? []
                : [.. document.RootElement.EnumerateObject().Select(m => PathTo(m.Name)).OfType<string>().Distinct(StringComparer.Ordinal)];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>A top member's path, or null for a name no step of it can write.</summary>
    private static string? PathTo(string member) =>
        member.Length > 0 && member.IndexOfAny(['.', '[', ']']) < 0 ? "$." + member
        : !member.Contains('"', StringComparison.Ordinal) ? $"$[\"{member}\"]"
        : !member.Contains('\'', StringComparison.Ordinal) ? $"$['{member}']"
        : null;

    /// <summary>What an XPath finds in an XML body as text: the first node's value, or a number's, truth's or string's; where
    /// it finds nothing, <paramref name="nothing"/>. A DTD is refused, and nothing outside the body is read.</summary>
    private static (string? Value, string? Why) XPathText(string body, string path, string nothing)
    {
        try
        {
            XPathExpression expression = XPathExpression.Compile(path);
            using XmlReader reader = XmlReader.Create(new StringReader(body), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return new XPathDocument(reader).CreateNavigator().Evaluate(expression) switch
            {
                XPathNodeIterator nodes when nodes.MoveNext() && nodes.Current is { } first => (first.Value, null),
                double number => (number.ToString(CultureInfo.InvariantCulture), null),
                bool truth => (truth ? "true" : "false", null),
                string text => (text, null),
                _ => (null, nothing),
            };
        }
        catch (XPathException)
        {
            return (null, $"\"{path}\" is no XPath");
        }
        catch (XmlException)
        {
            return (null, "the body is no XML");
        }
    }

    /// <summary>A request variable's parts after its request's name and dot: <c>response</c> or <c>request</c>, <c>body</c> or
    /// <c>headers</c>, then the path or header name.</summary>
    [GeneratedRegex(@"\G(?<whose>response|request)\.(?<what>body|headers)\.(?<part>.+)$", RegexOptions.Singleline)]
    private static partial Regex Parts();
}

/// <summary>The paths a request variable names a value of a JSON body by: <c>$.a.b[0]</c>, <c>$["a.b"]</c>, or <c>$</c> for
/// the whole.</summary>
internal static partial class JsonPaths
{
    /// <summary>Whether a path reads as one whose steps cover it whole.</summary>
    public static bool Is(string path) => Steps(path) is not null;

    /// <summary>What a path names in a JSON body, as text: a string's own, any other value as JSON writes it; null where it
    /// names nothing there, and <c>Json</c> false where the body is no JSON.</summary>
    public static (bool Json, string? Found) Text(string body, string path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return (true, Walk(document.RootElement, path) is not { } found ? null
                : found.ValueKind == JsonValueKind.String ? found.GetString() : found.GetRawText());
        }
        catch (JsonException)
        {
            return (false, null);
        }
    }

    private static JsonElement? Walk(JsonElement root, string path)
    {
        JsonElement at = root;
        foreach ((string? name, int index) in Steps(path) ?? [])
        {
            if (name is null)
            {
                if (at.ValueKind != JsonValueKind.Array || index < 0 || index >= at.GetArrayLength())
                {
                    return null;
                }
                at = at[index];
            }
            else if (JsonMembers.Value(at, name) is { } next)
            {
                at = next;
            }
            else
            {
                return null;
            }
        }
        return at;
    }

    /// <summary>A path's steps, a name (.name, ["name"], ['name']) or an index ([0]) each, which must cover it whole; null for
    /// a path with anything else in it. An index too large for any array is -1, which finds nothing.</summary>
    private static List<(string? Name, int Index)>? Steps(string path)
    {
        string rest = path.StartsWith('$') ? path[1..] : "." + path;
        List<(string? Name, int Index)> steps = [];
        for (int at = 0; at < rest.Length;)
        {
            Match step = PathStep().Match(rest, at);
            if (!step.Success)
            {
                return null;
            }
            steps.Add(step.Groups[2].Success
                ? (null, int.TryParse(step.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int index) ? index : -1)
                : (step.Groups[1].Success ? step.Groups[1].Value : step.Groups[3].Success ? step.Groups[3].Value : step.Groups[4].Value, 0));
            at += step.Length;
        }
        return steps;
    }

    [GeneratedRegex(@"\G(?:\.([^.\[\]]+)|\[(\d+)\]|\[""([^""]*)""\]|\['([^']*)'\])")]
    private static partial Regex PathStep();
}
