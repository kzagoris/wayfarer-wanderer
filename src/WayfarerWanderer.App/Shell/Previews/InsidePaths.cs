using Passenger.Core;

namespace WayfarerWanderer.App.Shell.Previews;

/// <summary>Where a path that a project's file names leads, asked of the disk only where asking reaches nothing: a share's, a
/// device's and an automounted path (<see cref="FoundPaths.Askable(string)"/>) are refused by their text, whether named
/// or what a link of the open folder leads to, as merely resolving one signs in to its host or mounts it.</summary>
internal static class InsidePaths
{
    /// <summary>The most links followed, as Linux has it.</summary>
    private const int MostLinks = 40;

    /// <summary>The path with its links resolved, wherever it is; null for one never asked of the disk, or that does not
    /// read.</summary>
    /// <param name="path">A full path; its dots are resolved by its text.</param>
    /// <param name="open">The open folder's canonical path, which the person opened wherever it is.</param>
    public static string? Resolved(string path, string open)
    {
        try
        {
            if (path.Length == 0 || path.Contains('\0'))
            {
                return null;
            }
            string full = Path.GetFullPath(path);
            for (int links = 0; links <= MostLinks; links++)
            {
                if (!FoundPaths.Askable(full, [open]))
                {
                    return null;
                }
                if (Led(full, open) is not { } led)
                {
                    return PathNames.Canonical(full);
                }
                full = led;
            }
            return null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The path with the first link on its way replaced by where it leads, read without going there; null for none.
    /// One outside the open folder is followed so too: it may lead anywhere (<c>/proc/self/root</c>).</summary>
    private static string? Led(string full, string open)
    {
        // The open folder's own path has none.
        string at = PathNames.IsUnder(full, open) ? Path.TrimEndingDirectorySeparator(open) : Path.GetPathRoot(full)!;
        string[] names = full[at.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < names.Length; i++)
        {
            string next = Path.Join(at, names[i]);
            if (new FileInfo(next).LinkTarget is { } target)
            {
                return Path.GetFullPath(Path.Join([Path.IsPathFullyQualified(target) ? target : Path.Join(at, target), .. names[(i + 1)..]]));
            }
            at = next;
        }
        return null;
    }
}
