using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App.Refactoring;

/// <summary>What a refactoring would change, before it is made: what is to be known of it, a box to tick where that has to be said to be seen, the files, and the chosen one's text
/// before beside its text after.</summary>
internal sealed class RefactoringPreview : DockPanel
{
    private readonly ContentControl diff = new();

    public RefactoringPreview(PreparedRefactoring prepared, Action changed)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        Prepared = prepared;
        Height = 480;
        if (prepared.Notes.Count > 0)
        {
            NoteList = new ListBox { Name = "RefactoringNotes", Classes = { StyleClasses.Tree }, ItemsSource = prepared.Notes };
            AutomationProperties.SetName(NoteList, "What to know first");
            ReusedRows.Use(NoteList, NoteRow);
            Border framed = new() { Classes = { StyleClasses.Framed }, ClipToBounds = true, MaxHeight = 150, Child = NoteList, Margin = new Thickness(0, 0, 0, Gaps.Normal) };
            SetDock(framed, Dock.Top);
            Children.Add(framed);
        }
        if (prepared.Agree is { } agree)
        {
            AgreeBox = new CheckBox { Name = "RefactoringAgree", Content = new WrappingWords { Text = agree }, Margin = new Thickness(0, 0, 0, Gaps.Normal) };
            AutomationProperties.SetName(AgreeBox, agree);
            AgreeBox.IsCheckedChanged += (_, _) => changed();
            SetDock(AgreeBox, Dock.Top);
            Children.Add(AgreeBox);
        }
        FileList = new ListBox { Name = "RefactoringFiles", Classes = { StyleClasses.Tree }, ItemsSource = prepared.Files };
        AutomationProperties.SetName(FileList, "Changed files");
        ReusedRows.Use(FileList, FileRow);
        FileList.SelectionChanged += (_, _) => ShowChosen();
        Border files = new() { Classes = { StyleClasses.Framed }, ClipToBounds = true, Width = 260, Child = FileList, Margin = new Thickness(0, 0, Gaps.Normal, 0) };
        SetDock(files, Dock.Left);
        Children.Add(files);
        Children.Add(new Border { Classes = { StyleClasses.Framed }, ClipToBounds = true, Child = diff });
        FileList.SelectedIndex = prepared.Files.Count > 0 ? 0 : -1;
    }

    public PreparedRefactoring Prepared { get; }

    public ListBox? NoteList { get; }

    public ListBox FileList { get; }

    /// <summary>The box by which the person says to have seen what is asked of them; null where nothing is.</summary>
    public CheckBox? AgreeBox { get; }

    /// <summary>The chosen file's text before and after.</summary>
    public DiffView? Diff => diff.Content as DiffView;

    /// <summary>Why it is not to be made yet; null where it is.</summary>
    public string? WhyNot => AgreeBox is { IsChecked: not true } ? "Look at the places listed and tick the box over the files first" : null;

    private void ShowChosen()
    {
        if (FileList.SelectedItem is not RefactoredFileShown file)
        {
            diff.Content = null;
            return;
        }
        TextDocument after = new(file.After);
        diff.Content = new DiffView(Path.GetFileName(file.Path), FileDiff.Compare(file.Before, after.Snapshot), after, editable: false, ("Before", "After"),
            noFile: file.IsNew ? MergeSide.Left : file.IsDeleted ? MergeSide.Right : null);
    }

    private static Control FileRow()
    {
        TextBlock name = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        TextBlock action = ListRow.DetailText();
        DockPanel.SetDock(action, Dock.Right);
        DockPanel row = new() { MinHeight = ListRow.Height, Margin = new Thickness(Gaps.Small, 0), Children = { action, name } };
        AutomationProperties.SetLabeledBy(row, name);
        return row.Showing<RefactoredFileShown>(file =>
        {
            name.Text = Path.GetFileName(file.Path);
            action.Text = file.Action;
            ToolTip.SetTip(row, file.Place);
        });
    }

    private static Control NoteRow()
    {
        TextBlock text = new WrappingWords();
        TextBlock place = new WrappingWords { Classes = { StyleClasses.Muted, StyleClasses.Caption } };
        StackPanel row = new() { Margin = new Thickness(Gaps.Small, Gaps.Hair), Children = { text, place } };
        AutomationProperties.SetLabeledBy(row, text);
        return row.Showing<RefactoringNote>(note =>
        {
            text.Text = note.Text;
            text.Classes.Set(StyleClasses.Error, note.IsProblem);
            place.Text = note.Place;
            place.IsVisible = note.Place is not null;
        });
    }
}
