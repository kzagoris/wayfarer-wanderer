// What Git needs of Passenger 494009d7 src/Passenger.App/Workspace/OpenDocument.cs, MIT (notices/Passenger/LICENSE): a file
// open in the editor, its text, how it was read, its change bars and blame, and taking what is on disk again.
// Left at the stamp: v0.5.1's changes are for what Wayfarer cut (DB Deck, debugger pins, assets, Annotate's faster
// labels on the blame column) or the move to Words.
using System.Text;
using Passenger.Editor;
using Passenger.Text;

namespace WayfarerWanderer.App.Shell.Workspace;

/// <summary>A file open in the window: its text, how it was read from disk (its encoding, BOM and breaks), and what Git
/// draws on it, its change bars against the last commit and its blame. A UI-thread object.</summary>
public sealed partial class OpenDocument
{
    public OpenDocument(string path, TextDocument text, FileText file)
    {
        filePath = path;
        Text = text;
        Text.HoldToThread();
        File = file;
    }

    private IReadOnlyList<ChangeMark> changeMarks = [];
    private IReadOnlyList<string?> gutterAnnotations = [];

    /// <summary>What its file last really held: the saved text and how it is stored, put back when a save still
    /// landing on Windows (<see cref="Landing"/>) never reaches the disk.</summary>
    internal (SaveMark Mark, FileText File) Landed;

    /// <summary>Called before a save is taken as written: with none still landing, what stands as saved now is on the disk.</summary>
    internal void KeepLanded()
    {
        if (Landing.IsCompleted)
        {
            Landed = (Text.LastSave, File);
        }
    }

    /// <summary>Completes once every save still landing (Windows only) has reached the disk or been given up.</summary>
    internal Task Landing { get; set; } = Task.CompletedTask;

    /// <summary>The newest save's own landing, or null where it was written at once: an older save's failure
    /// says nothing about the text as it is now saved.</summary>
    internal Task<Exception?>? NewestLanding { get; set; }

    private DocumentDecorations? decorations;
    private string filePath;

    /// <summary>The file's path, which follows a move.</summary>
    public string Path
    {
        get => filePath;
        set
        {
            if (filePath != value)
            {
                filePath = value;
                PathChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Raised when the file's path changes (a rename or move).</summary>
    public event EventHandler? PathChanged;

    public TextDocument Text { get; }

    /// <summary>The same text, by the name the window's code knows it by.</summary>
    public TextDocument Document => Text;

    /// <summary>The file as last read or written.</summary>
    public FileText File { get; set; }

    public Encoding Encoding => File.Encoding;

    public bool HasBom => File.HasBom;

    public LineSeparator Separator => File.CrBreaks ? LineSeparator.CR : Text.LineEnding == "\r\n" ? LineSeparator.CRLF : LineSeparator.LF;

    /// <summary>Whether this is release notes the app carries (or fetched for What's New), shown rendered and read-only in its tab.</summary>
    public bool IsReleaseNotes => Updates.ReleaseNotes.VersionOf(Path) is not null;

    /// <summary>What DB Deck shows in this tab of no file (<see cref="OfDatabase"/>); null for a file's.</summary>
    public Database.IDatabaseTab? DatabaseTab { get; private init; }

    /// <summary>The table whose rows this tab shows, where it shows one's.</summary>
    public Database.DatabaseTableTab? DatabaseTable => DatabaseTab as Database.DatabaseTableTab;

    /// <summary>A database tab's document (<paramref name="kind"/>: table, diagram), of no file: at a path of its own in its
    /// connection's folder that none holds.</summary>
    public static OpenDocument OfDatabase(Database.IDatabaseTab tab, string folder, string kind) =>
        new(System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, $".wayfarer-{kind}-{Guid.NewGuid():N}")), new TextDocument(string.Empty) { IsReadOnly = true },
            new FileText(string.Empty, new UTF8Encoding(false), false)) { DatabaseTab = tab };

    /// <summary>Raised when the tab's name, its connection's mark or whether it holds changes not yet written changes.</summary>
    public event EventHandler? TitleRaised;

    internal void TitleChanged() => TitleRaised?.Invoke(this, EventArgs.Empty);

    /// <summary>Whether its tab holds changes not yet written anywhere but in it: a table's not yet submitted.</summary>
    public bool HasPending => DatabaseTable is { Edits.IsEmpty: false };

    internal void PendingChanged() => TitleChanged();

    /// <summary>Whether it has text for Git to compare and editors to edit: release notes' Markdown is shown rendered, and a
    /// database's table or diagram is no file.</summary>
    public bool HoldsText => !IsReleaseNotes && DatabaseTab is null;

    public bool IsModified => HoldsText && Text.IsModified;

    /// <summary>Raised once the file is written.</summary>
    public event EventHandler? Saved;

    /// <summary>The file written as <paramref name="written"/>.</summary>
    public void OnSaved(FileText written)
    {
        File = written;
        Saved?.Invoke(this, EventArgs.Empty);
        StorageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The decorations the editor draws the text with, once it has been shown: the change bars go there.</summary>
    public DocumentDecorations? Decorations
    {
        get => decorations;
        set
        {
            decorations = value;
            value?.SetChangeMarks(changeMarks);
        }
    }

    /// <summary>The change bars: the lines that differ from the last commit.</summary>
    public IReadOnlyList<ChangeMark> ChangeMarks
    {
        get => changeMarks;
        set
        {
            if (!ReferenceEquals(changeMarks, value))
            {
                changeMarks = value;
                decorations?.SetChangeMarks(value);
                ChangeMarksChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Raised when <see cref="ChangeMarks"/> change.</summary>
    public event EventHandler? ChangeMarksChanged;

    /// <summary>Text per line at the gutter's left (Git blame's), empty for none.</summary>
    public IReadOnlyList<string?> GutterAnnotations
    {
        get => gutterAnnotations;
        set
        {
            if (!ReferenceEquals(gutterAnnotations, value))
            {
                gutterAnnotations = value;
                GutterAnnotationsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Raised when <see cref="GutterAnnotations"/> change.</summary>
    public event EventHandler? GutterAnnotationsChanged;

    /// <summary>Takes the file's text from disk again when something else changed it there (a checkout, a rollback), never
    /// over unsaved changes unless asked; whether the text changed.</summary>
    public bool Reload(bool overUnsaved = false)
    {
        if (IsModified && !overUnsaved)
        {
            return false;
        }
        FileText? read;
        try
        {
            read = FileText.Load(Path, Encoding);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        if (read is null or { IsBinary: true })
        {
            return false;
        }
        File = read;
        StorageChanged?.Invoke(this, EventArgs.Empty);
        if (Text.Snapshot.ToString() == read.Text)
        {
            return false;
        }
        Text.SetText(read.Text, SelectionSet.Single(0));
        Text.MarkSaved();
        return true;
    }

    public void Deconstruct(out TextDocument document, out FileText file)
    {
        document = Text;
        file = File;
    }
}
