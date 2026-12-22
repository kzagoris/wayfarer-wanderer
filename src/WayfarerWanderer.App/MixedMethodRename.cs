using System.Text.Json;
using System.Text.RegularExpressions;
using Passenger.Core;
using Passenger.Text;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>For ordinary named static functions, audit every possible spelling in the sources the build has, as one snapshot says them
/// (<see cref="SourceScan"/>): each by its canonical path, inside the project, and none that a pattern leaves out.
/// A server's rename establishes identity for its edits. For any omitted spelling, require an
/// unambiguous source declaration from its owning server. An uncertain result blocks the edit. It reads the sources as it is made: never on the window's
/// thread.</summary>
internal sealed class MixedMethodRename
{
    /// <summary>The most characters of all sources held at once.</summary>
    private const long MostText = 200_000_000;

    private readonly WorkspaceSnapshot snapshot;
    private readonly string root;
    private readonly CancellationToken cancel;
    private readonly Dictionary<string, string> texts;

    public MixedMethodRename(WorkspaceSnapshot snapshot, string root, CancellationToken cancel)
    {
        this.snapshot = snapshot;
        this.root = PathNames.Canonical(root);
        this.cancel = cancel;
        (texts, Incomplete) = Read();
    }

    /// <summary>Whether not every source could be looked at: there are more than one look takes, or one is too long or not to be read.</summary>
    public bool Incomplete { get; }

    public bool Mixed => texts.Keys.Any(p => p.EndsWith(".kt", StringComparison.OrdinalIgnoreCase)) &&
        texts.Keys.Any(p => p.EndsWith(".java", StringComparison.OrdinalIgnoreCase));

    /// <summary>A source's text as it was read; null for one that is none of the project's.</summary>
    public string? TextOf(string path) => texts.GetValueOrDefault(PathNames.Canonical(path));

    public void Revalidate()
    {
        (Dictionary<string, string> current, bool incomplete) = Read();
        if (incomplete || current.Count != texts.Count || current.Any(now => !texts.TryGetValue(now.Key, out string? was) || was != now.Value))
            throw new IOException("Project sources changed. Request a new rename preview.");
    }

    private (Dictionary<string, string> Texts, bool Incomplete) Read()
    {
        SourceCoverage coverage = new();
        Dictionary<string, string> read = new(PathNames.Comparer);
        long held = 0;
        foreach ((string path, _) in SourceScan.Files(snapshot, null, cancel, coverage))
        {
            cancel.ThrowIfCancellationRequested();
            // A source folder outside the project is read by its languages' servers, and never changed.
            if (Path.GetExtension(path) is not (".java" or ".kt") || !PathNames.IsUnder(path, root)) continue;
            if (SourceScan.Read(path) is not { } text || (held += text.Length) > MostText) return (read, true);
            read[path] = text;
        }
        return (read, coverage.Incomplete);
    }

    public async Task<string?> CoordinateAsync(Dictionary<string, List<TextEdit>> edits, string newName,
        Func<string, TextPosition, Task<JsonElement>> definition)
    {
        // A server spells a path as it was given; the sources are held by their canonical ones.
        Dictionary<string, string> given = new(PathNames.Comparer);
        foreach (string path in edits.Keys) given[PathNames.Canonical(path)] = path;
        var declarations = new List<(string Path, int Offset, string Name)>();
        foreach (var (path, replacements) in edits)
        {
            string source = PathNames.Canonical(path);
            if (!texts.TryGetValue(source, out var text)) return "The backend edited a file outside the source inventory.";
            var doc = TextSnapshot.From(text);
            foreach (var edit in replacements)
            {
                string name = doc.GetText(edit.Start, edit.Length);
                if (edit.Text != newName || !Regex.IsMatch(name, @"^[a-z][a-zA-Z0-9_]*$") || !Regex.IsMatch(newName, @"^[a-z][a-zA-Z0-9_]*$"))
                    return "The backend requested a transformation beyond a plain method rename.";
                var at = doc.GetPosition(edit.Start);
                string before = doc.GetLineText(at.Line)[..at.Column];
                string after = doc.GetLineText(at.Line)[(at.Column + name.Length)..];
                if (after.TrimStart().StartsWith('(') &&
                    (Regex.IsMatch(before, @"^fun\s+$") ||
                     Regex.IsMatch(before, @"^\s*(?:(?:public|private|protected|final|synchronized)\s+)*static\s+[\w.$<>?\[\],]+\s+$")))
                    declarations.Add((source, edit.Start, name));
            }
        }
        if (declarations.Count != 1) return "Coverage is available for one ordinary Java static method or Kotlin top-level function.";
        var target = declarations[0];
        if (Regex.IsMatch(target.Name, @"^(?:get|set|is)(?:$|[A-Z])") || Regex.IsMatch(newName, @"^(?:get|set|is)(?:$|[A-Z])"))
            return "Accessor syntax can use an alternate spelling of this method.";
        var token = new Regex(@"(?<![\w$])" + Regex.Escape(target.Name) + @"(?![\w$])");
        foreach (var (path, text) in texts)
        {
            if (text.Contains("\\u", StringComparison.Ordinal) || text.Contains("@JvmName", StringComparison.Ordinal))
                return "Escaped identifiers or JVM name mappings require a broader coverage check.";
            cancel.ThrowIfCancellationRequested();
            var doc = TextSnapshot.From(text);
            string key = given.GetValueOrDefault(path, path);
            foreach (Match match in token.Matches(text))
            {
                if (edits.TryGetValue(key, out var existing) && existing.Any(e => e.Start == match.Index && e.Length == match.Length)) continue;
                var result = await definition(path, doc.GetPosition(match.Index));
                var resolved = result.ValueKind == JsonValueKind.Array ? result.EnumerateArray().ToArray() :
                    result.ValueKind == JsonValueKind.Object ? [result] : Array.Empty<JsonElement>();
                if (resolved.Length != 1) return Unresolved(path, doc.GetPosition(match.Index));
                JsonElement loc = resolved[0];
                string uri = (loc.TryGetProperty("targetUri", out var targetUri) ? targetUri : loc.GetProperty("uri")).GetString()!;
                var dest = new Uri(uri);
                string at = dest.IsFile ? PathNames.Canonical(dest.LocalPath) : string.Empty;
                if (!texts.TryGetValue(at, out var declared)) return Unresolved(path, doc.GetPosition(match.Index));
                var range = loc.TryGetProperty("targetSelectionRange", out var selected) ? selected : loc.GetProperty("range");
                var decl = TextSnapshot.From(declared);
                var bounds = JvmSemanticEdits.Edit(decl, range, "");
                // Selection ranges from JDT and Kotlin point at the identifier. A broader range
                // cannot distinguish two declarations when one is nested inside the other.
                if (bounds.Length != target.Name.Length || decl.GetText(bounds.Start, bounds.Length) != target.Name)
                    return Unresolved(path, doc.GetPosition(match.Index));
                if (PathNames.Same(at, target.Path) && bounds.Start == target.Offset)
                {
                    if (existing == null) edits[key] = existing = [];
                    existing.Add(new(match.Index, match.Length, newName));
                }
            }
        }
        return null;
    }

    private string Unresolved(string path, TextPosition at) =>
        $"Reference identity is uncertain at {Path.GetRelativePath(root, path)} ({at.Line + 1}, {at.Column + 1}).";
}
