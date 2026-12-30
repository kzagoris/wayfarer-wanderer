using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>An explicit Save of a file something else changed on disk since it was read here: asked about, never written over
/// unasked. Whatever saves on its own (autosave, a build or run, an agent) is refused by <see cref="LookBeforeWriting"/> and
/// says so.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The question while it asks, else null.</summary>
    public ChangedOnDiskDialog? AskingChangedOnDisk { get; private set; }

    /// <summary>Optional hook replacing the modal dialog (for headless tests).</summary>
    public Func<ChangedOnDiskDialog, Task<ChangedOnDiskChoice>>? ChangedOnDiskPromptRunner { get; set; }

    /// <summary>Save: the file written, or asked about where something else changed it on disk. An answer holds for the text and
    /// the disk it was given about: either changed meanwhile is asked about again.</summary>
    private async Task SaveAskingAsync(OpenDocument source)
    {
        DiskLook? over = null;
        while (true)
        {
            DiskLook asked;
            try
            {
                SaveDocument(source, over);
                return;
            }
            catch (ChangedOnDiskException changed)
            {
                asked = changed.Look;
            }
            if (!source.IsModified && asked is { State: DiskState.Changed, Text: not null })
            {
                // Nothing of the person's to lose: the file as it is now.
                TakeFromDisk(source);
                return;
            }
            if (AskingChangedOnDisk is { } standing)
            {
                standing.Activate();
                return;
            }
            if (ChangedOnDiskPromptRunner is null && !IsVisible)
            {
                StatusText = new ChangedOnDiskException(source.Name, asked).Message;
                return;
            }
            ProjectSession? session = Session;
            int version = source.Text.Version;
            ChangedOnDiskChoice choice = await AskChangedOnDiskAsync(new ChangedOnDiskDialog(source.Name, asked));
            if (closing || closed || Session != session || !documents.ContainsValue(source))
            {
                return;
            }
            if (choice == ChangedOnDiskChoice.Cancel)
            {
                StatusText = $"{source.Name} was not saved";
                return;
            }
            if (choice == ChangedOnDiskChoice.ShowDifference)
            {
                await ShowDiskDifferenceAsync(source);
                return;
            }
            if (source.Text.Version != version)
            {
                over = null;
                continue;
            }
            if (choice == ChangedOnDiskChoice.Overwrite)
            {
                over = asked;
                continue;
            }
            if (asked.State != DiskState.Gone)
            {
                TakeFromDisk(source);
                return;
            }
            if (source.LookAtDisk().State == DiskState.Gone)
            {
                Forget(source.Path);
                return;
            }
            // It is there again: another question.
        }
    }

    private async Task<ChangedOnDiskChoice> AskChangedOnDiskAsync(ChangedOnDiskDialog dialog)
    {
        AskingChangedOnDisk = dialog;
        autosaveHeld++;
        try
        {
            if (ChangedOnDiskPromptRunner is { } runner)
            {
                return await runner(dialog);
            }
            await dialog.ShowDialog(this);
            return dialog.Chosen ?? ChangedOnDiskChoice.Cancel;
        }
        finally
        {
            autosaveHeld--;
            AskingChangedOnDisk = null;
        }
    }

    /// <summary>Save All: every file that is safe to write, then the rest asked about, or said.</summary>
    private async Task SaveAllAskingAsync()
    {
        List<OpenDocument> outside = [];
        if (SaveAllModified(outside) is { } refused)
        {
            StatusText = refused;
        }
        await AskAboutOutsideAsync(outside);
    }

    /// <summary>Files a save left alone as something else changed them: one is asked about; several are said, as a question a file
    /// would be too many.</summary>
    private async Task AskAboutOutsideAsync(IReadOnlyList<OpenDocument> outside)
    {
        if (outside.Count == 1)
        {
            await SaveAskingAsync(outside[0]);
        }
        else if (outside.Count > 1)
        {
            string left = LeftAsChanged([.. outside.Select(d => (d.Name, d.LookAtDisk().State))]);
            StatusText = StatusText is { Length: > 0 } said && said.Contains("could not be saved", StringComparison.Ordinal) ? $"{said} · {left}" : left;
        }
    }

    /// <summary>The disk's text in place of what the editor has, as one step of Undo.</summary>
    private void TakeFromDisk(OpenDocument source)
    {
        try
        {
            source.Reread(CaretsIn(source));
            saidOutside.Remove(source);
            StatusText = $"{source.Name} was read again from disk";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusText = $"{source.Name} could not be read again: {error.Message}";
        }
    }

    /// <summary>The disk's text beside what is typed, which stays unsaved: the next Save asks again.</summary>
    private async Task ShowDiskDifferenceAsync(OpenDocument source)
    {
        if (source.LookAtDisk().Text is not { } disk)
        {
            StatusText = $"{source.Name} has no text on disk to compare";
            return;
        }
        if (Math.Max(disk.Text.Length, source.Text.Snapshot.Length) > FileText.KeptLimit)
        {
            Refuse($"{source.Name} is too large to compare");
            return;
        }
        ProjectSession? session = Session;
        TextSnapshot mine = source.Text.Snapshot;
        FileDiff diff = await BackgroundWork.Run(() => FileDiff.Compare(disk.Text, mine));
        if (closing || closed || Session != session || !documents.ContainsValue(source))
        {
            return;
        }
        ShowLocalDiff(source.Path, source, source.Document, diff, "On disk");
        StatusText = $"{source.Name} is still unsaved: Save asks again";
    }
}
