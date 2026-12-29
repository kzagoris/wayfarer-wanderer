// From Passenger 914d39e52 src/Passenger.App/MainWindow.Stashes.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words; Drop asked without upstream's global Undo, which Wayfarer has not.
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App;

/// <summary>Stashes as the Git window's Stashes tab shows them: a stash's file beside what it was before the stash, and a
/// stash dropped once the person agrees.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The question before a stash is dropped, while it is asked.</summary>
    public ConfirmDialog? DropStashQuestion { get; private set; }

    private void AddStashes() =>
        // The Stashes tab read again, with the stash chosen and those open kept.
        Actions.Registry.Add(new IdeAction(AppActions.StashesRefresh, "Refresh Stashes", "Git", _ =>
        {
            ToolDock.Show(ToolWindowIds.Git);
            IdeErrors.Observe(GitWindow.ShowStashes().LoadAsync());
        })
        {
            WhyNot = _ => Session is null ? Refusals.NoFolder : Vcs.Repository is null ? Vcs.NoRepository : null,
        });

    /// <summary>The Git window's Stashes tab shown.</summary>
    public StashesView ShowStashes()
    {
        ToolDock.Show(ToolWindowIds.Git);
        return GitWindow.ShowStashes();
    }

    /// <summary>What a stash did to a file: the head it was made on's text beside the stash's, both read-only; a new file it
    /// put away beside an empty side.</summary>
    public async Task<DiffWindow?> ShowStashDiffAsync(StashInfo stash, FileChange file)
    {
        VcsController vcs = Vcs;
        if (vcs.Repository is null)
        {
            StatusText = vcs.NoRepository;
            return null;
        }
        bool untracked = file.Kind is ChangeKind.Unversioned;
        FileVersion? before = untracked || file.Kind is ChangeKind.Added ? null : await vcs.VersionAsync($"{stash.Commit}^1", file.From ?? file.Path, file.Path);
        FileVersion? after = file.Kind is ChangeKind.Deleted ? null : await vcs.VersionAsync(untracked ? $"{stash.Commit}^3" : stash.Commit, file.Path, file.Path);
        if (before is { IsBinary: true } || after is { IsBinary: true })
        {
            StatusText = $"{file.Name} is binary in the stash, so it has no lines to compare";
            return null;
        }
        StashSaid said = StashSaid.Of(stash.Message);
        TextDocument stashed = new(after?.Text ?? string.Empty);
        TextSnapshot text = stashed.Snapshot;
        string head = before?.Text ?? string.Empty;
        FileDiff diff = await BackgroundWork.Run(() => FileDiff.Compare(head, text));
        string left = untracked || file.Kind is ChangeKind.Added ? "Not there before" : said.Branch is { } branch ? $"{branch} as it was" : "Before the stash";
        MergeSide? noFile = untracked || file.Kind is ChangeKind.Added ? MergeSide.Left : file.Kind is ChangeKind.Deleted ? MergeSide.Right : null;
        return ShowDiff(new DiffContent($"{file.Name}: stash \"{said.Message}\"", $"{stash.Commit}\n{file.From ?? file.Path}\n{file.Path}", file.Path, null,
            () => Diffs.ForFile(file.Name, diff, stashed, null, (left, "Stashed"), file.From ?? file.Path, file.Path,
                (before is null ? null : VersionPlace($"{GitHashes.Short(stash.Commit)}^1", file.From ?? file.Path),
                    after is null ? null : VersionPlace(untracked ? $"{GitHashes.Short(stash.Commit)}^3" : GitHashes.Short(stash.Commit)!, file.Path)),
                noFile)));
    }

    /// <summary>Drop… of a stash in the Stashes tab: dropped once the person agrees, told it cannot be taken back here.</summary>
    public async Task AskDropStashAsync(StashInfo stash)
    {
        VcsController vcs = Vcs;
        StashSaid said = StashSaid.Of(stash.Message);
        ConfirmDialog question = new("Drop Stash",
            $"Drop the stash \"{said.Message}\" without putting its changes back? Wayfarer cannot take this back; git keeps its commit, {GitHashes.Short(stash.Commit)}, only until it next cleans up.",
            "Drop");
        DropStashQuestion = question;
        bool agreed;
        try
        {
            agreed = await question.ShowDialog<bool>(this);
        }
        finally
        {
            DropStashQuestion = null;
        }
        if (agreed && vcs == Vcs)
        {
            await vcs.DropStashAsync(stash);
        }
    }
}
