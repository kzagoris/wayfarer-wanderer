using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>The commands of the builds linked in the opened folder. Those for one build are of the project tree's chosen row while the tree asks, else of the file in front, else of the one the
/// selected run configuration runs; a build that is no link, or that cannot be told, is refused with why.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Asks for the build to link, given the one shown before where that changed; null on Cancel. The Link Build dialog unless a test sets another.</summary>
    internal Func<LinkedBuildsState, LinkCandidate?, Task<LinkCandidate?>> AskLinkBuild { get; set; } = null!;

    /// <summary>Asks before a build is unlinked; the same question as on the Linked Builds page unless a test sets another.</summary>
    internal Func<LinkedBuildRow, Task<bool>> ConfirmUnlinkBuild { get; set; } = null!;

    /// <summary>Asks before the folder of a linked build is trusted; the same question as on the Linked Builds page unless a test sets another.</summary>
    internal Func<LinkedBuildRow, Task<bool>> ConfirmTrustBuild { get; set; } = null!;

    private void AddLinkedBuildActions()
    {
        ConfirmTrustBuild = row => ProjectStructureDialog.TrustQuestion(row).ShowDialog<bool>(this);
        AskLinkBuild = (state, changed) => new LinkBuildDialog(state.Root, state.LookAsync, changed).ShowDialog<LinkCandidate?>(this);
        ConfirmUnlinkBuild = row => ProjectStructureDialog.UnlinkQuestion(row).ShowDialog<bool>(this);
        Actions.Registry.Add(new IdeAction(AppActions.LinkBuild, "Link Build…", WayfarerGroup, _ => UnawaitedWork.Observe(LinkBuildAsync()))
        {
            WhyNot = _ => LinkedBuilds is not { } state ? Refusals.NoFolder : !state.IsFolderTrusted ? Refusals.Untrusted : state.WhyNotLink,
        });
        Actions.Registry.Add(new IdeAction(AppActions.LinkedBuilds, "Linked Builds…", WayfarerGroup, _ => UnawaitedWork.Observe(ShowProjectStructureAsync(ProjectStructureDialog.LinkedBuildsPage)))
        {
            WhyNot = _ => LinkedBuilds is null ? Refusals.NoFolder : null,
        });
        ForLink(AppActions.ReloadLinkedBuild, "Reload Linked Build", name => $"Reload '{name}'", row => row.WhyNotReload, (state, row) => state.ReloadAsync(row.Id));
        Actions.Registry.Add(new IdeAction(AppActions.ReloadLinkedBuilds, "Reload All Linked Builds", WayfarerGroup, _ => UnawaitedWork.Observe(OfLinksAsync(state => state.ReloadAllAsync(linksOnly: true))))
        {
            WhyNot = _ => WhyNoLinks() ?? LinkedBuilds!.WhyNotReloadLinks,
            IsInMenus = AnyLinks,
        });
        ForLink(AppActions.CancelLinkedImport, "Cancel Linked Build Import", name => $"Cancel Import of '{name}'", row => row.WhyNotCancel, (state, row) => state.CancelAsync(row.Id));
        ForLink(AppActions.TrustLinkedBuild, "Trust Linked Build…", name => $"Trust '{name}'…", row => row.WhyNotTrust, TrustAskedAsync);
        // One that is not trusted can still be unlinked.
        ForLink(AppActions.UnlinkBuild, "Unlink Build…", name => $"Unlink '{name}'…", row => row.WhyNotUnlink, UnlinkAskedAsync, needsTrust: false);
    }

    /// <summary>A command of one linked build.</summary>
    private void ForLink(string id, string title, Func<string, string> named, Func<LinkedBuildRow, string?> whyNot, Func<LinkedBuildsState, LinkedBuildRow, Task<string?>> run, bool needsTrust = true) =>
        Actions.Registry.Add(new IdeAction(id, title, WayfarerGroup, context =>
        {
            if (LinkMeant(context).Row is { } row) UnawaitedWork.Observe(OfLinksAsync(state => run(state, row)));
        })
        {
            WhyNot = context =>
            {
                if (WhyNoLinks(needsTrust) is { } none) return none;
                (LinkedBuildRow? row, string? unclear) = LinkMeant(context);
                return row is null ? unclear : row.IsOwn ? $"'{row.Name}' is the opened folder's own build" : row.About(whyNot(row));
            },
            TitleIn = context => WhyNoLinks(needsTrust) is null && LinkMeant(context).Row is { IsOwn: false } row ? named(row.Name) : title,
            IsInMenus = AnyLinks,
        });

    private bool AnyLinks() => LinkedBuilds is { HasLinks: true };

    private string? WhyNoLinks(bool needsTrust = true) => LinkedBuilds is not { } state ? Refusals.NoFolder : needsTrust && !state.IsFolderTrusted ? Refusals.Untrusted : state.HasLinks ? null : "No build is linked here";

    /// <summary>Does something with the links of the folder that is open, and says why it was not done where the folder is open still.</summary>
    private async Task OfLinksAsync(Func<LinkedBuildsState, Task<string?>> work)
    {
        if (LinkedBuilds is { } state && await work(state) is { } whyNot && LinkedBuilds == state) StatusText = whyNot;
    }

    private Task LinkBuildAsync() => OfLinksAsync(async state =>
    {
        LinkCandidate? changed = null;
        while (await AskLinkBuild(state, changed) is { } shown && LinkedBuilds == state)
        {
            string? whyNot = await state.LinkAsync(shown);
            if (whyNot != LinkCandidate.Changed || LinkedBuilds != state) return whyNot;
            changed = shown;
        }
        return null;
    });

    private async Task<string?> UnlinkAskedAsync(LinkedBuildsState state, LinkedBuildRow row) =>
        await ConfirmUnlinkBuild(row) && LinkedBuilds == state ? await state.UnlinkAsync(row.Id) : null;

    private async Task<string?> TrustAskedAsync(LinkedBuildsState state, LinkedBuildRow row) =>
        await ConfirmTrustBuild(row) && LinkedBuilds == state ? await state.TrustAsync(row.Id) : null;

    /// <summary>The build that a command for one is of, the opened folder's own too; or why it cannot be told.</summary>
    private (LinkedBuildRow? Row, string? WhyNot) LinkMeant(ActionContext context)
    {
        if (LinkedBuilds is not { } state) return (null, Refusals.NoFolder);
        (LinkedBuildRow? row, string? whyNot) = BuildInFront(state, context);
        row ??= whyNot is null ? state.Used : null;
        return row is not null ? (row, null) : (null, whyNot ?? "Which linked build is meant cannot be told: select it in the project tree, or open one of its files");
    }

    /// <summary>The build of the project tree's chosen row, while the tree asks, else of the file in front: one without a model too. Neither for a place in no build.</summary>
    private (LinkedBuildRow? Row, string? WhyNot) BuildInFront(LinkedBuildsState state, ActionContext context)
    {
        if (Session is not { } session) return default;
        foreach (string path in new[] { RowOf(context)?.Path, SourcePath }.OfType<string>())
        {
            LinkedBuildRow? around = state.RowAt(path);
            if (around is not null && PathNames.Same(around.Root, path)) return (around, null);
            IReadOnlyList<string> several = session.Linked.Labels(WorkSelection.OfFile(path), Path.GetFileName(path));
            if (several.Count > 1) return (null, $"Which build is meant cannot be told: {string.Join(", ", several)}. Select the build's folder in the project tree");
            if (session.Linked.BuildOfFile(path).Build is { } of && state.RowOf(of.IsLink ? of.Owner : null) is { } its) return (its, null);
            if (around is not null) return (around, null);
        }
        return default;
    }

    /// <summary>Project Structure of the build in front. A linked one without a model has none to show: the Linked Builds page says how it stands. That page
    /// is shown too where the build cannot be told, and the status line says why.</summary>
    private Task ShowProjectStructureInFrontAsync(ActionContext context)
    {
        if (LinkedBuilds is not { HasLinks: true } state) return ShowProjectStructureAsync();
        (LinkedBuildRow? front, string? unclear) = BuildInFront(state, context);
        if (unclear is not null)
        {
            StatusText = unclear;
            return ShowProjectStructureAsync(ProjectStructureDialog.LinkedBuildsPage);
        }
        if (front is not { IsOwn: false } row) return ShowProjectStructureAsync();
        return Session?.Linked.Builds.FirstOrDefault(build => build.IsLink && PathNames.Same(build.Snapshot.Root, row.Root)) is { } of ? ShowProjectStructureAsync(of: of)
            : ShowProjectStructureAsync(ProjectStructureDialog.LinkedBuildsPage);
    }
}
