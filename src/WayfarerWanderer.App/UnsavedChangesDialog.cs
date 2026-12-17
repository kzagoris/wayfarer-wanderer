// From Passenger fcbf2fbb7 src/Passenger.App/ConfirmDialog.cs, MIT (notices/Passenger/LICENSE): a question in
// DialogFooter.Question's form, with the three answers leaving a folder or a window with unsaved files needs.
using Avalonia.Controls;
using WayfarerWanderer.App.Shell;

namespace WayfarerWanderer.App;

/// <summary>What the person chose when asked about unsaved files before their folder or window was left.</summary>
public enum UnsavedChoice
{
    SaveAll,
    DontSave,
    Cancel,
}

/// <summary>Asks before modified files are left (another folder opened, the project or the window closed, Wayfarer
/// quitting or restarting to update): Save All (the default), Don't Save, or Cancel, which leaves everything untouched. Escape cancels. Closing it without answering cancels.</summary>
public sealed class UnsavedChangesDialog : IdeWindow
{
    /// <param name="files">The modified files' names, as the question lists them.</param>
    /// <param name="before">What is about to happen, as the question ends: "before closing this window".</param>
    public UnsavedChangesDialog(IReadOnlyList<string> files, string before)
    {
        string listed = string.Join(", ", files);
        Question = files.Count == 1
            ? $"{listed} has unsaved changes. Save it {before}?"
            : $"{files.Count} files ({listed}) have unsaved changes. Save them {before}?";
        SaveAllButton = DialogFooter.Default("Save All");
        DontSaveButton = new Button { Content = "Don't Save" };
        CancelButton = DialogFooter.Cancel(() => Choose(UnsavedChoice.Cancel));
        SaveAllButton.Click += (_, _) => Choose(UnsavedChoice.SaveAll);
        DontSaveButton.Click += (_, _) => Choose(UnsavedChoice.DontSave);
        DialogFooter.Question(this, "Unsaved Changes", [DialogFooter.Paragraph(Question)],
            DialogFooter.Answers(SaveAllButton, DontSaveButton, CancelButton));
    }

    /// <summary>What it asks.</summary>
    public string Question { get; }

    /// <summary>The Save All answer, the default.</summary>
    public Button SaveAllButton { get; }

    /// <summary>The Don't Save answer.</summary>
    public Button DontSaveButton { get; }

    /// <summary>The Cancel answer: Escape clicks it too.</summary>
    public Button CancelButton { get; }

    /// <summary>What the person chose, or null while it still asks; closing it unanswered leaves it null, which
    /// the asker reads as Cancel.</summary>
    public UnsavedChoice? Chosen { get; private set; }

    private void Choose(UnsavedChoice choice)
    {
        Chosen = choice;
        Close();
    }
}
