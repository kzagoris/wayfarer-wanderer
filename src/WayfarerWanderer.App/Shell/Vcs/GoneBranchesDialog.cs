// From Passenger 9fdc93e39 src/Passenger.App/Vcs/GoneBranchesDialog.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of Words.
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>Delete Local Branches Gone from Remote…: the local branches whose upstream the remote no longer has, as last
/// fetched, each by its name, its upstream and whether it has commits of its own, checked unless it has; those checked out
/// here or in another worktree said to be left out. Space checks or clears the row chosen, Enter is Delete and Escape
/// cancels; it closes with the branches checked, or null, nothing deleted before.</summary>
public sealed class GoneBranchesDialog : IdeWindow
{
    private readonly CheckChoice[] choices;

    /// <param name="branches">The branches to offer.</param>
    /// <param name="own">Those with commits of their own, by their full names (<see cref="Git.WithOwnCommitsAsync"/>).</param>
    /// <param name="checkedOut">The names of those left out, checked out somewhere.</param>
    public GoneBranchesDialog(IReadOnlyList<BranchInfo> branches, IReadOnlySet<string> own, IReadOnlyList<string> checkedOut)
    {
        Title = "Delete Local Branches Gone from Remote";
        Width = DialogWidths.Form;
        Height = 420;
        MinWidth = 420;
        MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        choices = [.. branches.Select(branch => new CheckChoice(branch.Name, Said(branch, own.Contains(branch.Ref.FullName)), !own.Contains(branch.Ref.FullName), branch))];
        ListBox list = CheckRows.List(choices, Accept);
        list.SelectedIndex = 0;
        DeleteButton = DialogFooter.Default("Delete");
        DeleteButton.Click += (_, _) => Accept();
        foreach (CheckChoice choice in choices)
        {
            choice.PropertyChanged += OnChecked;
        }
        DockPanel page = new()
        {
            [DialogFooter.InsetProperty] = true,
            Children =
            {
                Note("The remote no longer has the branch each of these tracks, as last fetched. The branches checked here are deleted; Undo brings them back while git keeps their commits.", Dock.Top),
            },
        };
        if (checkedOut.Count > 0)
        {
            page.Children.Add(Note(LeftOut(checkedOut), Dock.Bottom));
        }
        if (own.Count > 0)
        {
            page.Children.Add(Note("A branch with commits of its own isn't checked: no other branch, remote or tag has them. One merged as a single commit (a squash merge) still has them.", Dock.Bottom));
        }
        page.Children.Add(new Border { Classes = { StyleClasses.Framed }, ClipToBounds = true, Child = list });
        Content = DialogFooter.Page(page, DialogFooter.OkCancel(DeleteButton, () => Close(null)));
        FirstKeys = list;
        Grey();
    }

    public Button DeleteButton { get; }

    /// <summary>The branches offered, each checked while it is to go.</summary>
    public IReadOnlyList<CheckChoice> Choices => choices;

    /// <summary>That these branches, checked out somewhere, are not offered.</summary>
    public static string LeftOut(IReadOnlyList<string> checkedOut) =>
        $"{Few(checkedOut)} {(checkedOut.Count == 1 ? "is checked out, so it is" : "are checked out, so they are")} left out.";

    /// <summary>Names as a sentence lists them, the first of many.</summary>
    public static string Few(IReadOnlyList<string> names) => names.Count switch
    {
        1 => names[0],
        <= 3 => $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}",
        _ => $"{names[0]}, {names[1]} and {names.Count - 2} more",
    };

    private void Accept()
    {
        if (DeleteButton.IsEnabled)
        {
            Close((IReadOnlyList<BranchInfo>)[.. choices.Where(c => c.IsChosen).Select(c => (BranchInfo)c.Value)]);
        }
    }

    private void OnChecked(object? sender, PropertyChangedEventArgs e) => Grey();

    private void Grey() => ToolButtons.Grey(DeleteButton, choices.Any(c => c.IsChosen) ? null : "No branch is checked");

    private static string Said(BranchInfo branch, bool own) => own ? $"{branch.Upstream}, has commits of its own" : branch.Upstream ?? string.Empty;

    private static TextBlock Note(string words, Dock at)
    {
        TextBlock note = MutedText.Wrapped(words);
        note[DockPanel.DockProperty] = at;
        note.Margin = at == Dock.Top ? new Thickness(0, 0, 0, Gaps.Wide) : new Thickness(0, Gaps.Normal, 0, 0);
        return note;
    }
}
