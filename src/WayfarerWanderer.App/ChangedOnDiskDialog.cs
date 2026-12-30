using Avalonia.Controls;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>What the person chose for a file they save that something else changed on disk.</summary>
public enum ChangedOnDiskChoice
{
    ShowDifference,
    Overwrite,

    /// <summary>The disk's text in place of what was typed; for a file that is gone, closing it.</summary>
    Reload,
    Cancel,
}

/// <summary>Asks before an explicit Save writes over a file something else changed, or took away, since it was read here: Show
/// Difference (the default, which decides nothing yet), Overwrite, Reload, or Cancel, which leaves the file unsaved. Escape and
/// closing it cancel.</summary>
public sealed class ChangedOnDiskDialog : IdeWindow
{
    internal ChangedOnDiskDialog(string name, DiskLook look)
    {
        bool gone = look.State == DiskState.Gone;
        Question = look.State switch
        {
            DiskState.Gone => $"{name} is no longer on disk: something deleted, moved or renamed it. Save it there again?",
            DiskState.Unread => $"{name} could not be read again, so whether it changed on disk is not known. Save over it?",
            _ when look.Text is null => $"{name} changed on disk since it was read here, and is no text now, or too long to show. Save over it?",
            _ => $"{name} changed on disk since it was read here. Saving writes over that change; Reload takes it and drops what you typed, until Undo.",
        };
        OverwriteButton = Of(gone ? "Save Again" : "Overwrite", ChangedOnDiskChoice.Overwrite);
        CancelButton = DialogFooter.Cancel(() => Choose(ChangedOnDiskChoice.Cancel));
        List<Button> answers = [];
        if (look is { State: DiskState.Changed, Text: not null })
        {
            DifferenceButton = Of("Show Difference", ChangedOnDiskChoice.ShowDifference, isDefault: true);
            ReloadButton = Of("Reload", ChangedOnDiskChoice.Reload);
            answers.AddRange([DifferenceButton, OverwriteButton, ReloadButton]);
        }
        else if (gone)
        {
            ReloadButton = Of("Close File", ChangedOnDiskChoice.Reload);
            answers.AddRange([OverwriteButton, ReloadButton]);
        }
        else
        {
            answers.Add(OverwriteButton);
        }
        DialogFooter.Question(this, gone ? "File Not on Disk" : "File Changed on Disk", [DialogFooter.Paragraph(Question)],
            DialogFooter.Answers([.. answers, CancelButton]));
    }

    /// <summary>What it asks.</summary>
    public string Question { get; }

    /// <summary>The Show Difference answer, the default; null where there is no text to show.</summary>
    public Button? DifferenceButton { get; }

    public Button OverwriteButton { get; }

    /// <summary>The Reload answer (Close File, for one that is gone); null where the disk has no text to take.</summary>
    public Button? ReloadButton { get; }

    public Button CancelButton { get; }

    /// <summary>What the person chose, null while it still asks.</summary>
    public ChangedOnDiskChoice? Chosen { get; private set; }

    private Button Of(string label, ChangedOnDiskChoice choice, bool isDefault = false)
    {
        Button button = isDefault ? DialogFooter.Default(label) : new Button { Content = label };
        button.Click += (_, _) => Choose(choice);
        return button;
    }

    private void Choose(ChangedOnDiskChoice choice)
    {
        Chosen = choice;
        Close();
    }
}
