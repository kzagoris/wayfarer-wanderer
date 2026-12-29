using System.Text;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Tables;
using WayfarerWanderer.App.Shell.Workspace;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>CSV and TSV read-only table viewer in each editor split: opens <c>.csv</c> and <c>.tsv</c> files as a table
/// over their text editor, switches cleanly between Table and Text, follows live edits and disk changes (in-workspace and
/// standalone) off the UI thread, bounds oversized files without loading gigabytes, and cancels in-flight work on close.</summary>
public sealed partial class EditorWindow
{
    private readonly Dictionary<OpenDocument, WatchedFile> tableWatches = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<OpenDocument, (int Generation, CancellationTokenSource Cancel)> tableReloads = new(ReferenceEqualityComparer.Instance);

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
                : ShownTableFile is not { } file ? "Table View is for CSV and TSV files"
                : file.IsDiskBounded ? "This file is too large to edit in Text view" : null,
            IsChecked = _ => ShownTableFile is { ShowsTable: true },
            Words = ["CSV Table", "CSV Viewer", "Show Table", "Show Text", "Toggle Table View"],
        });

        Actions.Registry.Add(new IdeAction(A.TableHeaderRow, "First Row Is Header", "Editor", _ =>
        {
            if (ShownTableFile is { } file)
            {
                file.HeaderRow = !file.HeaderRow;
            }
        })
        {
            WhyNot = _ => ShownFile is null ? Refusals.NoFile
                : ShownTableFile is not { } file ? "First Row Is Header is for CSV and TSV files"
                : !file.ShowsTable ? "Show Table to change the header row" : null,
            IsChecked = _ => ShownTableFile is { HeaderRow: true },
            Words = ["CSV Header Row", "Header Row", "Toggle Header Row"],
        });

        Closed += (_, _) => DisposeAllTables();
    }

    /// <summary>Opens an oversized CSV/TSV file as a read-only disk-bounded document so the UI thread never loads gigabytes
    /// into a mutable <see cref="TextDocument"/> and a partial view can never be saved over the original file.</summary>
    private static OpenDocument? TryOpenBoundedTable(string path)
    {
        if (!TableFile.IsTable(path))
        {
            return null;
        }
        try
        {
            FileInfo info = new(path);
            if (!info.Exists || info.Length <= TableFile.DefaultBounds.MaxChars)
            {
                return null;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        TextDocument placeholder = new(string.Empty) { IsReadOnly = true };
        OpenDocument bounded = new(path, placeholder, new FileText(string.Empty, new UTF8Encoding(false), false));
        TableFile table = TableFile.For(bounded)!;
        table.IsDiskBounded = true;
        return bounded;
    }

    private void ShowTable(EditorGroup group, OpenDocument document)
    {
        if (TableFile.For(document) is not { } file)
        {
            group.Tables?.Hide();
            group.Editor.IsVisible = true;
            return;
        }
        bool created = group.Tables is null;
        TableViewer viewer = group.EnsureTables();
        if (created)
        {
            viewer.HeaderToggleRequested = () =>
            {
                WorkIn(group);
                Actions.TryExecute(A.TableHeaderRow);
            };
            viewer.Refused += (_, why) => StatusText = why;
            viewer.Switched += (_, _) =>
            {
                group.Editor.IsVisible = !viewer.ShowsTable;
                FollowFindBar(group);
                if (group == splits.Active)
                {
                    FileShown();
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
        group.Editor.IsVisible = !viewer.ShowsTable;
    }

    private static void HideTable(EditorGroup group) => group.Tables?.Hide();

    private static void ForgetTable(EditorGroup group, OpenDocument document)
    {
        if (group.Tables is { } viewer && TableFile.Existing(document) is { } file)
        {
            viewer.Forget(file);
        }
    }

    private void WatchTableFile(OpenDocument document)
    {
        UnwatchTableFile(document);
        if (!document.HoldsText || !TableFile.IsTable(document.Path))
        {
            return;
        }
        try
        {
            tableWatches[document] = new WatchedFile(document.Path, "CSV viewer", _ =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!closing && documents.Values.Contains(document))
                    {
                        IdeErrors.Observe(ReloadTableDocumentAsync(document));
                    }
                });
                return true;
            }, asSeen: true, makesFolder: false);
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
    }

    private void UnwatchTableFile(OpenDocument document)
    {
        if (tableWatches.Remove(document, out WatchedFile? watch))
        {
            watch.Dispose();
        }
        CancelTableReload(document);
    }

    private void CancelTableReload(OpenDocument document)
    {
        if (tableReloads.Remove(document, out (int _, CancellationTokenSource Cancel) pending))
        {
            try
            {
                pending.Cancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            pending.Cancel.Dispose();
        }
    }

    private void DisposeTable(OpenDocument document)
    {
        UnwatchTableFile(document);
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
        foreach (OpenDocument document in tableWatches.Keys.ToList())
        {
            UnwatchTableFile(document);
        }
        foreach (OpenDocument document in tableReloads.Keys.ToList())
        {
            CancelTableReload(document);
        }
        foreach (OpenDocument document in documents.Values)
        {
            TableFile.Existing(document)?.Dispose();
        }
    }

    /// <summary>Reconciles table viewer state across every split after an open file is renamed or moved.</summary>
    private void FollowTableMoved(OpenDocument document)
    {
        WatchTableFile(document);
        bool isTable = document.HoldsText && TableFile.IsTable(document.Path);
        if (!isTable)
        {
            if (TableFile.Existing(document) is { } oldTable)
            {
                foreach (EditorGroup group in splits.Groups)
                {
                    group.Tables?.Forget(oldTable);
                }
                oldTable.Dispose();
            }
            foreach (EditorGroup group in splits.Groups.Where(g => g.Tabs.Active == document))
            {
                group.Tables?.Hide();
                group.Editor.IsVisible = true;
                FollowFindBar(group);
                if (group == splits.Active)
                {
                    FileShown();
                }
            }
            return;
        }
        if (TableFile.Existing(document) is { } existing)
        {
            existing.RefreshFromSource();
        }
        foreach (EditorGroup group in splits.Groups.Where(g => g.Tabs.Active == document))
        {
            ShowTable(group, document);
            FollowFindBar(group);
            if (group == splits.Active)
            {
                FileShown();
            }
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

    /// <summary>Reloads clean open CSV/TSV files changed on disk off the UI thread, preserving chosen encodings and never
    /// overwriting unsaved edits.</summary>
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
            IdeErrors.Observe(ReloadTableDocumentAsync(document));
        }
    }

    private async Task ReloadTableDocumentAsync(OpenDocument document)
    {
        if (closing || !documents.Values.Contains(document) || document.IsModified)
        {
            return;
        }
        if (TableFile.Existing(document) is { IsDiskBounded: true } bounded)
        {
            bounded.RefreshFromSource();
            return;
        }
        int generation = tableReloads.TryGetValue(document, out (int Generation, CancellationTokenSource Cancel) prev)
            ? prev.Generation + 1 : 1;
        CancelTableReload(document);
        CancellationTokenSource cts = new();
        CancellationToken token = cts.Token;
        tableReloads[document] = (generation, cts);
        string path = document.Path;
        Encoding chosen = document.Encoding;
        int maxBytes = TableFile.Existing(document)?.Bounds.MaxChars ?? TableFile.DefaultBounds.MaxChars;
        TextSnapshot before = document.Text.Snapshot;
        try
        {
            (FileText? Read, bool TooLarge) result = await BackgroundWork.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    FileInfo info = new(path);
                    if (!info.Exists)
                    {
                        return ((FileText?)null, false);
                    }
                    if (info.Length > maxBytes)
                    {
                        return (null, true);
                    }
                    return (FileText.Load(path, chosen), false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    return (null, false);
                }
            });
            if (closing || token.IsCancellationRequested
                || !tableReloads.TryGetValue(document, out (int Generation, CancellationTokenSource Cancel) current)
                || current.Generation != generation
                || !documents.Values.Contains(document)
                || !PathNames.Same(document.Path, path)
                || document.IsModified
                || !ReferenceEquals(document.Text.Snapshot, before))
            {
                return;
            }
            if (result.TooLarge)
            {
                if (TableFile.For(document) is { } oversized)
                {
                    document.Text.IsReadOnly = true;
                    oversized.IsDiskBounded = true;
                    oversized.ShowTable(true);
                    oversized.RefreshFromSource();
                }
                return;
            }
            if (result.Read is not { } read)
            {
                return;
            }
            document.File = read;
            if (document.Text.Snapshot.ToString() != read.Text)
            {
                document.Text.SetText(read.Text, SelectionSet.Single(0));
                document.Text.MarkSaved();
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (tableReloads.TryGetValue(document, out (int Generation, CancellationTokenSource Cancel) active)
                && ReferenceEquals(active.Cancel, cts))
            {
                tableReloads.Remove(document);
            }
            cts.Dispose();
        }
    }
}
