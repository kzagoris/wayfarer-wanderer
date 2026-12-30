using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App;

/// <summary>Files open with no tab of their own while a diff's right side edits them (upstream's <c>EditorArea.Hold</c> and
/// <c>MainWindow.WorkingFile</c>): among the open files for everything that reads or saves those (Save All, autosave, Git,
/// the language servers), and closed as a tab closes, its edits saved first, once no diff and no tab has them.</summary>
public sealed partial class EditorWindow
{
    /// <summary>How many hold each file open beside its tabs.</summary>
    private readonly Dictionary<OpenDocument, int> heldFiles = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a tab of any split shows the file.</summary>
    private bool HasTab(OpenDocument document) => splits.Groups.Any(group => group.Tabs.Has(document));

    /// <summary>The file a diff's right side shows as it is now, so that what is typed or put back there is the file's own
    /// edit, saved as its tab's would be: its open document, else one borrowed with no tab, held by the hold given until
    /// the diff holds it; neither for a file not on disk, or not text, a copy of which is shown read-only.</summary>
    private (OpenDocument? File, IDisposable? Lending) WorkingFile(string path)
    {
        string full = Path.GetFullPath(path);
        if (documents.TryGetValue(full, out OpenDocument? open))
        {
            return (open, HoldOpen(open));
        }
        FileText? file;
        try
        {
            file = File.Exists(full) ? FileText.Load(full) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (null, null);
        }
        if (file is null)
        {
            return (null, null);
        }
        OpenDocument borrowed = new(full, new TextDocument(file.Text), file);
        documents[full] = borrowed;
        IDisposable hold = HoldOpen(borrowed);
        FileOpened(borrowed);
        borrowed.Decorations = Hold(full, borrowed.Document).Decorations;
        ApplyKnownDiagnostics(borrowed);
        DocumentOpened(borrowed);
        return (borrowed, hold);
    }

    /// <summary>Keeps an open file open while a diff edits it: its tabs may close, and it closes once let go with none.</summary>
    private IDisposable HoldOpen(OpenDocument document)
    {
        heldFiles[document] = heldFiles.GetValueOrDefault(document) + 1;
        return new FileHold(this, document);
    }

    /// <summary>A hold let go: the file's last, with no tab showing it, closes it as a closed tab's file is, saved first. One
    /// that cannot be written stays open in a tab, its edits in it. In a window closing as the person answered, what is
    /// unsaved is what they chose to leave so; during a leave not done yet the file stays open, unsaved as it is.</summary>
    private void LetGo(OpenDocument document)
    {
        if (heldFiles.GetValueOrDefault(document) > 1)
        {
            heldFiles[document]--;
            return;
        }
        heldFiles.Remove(document);
        // Let go of already: deleted, or its folder closed.
        if (HasTab(document) || !documents.ContainsValue(document))
        {
            return;
        }
        if (KeepForLeave(document))
        {
            return;
        }
        if (document.IsModified && !leavesUnsaved && TrySaveDocument(document) is { } unsaved)
        {
            BackInTab(document);
            StatusText = $"{document.Name} stays open, unsaved: {unsaved}";
            return;
        }
        CloseDocument(document);
    }

    /// <summary>An open file left with no tab given one, in front only where no other file is.</summary>
    private void BackInTab(OpenDocument document)
    {
        if (SourcePath is null)
        {
            OpenSource(document.Path);
        }
        else
        {
            EditorTabs.Add(document);
        }
    }

    /// <summary>An open file let go of, with no tab or diff left: its folds kept, its colours, its language server's copy and
    /// Git's marks gone.</summary>
    private void CloseDocument(OpenDocument document)
    {
        if (!documents.Remove(document.Path))
        {
            return;
        }
        filesUsed.Went(document);
        ForgetCoverageOf(document.Document);
        if (shown.TryGetValue(document.Document, out Shown? held))
        {
            RememberFolds(held);
        }
        ForgetOutline(document.Document);
        ForgetLanguage(document.Document);
        NotifyDocumentClosed(document.Path);
        DocumentClosed(document);
        document.DatabaseTab?.Dispose();
        PreviewersFollowOpenFiles();
    }

    private sealed class FileHold(EditorWindow window, OpenDocument document) : IDisposable
    {
        private bool released;

        public void Dispose()
        {
            if (!released)
            {
                released = true;
                window.LetGo(document);
            }
        }
    }
}
