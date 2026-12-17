// From Passenger 914d39e52 src/Passenger.App/CSharp/EditorConfigAssist.cs, MIT (notices/Passenger/LICENSE): the hover card,
// completion and Go to Declaration from a section's glob as answers of their own (IFileAssist) for Wayfarer's editor;
// editorconfig.org's keys alone (EditorConfig.Standard), as Wayfarer has no Roslyn options, analyzer diagnostics or
// Settings rows said over by a key; a section's files found by a walk of its folder in place of the index's.
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App.Shell.Workspace;

/// <summary>An .editorconfig as its readers take it (<see cref="EditorConfig.Standard"/>): completion lists a section's
/// keys and a key's values; the hover card says what a key does and the values it takes, and what files a section's glob
/// matches; Go to Declaration from a glob lists those files (<see cref="DeclaredAsync"/>). Its marks: a section whose glob
/// cannot be used, and a value its key does not take, warnings.</summary>
public sealed class EditorConfigAssist : IFileAssist
{
    /// <summary>The most files a section's card names.</summary>
    private const int MostNamed = 8;

    /// <summary>The most files a section's glob is matched against, a walk of a huge folder cut there.</summary>
    private const int MostWalked = 20_000;

    /// <summary>Folders a section's files are never looked for in: version control's, builds' and tools' own.</summary>
    private static readonly HashSet<string> PassedOver = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".idea", ".gradle", ".wayfarer", "build", "target", "out", "node_modules", "bin", "obj",
    };

    public string WordCharacters => "._-";

    public bool Owns(string path) => string.Equals(Path.GetFileName(path), EditorConfig.FileName, StringComparison.OrdinalIgnoreCase);

    public (int Start, int End)? Spot(string text, int caret) =>
        Where(text, caret) is { Kind: not SpotKind.None and not SpotKind.Glob } spot ? (spot.Start, spot.End) : null;

    public bool Opens(string text, int caret, char typed)
    {
        LinePlace spot = Where(text, caret);
        return spot.Kind switch
        {
            SpotKind.Key => spot.Start == caret - 1 && !char.IsWhiteSpace(typed),
            SpotKind.Value => typed == '=' || (typed == ' ' && caret >= 2 && text[caret - 2] == '=') || (spot.Start == caret - 1 && !char.IsWhiteSpace(typed)),
            _ => false,
        };
    }

    public Task<IReadOnlyList<AssistItem>> ItemsAsync(string path, string text, int caret, CancellationToken cancel)
    {
        LinePlace spot = Where(text, caret);
        IReadOnlyList<AssistItem> items = spot.Kind switch
        {
            // Before the first section, only root; within one, every key but root.
            SpotKind.Key => [.. EditorConfig.Standard.Where(k => spot.Preamble == (k.Name == "root")).Select(k => new AssistItem(k.Name, 10, "EditorConfig", k.Said.Shown))],
            SpotKind.Value when Known(spot.Key) is { } key => [.. key.Values.Concat([EditorConfig.Unset]).Select(v => new AssistItem(v, 20, null, $"{key.Name} = {v}"))],
            _ => [],
        };
        return Task.FromResult(items);
    }

    /// <summary>What a key does and the values it takes, or what files a section's glob matches.</summary>
    public async Task<string?> HoverAsync(string path, TextSnapshot snapshot, bool modified, int offset, CancellationToken cancel)
    {
        string text = snapshot.ToString();
        offset = Math.Clamp(offset, 0, text.Length);
        LinePlace spot = Where(text, offset);
        if (spot.Kind == SpotKind.Glob && SectionAt(text, offset) is { } section)
        {
            Found found = await BackgroundWork.Run(() => Matched(path, section.Glob, cancel));
            cancel.ThrowIfCancellationRequested();
            return $"```editorconfig\n[{section.Glob}]\n```\n\n{MatchedWords(found.Files)}" + (found.Partial is { } partial ? $"\n\n{partial}" : "");
        }
        if (spot.Kind is not (SpotKind.Key or SpotKind.Value) || spot.Key.Length == 0)
        {
            return null;
        }
        string code = $"```editorconfig\n{spot.Key}\n```\n\n";
        if (Known(spot.Key) is not { } key)
        {
            return code + "No reader of an .editorconfig Wayfarer knows takes this key; tools of their own (an IDE, a formatter) may.";
        }
        List<string> said = [key.Said.Shown];
        if (key.Values.Count > 0)
        {
            said.Add($"Takes {Plural.Either([.. key.Values, .. key.Numbered ? ["a number"] : Array.Empty<string>()])}, or {EditorConfig.Unset}");
        }
        else if (key.Numbered)
        {
            said.Add($"Takes a number, or {EditorConfig.Unset}");
        }
        said.Add("Read by every editor that reads an .editorconfig (editorconfig.org)");
        return code + string.Join("\n\n", said);
    }

    /// <summary>From a section's glob, the files it matches under the .editorconfig's folder, as full paths, and why they may
    /// not be all; null elsewhere.</summary>
    public async Task<AssistDeclared?> DeclaredAsync(string path, TextSnapshot snapshot, int offset, CancellationToken cancel)
    {
        string text = snapshot.ToString();
        if (Where(text, offset).Kind != SpotKind.Glob || SectionAt(text, offset) is not { } section)
        {
            return null;
        }
        string folder = Path.GetDirectoryName(path)!;
        Found found = await BackgroundWork.Run(() => Matched(path, section.Glob, cancel));
        return new AssistDeclared([.. found.Files.Select(f => Path.GetFullPath(Path.Join(folder, f)))], found.Partial);
    }

    /// <summary>The glob of the section whose header is at an offset, for what Go to Declaration's status line says.</summary>
    public static string? GlobAt(string text, int offset) => SectionAt(text, offset)?.Glob;

    public Task<IReadOnlyList<Marker>> MarksAsync(string path, TextSnapshot snapshot, CancellationToken cancel)
    {
        string text = snapshot.ToString();
        EditorConfig.ConfigText read = EditorConfig.Lines(text);
        List<Marker> marks = [];
        foreach (EditorConfig.RefusedSection refused in EditorConfig.Refused(read))
        {
            marks.Add(new Marker(refused.Glob, MarkerKind.Warning, refused.Why));
        }
        foreach (EditorConfig.ConfigPair pair in read.Preamble.Concat(read.Sections.SelectMany(s => s.Pairs)))
        {
            if (Known(pair.Key.ToLowerInvariant()) is { } key && Problem(key, pair.Value) is { } why)
            {
                marks.Add(new Marker(pair.ValueAt, MarkerKind.Warning, why));
            }
        }
        return Task.FromResult<IReadOnlyList<Marker>>(marks);
    }

    /// <summary>Why a value is not one its key takes; null where it is (or is unset).</summary>
    private static string? Problem(EditorConfig.StandardKey key, string value)
    {
        string word = EditorConfig.Word(value) ?? string.Empty;
        if (word.Length == 0 || word == EditorConfig.Unset || key.Values.Contains(word, StringComparer.OrdinalIgnoreCase)
            || (key.Numbered && EditorConfig.Number(value) is not null))
        {
            return null;
        }
        List<string> takes = [.. key.Values];
        if (key.Numbered)
        {
            takes.Add("a number");
        }
        return $"{key.Name} takes {Plural.Either(takes)}, not {value.Trim()}";
    }

    private static EditorConfig.StandardKey? Known(string key) => EditorConfig.Standard.FirstOrDefault(k => k.Name == key);

    private static EditorConfig.ConfigSection? SectionAt(string text, int offset) =>
        EditorConfig.Lines(text).SectionAt(offset) is { } section && section.GlobAt.Start <= offset && offset <= section.GlobAt.End ? section : null;

    private static string MatchedWords(IReadOnlyList<string> files) =>
        files.Count == 0 ? "Matches no file under this folder"
            : $"Matches {Plural.Of(files.Count, "file")}: {string.Join(", ", files.Take(MostNamed))}{(files.Count > MostNamed ? $" and {files.Count - MostNamed:N0} more" : "")}";

    /// <summary>The files a glob was found to match, and why they may not be all of them (a walk cut short at
    /// <see cref="MostWalked"/>, folders passed over), or null where they are.</summary>
    private sealed record Found(IReadOnlyList<string> Files, string? Partial);

    /// <summary>Whether a glob names a folder as one of its parts (<c>build/**</c>, <c>{src,build}/*.java</c>), so a folder of
    /// that name is looked in though it is one passed over.</summary>
    private static bool Names(string glob, string folder) =>
        glob.Split(['/', '{', '}', ','], StringSplitOptions.RemoveEmptyEntries).Any(part => string.Equals(part, folder, StringComparison.OrdinalIgnoreCase));

    /// <summary>The files under an .editorconfig's folder a section's glob matches, by their paths from it in forward
    /// slashes, in order, saying where they may not be all. A worker's.</summary>
    private static Found Matched(string config, string glob, CancellationToken cancel)
    {
        string folder = Path.GetDirectoryName(config)!;
        List<string> found = [];
        List<string> passed = [];
        int walked = 0;
        Stack<string> folders = new([folder]);
        while (folders.Count > 0 && walked < MostWalked)
        {
            cancel.ThrowIfCancellationRequested();
            string at = folders.Pop();
            IEnumerable<string> files, under;
            try
            {
                files = Directory.EnumerateFiles(at);
                under = Directory.EnumerateDirectories(at);
                foreach (string file in files)
                {
                    if (++walked > MostWalked)
                    {
                        break;
                    }
                    string relative = Path.GetRelativePath(folder, file).Replace('\\', '/');
                    if (EditorConfig.Matches(glob, "/" + relative))
                    {
                        found.Add(relative);
                    }
                }
                foreach (string inner in under)
                {
                    if (new FileInfo(inner).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        continue;
                    }
                    string name = Path.GetFileName(inner);
                    if ((PassedOver.Contains(name) || FreedesktopTrash.IsDriveTrash(inner)) && !Names(glob, name))
                    {
                        passed.Add(Path.GetRelativePath(folder, inner).Replace('\\', '/') + "/");
                        continue;
                    }
                    folders.Push(inner);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be read holds nothing the glob is seen to match.
            }
        }
        found.Sort(StringComparer.Ordinal);
        passed.Sort(StringComparer.Ordinal);
        List<string> partial = [];
        if (walked >= MostWalked || folders.Count > 0)
        {
            partial.Add($"Only the first {MostWalked:N0} files were looked through; more may match.");
        }
        if (passed.Count > 0)
        {
            partial.Add($"Not looked in (build and tool folders): {string.Join(", ", passed.Take(MostNamed))}{(passed.Count > MostNamed ? $" and {passed.Count - MostNamed:N0} more" : "")}; "
                + "name one in the glob to count its files.");
        }
        return new Found(found, partial.Count > 0 ? string.Join(" ", partial) : null);
    }

    private enum SpotKind
    {
        None,
        Glob,
        Key,
        Value,
    }

    /// <summary>Where on an .editorconfig's line an offset is: a section's glob, a key or a value, with the stretch an item
    /// there replaces, the line's key, and whether it is before the first section.</summary>
    private sealed record LinePlace(SpotKind Kind, int Start, int End, string Key, bool Preamble);

    private static readonly LinePlace Nowhere = new(SpotKind.None, 0, 0, string.Empty, false);

    private static LinePlace Where(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        int start = TextNavigation.LineStart(text, offset);
        int end = TextNavigation.LineEnd(text, offset);
        int first = start;
        while (first < end && char.IsWhiteSpace(text[first]))
        {
            first++;
        }
        if (first < end && text[first] is '#' or ';' && offset > first)
        {
            return Nowhere;
        }
        int last = end;
        while (last > first && char.IsWhiteSpace(text[last - 1]))
        {
            last--;
        }
        bool preamble = !HeaderBefore(text, start);
        if (first < end && text[first] == '[')
        {
            int close = text.IndexOf(']', first, end - first);
            return offset <= first ? Nowhere : new LinePlace(SpotKind.Glob, first + 1, close < 0 ? last : close, string.Empty, false);
        }
        int equals = first < end ? text.IndexOf('=', first, end - first) : -1;
        if (equals < 0 || offset <= equals)
        {
            int keyEnd = equals < 0 ? last : equals;
            while (keyEnd > first && char.IsWhiteSpace(text[keyEnd - 1]))
            {
                keyEnd--;
            }
            return new LinePlace(SpotKind.Key, Math.Min(first, offset), Math.Max(keyEnd, offset), text[first..keyEnd].ToLowerInvariant(), preamble);
        }
        string key = text[first..equals].Trim().ToLowerInvariant();
        int valueStart = equals + 1;
        while (valueStart < offset && char.IsWhiteSpace(text[valueStart]))
        {
            valueStart++;
        }
        return new LinePlace(SpotKind.Value, valueStart, Math.Max(last, offset), key, preamble);
    }

    /// <summary>Whether a section's header stands on a line before an offset (a line's start).</summary>
    private static bool HeaderBefore(string text, int before)
    {
        for (int at = 0; at < before; at = TextNavigation.NextLineStart(text, at))
        {
            int first = at;
            while (first < before && text[first] is ' ' or '\t')
            {
                first++;
            }
            if (first < before && text[first] == '[')
            {
                return true;
            }
        }
        return false;
    }
}
