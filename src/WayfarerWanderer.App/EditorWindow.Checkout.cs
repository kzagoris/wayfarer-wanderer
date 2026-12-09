// From Passenger 018932bc src/Passenger.App/MainWindow.Checkout.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words; an agent's input and the folder keeping returning stashes are not in Wayfarer.
using Avalonia.Controls;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Settings;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App;

/// <summary>The person's checkouts (a branch's Checkout, Checkout Revision, a new branch made where another is) with
/// changes not yet committed: brought along as git carries them, stashed, or discarded once the person agrees, as Settings
/// says or the person answers, the question saying where git cannot bring them; a stash a checkout made, as the person
/// asked, unstashed as the branch it left is checked out again; and a cherry-pick, a revert or a merge with changes in its
/// way, stashed or discarded as the person answers. Where nobody can be asked, changes in the way are said by their files.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The ways the question of a checkout's uncommitted changes offers, by their buttons' words.</summary>
    public const string BringChanges = "Bring";
    public const string StashChanges = "Stash";
    public const string DiscardUncommitted = "Discard…";

    /// <summary>The question of a checkout's uncommitted changes, while it is asked.</summary>
    public ChoiceDialog? ChangesQuestion { get; private set; }

    /// <summary>The question before uncommitted changes are discarded, while it is asked.</summary>
    public ConfirmDialog? DiscardQuestion { get; private set; }

    /// <summary>A branch's or tag's Checkout, from the branches panel or a branch menu.</summary>
    public Task<VcsOutcome?> CheckoutAsync(BranchInfo branch, IReadOnlyList<BranchInfo> all) =>
        SwitchWithChangesAsync(branch.Kind == RefKind.Remote && VcsController.LocalOf(branch, all) is { } local ? local : branch.Name,
            VcsController.TargetOf(branch, all), () => Vcs.CheckoutRefAsync(branch, all));

    /// <summary>A commit of the Git log checked out on its own (a detached head).</summary>
    public Task<VcsOutcome?> CheckoutRevisionAsync(CommitInfo commit) =>
        SwitchWithChangesAsync(commit.Short, commit.Hash, () => Vcs.CheckoutRevisionAsync(commit.Hash));

    /// <summary>Cherry-Pick from the Git log: the commit's change made again on the head, refused where the head has it.</summary>
    public async Task<VcsOutcome?> CherryPickAsync(CommitInfo commit) =>
        await Vcs.WhyNotCherryPickAsync(commit.Hash) is { } had ? RefusedChange(had)
        : await MergeWithChangesAsync(MergeOperation.CherryPick, commit.Hash, $"the cherry-pick of {commit.Short}", () => Vcs.CherryPickAsync(commit.Hash));

    /// <summary>Revert Commit from the Git log: the commit's change undone by a new one.</summary>
    public Task<VcsOutcome?> RevertCommitAsync(CommitInfo commit) =>
        MergeWithChangesAsync(MergeOperation.Revert, commit.Hash, $"the revert of {commit.Short}", () => Vcs.RevertAsync(commit.Hash));

    /// <summary>Merge into Current from a branch's menu.</summary>
    public Task<VcsOutcome?> MergeBranchAsync(BranchInfo branch) =>
        MergeWithChangesAsync(MergeOperation.Merge, branch.Ref.FullName, $"the merge of {branch.Name} into {Vcs.Branch ?? "HEAD"}", () => Vcs.MergeAsync(branch));

    /// <summary>New Branch made at a commit of the Git log, checked out.</summary>
    public async Task<VcsOutcome?> NewBranchAtAsync(string name, CommitInfo commit) =>
        await WhyNotNewBranchAsync(name.Trim()) is { } refused ? RefusedChange(refused)
        : await SwitchWithChangesAsync(name.Trim(), commit.Hash, () => Vcs.NewBranchAtAsync(name.Trim(), commit.Hash));

    /// <summary>New Branch made where another branch or a tag is, checked out.</summary>
    public async Task<VcsOutcome?> NewBranchFromAsync(string name, BranchInfo from) =>
        await WhyNotNewBranchAsync(name.Trim()) is { } refused ? RefusedChange(refused)
        : await SwitchWithChangesAsync(name.Trim(), from.Ref.FullName, () => Vcs.NewBranchFromAsync(name.Trim(), from));

    /// <summary>Why git would make no branch of this name, asked before the question of the changes in the way, so changes
    /// discarded or stashed for it are never lost to a checkout git then refuses: a name git refuses, or a branch's own.</summary>
    private async Task<string?> WhyNotNewBranchAsync(string name) =>
        RefNames.WhyNot(name, "branch")?.Shown
        ?? ((await Vcs.LocalBranchesAsync()).Any(b => b.Name == name) ? $"A branch named {name} already exists" : null);

    /// <summary>Whether a question of uncommitted changes asks nobody here: no one sees the window.</summary>
    private bool AsksNobodyOfChanges => !IsVisible;

    /// <summary>A checkout to <paramref name="target"/> (shown as <paramref name="to"/>) by <paramref name="checkout"/>, what
    /// is open saved first: with nothing uncommitted but new files git can bring along, it runs as it is; else they go as
    /// Settings says or the person answers (<see cref="AskChangesAsync"/>), never asked where nobody is. What it came to;
    /// null where the person cancelled.</summary>
    private async Task<VcsOutcome?> SwitchWithChangesAsync(string to, string target, Func<Task<VcsOutcome>> checkout)
    {
        if (Vcs.Repository is null)
        {
            return await checkout();
        }
        (IReadOnlyList<FileChange> changes, string? unsaved) = await Vcs.ChangesSavedAsync();
        if (unsaved is not null)
        {
            return RefusedChange(unsaved);
        }
        ChangesInTheWay? inTheWay = changes.Count == 0 ? null : await Vcs.InTheWayAsync(target);
        CheckoutChanges way = changes.All(c => c.Kind is ChangeKind.Unversioned) && inTheWay is null ? CheckoutChanges.Bring : SettingsKept.Value.ChangesAtCheckout;
        if (way == CheckoutChanges.Bring && inTheWay is not null)
        {
            way = CheckoutChanges.Ask;
        }
        if (way == CheckoutChanges.Ask && AsksNobodyOfChanges)
        {
            if (inTheWay is not null)
            {
                return RefusedChange(InTheWay($"the checkout of {to}", inTheWay));
            }
            way = CheckoutChanges.Bring;
        }
        string? from = Vcs.Branch;
        if (way == CheckoutChanges.Ask)
        {
            (string? answer, bool back) = await AskChangesAsync(to, from, changes, inTheWay);
            if (answer is null)
            {
                return null;
            }
            if (answer == DiscardUncommitted)
            {
                return await DiscardThenAsync($"Discard the changes to {Named(changes)} and check out {to}?", changes, checkout);
            }
            way = answer == BringChanges ? CheckoutChanges.Bring : back ? CheckoutChanges.StashAndReturn : CheckoutChanges.Stash;
        }
        if (way == CheckoutChanges.Bring)
        {
            return await ReturnedAsync(await checkout());
        }
        (VcsOutcome switched, StashInfo? stash) = await Vcs.StashedCheckoutAsync(to, checkout);
        if (stash is not null && from is not null && way == CheckoutChanges.StashAndReturn)
        {
            Vcs.ReturnOnCheckout(from, stash);
        }
        return await ReturnedAsync(switched);
    }

    /// <summary>The question of a checkout's uncommitted changes: Bring, Stash, Discard or Cancel, Bring greyed saying why
    /// where git cannot bring them, the files listed, a box asking that a stash be unstashed on returning to
    /// <paramref name="from"/>, and Don't ask again, which keeps Bring or Stash in Settings. The answer's words, null for
    /// Cancel, and whether the box was ticked.</summary>
    private async Task<(string? Answer, bool Back)> AskChangesAsync(string to, string? from, IReadOnlyList<FileChange> changes, ChangesInTheWay? inTheWay)
    {
        string? cannot = inTheWay is null ? null
            : inTheWay.Files.Count == 0 ? $"Git cannot bring them to {to}: {inTheWay.Said}"
            : $"Git cannot bring them: {to} changes {FilesNamed(NamesOf(inTheWay))} too, which checking it out would write over";
        CheckBox back = new()
        {
            Content = $"Unstash them as {from} is checked out again",
            IsChecked = SettingsKept.Value.ChangesAtCheckout != CheckoutChanges.Stash,
            IsVisible = from is not null,
        };
        List<Control> detail = [CommitView.FileList(changes, Vcs.Repository)];
        if (cannot is not null)
        {
            detail.Add(DialogFooter.Paragraph($"{cannot}."));
        }
        detail.Add(back);
        ChoiceDialog question = new("Uncommitted Changes", $"Your changes to {Named(changes)} are not committed. Bring them to {to}, stash them, or discard them?",
            [BringChanges, StashChanges, DiscardUncommitted], cannot is null ? BringChanges : StashChanges, offersNotAgain: true, detail,
            cannot is null ? null : new Dictionary<string, string> { [BringChanges] = cannot });
        string? answer = await AskedAsync(question);
        bool returning = from is not null && back.IsChecked == true;
        if (question.NotAgain && answer is BringChanges or StashChanges)
        {
            SettingsKept.Update(s => s with
            {
                ChangesAtCheckout = answer == BringChanges ? CheckoutChanges.Bring : returning ? CheckoutChanges.StashAndReturn : CheckoutChanges.Stash,
            });
        }
        return (answer, returning);
    }

    /// <summary>A question of uncommitted changes, held as <see cref="ChangesQuestion"/> while it is asked: its answer.</summary>
    private async Task<string?> AskedAsync(ChoiceDialog question)
    {
        ChangesQuestion = question;
        try
        {
            return await question.ShowDialog<string?>(this);
        }
        finally
        {
            if (ChangesQuestion == question)
            {
                ChangesQuestion = null;
            }
        }
    }

    /// <summary>A change merged into the head by <paramref name="change"/> (a cherry-pick, a revert, a merge, said as
    /// <paramref name="what"/>), what is open saved first: run as it is where git carries the uncommitted changes along; else
    /// the person asked to stash them, unstashed after it as the question's box asks, or to discard them, Bring never offered
    /// as git cannot; where nobody can be asked, refused naming the files in its way. What it came to; null where the person
    /// cancelled.</summary>
    private async Task<VcsOutcome?> MergeWithChangesAsync(MergeOperation operation, string revision, string what, Func<Task<VcsOutcome>> change)
    {
        if (Vcs.Repository is null)
        {
            return await change();
        }
        (IReadOnlyList<FileChange> changes, string? unsaved) = await Vcs.ChangesSavedAsync();
        if (unsaved is not null)
        {
            return RefusedChange(unsaved);
        }
        if (changes.Count == 0 || await Vcs.InTheWayOfAsync(operation, revision) is not { } inTheWay)
        {
            return await change();
        }
        if (AsksNobodyOfChanges)
        {
            return RefusedChange(InTheWay(what, inTheWay));
        }
        CheckBox back = new() { Content = $"Unstash them after {what}", IsChecked = true };
        ChoiceDialog question = new("Uncommitted Changes",
            inTheWay.Files.Count == 0 ? InTheWay(what, inTheWay) : $"Your changes to {FilesNamed(NamesOf(inTheWay))} are in the way of {what}. Stash them, or discard them?",
            [StashChanges, DiscardUncommitted], StashChanges, offersNotAgain: false, [CommitView.FileList(changes, Vcs.Repository), back]);
        string? answer = await AskedAsync(question);
        return answer is null ? null
            : answer == DiscardUncommitted ? await DiscardThenAsync($"Discard the changes to {Named(changes)} before {what}?", changes, change)
            : await Vcs.StashedChangeAsync(what, change, back.IsChecked == true);
    }

    /// <summary>A checkout or change refused, said in the status line, and what it came to.</summary>
    private VcsOutcome RefusedChange(string why)
    {
        StatusText = why;
        return new VcsOutcome(false, why);
    }

    /// <summary>Discard…: once the person agrees to <paramref name="asked"/>, every change rolled back as Rollback does it,
    /// new files to the Trash, then the checkout or change.</summary>
    private async Task<VcsOutcome?> DiscardThenAsync(string asked, IReadOnlyList<FileChange> changes, Func<Task<VcsOutcome>> checkout)
    {
        if (Vcs.WhyNotRollback(changes) is { } refused)
        {
            return RefusedChange(refused);
        }
        ConfirmDialog question = new("Discard Changes", string.Join(" ", [asked, .. LostWords(changes)]), "Discard", detail: CommitView.FileList(changes, Vcs.Repository));
        DiscardQuestion = question;
        bool agreed;
        try
        {
            agreed = await question.ShowDialog<bool>(this);
        }
        finally
        {
            DiscardQuestion = null;
        }
        if (!agreed)
        {
            return null;
        }
        VcsOutcome rolled = await Vcs.RollbackAsync(changes);
        return rolled.Succeeded ? await ReturnedAsync(await checkout()) : rolled;
    }

    /// <summary>What a rollback of <paramref name="changes"/> loses, as its question says it: files added to Git stay on disk,
    /// new files go to the Trash, and the rest cannot be undone.</summary>
    private static IEnumerable<string> LostWords(IReadOnlyList<FileChange> changes)
    {
        bool unversioned = changes.Any(c => c.Kind is ChangeKind.Unversioned);
        if (changes.Any(c => c.Kind is ChangeKind.Added))
        {
            yield return "Files added to Git stay on disk, unversioned.";
        }
        if (unversioned)
        {
            yield return "Unversioned files are moved to the Trash.";
        }
        if (changes.Any(c => c.Kind is not (ChangeKind.Unversioned or ChangeKind.Added)))
        {
            yield return unversioned ? "The other changes cannot be undone." : "This cannot be undone.";
        }
    }

    /// <summary>A checkout's outcome, after which a stash made as the branch now checked out was left, as the person asked,
    /// is unstashed.</summary>
    private async Task<VcsOutcome> ReturnedAsync(VcsOutcome switched)
    {
        if (!switched.Succeeded || Vcs.Branch is not { } now || await Vcs.TakeReturningAsync(now) is not { } stash)
        {
            return switched;
        }
        VcsOutcome unstashed = await Vcs.UnstashAsync(stash, pop: true, index: true);
        if (unstashed.Succeeded)
        {
            string said = $"{switched.Message}, and the changes left on it were unstashed";
            StatusText = said;
            return new VcsOutcome(true, said);
        }
        return unstashed;
    }

    /// <summary>The changes named in a question: the one file's name, else how many.</summary>
    private static string Named(IReadOnlyList<FileChange> changes) => changes.Count == 1 ? changes[0].Name : $"these {changes.Count} files";

    /// <summary>Why <paramref name="what"/> (a checkout, a cherry-pick, a revert, a merge) was not made where nobody could be
    /// asked of the uncommitted changes in its way: the files git would write over, or git's own words where it named none.</summary>
    public static string InTheWay(string what, ChangesInTheWay inTheWay) => inTheWay.Files.Count == 0
        ? $"Your uncommitted changes are in the way of {what}: {inTheWay.Said}"
        : $"Your uncommitted changes to {FilesNamed(NamesOf(inTheWay))} are in the way of {what}: commit, stash or discard them first";

    /// <summary>The names of the files in the way, as a question or a refusal names them.</summary>
    private static IReadOnlyList<string> NamesOf(ChangesInTheWay inTheWay) => [.. inTheWay.Files.Select(Path.GetFileName).OfType<string>()];

    /// <summary>Files named in a question or a refusal: each of up to three, else the first two and how many more.</summary>
    private static string FilesNamed(IReadOnlyList<string> files) => files.Count switch
    {
        0 => string.Empty,
        1 => files[0],
        2 => $"{files[0]} and {files[1]}",
        3 => $"{files[0]}, {files[1]} and {files[2]}",
        _ => $"{files[0]}, {files[1]} and {(files.Count - 2 == 1 ? "1 more file" : $"{files.Count - 2} more files")}",
    };
}
