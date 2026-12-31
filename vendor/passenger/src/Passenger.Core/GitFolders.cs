namespace Passenger.Core;

/// <summary>The folders git keeps a working tree in, read from its own files, never asked of git. A file that cannot be
/// read throws as its read does.</summary>
public static class GitFolders
{
    /// <summary>The most of such a file that is read: each holds one path or one ref.</summary>
    private const int Longest = 64 * 1024;

    /// <summary>The text of one of git's small files (a <c>.git</c> file, commondir, gitdir, HEAD), whose folder may be
    /// anyone's: refused as unreadable where it is no plain file (a FIFO, whose open waits for a writer) or holds more than
    /// such a file does.</summary>
    public static string Read(string file)
    {
        if (FileKinds.Of(file) is not (null or FileKind.File))
        {
            throw new IOException();
        }
        using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        byte[] read = Streams.Bounded(stream, Longest) ?? throw new IOException();
        using StreamReader text = new(new MemoryStream(read));
        return text.ReadToEnd();
    }

    /// <summary>The folder git keeps a working tree's own state in (its HEAD, its index): the <c>.git</c> folder at its top,
    /// or the one its <c>.git</c> file names (a linked worktree's, a submodule's); null where it has neither. The path as
    /// written there, made full from the working tree.</summary>
    public static string? Of(string tree)
    {
        string dotGit = Path.Combine(tree, ".git");
        return Directory.Exists(dotGit) ? dotGit
            : File.Exists(dotGit) && Read(dotGit).Trim() is { } link && link.StartsWith("gitdir:", StringComparison.Ordinal)
                ? Path.GetFullPath(link["gitdir:".Length..].Trim(), tree)
                : null;
    }

    /// <summary>The folder git keeps what every working tree of a repository shares in (its refs, its objects): the one a
    /// linked worktree's Git folder names in its commondir file, and any other's its Git folder itself.</summary>
    public static string CommonOf(string git)
    {
        string named = Path.Combine(git, "commondir");
        return File.Exists(named) ? Path.GetFullPath(Read(named).Trim(), git) : git;
    }
}
