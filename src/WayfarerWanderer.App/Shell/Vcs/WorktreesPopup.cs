// From Passenger 914d39e52 src/Passenger.App/Vcs/WorktreesPopup.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words, narrowed as Run Anything narrows (FuzzyMatch.Narrowed, Wayfarer's ChoicePopup.Narrowed).
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>One worktree Open Worktree… offers: what it has checked out, what it says beside that, and whether it is this
/// window's.</summary>
public sealed record WorktreeRow(string Label, string Detail, WorktreeInfo Worktree, bool Here);

/// <summary>Open Worktree…: a search box over the repository's worktrees, this window's first, its name strong behind a
/// tick and its mark in the chosen mark's colour, and the next one chosen as it opens; narrowed as Run Anything narrows.
/// Enter or a double-click takes the one chosen, <see cref="ApartKey"/> takes it for a window of its own
/// (<see cref="InNewWindow"/>), as the search's hint says, Escape gives up. Both Enters are its own (<see cref="IOwnKeys"/>),
/// so no keymap runs them while it has the keys.</summary>
public sealed class WorktreesPopup : SearchPopup<WorktreeRow>, IOwnKeys
{
    private readonly IReadOnlyList<WorktreeRow> worktrees;

    /// <summary>The key that takes the choice for a window of its own: Ctrl+Enter (Cmd+Enter on the Mac).</summary>
    public static KeyModifiers ApartModifiers => Keystroke.Command;

    /// <summary>The words of <see cref="ApartModifiers"/> with Enter, as the hint says them.</summary>
    public static string ApartKey => OperatingSystem.IsMacOS() ? "⌘Enter" : "Ctrl+Enter";

    public WorktreesPopup(string title, IReadOnlyList<WorktreeRow> worktrees)
        : base(title, $"Open a worktree; {ApartKey} opens it in a new window", PopupFrame.Medium)
    {
        this.worktrees = [.. worktrees.OrderByDescending(w => w.Here)];
        QueryChanged();
    }

    /// <summary>Whether the choice was taken for a window of its own.</summary>
    public bool InNewWindow { get; private set; }

    /// <summary>Takes the row chosen for a window of its own, as <see cref="ApartKey"/> does.</summary>
    public void ChooseApart()
    {
        InNewWindow = true;
        Choose();
    }

    protected override void QueryChanged()
    {
        if (worktrees is null)
        {
            return;
        }
        IReadOnlyList<WorktreeRow> found = FuzzyMatch.Narrowed(worktrees, Query, w => w.Label, w => w.Detail);
        Show(found, "No worktree matches", Query.Length == 0 && found is [{ Here: true }, _, ..] ? 1 : 0);
    }

    protected override bool TakesKey(KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers != ApartModifiers)
        {
            return false;
        }
        ChooseApart();
        return true;
    }

    bool IOwnKeys.TakesKey(KeyEventArgs e) => e.Key == Key.Enter;

    /// <summary>A worktree's row: a tick's column, filled for this window's alone so every row's mark and name line up,
    /// its mark, in the chosen mark's colour for this window's, what it has checked out, strong for this window's, and
    /// what it says beside that at the right, muted.</summary>
    protected override Control Row()
    {
        RowIcon here = new() { ForegroundKey = TokenKeys.Text, Margin = new Thickness(0, 0, Gaps.Tight, 0), VerticalAlignment = VerticalAlignment.Center };
        RowIcon mark = new() { DataKey = IconKeys.Explorer, Margin = new Thickness(0, 0, Gaps.Small, 0), VerticalAlignment = VerticalAlignment.Center };
        TextBlock beside = ListRow.DetailText();
        TextBlock named = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ShrinkingRow row = new() { Height = ListRow.Height, Margin = ListRow.Inset, Children = { here, mark, named, beside } };
        return row.Showing<WorktreeRow>(worktree =>
        {
            here.DataKey = worktree.Here ? IconKeys.Check : null;
            mark.ForegroundKey = worktree.Here ? TokenKeys.ChosenMark : null;
            named.Classes.Set(StyleClasses.Strong, worktree.Here);
            // A reader hears this window's said so, which the tick and the strong name only show.
            AutomationProperties.SetName(row, worktree.Here ? $"{worktree.Label}, this window" : null);
            beside.Text = worktree.Detail;
            named.Text = worktree.Label;
        });
    }
}
