// From Passenger d97d75a0f src/Passenger.App/History/HistoryTab.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of HistoryWords; the diff's right side the open file's own text, else the disk's read-only (Wayfarer's window
// lends no document of a file not open, so an arrow puts a change back only in an open file).
using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Passenger.Core;
using Passenger.Editor;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell.ToolWindows;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;

namespace WayfarerWanderer.App.Shell.History;

/// <summary>What the window lends a history: the open file of a path (whose text is the diff's right side, so a change put
/// back there is the file's), a file's text on disk, the revert of files to versions made under an activity's name, and
/// how its diffs are made.</summary>
public sealed record HistoryHost(Func<string, OpenDocument?> OpenOf, Func<string, string?> DiskText,
    Func<IReadOnlyList<(string Path, string? Version)>, string, Task> Revert, DiffPanes Diffs, Func<string?>? Folder = null);

/// <summary>One of the Local History window's tabs: what a file or folder went through, newest first, each change set
/// with its name and time and the labels among them, narrowed by content (a file's) or by file name (a folder's). A
/// file's chosen row shows the file before it beside the file now; a folder's lists its files that are not now what they
/// were then, each shown so as it is chosen. Revert Selected and Later Changes puts back what the chosen row's version
/// was; a folder's Revert Selection, only the files chosen.</summary>
public sealed class HistoryTab : DockPanel
{
    private readonly LocalHistory store;
    private readonly HistoryHost host;
    private readonly ListBox list;
    private readonly EmptyState placeholder;
    private readonly TextBox filter;
    private readonly ContentControl diffHost = new();
    private readonly EmptyState diffPlaceholder;
    private readonly ListBox? fileList;
    private readonly Button revert;
    private readonly Button? revertSelection;
    private readonly ConcurrentDictionary<string, string?> texts = new(StringComparer.Ordinal);

    /// <summary>The lines between two versions counted, by their hashes; null where either is not text.</summary>
    private readonly ConcurrentDictionary<(string? Then, string? Now), LinesChanged?> lines = [];
    private readonly EventHandler onStoreChanged;
    private IReadOnlyList<HistoryEvent> events = [];
    private IReadOnlyDictionary<string, string?> known = new Dictionary<string, string?>();
    private IReadOnlyList<HistoryRow> all = [];
    private IReadOnlyList<HistoryRow> rows = [];
    private IReadOnlyList<HistoryDifference> files = [];
    /// <summary>The change set <see cref="files"/> were worked out for, so a revert never takes another row's.</summary>
    private long? filesOf;
    /// <summary>How many characters of versions <see cref="texts"/> holds, bounded by <see cref="TextsHeld"/>.</summary>
    private long textsHeld;
    private const long TextsHeld = 32L * 1024 * 1024;
    private (long Set, string Path, string? Version)? shownDiff;
    private int loads;
    private int filtering;
    private int shows;
    private bool closed;
    private bool away;

    public HistoryTab(LocalHistory store, HistoryHost host, string path, bool isFolder)
    {
        this.store = store;
        this.host = host;
        Path = path;
        IsFolder = isFolder;
        list = new ListBox
        {
            Classes = { StyleClasses.Tree },
        };
        ReusedRows.Use(list, Row);
        list.SelectionChanged += (_, _) => IdeErrors.Observe(ShowAsync());
        ListMenus.Attach(list, () => Selected is null ? [] :
        [
            ListMenus.Item(RevertSelectedAndLater, () => IdeErrors.Observe(RevertAsync()), WhyNotRevert),
        ]);
        placeholder = new EmptyState();
        diffPlaceholder = new EmptyState(SelectActivity);
        diffHost.Content = diffPlaceholder;

        filter = SearchBox.Searching(isFolder ? "Search changes by file name" : "Search changes by content");
        TypedText.Hear(filter, () => IdeErrors.Observe(FilterAsync()));
        revert = ToolButtons.Of(IconKeys.Rollback, RevertSelectedAndLater, () => IdeErrors.Observe(RevertAsync()));
        Border top = ToolBars.Top(new DockPanel
        {
            Children = { Docked(revert, Dock.Right), filter },
        });
        ListFilter.Over(filter, list);

        Control right = diffHost;
        if (isFolder)
        {
            fileList = new ListBox
            {
                Classes = { StyleClasses.Tree },
                SelectionMode = SelectionMode.Multiple,
            };
            ReusedRows.Use(fileList, FileRow);
            LinesText.Follow(fileList, () => IdeErrors.Observe(CountLinesAsync()));
            fileList.SelectionChanged += (_, _) =>
            {
                Grey();
                IdeErrors.Observe(ShowFileAsync());
            };
            ListMenus.Attach(fileList, () => fileList.SelectedItems?.Count > 0 ? [ListMenus.Item(RevertSelectionTitle, () => IdeErrors.Observe(RevertSelectionAsync()))] : []);
            revertSelection = ToolButtons.Of(IconKeys.Rollback, RevertSelectionTitle, () => IdeErrors.Observe(RevertSelectionAsync()));
            Border fileBar = ToolBars.Top(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(Gaps.Tight, 0),
                Children = { revertSelection },
            });
            Grid split = new() { RowDefinitions = new RowDefinitions("*,1,2*") };
            DockPanel changes = new() { Children = { Docked(fileBar, Dock.Top), fileList } };
            HairlineDivider between = new(GridResizeDirection.Rows) { [Grid.RowProperty] = 1 };
            Grid.SetRow(diffHost, 2);
            split.Children.Add(changes);
            split.Children.Add(between);
            split.Children.Add(diffHost);
            right = split;
        }
        Grey();
        Children.Add(Docked(top, Dock.Top));
        Children.Add(new PaneSplit(new Panel { Children = { list, placeholder } }, right, "2*,1,5*"));

        onStoreChanged = (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => IdeErrors.Observe(LoadAsync()));
        store.Changed += onStoreChanged;
        // A diff that left the window (another tab shown, the tool window hidden or moved) let go of its panes: back, it is shown anew.
        DetachedFromVisualTree += (_, _) => away = true;
        AttachedToVisualTree += (_, _) =>
        {
            if (away && !closed)
            {
                away = false;
                shownDiff = null;
                IdeErrors.Observe(ShowAsync());
            }
        };
        IdeErrors.Observe(LoadAsync());
    }

    private const string RevertSelectedAndLater = "Revert Selected and Later Changes";
    private const string RevertSelectionTitle = "Revert Selection";
    private const string SelectActivity = "Select activity to view changes";
    private const string FileGone = "File does not exist";
    private const string VersionGone = "This version is no longer kept";

    /// <summary>The file or folder the history is of, as it is named now.</summary>
    public string Path { get; }

    public bool IsFolder { get; }

    /// <summary>The rows listed, after the search.</summary>
    public IReadOnlyList<HistoryRow> Rows => rows;

    public HistoryRow? Selected => list.SelectedItem as HistoryRow;

    /// <summary>A folder's files that are not now what they were before the chosen row.</summary>
    public IReadOnlyList<HistoryDifference> Files => files;

    /// <summary>The diff shown, of the file or of the folder's file chosen.</summary>
    public DiffView? Diff => diffHost.Content as DiffView;

    /// <summary>What the list says when it lists nothing.</summary>
    public string Placeholder => placeholder.IsVisible ? placeholder.Text ?? string.Empty : string.Empty;

    /// <summary>What the diff's place says while it shows no diff.</summary>
    public string DiffPlaceholder => diffHost.Content == diffPlaceholder ? diffPlaceholder.Text ?? string.Empty : string.Empty;

    public string FilterText
    {
        get => filter.Text ?? string.Empty;
        set => filter.Text = value;
    }

    /// <summary>Chooses a row, as a click on it does.</summary>
    public void Select(HistoryRow row) => list.SelectedItem = rows.FirstOrDefault(r => r.Set == row.Set);

    /// <summary>Chooses the row of a change set, once the history has it.</summary>
    public void SelectSet(long set) => list.SelectedItem = rows.FirstOrDefault(r => r.Set == set);

    /// <summary>Chooses a file of a folder's chosen change set, as a click on it does.</summary>
    public void SelectFile(HistoryDifference file) => fileList!.SelectedItem = file;

    /// <summary>The tab closed: it stops following the history.</summary>
    public void Close()
    {
        closed = true;
        shows++;
        store.Changed -= onStoreChanged;
        diffHost.Content = null;
    }

    /// <summary>Reads the history again, keeping the row chosen while it is still there; a new one opens on the newest.</summary>
    public async Task LoadAsync()
    {
        int load = ++loads;
        (IReadOnlyList<HistoryEvent> readEvents, IReadOnlyDictionary<string, string?> readKnown) = store.Snapshot();
        IReadOnlyList<HistoryRow> read = await BackgroundWork.Run(() => IsFolder
            ? HistoryRows.OfFolder(readEvents, Path)
            : HistoryRows.OfFile(readEvents, readKnown, Path));
        if (load != loads || closed)
        {
            return;
        }
        events = readEvents;
        known = readKnown;
        all = read;
        await FilterAsync();
        // What the chosen row's version is against may have changed (a revert, a file deleted): it is shown again.
        shownDiff = null;
        await ShowAsync();
    }

    /// <summary>Revert Selected and Later Changes: the file, or every file of the folder that differs, back as it was before
    /// the chosen row's change set.</summary>
    public Task RevertAsync()
    {
        if (Selected is not { } row || WhyNotRevert is not null || IsFolder && filesOf != row.Set)
        {
            return Task.CompletedTask;
        }
        string name = RevertName(row);
        return IsFolder ? host.Revert([.. files.Select(f => (f.Path, f.Then))], name) : host.Revert([(Path, row.Version)], name);
    }

    /// <summary>Why Revert Selected and Later Changes has nothing to put back: no change chosen, or a folder's files all
    /// as they were before it; null where it puts files back.</summary>
    public string? WhyNotRevert => Selected is null ? "No row is chosen"
        : IsFolder && filesOf != Selected.Set ? "The change's files are still being read"
        : IsFolder && files.Count == 0 ? "Nothing to put back"
        : !IsFolder && Selected.Version is { } version && Missing(version) ? VersionGone
        : null;

    /// <summary>Why Revert Selection has nothing to put back: none of the chosen change's files chosen; null where it does.</summary>
    public string? WhyNotRevertSelection => fileList?.SelectedItems is not { Count: > 0 } ? "No row is chosen"
        : filesOf != Selected?.Set ? "The change's files are still being read"
        : null;

    /// <summary>The revert buttons greyed, their tips saying why, while they would put nothing back.</summary>
    private void Grey()
    {
        ToolButtons.Grey(revert, WhyNotRevert, RevertSelectedAndLater);
        if (revertSelection is not null)
        {
            ToolButtons.Grey(revertSelection, WhyNotRevertSelection, RevertSelectionTitle);
        }
    }

    /// <summary>When a row was, as its list and its revert say it.</summary>
    private static string When(HistoryRow row) => Moments.Said(row.Time, MomentParts.Recent);

    /// <summary>What Revert Selected and Later Changes names its activity: the row's label or time.</summary>
    public static string RevertName(HistoryRow row) =>
        row.Name is not null ? $"Revert to '{row.Title}' at {When(row)}" : $"Revert to {When(row)}";

    /// <summary>Revert Selection: only the folder's files chosen, back as they were before the chosen row.</summary>
    public Task RevertSelectionAsync()
    {
        if (Selected is not { } row || fileList?.SelectedItems is not { Count: > 0 } chosen || filesOf != row.Set)
        {
            return Task.CompletedTask;
        }
        string name = row.Name is not null ? $"Revert '{row.Title}' at {When(row)}" : $"Revert {When(row)}";
        return host.Revert([.. chosen.OfType<HistoryDifference>().Select(f => (f.Path, f.Then))], name);
    }

    /// <summary>Lists the rows the search keeps: a file's whose version holds the text, a folder's that touched a file
    /// whose name has it; the row chosen stays chosen while listed.</summary>
    private async Task FilterAsync()
    {
        int filtered = ++filtering;
        string text = FilterText.Trim();
        IReadOnlyList<HistoryRow> from = all;
        IReadOnlyList<HistoryRow> kept = text.Length == 0 ? from
            : IsFolder ? [.. from.Where(r => r.Files.Any(f => System.IO.Path.GetFileName(f).Contains(text, StringComparison.OrdinalIgnoreCase)))]
            : await BackgroundWork.Run(() => (IReadOnlyList<HistoryRow>)[.. from.Where(r => r.Version is { } version && TextOf(version)?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)]);
        if (filtered != filtering || closed)
        {
            return;
        }
        long? chosen = Selected?.Set;
        rows = kept;
        list.ItemsSource = rows;
        string name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path));
        placeholder.Text = text.Length > 0 ? $"No matching activity in {name} detected" : $"No activity in {name} detected";
        placeholder.IsVisible = rows.Count == 0;
        HistoryRow? again = chosen is { } set ? rows.FirstOrDefault(r => r.Set == set) : null;
        list.SelectedItem = again ?? (rows.Count > 0 ? rows[0] : null);
    }

    /// <summary>What the chosen row shows: a file's version beside the file now, or the folder's files that differ since.</summary>
    private async Task ShowAsync()
    {
        if (closed)
        {
            return;
        }
        if (Selected is not { } row)
        {
            files = [];
            filesOf = null;
            if (fileList is not null)
            {
                fileList.ItemsSource = files;
            }
            Grey();
            ShowNothing(SelectActivity);
            return;
        }
        if (!IsFolder)
        {
            Grey();
            await ShowDiffAsync(row.Set, Path, row.Version, Before(row));
            return;
        }
        int show = ++shows;
        // The last row's files are not this one's: nothing is put back until this row's are read.
        if (filesOf != row.Set)
        {
            filesOf = null;
            files = [];
            fileList!.ItemsSource = files;
            Grey();
        }
        IReadOnlyList<HistoryEvent> readEvents = events;
        IReadOnlyDictionary<string, string?> readKnown = known;
        IReadOnlyList<HistoryDifference> found = await BackgroundWork.Run(() => HistoryRows.Since(readEvents, readKnown, row.Set, Path));
        if (show != shows || closed)
        {
            return;
        }
        string? chosen = (fileList!.SelectedItem as HistoryDifference)?.Path;
        files = found;
        filesOf = row.Set;
        fileList.ItemsSource = files;
        Grey();
        if (files.Count == 0)
        {
            ShowNothing("No changes detected");
            return;
        }
        IdeErrors.Observe(CountLinesAsync());
        fileList.SelectedItem = files.FirstOrDefault(f => chosen is not null && PathNames.Same(f.Path, chosen)) ?? files[0];
        await ShowFileAsync();
    }

    private async Task ShowFileAsync()
    {
        if (Selected is { } row && fileList?.SelectedItem is HistoryDifference file)
        {
            await ShowDiffAsync(row.Set, file.Path, file.Then, Before(row));
        }
    }

    /// <summary>A row's version, as the diff's left side names it.</summary>
    private static string Before(HistoryRow row) => row.IsLabel ? $"{row.Title} · {When(row)}" : $"Before {row.Title} · {When(row)}";

    /// <summary>A version of a file beside the file now: the open file's own text, so an arrow puts a change back in it, else
    /// the disk's, read-only; empty where the file is gone.</summary>
    private async Task ShowDiffAsync(long set, string path, string? version, string title)
    {
        if (shownDiff == (set, path, version) && Diff is not null)
        {
            return;
        }
        int show = ++shows;
        string? before = version is null ? string.Empty : await BackgroundWork.Run(() => TextOf(version));
        if (show != shows || closed)
        {
            return;
        }
        // Pruned away, the version is no empty file to put back: it is said to be gone, and nothing is offered.
        if (before is null)
        {
            ShowNothing(VersionGone);
            return;
        }
        OpenDocument? open = host.OpenOf(path);
        string? disk = open is null ? await BackgroundWork.Run(() => host.DiskText(path)) : null;
        if (show != shows || closed)
        {
            return;
        }
        // Closed while its text was read, the file is shown from the disk.
        open = open is not null && host.OpenOf(path) == open ? open : null;
        bool exists = open is not null || disk is not null;
        TextDocument mine = open?.Text ?? new TextDocument(disk ?? string.Empty);
        TextSnapshot text = mine.Snapshot;
        FileDiff diff = await BackgroundWork.Run(() => FileDiff.Compare(before, text));
        if (show != shows || closed || away)
        {
            return;
        }
        string right = !exists ? FileGone : open is not null ? "Current" : "Current (read-only)";
        DiffView view = host.Diffs.ForFile(System.IO.Path.GetFileName(path), diff, mine, open, (version is null ? FileGone : title, right), path, path,
            (null, !exists ? null : LinePlaces.OfFile(path, host.Folder?.Invoke())),
            version is null ? MergeSide.Left : !exists ? MergeSide.Right : null);
        diffHost.Content = view;
        shownDiff = (set, path, version);
    }

    private void ShowNothing(string why)
    {
        shows++;
        shownDiff = null;
        diffPlaceholder.Text = why;
        diffHost.Content = diffPlaceholder;
    }

    /// <summary>A version's text, held once read while the versions held stay under <see cref="TextsHeld"/> characters
    /// (a search through many versions of a large file reads each again rather than holding them all); null when the
    /// history no longer keeps it.</summary>
    private string? TextOf(string hash)
    {
        if (texts.TryGetValue(hash, out string? held))
        {
            return held;
        }
        string? text = store.Content(hash) is { } bytes ? FileText.FromBytes(bytes)?.Text ?? string.Empty : null;
        if (Interlocked.Add(ref textsHeld, text?.Length ?? 0) <= TextsHeld)
        {
            texts.TryAdd(hash, text);
        }
        else
        {
            Interlocked.Add(ref textsHeld, -(text?.Length ?? 0));
        }
        return text;
    }

    /// <summary>Whether the history no longer keeps a version, as one pruned away while its file was still known.</summary>
    private bool Missing(string hash) => texts.TryGetValue(hash, out string? held) ? held is null : !store.Has(hash);

    private static T Docked<T>(T control, Dock dock) where T : Control
    {
        DockPanel.SetDock(control, dock);
        return control;
    }

    /// <summary>A save's or label's row: its title (a label's strong, after its tag, the IDE's own muted beside the
    /// person's), and when it was at the right.</summary>
    private Control Row()
    {
        DockPanel line = new() { Height = ListRow.Height, LastChildFill = true };
        TextBlock time = MutedText.Of(string.Empty);
        time[DockProperty] = Dock.Right;
        time.Margin = new Thickness(Gaps.Normal, 0, Gaps.Tight, 0);
        RowIcon tag = new() { Margin = new Thickness(0, 0, Gaps.Small, 0), [DockProperty] = Dock.Left };
        TextBlock title = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        line.Children.Add(time);
        line.Children.Add(tag);
        line.Children.Add(title);
        return line.Showing<HistoryRow>(row =>
        {
            time.Text = When(row);
            tag.IsVisible = row.IsLabel;
            tag.DataKey = row.IsLabel ? IconKeys.Label : null;
            tag.ForegroundKey = row.IsLabel && row.System ? TokenKeys.TextMuted : null;
            title.Text = row.Title;
            title.Classes.Set(StyleClasses.Strong, row.IsLabel);
        });
    }

    /// <summary>A changed file's row (<see cref="ChangedFileRow"/>), its folder under the folder whose history this is.</summary>
    private Control FileRow()
    {
        ChangedFileRow row = new();
        return row.Line.Showing<HistoryDifference>(file => row.Show(file.Path, file.Kind, ChangedFileRow.Folder(PathNames.Shown(file.Path, Path)),
            lines.GetValueOrDefault((file.Then, file.Now))));
    }

    /// <summary>Counts the lines each file listed has changed, off the window's thread, the names standing without them until they are.</summary>
    private async Task CountLinesAsync()
    {
        IReadOnlyList<HistoryDifference> listed = files;
        if (fileList is null || !LinesText.AreShown(fileList) || listed.Count == 0)
        {
            return;
        }
        await BackgroundWork.Run(() =>
        {
            foreach (HistoryDifference file in listed)
            {
                if (closed || !ReferenceEquals(listed, files))
                {
                    return;
                }
                lines.GetOrAdd((file.Then, file.Now), Between);
            }
        });
        if (ReferenceEquals(listed, files) && !closed)
        {
            ReusedRows.ShowAgain(fileList);
        }

        // Read past the texts a shown diff keeps, so a folder of thousands holds none of them.
        LinesChanged? Between((string? Then, string? Now) of) => Text(of.Then) is { } then && Text(of.Now) is { } now ? LinesChanged.Between(then, now) : null;

        string? Text(string? hash) => hash is null ? string.Empty : store.Content(hash) is { Length: <= MostCounted } bytes ? FileText.FromBytes(bytes)?.Text : null;
    }

    /// <summary>The longest version whose lines are counted, in bytes: Git's lists count none longer either.</summary>
    private const int MostCounted = 16 * 1024 * 1024;
}
