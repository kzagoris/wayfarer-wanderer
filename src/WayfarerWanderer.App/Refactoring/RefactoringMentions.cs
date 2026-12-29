using System.Text.RegularExpressions;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>What a Java refactoring makes read another way: names alone, as another language's source spells them, and whole ones, as a build file or a string does.</summary>
internal sealed record ChangedNames(IReadOnlyList<string> Simple, IReadOnlyList<string> Whole)
{
    /// <summary>A package's name, looked for where it stands before a class's, in a declaration or an import, or alone in quotes.</summary>
    public string? Package { get; init; }

    public bool IsEmpty => Simple.Count == 0 && Whole.Count == 0 && Package is null;

    /// <summary>A member's name, with the property Kotlin and FXML make of a getter's or setter's.</summary>
    public static IEnumerable<string> OfMember(string name)
    {
        yield return name;
        if (Regex.Match(name, "^(?:get|set|is)(?<of>[A-Z].*)$") is { Success: true } accessor)
        {
            string of = accessor.Groups["of"].Value;
            yield return char.ToLowerInvariant(of[0]) + of[1..];
        }
    }
}

/// <summary>A place that says a name, its line from 1.</summary>
internal sealed record Mention(string Path, int Line, string Text);

/// <summary>Looks through the files of the folder that JDT does not change, for the names a refactoring changes: Kotlin and other languages, FXML, forms and service files by the
/// name alone, build files, resources, module declarations and Java's strings by the whole one. That a name is there does not say what it means, so what is found is shown to the
/// person, and nothing is changed by it.</summary>
internal static class RefactoringMentions
{
    private const int MostFiles = 50_000;

    private const int LongestFile = 1 << 20;

    /// <summary>The most places told of: past them the person has seen that there are many.</summary>
    internal const int Most = 200;

    private static readonly string[] Outputs = ["target", "build", "out", "bin", "node_modules"];

    /// <summary>Every place found, and whether each file could be looked at. It reads files, so it is not for the window's thread.</summary>
    /// <param name="root">The folder.</param>
    /// <param name="names">The names.</param>
    /// <param name="open">The open files' texts, which are looked at in place of the disk's.</param>
    /// <param name="cancel">Stops it.</param>
    public static (IReadOnlyList<Mention> Found, bool IsWhole) Find(string root, ChangedNames names, IReadOnlyDictionary<string, string> open, CancellationToken cancel)
    {
        List<Mention> found = [];
        bool whole = true;
        int looked = 0;
        Regex? simple = Pattern(names.Simple, whole: false), full = Pattern(names.Whole, whole: true), quoted = names.Whole.Count == 0 ? null : new("\"(?:" + Alternatives(names.Whole) + ")(?![\\w])");
        if (names.Package is { } package)
        {
            string name = Regex.Escape(package);
            simple = full = new($@"(?<![\w$./]){name}(?=[./]\w)|(?<=\b(?:package|exports|opens)[ \t]+){name}(?![\w$.])|(?<=[""'>,]){name}(?=[""'<,])");
            quoted = new($@"""{name}(?=[."")])");
        }
        foreach ((_, IReadOnlyList<string> files) in PathNames.FilesUnder(root, folder => Enters(folder, root)))
        {
            foreach (string file in files)
            {
                cancel.ThrowIfCancellationRequested();
                if ((KindOf(file) switch { 1 => simple, 2 => full, 3 => quoted, _ => null }) is not { } pattern) continue;
                if (++looked > MostFiles) return (found, false);
                if (TextOf(file, open) is not { } text)
                {
                    whole = false;
                    continue;
                }
                LineStarts? lines = null;
                int last = -1;
                foreach (Match match in pattern.Matches(text))
                {
                    lines ??= new(text);
                    int line = lines.LineOf(match.Index);
                    if (line == last) continue;
                    last = line;
                    int start = lines[line], end = text.IndexOf('\n', start) is >= 0 and int newline ? newline : text.Length;
                    found.Add(new(file, line + 1, text[start..Math.Min(end, start + 200)].Trim()));
                    if (found.Count >= Most) return (found, false);
                }
            }
        }
        return (found, whole);
    }

    private static Regex? Pattern(IReadOnlyList<string> names, bool whole) =>
        names.Count == 0 ? null : new((whole ? @"(?<![\w$.])" : @"(?<![\w$])") + "(?:" + Alternatives(names) + @")(?![\w$])");

    /// <summary>A nested class is written with a dot by Java and with a dollar by what loads it.</summary>
    private static string Alternatives(IReadOnlyList<string> names) => string.Join('|', names.Select(name => Regex.Escape(name).Replace(@"\.", "[.$]", StringComparison.Ordinal)));

    private static bool Enters(string folder, string root)
    {
        string name = Path.GetFileName(folder);
        if (name.StartsWith('.')) return false;
        if (!Outputs.Contains(name, PathNames.Comparer)) return true;
        // A package may be called so.
        return PathNames.Slashed(Path.GetRelativePath(root, folder)).Split('/').Contains("src", PathNames.Comparer);
    }

    /// <summary>How a file is looked at: 1 by the name alone, 2 by the whole one, 3 by the whole one at a string's start, 0 not at all.</summary>
    private static int KindOf(string path)
    {
        if (Path.GetFileName(path) == "module-info.java") return 2;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".kt" or ".groovy" or ".scala" or ".fxml" or ".form" => 1,
            ".java" => 3,
            ".xml" or ".properties" or ".yml" or ".yaml" or ".json" or ".toml" or ".gradle" or ".kts" or ".conf" => 2,
            _ => PathNames.Slashed(path).Contains("/META-INF/services/", StringComparison.Ordinal) ? 1 : 0,
        };
    }

    private static string? TextOf(string path, IReadOnlyDictionary<string, string> open)
    {
        if (open.TryGetValue(path, out string? shown)) return shown;
        try { return new FileInfo(path).Length > LongestFile ? null : FileText.Load(path) is { IsBinary: false } file ? file.Text : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}
