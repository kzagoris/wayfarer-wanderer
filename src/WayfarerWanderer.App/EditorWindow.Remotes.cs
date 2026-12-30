// From Passenger 018932bc src/Passenger.App/MainWindow.Remotes.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words; one repository per folder, as Wayfarer's Commit window has.
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App;

/// <summary>Remotes, managed in the Remotes dialog (Manage Remotes… in the Git menu, and the Remote group's menu in the Git
/// log's branches panel): added and edited in the Add Remote dialog, which says what each does before it runs, and removed
/// once the person agrees; and a branch pushed in the Push dialog (Push… and Push to…, the Git menu and a branch's menu)
/// to where it tracks or any remote, forced under a lease once the person agrees.</summary>
public sealed partial class EditorWindow
{
    private PushDialog? pushDialog;
    private RemotesDialog? remotesDialog;
    private RemoteDialog? remoteDialog;

    /// <summary>The Remotes dialog while it is open.</summary>
    public RemotesDialog? RemotesWindow => remotesDialog;

    /// <summary>The Add Remote or Edit Remote dialog while it is open.</summary>
    public RemoteDialog? RemoteWindow => remoteDialog;

    /// <summary>The question before a remote is removed, while it is asked.</summary>
    public ConfirmDialog? RemoveRemoteQuestion { get; private set; }

    /// <summary>Manage Remotes…: the Remotes dialog over the window, each change made through it read again as it lands.</summary>
    public RemotesDialog ShowRemotes()
    {
        RemotesDialog dialog = new(Vcs.RemoteUrlsAsync, editing => ToldAsync(EditRemoteAsync(editing)), remote => ToldAsync(AskRemoveRemoteAsync(remote)));
        remotesDialog = dialog;
        dialog.Closed += (_, _) => remotesDialog = remotesDialog == dialog ? null : remotesDialog;
        dialog.Show(this);
        return dialog;
    }

    /// <summary>Add Remote… (<paramref name="editing"/> null) or Edit Remote…: the dialog over the window in front, then the
    /// plan it closes with carried out.</summary>
    public async Task EditRemoteAsync(RemoteInfo? editing)
    {
        VcsController vcs = Vcs;
        IReadOnlyList<string> remotes = await vcs.RemotesAsync();
        IReadOnlyList<string> branches = editing is null ? [] : [.. (await vcs.BranchTreeAsync()).Branches
            .Where(b => b.Kind == RefKind.Remote && b.Name.StartsWith(editing.Name + "/", StringComparison.Ordinal)).Select(b => b.Name)];
        RemoteStart start = new(editing, remotes, branches, editing is null ? [] : await vcs.TrackingAsync(editing.Name), vcs.WhyNotRemote);
        RemoteDialog dialog = new(start);
        remoteDialog = dialog;
        dialog.Closed += (_, _) => remoteDialog = remoteDialog == dialog ? null : remoteDialog;
        if (await dialog.ShowDialog<RemotePlan?>(remotesDialog is { IsVisible: true } over ? over : this) is { } plan && vcs == Vcs)
        {
            await vcs.SaveRemoteAsync(plan);
        }
    }

    /// <summary>Remove Remote…: what goes said first (its branches here, the local branches tracking it, the repository it
    /// names kept whole), then removed once the person agrees.</summary>
    public async Task AskRemoveRemoteAsync(RemoteInfo remote)
    {
        VcsController vcs = Vcs;
        int branches = (await vcs.BranchTreeAsync()).Branches.Count(b => b.Kind == RefKind.Remote && b.Name.StartsWith(remote.Name + "/", StringComparison.Ordinal));
        IReadOnlyList<string> tracking = await vcs.TrackingAsync(remote.Name);
        string its = branches == 0 ? "It has no branches here" : branches == 1 ? "Its 1 branch here goes with it" : $"Its {branches} branches here go with it";
        string tracked = tracking.Count == 0 ? string.Empty : $", and {VcsController.Listed(tracking)} {(tracking.Count == 1 ? "tracks" : "track")} nothing from then on";
        ConfirmDialog question = new("Remove Remote",
            $"Remove the remote {remote.Name}? {its}{tracked}. The repository at {VcsController.UrlShown(remote.Url)} keeps everything: adding the remote again and fetching brings its branches back.",
            "Remove");
        RemoveRemoteQuestion = question;
        bool agreed;
        try
        {
            agreed = await question.ShowDialog<bool>(remotesDialog is { IsVisible: true } over ? over : this);
        }
        finally
        {
            RemoveRemoteQuestion = null;
        }
        if (agreed && vcs == Vcs)
        {
            await vcs.RemoveRemoteAsync(remote.Name);
        }
    }

    /// <summary>The Push dialog while it is open.</summary>
    public PushDialog? PushWindow => pushDialog;

    /// <summary>The question before a force push, while it is asked.</summary>
    public ConfirmDialog? ForcePushQuestion { get; private set; }

    /// <summary>Push… (where the branch goes as it tracks, or for a branch tracking none, to origin or the first remote) or
    /// Push to… (<paramref name="elsewhere"/>: to another remote than the one tracked): the Push dialog for a local branch,
    /// the one checked out where none is given, what a push there sends read first; then the plan it closes with pushed, a
    /// force push only once the person agrees. Opened again over a push refused, <paramref name="refused"/> says why under it.</summary>
    public async Task ShowPushAsync(BranchInfo? branch, bool elsewhere, string? refused = null)
    {
        VcsController vcs = Vcs;
        PushStart start;
        PushPreview? first;
        using (Working? reading = Actions.Registry.Work.Begin(elsewhere ? AppActions.PushTo : AppActions.Push, "Reading what Push sends…", stoppable: false))
        {
            BranchInfo? pushed = branch ?? (await vcs.LocalBranchesAsync()).FirstOrDefault(b => b.IsCurrent);
            if (pushed is null)
            {
                StatusText = Refusals.Detached;
                reading?.Tell(false, Refusals.Detached);
                return;
            }
            string? upstream = pushed.UpstreamBranch is { } full ? VcsController.ShortBranch(full) : null;
            string? tracked = upstream;
            string? toRemote = pushed.UpstreamRemote;
            // Push… opens where git's own push goes, a remote set to take the branch's pushes (pushRemote, pushDefault)
            // before the one it fetches from.
            if (!elsewhere && await vcs.PushDestinationAsync(pushed.Name) is { } destination)
            {
                (toRemote, tracked) = destination;
            }
            start = new PushStart(pushed.Name, toRemote, tracked, await vcs.RemotesAsync(), elsewhere)
            {
                // Update Project brings in what the branch checked out tracks, never where its pushes alone go.
                IsUpdated = pushed.IsCurrent && toRemote is not null && toRemote == pushed.UpstreamRemote && tracked == upstream,
            };
            first = start.Remote is { } remote && RefNames.WhyNot(start.RemoteBranch, "branch") is null ? await vcs.PushPreviewAsync(start.Branch, remote, start.RemoteBranch) : null;
        }
        if (refused is not null)
        {
            StatusText = refused;
        }
        PushDialog dialog = new(start, vcs.PushPreviewAsync, first);
        pushDialog = dialog;
        dialog.Closed += (_, _) => pushDialog = pushDialog == dialog ? null : pushDialog;
        if (await dialog.ShowDialog<PushPlan?>(this) is not { } plan || vcs != Vcs)
        {
            return;
        }
        string there = $"{plan.Remote}/{plan.RemoteBranch}";
        if (plan.Force)
        {
            ConfirmDialog question = new("Force Push",
                $"Force push {plan.Branch} to {there}? The commits there that {plan.Branch} lacks are replaced. Git replaces only what {plan.Branch} once held, "
                + $"as {there} was last fetched: where someone pushed there since, it refuses and nothing is replaced.", "Force Push");
            ForcePushQuestion = question;
            try
            {
                if (!await question.ShowDialog<bool>(this))
                {
                    return;
                }
            }
            finally
            {
                ForcePushQuestion = null;
            }
        }
        if (dialog.UpdatesFirst && (!(await vcs.UpdateAsync()).Succeeded || vcs != Vcs))
        {
            return;
        }
        VcsOutcome sent = await vcs.PushToAsync(plan);
        if (sent.UpdateFirst && !vcsClosed && start.IsUpdated && start.UpstreamRemote == plan.Remote && start.UpstreamBranch == plan.RemoteBranch)
        {
            // Fetched by now: the dialog again, which lists what is there and offers Update and Push.
            await ShowPushAsync(branch, elsewhere: false, sent.Message);
        }
    }
}
