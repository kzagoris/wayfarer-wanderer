using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Database;

/// <summary>The databases a JVM project's own settings name: Spring's, Quarkus's and Micronaut's <c>application</c> files,
/// as properties or YAML, with the user and password written beside each URL. A value's placeholders
/// (<c>${DB_HOST:localhost}</c>) are read from the file itself, then this machine's environment, then the default they give; a
/// URL with one that reads nowhere names no database. Only text is read: no code of the project's runs.</summary>
public static partial class ConfiguredDatabases
{
    /// <summary>The longest settings file read.</summary>
    private const int Longest = 1024 * 1024;

    /// <summary>The deepest a placeholder's value is read into other placeholders.</summary>
    private const int Deepest = 8;

    /// <summary>A database a settings file names: the name it goes by there, with the profile it is for
    /// (<c>datasource (dev)</c>), as each profile's is named alike and a connection's mark is kept by its name; and its URL as
    /// written once its placeholders are read, JDBC's or the database's own, with the user and password beside it.</summary>
    public sealed record Named(string Name, string Url, string? User, string? Password);

    /// <summary>Whether a file, by its name, is an application's settings: <c>application.properties</c>,
    /// <c>application-dev.yml</c>, <c>bootstrap.yaml</c>.</summary>
    public static bool Is(string path) => SettingsName().IsMatch(Path.GetFileName(path));

    /// <summary>The databases a settings file names, in the order it names them; none for one that cannot be read or is too
    /// long to be settings. Reads the disk.</summary>
    public static IReadOnlyList<Named> In(string path)
    {
        string text;
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > Longest)
            {
                return [];
            }
            using StreamReader reader = new(stream);
            char[] read = new char[Longest];
            text = new string(read, 0, reader.ReadBlock(read, 0, read.Length));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        return Of(PathNames.HasExtension(path, [".properties"]) ? Properties(text) : Yaml(text), SettingsName().Match(Path.GetFileName(path)).Groups["profile"].Value);
    }

    /// <summary>The databases settings name, each document of them read alone, its placeholders from every document; a
    /// document that names no <paramref name="profile"/> of its own is for the file's.</summary>
    internal static IReadOnlyList<Named> Of(IReadOnlyList<IReadOnlyList<KeyValuePair<string, string>>> documents, string profile = "")
    {
        Dictionary<string, string> all = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in documents.SelectMany(d => d))
        {
            all.TryAdd(key, value);
        }
        List<Named> named = [];
        foreach (IReadOnlyList<KeyValuePair<string, string>> document in documents)
        {
            Dictionary<string, string> own = new(StringComparer.OrdinalIgnoreCase);
            foreach ((string key, string value) in document)
            {
                own[key] = value;
            }
            string active = own.GetValueOrDefault("spring.config.activate.on-profile") ?? own.GetValueOrDefault("spring.profiles") ?? profile;
            foreach ((string key, string value) in document)
            {
                string last = key[(key.LastIndexOf('.') + 1)..];
                if (last.ToLowerInvariant() is not ("url" or "uri" or "jdbc-url" or "jdbcurl") || Resolved(value, own, all) is not { } url || !NamesDatabase(url))
                {
                    continue;
                }
                string under = key.Contains('.') ? key[..key.LastIndexOf('.')] : string.Empty;
                // Quarkus writes the URL a step deeper (quarkus.datasource.jdbc.url) than the user beside it.
                string beside = under.EndsWith(".jdbc", StringComparison.OrdinalIgnoreCase) ? under[..^".jdbc".Length] : under;
                // Quarkus writes a profile before its key (%dev.quarkus.datasource.jdbc.url).
                string of = beside.StartsWith('%') ? beside[1..Math.Max(1, beside.IndexOf('.', StringComparison.Ordinal))] : active;
                string called = of.Trim('[', ']', ' ', '"', '\'') is { Length: > 0 } given ? $"{NameOf(beside)} ({given})" : NameOf(beside);
                Named found = new(called, url, Beside(beside, "username", "user"), Beside(beside, "password"));
                if (!named.Contains(found))
                {
                    named.Add(found);
                }
            }

            string? Beside(string under, params ReadOnlySpan<string> names)
            {
                foreach (string name in names)
                {
                    if (own.GetValueOrDefault($"{under}.{name}") is { } value)
                    {
                        return Resolved(value, own, all);
                    }
                }
                return null;
            }
        }
        return named;
    }

    private static bool NamesDatabase(string url) => JdbcUrls.Is(url)
        || url.StartsWith("mongodb://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase)
        || url.StartsWith("redis://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase);

    /// <summary>What a database goes by: the last part of its key that is its own rather than the framework's
    /// (<c>datasources.orders</c> is orders, <c>spring.datasource</c> datasource).</summary>
    private static string NameOf(string under)
    {
        string[] parts = under.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.LastOrDefault(p => p is not ("hikari" or "configuration")) is { } last ? last.Trim('"', '\'', '[', ']') : "datasource";
    }

    /// <summary>A value with its placeholders read, or null where one reads nowhere.</summary>
    private static string? Resolved(string value, Dictionary<string, string> own, Dictionary<string, string> all, int depth = 0)
    {
        int at = value.IndexOf("${", StringComparison.Ordinal);
        if (at < 0)
        {
            return value;
        }
        if (depth == Deepest)
        {
            return null;
        }
        int open = 0;
        int end = at;
        for (; end < value.Length; end++)
        {
            if (value[end] == '{')
            {
                open++;
            }
            else if (value[end] == '}' && --open == 0)
            {
                break;
            }
        }
        if (end == value.Length)
        {
            return null;
        }
        string asked = value[(at + 2)..end];
        int colon = asked.IndexOf(':', StringComparison.Ordinal);
        string name = colon < 0 ? asked : asked[..colon];
        string? found = own.GetValueOrDefault(name) ?? all.GetValueOrDefault(name) ?? Environment.GetEnvironmentVariable(name) ?? (colon < 0 ? null : asked[(colon + 1)..]);
        return found is null || Resolved(found, own, all, depth + 1) is not { } read || Resolved(value[(end + 1)..], own, all, depth) is not { } rest
            ? null : value[..at] + read + rest;
    }

    /// <summary>A properties file's keys and values, its documents parted by <c>#---</c> as Spring parts them.</summary>
    internal static IReadOnlyList<IReadOnlyList<KeyValuePair<string, string>>> Properties(string text)
    {
        List<List<KeyValuePair<string, string>>> documents = [[]];
        string held = string.Empty;
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            string written = held + line.TrimStart();
            held = string.Empty;
            if (written.StartsWith("#---", StringComparison.Ordinal) || written.StartsWith("!---", StringComparison.Ordinal))
            {
                documents.Add([]);
                continue;
            }
            if (written.Length == 0 || written[0] is '#' or '!')
            {
                continue;
            }
            // An odd backslash at its end carries a line on to the next; an even one is a backslash written.
            if ((written.Length - written.TrimEnd('\\').Length) % 2 == 1)
            {
                held = written[..^1];
                continue;
            }
            int between = 0;
            while (between < written.Length && written[between] is not ('=' or ':'))
            {
                between += written[between] == '\\' ? 2 : 1;
            }
            if (between > 0 && between < written.Length)
            {
                documents[^1].Add(new(Unescaped(Key(written[..between])), Unescaped(written[(between + 1)..].Trim())));
            }
        }
        return documents;
    }

    /// <summary>A text with its backslashes read as a properties file and YAML's double quotes both read them: a tab, a line's
    /// end or a character by its number, else the character after it as it stands (<c>db\\SQLEXPRESS</c> is db\SQLEXPRESS).</summary>
    private static string Unescaped(string written)
    {
        if (!written.Contains('\\', StringComparison.Ordinal))
        {
            return written;
        }
        System.Text.StringBuilder read = new(written.Length);
        for (int at = 0; at < written.Length; at++)
        {
            if (written[at] != '\\' || at + 1 == written.Length)
            {
                read.Append(written[at]);
                continue;
            }
            char after = written[++at];
            if (after == 'u' && at + 4 < written.Length
                && ushort.TryParse(written.AsSpan(at + 1, 4), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out ushort number))
            {
                read.Append((char)number);
                at += 4;
                continue;
            }
            read.Append(after switch { 't' => '\t', 'n' => '\n', 'r' => '\r', 'f' => '\f', _ => after });
        }
        return read.ToString();
    }

    /// <summary>A YAML file's plain values by their keys from the top (<c>spring.datasource.url</c>), its lists and blocks of
    /// text passed over: a database's settings are written in neither.</summary>
    internal static IReadOnlyList<IReadOnlyList<KeyValuePair<string, string>>> Yaml(string text)
    {
        List<List<KeyValuePair<string, string>>> documents = [[]];
        Stack<(int Indent, string Key)> above = new();
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.StartsWith("---", StringComparison.Ordinal))
            {
                documents.Add([]);
                above.Clear();
                continue;
            }
            string written = line.TrimStart(' ');
            if (written.Length == 0 || written[0] is '#' or '-' || YamlLine().Match(written) is not { Success: true } read)
            {
                continue;
            }
            int indent = line.Length - written.Length;
            while (above.Count > 0 && above.Peek().Indent >= indent)
            {
                above.Pop();
            }
            string key = read.Groups["key"].Value.Trim('"', '\'');
            string full = above.Count > 0 ? $"{above.Peek().Key}.{key}" : key;
            string value = Scalar(read.Groups["value"].Value);
            if (value.Length == 0)
            {
                above.Push((indent, full));
            }
            else
            {
                documents[^1].Add(new(Key(full), value));
            }
        }
        return documents;
    }

    private static string Key(string key) => key.Trim();

    /// <summary>A YAML value as its text: out of its quotes, a double quote's backslashes and a single quote's doubled quotes
    /// read, or up to the comment after it.</summary>
    private static string Scalar(string value)
    {
        string written = value.Trim();
        if (written.Length > 1 && written[0] is '"' or '\'')
        {
            bool escapes = written[0] == '"';
            int end = 1;
            while (end < written.Length && (written[end] != written[0] || !escapes && end + 1 < written.Length && written[end + 1] == '\''))
            {
                end += written[end] == (escapes ? '\\' : '\'') ? 2 : 1;
            }
            string held = written[1..Math.Min(end, written.Length)];
            return escapes ? Unescaped(held) : held.Replace("''", "'", StringComparison.Ordinal);
        }
        int comment = written.StartsWith('#') ? 0 : written.IndexOf(" #", StringComparison.Ordinal);
        return (comment < 0 ? written : written[..comment]).TrimEnd();
    }

    [GeneratedRegex(@"^(application|bootstrap)([-.](?<profile>[^/\\]+))?\.(properties|ya?ml)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SettingsName();

    [GeneratedRegex("""^(?<key>"[^"]*"|'[^']*'|[^\s:#][^:#]*?)\s*:(?:\s+(?<value>.*))?$""", RegexOptions.CultureInvariant)]
    private static partial Regex YamlLine();
}
