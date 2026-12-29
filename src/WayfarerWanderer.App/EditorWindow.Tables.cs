using Avalonia.Input;
using Avalonia.Interactivity;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.Workspace;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>CSV and TSV read-only table viewer in each editor split: opens <c>.csv</c> and <c>.tsv</c> files as a table
/// over their text editor, switches cleanly between Table and Text, follows live edits and disk changes, and cancels
/// in-flight parses on close.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The CSV/TSV viewer of the active split, or null before a table file has been shown there.</summary>
    public TableViewer? ActiveTableViewer => splits.Active.Tables;

    /// <summary>The active CSV/TSV grid while a table file shows in Table mode; null in Text mode or for other files.</summary>
    public CellGrid? ActiveTableGrid => splits.Active.Table;

    private TableFile? ShownTableFile => ShownFile is { } doc ? TableFile.For(doc) : null;

    private void AddTables()
    {
        Actions.Registry.Add(new IdeAction(A.TableView, "Table View", "Editor", _ =>
        {
            if (ShownTableFile is { } file)
            {
                file.ShowTable(!file.ShowsTable);
            }
        })
        {
            WhyNot = _ => ShownFile is null ? Refusals.NoFile
                : ShownTableFile is null ? "Table View is for CSV and TSV files" : null,
            IsChecked = _ => ShownTableFile is { ShowsTable: true },
            Words = ["CSV Table", "CSV Viewer", "Show Table", "Show Text", "Toggle Table View"],
        });

        Closed += (_, _) => DisposeAllTables();
    }

    private void ShowTable(EditorGroup group, OpenDocument document)
    {
        if (TableFile.For(document) is not { } file)
        {
            group.Tables?.Hide();
            return;
        }
        bool created = group.Tables is null;
        TableViewer viewer = group.EnsureTables();
        if (created)
        {
            viewer.Switched += (_, _) =>
            {
                FollowFindBar(group);
                if (group == splits.Active)
                {
                    if (viewer.ShowsTable)
                    {
                        viewer.TakeKeys();
                    }
                    else
                    {
                        group.Editor.Focus();
                    }
                }
            };
            viewer.Header.AddHandler(PointerPressedEvent, (_, _) => WorkIn(group), RoutingStrategies.Tunnel);
            viewer.Header.AddHandler(GotFocusEvent, (_, _) => WorkIn(group), RoutingStrategies.Bubble);
            viewer.Body.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (!e.Handled && group.FindBar.IsVisible
                    && keys.ActionFor(new Shortcut(Keystroke.From(e))) == Passenger.Editor.EditorActions.Escape)
                {
                    group.FindBar.Close();
                    e.Handled = true;
                }
            }, RoutingStrategies.Bubble);
        }
        viewer.Show(file);
    }

    private static void HideTable(EditorGroup group) => group.Tables?.Hide();

    private static void ForgetTable(EditorGroup group, OpenDocument document)
    {
        if (group.Tables is { } viewer && TableFile.Existing(document) is { } file)
        {
            viewer.Forget(file);
        }
    }

    private void DisposeTable(OpenDocument document)
    {
        if (TableFile.Existing(document) is not { } file)
        {
            return;
        }
        foreach (EditorGroup group in splits.Groups)
        {
            group.Tables?.Forget(file);
        }
        file.Dispose();
    }

    private void DisposeAllTables()
    {
        foreach (OpenDocument document in documents.Values)
        {
            TableFile.Existing(document)?.Dispose();
        }
    }

    /// <summary>Focuses the active split's table grid (or its loading place) when a CSV/TSV file is in Table view.</summary>
    private bool FocusTable(NavigationMethod method)
    {
        if (splits.Active.Tables is not { ShowsTable: true } viewer)
        {
            return false;
        }
        return viewer.View.IsVisible ? viewer.View.Focus(method) : viewer.Body.Focus(method);
    }

    /// <summary>Reloads clean open CSV/TSV files changed on disk so their tables stay in sync without ever overwriting
    /// unsaved edits.</summary>
    private void TableFilesChanged(IReadOnlyCollection<string>? paths)
    {
        foreach (OpenDocument document in documents.Values.ToList())
        {
            if (!document.HoldsText || !TableFile.IsTable(document.Path) || document.IsModified)
            {
                continue;
            }
            if (paths is not null && !paths.Any(p => PathNames.Same(p, document.Path)))
            {
                continue;
            }
            document.Reload(overUnsaved: false);
        }
    }
}
