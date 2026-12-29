// From Passenger 8a1df7e4 src/Passenger.App/Welcome/RecentSolutions.cs, MIT (notices/Passenger/LICENSE): its recent
// solutions, kept as the folders Wayfarer opens. From b32804b1e and 14ca8be72: the repository and worktree each was found
// in, those removed from Git forgotten, and rows told apart by one source.
using System.Text.Json.Nodes;
using Passenger.Core;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Shell.Welcome;

/// <summary>The folders opened lately, by canonical path: what the Welcome screen and File, Recent Folders list, and those
/// still open in a window as Wayfarer last quit, which a start reopens. Kept by path rather than as a list, so two windows'
/// openings and removals merge entry by entry.</summary>
public sealed record RecentFoldersState : IStateDocument<RecentFoldersState>
{
    /// <summary>How many are kept, the oldest dropped past it.</summary>
    public const int Limit = 50;

    public Dictionary<string, RecentFolder> Folders { get; init; } = [];

    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned];

    /// <summary>The newest first, each with its path.</summary>
    public IReadOnlyList<(string Path, RecentFolder Entry)> Newest() =>
        [.. Folders.OrderByDescending(s => s.Value.Opened).ThenBy(s => s.Key, StringComparer.Ordinal).Select(s => (s.Key, s.Value))];

    /// <summary>Those a window had open as Wayfarer last quit, or has open now, oldest first, so the newest opens last.</summary>
    public IReadOnlyList<(string Path, RecentFolder Entry)> StillOpen() => [.. Newest().Where(s => s.Entry.Open).Reverse()];

    /// <summary>With a path opened now, newest of all even on a clock that has not moved since the last, and open.</summary>
    public RecentFoldersState Opened(string path, string name, DateTimeOffset at)
    {
        Dictionary<string, RecentFolder> next = new(Folders)
        {
            [path] = (Folders.GetValueOrDefault(path) ?? new()) with { Name = name, Opened = at, Open = true },
        };
        return this with { Folders = Kept(next) };
    }

    /// <summary>When a path asked for <paramref name="now"/> is kept as opened: then, but later than every one kept and than
    /// <paramref name="after"/>, one asked for before it and not kept yet, even on a clock that has not moved since.</summary>
    public DateTimeOffset Next(DateTimeOffset now, DateTimeOffset after)
    {
        DateTimeOffset latest = Folders.Values.Select(s => s.Opened).Append(after).Max();
        return now > latest ? now : latest.AddTicks(1);
    }

    /// <summary>With a path no window has open any longer (its window closed, or another folder opened in it), so a start
    /// leaves it closed; kept among the recent ones.</summary>
    public RecentFoldersState Closed(string path)
    {
        if (!Folders.TryGetValue(path, out RecentFolder? entry) || !entry.Open)
        {
            return this;
        }
        return this with { Folders = new(Folders) { [path] = entry with { Open = false } } };
    }

    public RecentFoldersState Without(params IEnumerable<string> paths)
    {
        Dictionary<string, RecentFolder> next = new(Folders);
        foreach (string path in paths)
        {
            next.Remove(path);
        }
        return this with { Folders = next };
    }

    /// <summary>With what a look at the disk found (<see cref="RecentDisk"/>): each kept with the repository and worktree it is
    /// in, and those whose worktree Git no longer lists forgotten, but one a window has open. Itself where nothing is new.</summary>
    public RecentFoldersState Found(IReadOnlyDictionary<string, RecentStanding> found)
    {
        RecentFoldersState next = Without(found.Where(one => one.Value.Removed && Folders.GetValueOrDefault(one.Key) is { Open: false }).Select(one => one.Key));
        bool changed = next.Folders.Count != Folders.Count;
        foreach ((string path, RecentStanding standing) in found)
        {
            if (next.Folders.TryGetValue(path, out RecentFolder? entry) && (entry.Repository != standing.Repository || entry.Worktree != standing.Worktree))
            {
                next.Folders[path] = entry with { Repository = standing.Repository, Worktree = standing.Worktree };
                changed = true;
            }
        }
        return changed ? next : this;
    }

    /// <summary>An entry without a path is left out, a name missing is the path's own, and only the newest are kept.</summary>
    public RecentFoldersState Clamped() => this with
    {
        Folders = Kept((Folders ?? []).Where(s => !string.IsNullOrEmpty(s.Key) && s.Value is not null)
            .ToDictionary(s => s.Key, s => s.Value with { Name = string.IsNullOrEmpty(s.Value.Name) ? Path.GetFileName(s.Key.TrimEnd('/', '\\')) : s.Value.Name })),
    };

    private static Dictionary<string, RecentFolder> Kept(Dictionary<string, RecentFolder> all) =>
        all.Count <= Limit ? all : all.OrderByDescending(s => s.Value.Opened).Take(Limit).ToDictionary(s => s.Key, s => s.Value);
}

/// <summary>One recent folder: its name as the window showed it, when it was last opened, whether a window still had it open
/// as Wayfarer last quit, and the repository and linked worktree it was last found in (<see cref="RecentStanding"/>).</summary>
public sealed record RecentFolder
{
    public string Name { get; init; } = string.Empty;

    public DateTimeOffset Opened { get; init; }

    public bool Open { get; init; }

    public string? Repository { get; init; }

    public string? Worktree { get; init; }
}

/// <summary>A recent folder as every list shows it: where it is, its name, its path with the home folder as ~, its title,
/// which tells it from the others, whether the last look at the disk found it gone (<see cref="RecentDisk"/>), and what it
/// opens as, null until it was looked at.</summary>
public sealed record RecentRow(string Path, string Name, string Shown, string Title, bool Missing, string? Kind)
{
    /// <summary>Its line in a menu: its title, marked where it is gone.</summary>
    public string Line => Missing ? $"{Title} (missing)" : Title;

    /// <summary>The recent ones, newest first, told apart over all that are kept, whatever a list then leaves out: one a menu
    /// leaves out is open in the window, so its name stands beside the menu's.</summary>
    public static IReadOnlyList<RecentRow> Of(RecentFoldersState recent)
    {
        IReadOnlyList<(string Path, RecentFolder Entry)> newest = recent.Newest();
        IReadOnlyList<string> titles = RecentShortcut.TitlesApart([.. newest.Select(one => (one.Entry.Name, Home(one.Path)))]);
        return [.. newest.Zip(titles, (one, title) => new RecentRow(one.Path, one.Entry.Name, Home(one.Path), title,
            RecentDisk.IsMissing(one.Path), RecentDisk.LastOf(one.Path)?.Kind))];
    }

    /// <summary>A path under the home folder, shown from ~.</summary>
    public static string Home(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 0 && PathNames.IsUnder(path, home) ? "~" + path[home.TrimEnd('/', '\\').Length..] : path;
    }

    /// <summary>What a folder opens as, by the build it holds at its top: Maven, Gradle, an IntelliJ module, or a folder. Off the window's thread.</summary>
    public static string KindOf(string path)
    {
        if (File.Exists(System.IO.Path.Combine(path, "pom.xml")))
        {
            return "Maven";
        }
        if (((string[])["build.gradle.kts", "build.gradle", "settings.gradle.kts", "settings.gradle"]).Any(f => File.Exists(System.IO.Path.Combine(path, f))))
        {
            return "Gradle";
        }
        try
        {
            return Directory.Exists(path) && Directory.EnumerateFiles(path, "*.iml").Any() ? "IntelliJ" : "Folder";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "Folder";
        }
    }
}
