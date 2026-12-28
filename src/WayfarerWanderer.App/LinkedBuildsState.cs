using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>What is shown of one build: all of it in words. Of two equal ones nothing is drawn anew.</summary>
/// <param name="Id">What tells the build from the others (<see cref="BuildStatus.Id"/>).</param>
/// <param name="Name">What it is called among them.</param>
/// <param name="Tool">Its build tool; null where that is not known.</param>
/// <param name="Tag">Its state in a few words.</param>
/// <param name="Detail">One line more; empty where there is no more to say.</param>
internal sealed record LinkedBuildRow(string Id, string Name, string? Tool, string Tag, string Detail)
{
    /// <summary>Its folder.</summary>
    public string Root { get; init; } = string.Empty;

    /// <summary>Whether it is the opened folder's own build.</summary>
    public bool IsOwn { get; init; }

    /// <summary>Whether a bar is shown for an import under way.</summary>
    public bool IsImporting { get; init; }

    /// <summary>Whether there is a model of it, for Project Structure to show.</summary>
    public bool HasModel { get; init; }

    /// <summary>What <see cref="Detail"/> begins with where it gives a reason, which may be long; empty where it gives none.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>Said of the build that the selected run configuration is of; null for the others.</summary>
    public string? Used { get; init; }

    /// <summary>Why it cannot be imported again now; null where it can. The others are alike.</summary>
    public string? WhyNotReload { get; init; }

    public string? WhyNotCancel { get; init; }

    public string? WhyNotUnlink { get; init; }

    public string? WhyNotTrust { get; init; }

    private const string DoesNotRead = "Its entry in the list of linked builds does not read", BeingImported = "It is being imported already", HasNoFolder = "Another build has its folder", ItIs = "It is ";

    /// <summary>Why something cannot be done with it, said where the build is not in sight: with its name.</summary>
    /// <param name="whyNot">One of the four causes below; null for none.</param>
    public string? About(string? whyNot) => whyNot switch
    {
        BeingImported => $"'{Name}' is being imported",
        HasNoFolder => $"Another build has the folder of '{Name}'",
        not null when whyNot.StartsWith(ItIs, StringComparison.Ordinal) => $"'{Name}' is {whyNot[ItIs.Length..]}",
        _ => whyNot,
    };

    /// <summary>The row of a build.</summary>
    /// <param name="build">What is known of it.</param>
    /// <param name="now">The time now.</param>
    /// <param name="zone">Whose hours a time is told in.</param>
    /// <param name="isUsed">Whether the selected run configuration is of it.</param>
    /// <param name="isFolderTrusted">Whether the opened folder is trusted.</param>
    /// <param name="leaving">Why nothing may be done with it at present, as it is being unlinked; else null.</param>
    public static LinkedBuildRow Of(BuildStatus build, DateTimeOffset now, TimeZoneInfo zone, bool isUsed = false, bool isFolderTrusted = true, string? leaving = null)
    {
        (string tag, string detail) = Said(build, now, zone);
        bool isUnread = build.Condition == BuildCondition.Unread, isUntrusted = build.Condition == BuildCondition.Untrusted;
        return new(build.Id, build.Called, build.System switch { JvmBuildSystem.Maven => "Maven", JvmBuildSystem.Gradle => "Gradle", null => null, _ => "IntelliJ" }, tag, detail)
        {
            Root = build.Root,
            Reason = ReasonOf(build) is { Length: > 0 } reason && detail.StartsWith(reason, StringComparison.Ordinal) ? reason : string.Empty,
            IsOwn = build.IsOwn,
            IsImporting = build.IsImporting,
            HasModel = build.HasModel,
            Used = isUsed ? "Used by the selected run configuration" : null,
            WhyNotReload = leaving ?? (isUnread ? DoesNotRead : isUntrusted ? "It is not trusted" : build.IsImporting ? BeingImported
                : build.Condition == BuildCondition.Conflict ? HasNoFolder : null),
            WhyNotCancel = leaving ?? (build.IsImporting ? null : "It is not being imported"),
            WhyNotUnlink = leaving ?? (build.IsOwn ? "It is the opened folder's own build, not a linked one" : null),
            WhyNotTrust = leaving ?? (isUnread ? DoesNotRead : !isUntrusted ? "It is trusted already" : !isFolderTrusted && !build.IsOwn ? "The opened folder is not trusted" : null),
        };
    }

    /// <summary>The reason of a build as a sentence; empty where there is none.</summary>
    private static string ReasonOf(BuildStatus build) => build.Reason?.Trim() is { Length: > 0 } said ? said[^1] is '.' or '!' or '?' or '…' ? said : said + "." : string.Empty;

    private static (string Tag, string Detail) Said(BuildStatus build, DateTimeOffset now, TimeZoneInfo zone)
    {
        string At(DateTimeOffset time) => TimeZoneInfo.ConvertTime(time, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
        if (build.IsImporting)
        {
            string tag = build.ImportingSince is { } since ? string.Create(CultureInfo.InvariantCulture, $"Importing, {Math.Max(0, (long)(now - since).TotalSeconds)} s") : "Importing";
            return (tag, build.ImportedAt is { } last ? $"Last imported {At(last)}" : build.HasModel ? "Using the model from an earlier run" : string.Empty);
        }
        string reason = ReasonOf(build);
        string Using(string none) => $"{reason} {(build.HasModel ? $"Using {(build.ImportedAt is { } at ? $"the model from {At(at)}" : "the model from an earlier run")}" : none)}".Trim();
        return build.Condition switch
        {
            BuildCondition.Current => ("Up to date", build.ImportedAt is { } at ? $"Imported {At(at)}" : "Using the model from an earlier run"),
            BuildCondition.Stale or BuildCondition.Retained => (build.HasFailed ? "Import failed" : "Out of date", Using("No earlier model to use")),
            BuildCondition.Failed => ("Import failed", Using("No earlier model to use")),
            BuildCondition.Conflict => ("Conflict", reason),
            BuildCondition.Untrusted => ("Not trusted", "Nothing of it is read or run until you trust it"),
            BuildCondition.Unavailable or BuildCondition.Unread => ("Unavailable", reason),
            _ => ("Not imported", reason),
        };
    }
}

/// <summary>One build's place in what is shown, for as long as it is there: its row changes, and only then is it told of.</summary>
internal sealed class LinkedBuildItem(LinkedBuildRow row) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs RowChanged = new(nameof(Row));

    public event PropertyChangedEventHandler? PropertyChanged;

    public LinkedBuildRow Row { get; private set; } = row;

    internal void Take(LinkedBuildRow next)
    {
        if (next == Row) return;
        Row = next;
        PropertyChanged?.Invoke(this, RowChanged);
    }
}

/// <summary>
/// The builds of one open folder as the Linked Builds page, the Build window's strip and the commands show them, and what can be done with them. It is made, read, asked and let go of on
/// the UI thread, and tells of changes there. It follows one <see cref="ProjectSession"/>, and changes no more once disposed, whatever that session still does.
/// </summary>
internal sealed class LinkedBuildsState : IDisposable
{
    private const string Closed = "The folder was closed";

    private readonly ProjectSession session;
    private readonly Func<(bool IsKnown, JvmOwnerKey? Owner)> selected;
    private readonly Action<string> keepTrust;
    private readonly TimeProvider clock;
    private readonly Dictionary<string, TaskCompletionSource> working = [];
    private readonly ObservableCollection<LinkedBuildItem> items = [];
    private IReadOnlyList<BuildStatus> builds = [];
    private ITimer? ticking;
    private int lookers;
    private int asked;
    private bool disposed;

    /// <param name="session">The open folder.</param>
    /// <param name="selected">Whose the selected run configuration is, asked on the UI thread: null is the opened folder's own build, and not known where none is resolved.</param>
    /// <param name="keepTrust">Keeps the trust given to a folder alone in the person's state.</param>
    /// <param name="clock">What time it is.</param>
    public LinkedBuildsState(ProjectSession session, Func<(bool IsKnown, JvmOwnerKey? Owner)> selected, Action<string> keepTrust, TimeProvider? clock = null)
    {
        this.session = session;
        this.selected = selected;
        this.keepTrust = keepTrust;
        this.clock = clock ?? TimeProvider.System;
        Builds = new(items);
        session.Linked.LinksChanged += Ask;
        session.Linked.Own.Started += OnOwnStarted;
        session.Linked.Own.Ended += OnOwnEnded;
        session.SnapshotChanged += Ask;
        WorkspaceTrust.Changed += OnTrustChanged;
        Publish();
    }

    /// <summary>What is done just before a folder is linked: it is held to what the person said of its trust before.</summary>
    public Func<string, Task>? BeforeLink { get; init; }

    /// <summary>Reloads the opened folder's own build as the window does, with all that shows it. Where null it is only imported.</summary>
    public Func<Task>? ReloadOwn { get; init; }

    /// <summary>For tests: awaited on the worker that looks at a folder before it is trusted.</summary>
    internal Func<Task>? Trusting { get; init; }

    /// <summary>The builds: the opened folder's own first, then the links as they were linked. An item stays for as long as its build is there.</summary>
    public ReadOnlyObservableCollection<LinkedBuildItem> Builds { get; }

    /// <summary>The opened folder.</summary>
    public string Root => session.Root;

    /// <summary>Whether the opened folder is trusted; without that nothing of any link is read or run.</summary>
    public bool IsFolderTrusted => session.IsTrusted;

    /// <summary>Whether there is a link, one too that does not read.</summary>
    public bool HasLinks => builds.Any(build => !build.IsOwn);

    /// <summary>Why the list of linked builds does not read; null where it does.</summary>
    public string? ListProblem { get; private set; }

    /// <summary>Why no build can be linked here now; null where one can.</summary>
    public string? WhyNotLink => disposed ? Closed : !session.IsTrusted ? "The opened folder is not trusted" : working.ContainsKey("link") ? "A build is being linked already" : ListProblem;

    /// <summary>Why nothing is there to import again; null where something is.</summary>
    public string? WhyNotReloadAll => disposed ? Closed : working.ContainsKey("reload all") ? "All builds are being imported already"
        : items.Any(item => item.Row.WhyNotReload is null) ? null : Causes(items.Select(item => item.Row)) ?? "No build can be imported again now";

    /// <summary>The same for the links alone.</summary>
    public string? WhyNotReloadLinks => disposed ? Closed : working.ContainsKey("reload links") ? "The linked builds are being imported already"
        : items.Any(item => item.Row is { IsOwn: false, WhyNotReload: null }) ? null : Causes(items.Select(item => item.Row).Where(row => !row.IsOwn)) ?? "No linked build can be imported again now";

    /// <summary>Why none of some builds can be imported again: each with its cause, the first few of them.</summary>
    private static string? Causes(IEnumerable<LinkedBuildRow> rows)
    {
        string[] causes = [.. rows.Select(row => row.About(row.WhyNotReload)).OfType<string>()];
        return causes.Length == 0 ? null : string.Join("; ", causes.Take(3)) + (causes.Length > 3 ? $"; and {causes.Length - 3} more" : string.Empty);
    }

    /// <summary>The build whose folder a path is or lies in, the nearest one, the opened folder's own too; null for a path in none.</summary>
    public LinkedBuildRow? RowAt(string path) =>
        builds.Where(build => build.Condition != BuildCondition.Unread && PathNames.Within(path, build.Root)).MaxBy(build => build.Root.Length) is { } nearest ? RowWith(nearest.Id) : null;

    /// <summary>The row of an owner's build; null is the opened folder's own.</summary>
    public LinkedBuildRow? RowOf(JvmOwnerKey? owner) =>
        builds.FirstOrDefault(build => build.Condition != BuildCondition.Unread && (owner is null ? build.IsOwn : !build.IsOwn && SelectionOwners.Same(build.Owner, owner))) is { } its ? RowWith(its.Id) : null;

    /// <summary>The build of the selected run configuration, asked now; null where none is known.</summary>
    public LinkedBuildRow? Used => selected() is (true, var owner) ? RowOf(owner) : null;

    private LinkedBuildRow? RowWith(string id) => items.FirstOrDefault(item => item.Row.Id == id)?.Row;

    /// <summary>Raised once the builds were looked at again and something of them, or of what can be done, may be another.</summary>
    public event Action? Changed;

    /// <summary>Has the builds looked at again soon, as where another run configuration was selected. Any thread; many at once are one.</summary>
    public void Ask()
    {
        if (Interlocked.Exchange(ref asked, 1) == 0) UiThread.Post(Publish);
    }

    /// <summary>Says that someone looks at the builds until it is disposed: only then do the seconds of an import go on.</summary>
    public IDisposable Look()
    {
        lookers++;
        Publish();
        return new Looking(this);
    }

    private sealed class Looking(LinkedBuildsState state) : IDisposable
    {
        private bool isOver;

        public void Dispose()
        {
            if (isOver) return;
            isOver = true;
            state.lookers--;
            state.Tick();
        }
    }

    private void OnOwnStarted(long generation) => Ask();

    private void OnOwnEnded(ImportEnding ending) => Ask();

    private void OnTrustChanged(object? sender, EventArgs e) => Ask();

    private void Publish()
    {
        // Before anything is read: what changes from here on asks again.
        Interlocked.Exchange(ref asked, 0);
        if (disposed) return;
        builds = session.Linked.Statuses;
        ListProblem = session.Linked.ListProblem;
        bool isTrusted = session.IsTrusted;
        (bool isKnown, JvmOwnerKey? owner) = selected();
        DateTimeOffset now = clock.GetUtcNow();
        LinkedBuildRow[] rows = [.. builds.DistinctBy(build => build.Id).Select(build => LinkedBuildRow.Of(build, now, clock.LocalTimeZone,
            isKnown && build.Condition != BuildCondition.Unread && (owner is null ? build.IsOwn : !build.IsOwn && SelectionOwners.Same(build.Owner, owner)), isTrusted,
            working.ContainsKey("unlink " + build.Id) ? "It is being unlinked" : null))];
        for (int at = items.Count - 1; at >= 0; at--)
        {
            if (!rows.Any(row => row.Id == items[at].Row.Id)) items.RemoveAt(at);
        }
        for (int at = 0; at < rows.Length; at++)
        {
            int was = at;
            while (was < items.Count && items[was].Row.Id != rows[at].Id) was++;
            if (was == items.Count)
            {
                items.Insert(at, new(rows[at]));
                continue;
            }
            if (was != at) items.Move(was, at);
            items[at].Take(rows[at]);
        }
        Tick();
        Changed?.Invoke();
    }

    /// <summary>Has the seconds go on while something is imported and someone looks, and not otherwise.</summary>
    private void Tick()
    {
        bool ticks = !disposed && lookers > 0 && builds.Any(build => build.ImportingSince is not null);
        if (ticks == ticking is not null) return;
        ticking?.Dispose();
        ticking = ticks ? clock.CreateTimer(_ => Ask(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)) : null;
    }

    /// <summary>What linking a folder would come to. Nothing is written or run.</summary>
    public Task<LinkCandidate> LookAsync(string folder, CancellationToken cancellationToken) => session.Linked.LookAsync(folder, cancellationToken);

    /// <summary>Links the build in a folder. Null once it is linked, its import begun; else why it is not. So do the others answer: null for what was done.</summary>
    /// <param name="shown">What <see cref="LookAsync"/> found: that build is linked or none, with <see cref="LinkCandidate.Changed"/> for another that is there by now.</param>
    /// <param name="cancellationToken">Ends it before the build is linked.</param>
    public Task<string?> LinkAsync(LinkCandidate shown, CancellationToken cancellationToken = default) =>
        WhyNotLink is { } whyNot ? Task.FromResult<string?>(whyNot) : WorkAsync("link", async () =>
        {
            if (BeforeLink is { } before && shown.Root is { } folder) await before(folder);
            return await session.Linked.LinkBuildAsync(shown, cancellationToken);
        });

    public Task<string?> UnlinkAsync(string id) => DoAsync("unlink", id, row => row.WhyNotUnlink, build => session.Linked.UnlinkAsync(build));

    /// <summary>Imports one build again. Done once that has ended; how it did is in its row.</summary>
    public async Task<string?> ReloadAsync(string id)
    {
        // Its import may have ended, and its row offer the next, a moment before the last reload is done: what the row offers is not refused.
        if (working.TryGetValue($"reload {id}", out TaskCompletionSource? last))
        {
            Publish();
            if (items.FirstOrDefault(item => item.Row.Id == id) is { Row.WhyNotReload: null }) await last.Task;
        }
        return await DoAsync("reload", id, row => row.WhyNotReload, ImportedAsync);
    }

    /// <summary>Imports every build again that can be.</summary>
    /// <param name="linksOnly">Whether the opened folder's own build is left as it is.</param>
    public Task<string?> ReloadAllAsync(bool linksOnly = false)
    {
        Publish();
        if ((linksOnly ? WhyNotReloadLinks : WhyNotReloadAll) is { } whyNot) return Task.FromResult<string?>(whyNot);
        string[] ids = [.. items.Where(item => item.Row.WhyNotReload is null && !(linksOnly && item.Row.IsOwn)).Select(item => item.Row.Id)];
        return WorkAsync(linksOnly ? "reload links" : "reload all", async () =>
        {
            await Task.WhenAll(ids.Select(ReloadAfterAsync));
            return null;
        });
    }

    /// <summary>Reloads a build once a reload of it that is not quite done is: its import may have ended, and its row offer the next, a moment before.</summary>
    private async Task ReloadAfterAsync(string id)
    {
        if (working.TryGetValue($"reload {id}", out TaskCompletionSource? last)) await last.Task;
        await ReloadAsync(id);
    }

    /// <summary>Cancels the import of one build, running or waiting, and no other's.</summary>
    public Task<string?> CancelAsync(string id) => DoAsync("cancel", id, row => row.WhyNotCancel, async build =>
    {
        await session.Linked.CancelAsync(build.IsOwn ? null : build.Owner, "Cancel was pressed");
        return null;
    });

    /// <summary>Trusts the folder of one link, and nothing else, from now on; it is imported then. The opened folder's own trust is asked for by its own prompt.</summary>
    public Task<string?> TrustAsync(string id) => DoAsync("trust", id, row => row.IsOwn ? "The opened folder is trusted by its own prompt" : row.WhyNotTrust, async build =>
    {
        bool wasRefused = IsRefused(build);
        string? whyNot = await Task.Run(async () =>
        {
            if (Trusting is { } held) await held();
            if (!Directory.Exists(build.Root) || !PathNames.Same(PathNames.Canonical(build.Root), build.Root)) return "Its folder is not there any more, or leads elsewhere";
            return session.Linked.WhyNotLinked(build);
        });
        // From here to the end on the UI thread in one go, where the folder is closed and answers are given too: nothing comes between the last look, the trust and its keeping.
        if (disposed) return Closed;
        if (whyNot is not null) return whyNot;
        if (!session.IsTrusted) return "The opened folder is not trusted";
        if (!session.Linked.Statuses.Any(one => one.Id == build.Id)) return BuildStatus.NotLinked;
        if (!wasRefused && IsRefused(build)) return "Its folder was refused again meanwhile";
        WorkspaceTrust.TrustAlone(build.Root);
        if (!WorkspaceTrust.Trusts(build.Root)) return "Its folder could not be trusted";
        keepTrust(build.Root);
        return null;
    });

    private bool IsRefused(BuildStatus build) => session.Linked.Refuses?.Invoke(build.Root) == true;

    private async Task<string?> ImportedAsync(BuildStatus build)
    {
        try
        {
            if (build.IsOwn) await (ReloadOwn?.Invoke() ?? session.ImportOwnAsync());
            else await session.Linked.ReloadAsync(build.Owner!);
        }
        catch (Exception ended) when (ended is ProjectHostFailed or UntrustedFolderException or IOException or UnauthorizedAccessException or InvalidOperationException and not ObjectDisposedException)
        {
            // Its row says so.
        }
        return null;
    }

    private Task<string?> DoAsync(string what, string id, Func<LinkedBuildRow, string?> whyNot, Func<BuildStatus, Task<string?>> work)
    {
        if (disposed) return Task.FromResult<string?>(Closed);
        // What is shown may be a moment old.
        Publish();
        if (items.FirstOrDefault(item => item.Row.Id == id) is not { } item || builds.FirstOrDefault(build => build.Id == id) is not { } build)
        {
            return Task.FromResult<string?>(BuildStatus.NotLinked);
        }
        return (whyNot(item.Row) ?? (working.ContainsKey($"{what} {id}") ? "That is being done already" : null)) is { } refused ? Task.FromResult<string?>(refused) : WorkAsync($"{what} {id}", () => work(build));
    }

    private async Task<string?> WorkAsync(string what, Func<Task<string?>> work)
    {
        TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        working.Add(what, done);
        try
        {
            Task<string?> doing = work();
            Ask();
            return await doing;
        }
        catch (ObjectDisposedException)
        {
            return Closed;
        }
        catch (OperationCanceledException)
        {
            return disposed ? Closed : null;
        }
        finally
        {
            working.Remove(what);
            done.SetResult();
            Ask();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        session.Linked.LinksChanged -= Ask;
        session.Linked.Own.Started -= OnOwnStarted;
        session.Linked.Own.Ended -= OnOwnEnded;
        session.SnapshotChanged -= Ask;
        WorkspaceTrust.Changed -= OnTrustChanged;
        Tick();
    }
}
