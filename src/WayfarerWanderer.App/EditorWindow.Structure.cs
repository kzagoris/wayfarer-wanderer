// From Passenger 914d39e52 src/Passenger.App/ToolWindows/StructureView.cs (its following of the editor) and
// MainWindow.Layout.cs (the window's place), MIT (notices/Passenger/LICENSE): English literals; a Java or Kotlin file's
// rows are the outline the navigation bar is given (EditorWindow.Breadcrumbs), never asked of a server the folder's trust
// has not started; a Markdown, JSON or XML file's are read here (FileOutlines).
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Docking;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.ToolWindows;

namespace WayfarerWanderer.App;

/// <summary>The Structure window (IntelliJ's Alt+7): the file shown's outline, following the editor as another file is shown,
/// as the file is edited (a moment after typing stops) and as the caret moves. A Java or Kotlin file's comes from its
/// language server, which an untrusted folder never starts, so it says why rather than start one; a Markdown, JSON or XML
/// file's is read from its text, off the window's thread.</summary>
public sealed partial class EditorWindow
{
    private StructureView? structureView;

    /// <summary>Reads a Markdown, JSON or XML file's outline again once typing pauses.</summary>
    private Debounce? structureAgain;

    /// <summary>The read of a file's own outline under way, given up as another is asked for.</summary>
    private CancellationTokenSource? structureReading;

    /// <summary>The text whose edits the window follows for its own outline.</summary>
    private TextDocument? structureText;

    /// <summary>The Structure window's view, built as it is first shown or asked for.</summary>
    public StructureView StructureWindow => structureView ?? (StructureView)ToolDock[ToolWindowIds.Structure].Content;

    /// <summary>Done once the file's own outline asked for last is read, for a test.</summary>
    public Task StructureRead { get; private set; } = Task.CompletedTask;

    private void AddStructureWindow()
    {
        structureAgain = new Debounce(OutlinePause, () =>
        {
            RefreshStructure();
            return StructureRead;
        });
        ToolDock.Add(new ToolWindow(ToolWindowIds.Structure, "Structure", IconKeys.Structure, MakeStructure, ToolAnchor.LeftBottom)
        {
            Action = AppActions.ShowStructure,
            ActionTitle = "Structure Tool Window",
        });
    }

    private StructureView MakeStructure()
    {
        StructureView view = structureView = new StructureView();
        view.GoToRequested += (_, row) => NavigateTo(row.Path, row.Position);
        view.PeekRequested += (_, row) =>
        {
            // The rows are the file shown's: the caret goes there, the keys staying in the list.
            if (Editor.IsVisible && SourcePath is { } path && PathNames.Same(path, row.Path))
            {
                Editor.GoTo(row.Position);
            }
        };
        view.ActionRequested += (_, action) => Actions.TryExecute(action);
        view.ShownChanged += (_, shown) =>
        {
            if (shown)
            {
                RefreshStructure();
            }
            else
            {
                structureAgain?.Stop();
                structureReading?.Cancel();
            }
        };
        return view;
    }

    /// <summary>Another file shown, or none: the window lists its outline, and follows its edits where it reads the outline
    /// itself.</summary>
    private void StructureFollowFile()
    {
        TextDocument? text = Editor.IsVisible && SourcePath is { } path && FileOutlines.Outlines(path) && Language(path) is null ? Editor.Document : null;
        if (!ReferenceEquals(text, structureText))
        {
            if (structureText is not null)
            {
                structureText.Changed -= OnStructureTextChanged;
            }
            structureText = text;
            if (text is not null)
            {
                text.Changed += OnStructureTextChanged;
            }
        }
        RefreshStructure();
    }

    private void OnStructureTextChanged(object? sender, DocumentChangedEventArgs e)
    {
        if (structureView is { IsShown: true })
        {
            structureAgain?.Restart();
        }
    }

    /// <summary>The navigation bar was given a Java or Kotlin file's outline: the window lists it too, where it shows that file.</summary>
    private void StructureFollowOutline()
    {
        if (structureView is { IsShown: true } && SourcePath is { } path && Language(path) is not null)
        {
            RefreshStructure();
        }
    }

    /// <summary>The caret moved: the window chooses the member it is in.</summary>
    private void StructureFollowCaret()
    {
        if (structureView is { IsShown: true } view && Editor.IsVisible && SourcePath is { } path && view.Outlined is { } outlinedPath && PathNames.Same(path, outlinedPath))
        {
            view.FollowCaret(Editor.CaretPosition);
        }
    }

    /// <summary>Hands the shown window the file shown's outline, or why there is none: read from its text, the outline the
    /// navigation bar has, or none yet with why.</summary>
    private void RefreshStructure()
    {
        if (structureView is not { IsShown: true } view)
        {
            return;
        }
        structureReading?.Cancel();
        structureReading = null;
        if (!Editor.IsVisible || SourcePath is not { } path)
        {
            view.Show(null, [], null);
            return;
        }
        string name = Path.GetFileName(path);
        TextPosition caret = Editor.CaretPosition;
        if (Language(path) is { } language)
        {
            string server = language == "kotlin" ? "Kotlin" : "Java";
            if (outlined == path)
            {
                view.Show(path, outline, outline.Count == 0 ? $"{name} has nothing to outline" : null, caret);
            }
            else if (!languageSessionInjected && Session is not { IsTrusted: true })
            {
                view.Show(path, [], $"No language server reads {name}: the folder is not trusted, so none is started. Trust the folder to see its structure");
            }
            else if (!languageSessionInjected && Session is not { Snapshot: not null })
            {
                view.Show(path, [], $"{name}'s structure is read once the project is read");
            }
            else if (RunningServerFor(path) is null)
            {
                view.Show(path, [], $"{name}'s structure shows once the {server} language server is running");
            }
            else
            {
                view.Show(path, [], $"Reading {name}'s structure…");
                IdeErrors.Observe(OutlineAsync());
            }
            return;
        }
        if (!FileOutlines.Outlines(path))
        {
            view.Show(path, [], $"{name} has no structure to show: Java, Kotlin, Markdown, JSON and XML files have one");
            return;
        }
        TextSnapshot text = Editor.Document.Snapshot;
        if (text.Length > FileOutlines.MostCharacters)
        {
            view.Show(path, [], $"{name} is too large to outline");
            return;
        }
        CancellationTokenSource mine = structureReading = new CancellationTokenSource();
        StructureRead = ReadAsync();

        async Task ReadAsync()
        {
            BackgroundWork.Begin();
            try
            {
                IReadOnlyList<SymbolRow> rows = await Task.Run(() => FileOutlines.Of(text, path, mine.Token) ?? [], mine.Token);
                if (mine.IsCancellationRequested || structureReading != mine || SourcePath != path)
                {
                    return;
                }
                view.Show(path, rows, rows.Count == 0 ? $"{name} has nothing to outline" : null, Editor.CaretPosition);
            }
            catch (OperationCanceledException)
            {
                // Asked again since, or hidden.
            }
            finally
            {
                BackgroundWork.End();
                if (structureReading == mine)
                {
                    structureReading = null;
                }
                mine.Dispose();
            }
        }
    }
}
