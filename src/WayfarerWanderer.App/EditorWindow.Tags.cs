// From Passenger 018932bc src/Passenger.App/MainWindow.Tags.cs, MIT (notices/Passenger/LICENSE): English literals in place
// of Words; one repository per folder, as Wayfarer's Commit window has.
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App;

/// <summary>Tags, made and moved in the New Tag dialog (from the Git menu at HEAD, a commit of the log, a branch, or Move
/// Tag… of a tag), pushed from a tag's menu (a remote that has its own tag of the name asked about first), and deleted on
/// a remote once the person agrees.</summary>
public sealed partial class EditorWindow
{
    private TagDialog? tagDialog;

    /// <summary>The New Tag dialog while it is open.</summary>
    public TagDialog? TagWindow => tagDialog;

    /// <summary>The question before a tag replaces a remote's own, or is deleted on a remote, while it is asked.</summary>
    public ConfirmDialog? TagQuestion { get; private set; }

    /// <summary>New Tag… at a revision (a commit's hash, a branch, HEAD), or Move Tag… of the tag <paramref name="moving"/>:
    /// the dialog over the window, then the plan it closes with carried out.</summary>
    public async Task ShowNewTagAsync(string at, string? moving = null)
    {
        VcsController vcs = Vcs;
        TagStart start;
        using (Actions.Registry.Work.Begin(AppActions.NewTag, "Reading the remotes and how tags are signed…", stoppable: false))
        {
            start = new TagStart(at, moving, await vcs.SigningAsync(), await vcs.RemotesAsync(), vcs.WhyNotRemote);
        }
        TagDialog dialog = new(start, vcs.CommitAtAsync, vcs.TagOfAsync);
        tagDialog = dialog;
        dialog.Closed += (_, _) => tagDialog = tagDialog == dialog ? null : tagDialog;
        if (await dialog.ShowDialog<TagPlan?>(this) is not { } plan || vcs != Vcs)
        {
            return;
        }
        if (plan is { Moving: not null, PushTo: { } remote })
        {
            // A moved tag goes to the remote as a tag's Push… sends it: where the remote has its own of the name (where the
            // tag was, or where someone else moved it), the person is asked before it is replaced.
            if ((await vcs.MakeTagAsync(plan with { PushTo = null })).Succeeded && vcs == Vcs)
            {
                await PushTagToAsync(vcs, plan.Name, remote);
            }
            return;
        }
        await vcs.MakeTagAsync(plan);
    }

    /// <summary>A tag's Push…: to the only remote or the one chosen of several; where that remote has its own tag of the
    /// name, naming another commit, the person is asked whether to push this one in its place.</summary>
    public async Task PushTagAsync(BranchInfo tag)
    {
        VcsController vcs = Vcs;
        if (await vcs.TagRemoteAsync(tag.Name, $"Push tag {tag.Name} to") is not { } remote)
        {
            return;
        }
        await PushTagToAsync(vcs, tag.Name, remote);
    }

    /// <summary>A tag pushed to <paramref name="remote"/>; where the remote has its own of the name, naming another commit,
    /// the person is asked whether to push this one in its place.</summary>
    private async Task PushTagToAsync(VcsController vcs, string name, string remote)
    {
        TagPush pushed = await vcs.PushTagAsync(name, remote);
        if (pushed.RemoteHasAnother && vcs == Vcs && await AskTagAsync($"Replace {remote}'s Tag {name}",
            $"{remote} has its own tag {name}, naming another commit. Push this one in its place? Whoever fetches from {remote} gets this one from then on; whoever fetched {remote}'s keeps it until they fetch tags again with --force.",
            "Replace"))
        {
            await vcs.PushTagAsync(name, remote, replace: true);
        }
    }

    /// <summary>A tag's Delete on Remote…: on the only remote or the one chosen of several, once the person agrees.</summary>
    public async Task DeleteRemoteTagAsync(BranchInfo tag)
    {
        VcsController vcs = Vcs;
        if (await vcs.TagRemoteAsync(tag.Name, $"Delete tag {tag.Name} on") is not { } remote)
        {
            return;
        }
        if (vcs == Vcs && await AskTagAsync("Delete Tag on Remote",
            $"Delete tag {tag.Name} on {remote}? Whoever fetches from {remote} gets it no more; a repository that fetched it, this one too, keeps its own until it is deleted there.",
            "Delete"))
        {
            await vcs.DeleteRemoteTagAsync(tag.Name, remote);
        }
    }

    private async Task<bool> AskTagAsync(string title, string text, string yes)
    {
        ConfirmDialog question = new(title, text, yes);
        TagQuestion = question;
        try
        {
            return await question.ShowDialog<bool>(this);
        }
        finally
        {
            TagQuestion = null;
        }
    }
}
