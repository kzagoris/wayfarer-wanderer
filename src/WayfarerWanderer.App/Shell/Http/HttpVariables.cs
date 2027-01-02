// From Passenger 72381699e src/Passenger.App/Endpoints/HttpVariables.cs, MIT (notices/Passenger/LICENSE): English literals
// in place of Words. Wayfarer's own: every text is filled in twice at once, as it is sent and as it is shown (a private
// file's values, a secret by its name and the person's environment masked); environment files are read only inside the open
// folder, bounded, and as an editor has them.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Http;

/// <summary>A variable's value, and whether it is a secret: one of a private environment file, or named as one.</summary>
public sealed record HttpVariable(string Value, bool Secret);

/// <summary>Text filled in: as it is sent, and as it is shown, each secret in it dots.</summary>
public readonly record struct Filled(string Value, string Shown)
{
    public static Filled Plain(string text) => new(text, text);
}

/// <summary>The variables of a request's file in an environment, and what of its environment files was not read, and why.</summary>
public sealed record HttpVariableSet(IReadOnlyDictionary<string, HttpVariable> Values, IReadOnlyList<string> Problems);

/// <summary>The environments of an .http file: <c>http-client.env.json</c> beside it or in a folder over it up to the open
/// folder, the private files beside it laid over it (<c>http-client.private.env.json</c>, then
/// <c>http-client.env.json.user</c>), each an object of environments (<c>{"dev": {"host": "localhost:8080"}}</c>), and the
/// <c>$shared</c> one that every environment starts from.</summary>
public static partial class HttpVariables
{
    public const string PublicFile = "http-client.env.json";
    public const string PrivateFile = "http-client.private.env.json";
    private const string UserFile = "http-client.env.json.user";
    private const string Shared = "$shared";

    /// <summary>The most of an environment file read.</summary>
    private const int MostOfFile = 1024 * 1024;

    /// <summary>A folder's environment files in the order they are laid, each over those before it.</summary>
    private static readonly string[] EnvFiles = [PublicFile, PrivateFile, UserFile];

    /// <summary>Whether a file is an environment file, whichever.</summary>
    public static bool IsEnvFile(string path) => EnvFiles.Contains(Path.GetFileName(path), StringComparer.Ordinal);

    /// <summary>The environment files that hold for an .http file: the nearest folder's from it up to the root that has any,
    /// in the person's folders (<see cref="FoldersUp"/>), the public first and the private ones over it. Reads the disk.</summary>
    public static IReadOnlyList<string> FilesFor(string httpFile, string root)
    {
        // Canonical both, so a folder reached through a link still holds its files.
        string top = Path.TrimEndingDirectorySeparator(PathNames.Canonical(root));
        foreach (string folder in Path.GetDirectoryName(PathNames.Canonical(httpFile)) is { } start && PathNames.Within(start, top) ? FoldersUp.From(start) : [])
        {
            string[] found = [.. EnvFiles.Select(n => FoldersUp.Found(folder, n)).OfType<string>().Where(File.Exists)];
            if (found.Length > 0)
            {
                return found;
            }
            if (PathNames.Same(Path.TrimEndingDirectorySeparator(folder), top))
            {
                break;
            }
        }
        return [];
    }

    /// <summary>The environments an .http file's environment files name, in the order first written. Reads the disk.</summary>
    /// <param name="typed">An open file's text as its editor has it, by path, in place of the disk's.</param>
    public static IReadOnlyList<string> Environments(string httpFile, string root, IReadOnlyDictionary<string, string>? typed = null) =>
        [.. FilesFor(httpFile, root).SelectMany(f => Read(f, root, typed, null).Keys).Where(n => n != Shared).Distinct(StringComparer.Ordinal)];

    /// <summary>The names of the variables the environment files of an .http file set, in any environment, in the order first
    /// written, each with the files it is in; never their values. Reads the disk.</summary>
    public static IReadOnlyList<(string Name, string File)> EnvironmentNames(string httpFile, string root, IReadOnlyDictionary<string, string>? typed = null) =>
        [.. FilesFor(httpFile, root).SelectMany(f => Read(f, root, typed, null).Values.SelectMany(v => v.Keys).Select(n => (Name: n, File: Path.GetFileName(f)))).Distinct()];

    /// <summary>Every variable a request of this file sees in an environment: <c>$shared</c>'s, then the environment's, which
    /// win over any file's <c>$shared</c>, the private files' winning over the public's in each, then the file's own
    /// (<c>@name = value</c>), which win. Reads the disk.</summary>
    public static HttpVariableSet For(HttpFile file, string? environment, string root, IReadOnlyDictionary<string, string>? typed = null)
    {
        Dictionary<string, HttpVariable> variables = new(StringComparer.Ordinal);
        List<string> problems = [];
        List<(bool Private, Dictionary<string, Dictionary<string, string>> Environments)> envFiles =
            [.. FilesFor(file.Path, root).Select(f => (Path.GetFileName(f) != PublicFile, Read(f, root, typed, problems)))];
        foreach (string name in new[] { Shared, environment }.OfType<string>())
        {
            foreach ((bool isPrivate, Dictionary<string, Dictionary<string, string>> environments) in envFiles)
            {
                foreach ((string key, string value) in environments.GetValueOrDefault(name) ?? [])
                {
                    variables[key] = new HttpVariable(value, isPrivate || RequestSecrets.Named(key));
                }
            }
        }
        foreach ((string key, string value) in file.Variables)
        {
            variables[key] = new HttpVariable(value, RequestSecrets.Named(key));
        }
        return new HttpVariableSet(variables, problems);
    }

    /// <summary>Why a request's texts can't be filled in now: they need a value that is none of its file's own, and an env
    /// file of it does not read (half written), whose values may be missing or stand over another's. Reads the disk.</summary>
    public static string? WhyUnread(HttpFile file, string root, FileRequests requests, IEnumerable<string> texts, IReadOnlyDictionary<string, string>? typed = null)
    {
        Dictionary<string, HttpVariable> ownVariables = new(StringComparer.Ordinal);
        foreach ((string key, string value) in file.Variables)
        {
            ownVariables[key] = new HttpVariable(value, RequestSecrets.Named(key));
        }
        Filling own = new() { Requests = requests };
        foreach (string text in texts)
        {
            Resolve(text, ownVariables, own);
        }
        if (own.Unresolved.Count == 0)
        {
            return null;
        }
        List<string> problems = [];
        foreach (string envFile in FilesFor(file.Path, root))
        {
            Read(envFile, root, typed, problems);
            if (problems.Count > 0)
            {
                return problems[0];
            }
        }
        return null;
    }

    private static Dictionary<string, Dictionary<string, string>> Read(string envFile, string root, IReadOnlyDictionary<string, string>? typed, List<string>? problems)
    {
        Dictionary<string, Dictionary<string, string>> environments = new(StringComparer.Ordinal);
        // An editor's text is no way round where the file is: one that leads out of the folder is refused below.
        string? text = typed?.GetValueOrDefault(envFile) is { Length: <= MostOfFile } open && PathNames.IsUnder(PathNames.Canonical(envFile), PathNames.Canonical(root)) ? open : null;
        if (text is null)
        {
            (byte[]? bytes, string? why) = ContainedFile.Read(envFile, root, MostOfFile);
            if (bytes is null)
            {
                problems?.Add($"{Path.GetFileName(envFile)} was not read: {why}");
                return environments;
            }
            text = FileText.Decoded(bytes);
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, LenientJson.Document);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                problems?.Add($"{Path.GetFileName(envFile)} was not read: it is not an object of environments");
                return environments;
            }
            foreach (JsonProperty environment in document.RootElement.EnumerateObject().Where(e => e.Value.ValueKind == JsonValueKind.Object))
            {
                Dictionary<string, string> values = new(StringComparer.Ordinal);
                foreach (JsonProperty variable in environment.Value.EnumerateObject())
                {
                    values[variable.Name] = variable.Value.ValueKind == JsonValueKind.String ? variable.Value.GetString()! : variable.Value.GetRawText();
                }
                environments[environment.Name] = values;
            }
        }
        catch (JsonException)
        {
            // One half-typed: its environments come back when it reads. Never the parser's words, which may quote a value.
            problems?.Add($"{Path.GetFileName(envFile)} was not read: it is not JSON");
        }
        return environments;
    }

    /// <summary>The most a request's variables may fill in, in characters, so a file whose variables name each other over and
    /// over (each twice, ten deep) cannot hold a send up.</summary>
    public const int MostFilledIn = 1024 * 1024;

    /// <summary>One request's filling in: the names no value was found for, the person's environment variables it read (those
    /// not set among them), what its request variables took or why not, and how much is left to fill in.</summary>
    public sealed class Filling
    {
        public HashSet<string> Unresolved { get; } = new(StringComparer.Ordinal);

        /// <summary>The file's requests, whose last exchanges its request variables read; none by default.</summary>
        public FileRequests Requests { get; init; } = FileRequests.None;

        /// <summary>The request variables whose request has not been sent, as written, each with its request's name.</summary>
        public List<(string Reference, string Request)> Unsent { get; } = [];

        /// <summary>The request variables whose request's last exchange gives them no value, as written, each with why.</summary>
        public List<(string Reference, string Why)> Unread { get; } = [];

        /// <summary>The environment variables read, through the file's variables and the environment files' values alike.</summary>
        public SortedSet<string> Environment { get; } = new(StringComparer.Ordinal);

        /// <summary>Those of <see cref="Environment"/> that are not set.</summary>
        public SortedSet<string> Unset { get; } = new(StringComparer.Ordinal);

        public int Left { get; set; } = MostFilledIn;

        /// <summary>Whether the variables came to more than <see cref="MostFilledIn"/>, the rest left as written.</summary>
        public bool Overflowed => Left < 0;
    }

    /// <summary>Text with its <c>{{name}}</c> replaced, variables that name others followed, the dynamic ones made anew each
    /// time ($uuid, $timestamp, $isoTimestamp, $randomInt, $processEnv NAME), and request variables taken from their
    /// requests' last exchanges as they came (<see cref="RequestVariables"/>); the names it could not resolve are added to
    /// the filling and left as written.</summary>
    public static Filled Resolve(string text, IReadOnlyDictionary<string, HttpVariable> variables, Filling filling, int depth = 0)
    {
        StringBuilder sent = new();
        StringBuilder shown = new();
        int at = 0;
        foreach (Match match in Reference().Matches(text))
        {
            sent.Append(text, at, match.Index - at);
            shown.Append(text, at, match.Index - at);
            at = match.Index + match.Length;
            Filled filled = ValueOf(match, variables, filling, depth) ?? Filled.Plain(match.Value);
            sent.Append(filled.Value);
            shown.Append(filled.Shown);
        }
        return new Filled(sent.Append(text, at, text.Length - at).ToString(), shown.Append(text, at, text.Length - at).ToString());
    }

    private static Filled? ValueOf(Match match, IReadOnlyDictionary<string, HttpVariable> variables, Filling filling, int depth)
    {
        if (filling.Overflowed)
        {
            return null;
        }
        string name = match.Groups[1].Value.Trim();
        Filled? filled = Dynamic(name, filling);
        if (filled is null && depth < 10 && variables.TryGetValue(name, out HttpVariable? variable))
        {
            Filled followed = Resolve(variable.Value, variables, filling, depth + 1);
            filled = variable.Secret ? Hidden(followed.Value) : followed;
        }
        if (filled is null && RequestVariables.Read(name, filling.Requests.Named) is { } reference)
        {
            filled = RequestVariables.Fill(match.Value, reference, filling);
            if (filled is null)
            {
                return null;
            }
        }
        if (filled is not { } value)
        {
            filling.Unresolved.Add(name);
            return null;
        }
        // Every reference costs at least one, so a thousand empty ones cost as much as a thousand characters.
        filling.Left -= Math.Max(1, value.Value.Length);
        return filling.Overflowed ? null : value;
    }

    internal static Filled Hidden(string value) => new(value, value.Length > 0 ? ContainerSecrets.Masked : string.Empty);

    private static Filled? Dynamic(string name, Filling filling)
    {
        if (name.StartsWith("$processEnv ", StringComparison.Ordinal) || name.StartsWith("$env.", StringComparison.Ordinal))
        {
            string variable = (name.StartsWith("$env.", StringComparison.Ordinal) ? name[5..] : name[12..]).Trim();
            filling.Environment.Add(variable);
            if (Environment.GetEnvironmentVariable(variable) is { } set)
            {
                return Hidden(set);
            }
            filling.Unset.Add(variable);
            return Filled.Plain(string.Empty);
        }
        return name switch
        {
            "$uuid" or "$guid" or "$random.uuid" => Filled.Plain(Guid.NewGuid().ToString()),
            "$timestamp" => Filled.Plain(DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            "$isoTimestamp" => Filled.Plain(DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture)),
            "$randomInt" => Filled.Plain(Random.Shared.Next(0, 1000).ToString(CultureInfo.InvariantCulture)),
            _ => null,
        };
    }

    // No braces or line ends between them and a bounded length, so a body full of braces is still read in one pass.
    [GeneratedRegex(@"\{\{([^{}\r\n]{1,500})\}\}")]
    private static partial Regex Reference();
}
