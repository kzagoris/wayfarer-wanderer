using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>Which of the builds in the opened folder, its own or one linked in it, the window's selections are of. With nothing linked each is of
/// the opened folder's own.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The build a file or folder is of, or why nothing of it is run; neither for one in no build.</summary>
    private (SelectedBuild? Build, string? WhyNot) BuildOf(string path) => Session?.Linked.BuildOfFile(path) ?? default;

    /// <summary>The same, with why for one that lies in a linked build's folder and in no module of it: neither is left only for one that is the opened folder's own to answer for.</summary>
    private (SelectedBuild? Build, string? WhyNot) OwnerAt(string path)
    {
        (SelectedBuild? of, string? whyNot) = BuildOf(path);
        return of is null && whyNot is null && Session is { Linked: { HasLinks: true } linked } && linked.IsInLink(path) ? (null, $"{Path.GetFileName(path)} is in no module of the linked build it lies in.") : (of, whyNot);
    }

    /// <summary>The model a file or folder is of: its build's, or, of one in none, the opened folder's own; null where there is neither, and where its build cannot be told or has none.</summary>
    private WorkspaceSnapshot? ModelAt(string path) => OwnerAt(path) is var (of, whyNot) && whyNot is null ? of?.Snapshot ?? Session?.Snapshot : null;

    /// <summary>Where builds are linked, the build whose main class is run for a file: its own, or for one in none that of work on the whole project; and why nothing is.</summary>
    private (SelectedBuild? Build, string? WhyNot) RunBuildAt(string path)
    {
        (SelectedBuild? of, string? whyNot) = OwnerAt(path);
        if (of is null && whyNot is null)
        {
            (of, whyNot) = ProjectBuild();
        }
        return whyNot is not null ? (null, whyNot) : of is null ? (null, $"{Path.GetFileName(path)} is in no build that has a model.")
            : of.Snapshot.MainClasses.Count == 0 ? (null, $"{of.Called} has no main class.") : (of, null);
    }

    /// <summary>Why an edit of several files that begins in a file has to wait for a whole model: the opened folder's own, or that of the linked build the file is of.</summary>
    private string? WhyNotWholeAt(string path) => Session?.WhyNotWhole() ?? BuildOf(path).Build?.Older;

    /// <summary>What Run, Debug and the toolbar take, with the build it is of: the main class that the file worked in leads to in its own build; with no file open that of the
    /// first build with one, a configured one before others. None where the file's build cannot be told or has no model (<see cref="WhyNotCurrentFile"/>).</summary>
    private (SelectedBuild Of, JvmLaunchConfiguration Launch)? CurrentRun()
    {
        if (Session is not { } session)
        {
            return null;
        }
        if (SourcePath is { Length: > 0 } path)
        {
            if (session.Linked.HasLinks)
            {
                return RunBuildAt(path).Build is { } meant && SelectLaunch(meant.Snapshot, path) is { } main ? (meant, main with { Owner = meant.Owner }) : null;
            }
            (SelectedBuild? of, string? whyNot) = BuildOf(path);
            if (whyNot is not null)
            {
                return null;
            }
            if (of is not null && SelectLaunch(of.Snapshot, path) is { } its)
            {
                return (of, its with { Owner = of.Owner });
            }
        }
        IReadOnlyList<SelectedBuild> builds = session.Linked.Builds;
        SelectedBuild? first = builds.FirstOrDefault(build => build.Snapshot.MainClasses.Any(main => main.Configured)) ?? builds.FirstOrDefault(build => build.Snapshot.MainClasses.Count > 0);
        return first is not null && SelectLaunch(first.Snapshot, null) is { } launch ? (first, launch with { Owner = first.Owner }) : null;
    }

    /// <summary>The model of the build a configuration is of as things stand; null for none.</summary>
    internal static WorkspaceSnapshot? ModelOf(ProjectSession session, JvmLaunchConfiguration configuration) => session.Linked.Selected(WorkSelection.Of(configuration)).Build?.Snapshot;

    /// <summary>The model of an owner that was stated, or the opened folder's own for none.</summary>
    private static WorkspaceSnapshot? ModelOf(ProjectSession session, JvmOwnerKey? owner) => owner is null ? session.Snapshot
        : session.Linked.Builds.FirstOrDefault(build => SelectionOwners.Same(build.Owner, owner))?.Snapshot;

    /// <summary>Why there is no build to work on, neither the opened folder's own nor one linked in it.</summary>
    private static string? WhyNoBuilds(ProjectSession session) => session.WhyNoBuild is { } none && session.Linked.Builds.Count == 0 ? none : null;

    /// <summary>The build that work on a whole project is of: the opened folder's own, and in a folder without one that of the open file, else the only one there is.</summary>
    private (SelectedBuild? Build, string? WhyNot) ProjectBuild()
    {
        if (Session is not { } session)
        {
            return default;
        }
        IReadOnlyList<SelectedBuild> builds = session.Linked.Builds;
        if (session.WhyNoBuild is not { } none)
        {
            return (builds.FirstOrDefault(build => !build.IsLink), null);
        }
        if (SourcePath is { } path && BuildOf(path) is var (of, whyNot) && (of is not null || whyNot is not null))
        {
            return (of, whyNot);
        }
        return builds switch
        {
            [] => (null, none),
            [var only] => (only, null),
            _ => (null, $"Several builds are linked here: {string.Join(", ", builds.Select(build => build.Called))}. Open a file of the one that is meant"),
        };
    }

    /// <summary>The build that a program started elsewhere is taken to be of: the open file's, else the one that work on the whole project is of.</summary>
    private (SelectedBuild? Build, string? WhyNot) DebuggedBuild() =>
        SourcePath is { } path && OwnerAt(path) is var (of, whyNot) && (of is not null || whyNot is not null) ? (of, whyNot) : ProjectBuild();

    /// <summary>Attaches the debugger to a program started elsewhere, its sources those of <see cref="DebuggedBuild"/>; where that cannot be told nothing is attached to, and why.</summary>
    private Task AttachAsync(ProjectSession session, string host, int port, int timeoutMs = 15000, CancellationToken startupCancel = default)
    {
        if (!session.Linked.HasLinks)
        {
            return session.AttachDebugAsync(host, port, timeoutMs: timeoutMs, startupCancel: startupCancel);
        }
        (SelectedBuild? of, string? whyNot) = DebuggedBuild();
        return whyNot is null ? session.AttachDebugAsync(host, port, timeoutMs: timeoutMs, startupCancel: startupCancel, owner: of?.Owner)
            : throw new SelectionRefusedException(whyNot.TrimEnd('.') + ".");
    }

    /// <summary>Why Run would start nothing of the build it is to run: of a task of a link that is gone or cannot be read, and, where builds are linked, of a file whose build cannot be told.</summary>
    private string? WhyNotRunOfBuild() =>
        Session is not { IsTrusted: true } session ? null
        : WhyNotChosenRun() is { } unread ? unread
        : SelectedGradleRun() is { } task ? session.Linked.Selected(WorkSelection.OfTask(task.Owner, task.OwnerProblem, task.Task)).WhyNot
        : session.Linked.HasLinks ? WhyNotCurrentFile() : null;

    /// <summary>What a path's build makes of it, stating that build; for a path of a build that cannot be told or has no model, why.</summary>
    private TestCaretTarget? TargetIn(string path, Func<WorkspaceSnapshot, TestCaretTarget?> made)
    {
        (SelectedBuild? of, string? whyNot) = BuildOf(path);
        return whyNot is not null ? CannotRun(whyNot) : of is not null ? Stating(of, made(of.Snapshot)) : Session?.Linked.Builds.Count > 0 ? InNoModule(path) : null;
    }

    private static TestCaretTarget? Stating(SelectedBuild of, TestCaretTarget? target) =>
        of.Owner is not { } owner || target is null ? target : target with { Owner = owner, Selector = target.Selector is { } tests ? tests with { Owner = owner } : null };

    /// <summary>The builds of the open folder as they are shown, and what can be done with them; null with no folder open.</summary>
    internal LinkedBuildsState? LinkedBuilds
    {
        get;
        private set
        {
            field = value;
            buildTool?.Follow(value);
        }
    }

    /// <summary>Whose the selected run configuration is, as things stand.</summary>
    private (bool IsKnown, JvmOwnerKey? Owner) SelectedOwner(ProjectSession of)
    {
        if (Session != of || WhyNotChosenRun() is not null || SelectedShellRun() is not null) return default;
        WorkSelection? selection = SelectedGradleRun() is { } task ? WorkSelection.OfTask(task.Owner, task.OwnerProblem, task.Task) : CurrentLaunch() is { } launch ? WorkSelection.Of(launch) : null;
        return selection is not null && of.Linked.Selected(selection).Build is { } build ? (true, build.IsLink ? build.Owner : null) : default;
    }

    /// <summary>Keeps the trust given to a linked build's folder alone among the person's answers.</summary>
    private static void KeepTrustAlone(string folder)
    {
        if (EditorApplication.State is { } state) state.Trust.Set(state.Trust.Value.WithAlone(folder));
    }

    /// <summary>Holds the folders of linked builds to what the person last said of them, before anything of them is read: one they do not trust lies in a trusted folder, whose trust would
    /// hold for it too. A folder that is not linked is trusted with the one around it, as it was before there were links.</summary>
    /// <param name="also">A folder about to be linked.</param>
    internal async Task HoldDeclinedLinksAsync(ProjectSession of, string? also = null)
    {
        if (EditorApplication.State is not { } state || state.Trust.Value.Untrusted.Count == 0 && !WorkspaceTrust.HoldsRefusals) return;
        string[] links = await Task.Run(() => (string[])[.. of.Linked.KeptFolders(), .. also is null ? Array.Empty<string>() : [PathNames.Canonical(also)]]);
        if (HoldingLinks is { } held) await held();
        // The folder may have been closed meanwhile, and another answer given.
        if (Session != of || closing) return;
        var answers = state.Trust.Value;
        string[] declined = [.. links.Where(answers.Declines)];
        if (declined.Length > 0) WorkspaceTrust.DeclineAlone(declined);
        // One that is declined no more, and one that lies in a declined one and was trusted alone.
        string[] trusted = [.. links.Except(declined, PathNames.Comparer).Where(answers.Answered), .. answers.Trusted.Where(folder => declined.Any(no => PathNames.IsUnder(folder, no)))];
        foreach (string one in trusted.Where(folder => !WorkspaceTrust.Trusts(folder))) WorkspaceTrust.TrustAlone(one);
    }

    /// <summary>For tests: awaited once the links were read and before they are held to an answer.</summary>
    internal Func<Task>? HoldingLinks { get; set; }

    /// <summary>Asks for the trust of the opened folder, without which no build linked in it is read, where that folder is still the one open.</summary>
    private Task AskFolderTrustAsync(ProjectSession of) => Session == of ? EnsureTrustedAndRunAsync("import its linked builds", "Import", () => { }) : Task.CompletedTask;

    /// <summary>A linked build came, went or was read again: what the window shows of its files and offers to run is asked again.</summary>
    private void FollowLinks(ProjectSession opened)
    {
        LinkedBuilds?.Dispose();
        opened.Linked.Refuses = folder => EditorApplication.State?.Trust.Value.Declines(folder) == true;
        LinkedBuilds = new(opened, () => SelectedOwner(opened), KeepTrustAlone) { BeforeLink = folder => HoldDeclinedLinksAsync(opened, folder), ReloadOwn = () => ImportAgainAsync(opened) };
        opened.WorkedOnChanged += () =>
        {
            if (Session == opened) ForgetConsoleLinks();
        };
        object? followed = null;
        ImportsTaken taken = opened.Linked.LinksTaken;
        opened.Linked.LinksChanged += () => UiThread.Post(() =>
        {
            if (Session != opened || closing) return;
            // An import that only began or ended changes nothing but how its build is said to stand (LinkedBuilds).
            object now = opened.Linked.State;
            // Told of too early: the servers would be given the model now, and once more as it is shown.
            if (ReferenceEquals(now, followed) && opened.Linked.IsMerging) return;
            // One read again that is the same leaves the workspace as it was, but what it made on disk may be another, and a server that failed is asked again.
            ImportsTaken links = opened.Linked.LinksTaken;
            bool isReadAgain = !links.IsSame(taken);
            taken = links;
            if (ReferenceEquals(now, followed))
            {
                if (!isReadAgain) return;
                // What was found, or not, of the files a console names, and whether a JDK is missing, may be otherwise too.
                ForgetConsoleLinks();
                ShowMissingJdks();
                JavaFollowsLinks(opened, isReadAgain);
                KotlinFollowsLinks(opened);
                return;
            }
            followed = now;
            ForgetOwners();
            ForgetConsoleLinks();
            IdeErrors.Observe(MarkExplorerAsync(opened));
            AskOwnersAgain();
            JavaFollowsLinks(opened, isReadAgain);
            KotlinFollowsLinks(opened);
            if (opened.Linked.HasLinks || missingJdksOf.Any(link => link is not null)) ShowMissingJdks();
        });
    }
}
