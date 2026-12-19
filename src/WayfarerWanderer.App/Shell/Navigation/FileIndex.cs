// From Passenger 873631443 src/Passenger.App/Workspace/FileIndex.cs, MIT (notices/Passenger/LICENSE), adapted for JVM source trees.
using Passenger.Core;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Navigation;

/// <summary>Every file under the open folder, by its path from the folder, for Go to File and Search Everywhere, ranked as
/// Passenger's index ranks them (<see cref="FuzzyMatch"/>: the highest score, then the shortest path, then by name). Read
/// whole off the window's thread as a popup opens, so it is never stale: version control, build output, the IDE's and the
/// build tools' own folders, dependencies and a drive's Trash at its top are left out, and a linked folder is never walked.</summary>
public sealed class FileIndex
{
    /// <summary>The most files read, so a folder that is really a disk does not hold the popup up.</summary>
    private const int Limit = 200_000;

    /// <summary>Folders no one goes to a file in: version control, the IDE's and the build tools' own, and dependencies.</summary>
    private static readonly HashSet<string> AlwaysSkipped = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".idea", ".gradle", ".kotlin", ".vscode", "node_modules",
    };

    /// <summary>Build output folder names skipped at the project or module level, but kept inside source trees (so Java or
    /// Kotlin packages such as <c>com.example.target</c> or <c>com.example.build</c> stay searchable).</summary>
    private static readonly HashSet<string> BuildOutputs = new(StringComparer.OrdinalIgnoreCase)
    {
        "build", "target", "out", "bin",
    };

    private static bool Skipped(string name, bool source) => AlwaysSkipped.Contains(name) || (!source && BuildOutputs.Contains(name));

    /// <summary>How the project walk would reach an explicitly selected directory. An excluded directory
    /// chosen by name is searched whole, including nested dependencies and build output.</summary>
    internal static (bool Everything, bool Source) Scope(string root, string folder)
    {
        bool source = false;
        foreach (string part in PathNames.Below(folder, root).ToString().Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (Skipped(part, source))
            {
                return (true, source);
            }
            source |= part.Equals("src", StringComparison.OrdinalIgnoreCase);
        }
        return (false, source);
    }

    private readonly string[] files;
    private readonly PathLetters[] letters;

    private FileIndex(string root, string[] files)
    {
        Root = root;
        this.files = files;
        letters = [.. files.Select(PathLetters.Of)];
    }

    /// <summary>The folder the paths are from.</summary>
    public string Root { get; }

    /// <summary>Every file, by its path from <see cref="Root"/>, in the walk's order.</summary>
    public IReadOnlyList<string> Files => files;

    /// <summary>The folder's files read now, on the calling thread.</summary>
    public static FileIndex Of(string root, CancellationToken cancel = default) => new(root, [.. Walk(root, cancel)]);

    /// <summary>Walk in index order without building fuzzy-search data for Find in Files.</summary>
    internal static IEnumerable<string> Walk(string root, CancellationToken cancel, bool recursive = true, bool everything = false, bool source = false)
    {
        int found = 0;
        Stack<(string Folder, bool Source)> folders = new([(root, source)]);
        while (folders.Count > 0 && found < Limit)
        {
            cancel.ThrowIfCancellationRequested();
            (string folder, bool inSource) = folders.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(folder).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            List<(string Folder, bool Source)> under = [];
            foreach (FileSystemInfo entry in entries)
            {
                cancel.ThrowIfCancellationRequested();
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }
                if (entry is DirectoryInfo)
                {
                    if (recursive && !FreedesktopTrash.IsDriveTrash(entry.FullName) && (everything || !Skipped(entry.Name, inSource)))
                    {
                        under.Add((entry.FullName, inSource || entry.Name.Equals("src", StringComparison.OrdinalIgnoreCase)));
                    }
                }
                else if (found < Limit)
                {
                    found++;
                    yield return Path.GetRelativePath(root, entry.FullName);
                }
            }
            // Walked in name order: the stack takes the last pushed first.
            for (int i = under.Count - 1; i >= 0; i--)
            {
                folders.Push(under[i]);
            }
        }
    }

    /// <summary>The best matches for a query, best first, as paths from <see cref="Root"/>.</summary>
    public IReadOnlyList<string> Search(string query, int limit = 60)
    {
        string trimmed = query.Trim();
        if (limit <= 0 || trimmed.Length == 0)
        {
            return [];
        }
        ulong wanted = FuzzyMatch.Wanted(trimmed);
        List<(int Score, string Path)> scored = [];
        for (int i = 0; i < files.Length; i++)
        {
            if (FuzzyMatch.Score(trimmed, wanted, files[i], letters[i]) is { } score)
            {
                scored.Add((score, files[i]));
            }
        }
        return [.. scored
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Path.Length)
            .ThenBy(s => s.Path, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(s => s.Path)];
    }

    /// <summary>A path as a row shows it: from the folder where it is under it, else whole.</summary>
    public static string Shown(string path, string? root) =>
        root is not null && PathNames.IsUnder(path, root) ? Path.GetRelativePath(root, path) : path;
}
