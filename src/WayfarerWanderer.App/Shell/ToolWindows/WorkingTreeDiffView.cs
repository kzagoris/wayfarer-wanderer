// From Passenger 494009d7 src/Passenger.App/ToolWindows/WorkingTreeDiffView.cs, MIT (notices/Passenger/LICENSE).
// Taken from Passenger 914d39e52: Group By in a bar over the files, which lists them under their folders; a branch's file
// taken whole by Get from Branch.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using WayfarerWanderer.App.Shell.Vcs;
using Passenger.Core;
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.ToolWindows;

/// <summary>A tab of the Git window, Show Diff with Working Tree's: the files that differ between a branch and the working
/// tree, or those a stash holds, read again while shown as the working tree changes, the first chosen; a file's diff (the
/// branch's or stash's text beside the file's) opens wherever Settings opens diffs, the list staying. Where nothing
/// differs it says so.</summary>
public sealed class WorkingTreeDiffView : DockPanel, IOwnKeys
{
    private readonly VcsController vcs;
    private readonly ChangedFileList files;
    private readonly EmptyState placeholder = new() { IsVisible = false };
    private readonly EventHandler onChanged;
    private bool stale = true;
    private bool read;
    private int loads;

    public WorkingTreeDiffView(VcsController git, WorkingTreeComparison compared)
    {
        vcs = git;
        Compared = compared;
        // A branch's or tag's file can be taken whole into the working tree; a stash's is unstashed.
        files = new ChangedFileList(() => vcs, change => compared.Stash is not null ? [] :
        [
            ListMenus.Item($"Get from {compared.Name}", () => GetFromRequested?.Invoke(this, change)),
        ]);
        files.DiffRequested += (_, change) => DiffRequested?.Invoke(this, change);
        files.OpenRequested += (_, path) => OpenRequested?.Invoke(this, path);
        files.ActionRequested += (_, action) => ActionRequested?.Invoke(this, action);
        Children.Add(ToolBars.Top(new ToolFlow { Margin = new Thickness(Gaps.Normal, Gaps.Hair), Children = { ToolFlow.Spring(), files.GroupBy.Button } }));
        Children.Add(new Panel { Children = { files.List, placeholder } });
        onChanged = (_, _) =>
        {
            // Read again now when shown, else when it next is: a tab not shown is out of the visual tree.
            stale = true;
            if (VisualRoot is not null)
            {
                IdeErrors.Observe(LoadAsync());
            }
        };
        vcs.Changed += onChanged;
        AttachedToVisualTree += (_, _) =>
        {
            if (stale)
            {
                IdeErrors.Observe(LoadAsync());
            }
        };
    }

    /// <summary>The branch or stash the working tree is compared with.</summary>
    public WorkingTreeComparison Compared { get; }

    /// <summary>The files that differ, as last read.</summary>
    public IReadOnlyList<FileChange> Files => files.Files;

    /// <summary>The list of files, its rows the person's to choose.</summary>
    public ListBox List => files.List;

    /// <summary>The files as listed: folders and files, top to bottom.</summary>
    public IReadOnlyList<ITreeRow> Rows => files.Rows;

    /// <summary>Group By over the files.</summary>
    public GroupByButton GroupBy => files.GroupBy;

    /// <summary>Chooses a file's row, as a click on it does.</summary>
    public void Choose(FileChange change) => files.Choose(change);

    /// <summary>A file to take the branch's or tag's version of, whole (Get from Branch).</summary>
    public event EventHandler<FileChange>? GetFromRequested;

    /// <summary>One of the window's actions asked for by its button (Group by Directory).</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>What it says while nothing differs.</summary>
    public string? Placeholder => placeholder.IsVisible ? placeholder.Text : null;

    /// <summary>A file's diff asked for: the branch's or stash's text beside the file's.</summary>
    public event EventHandler<FileChange>? DiffRequested;

    /// <summary>A file asked for as it is now, by its path.</summary>
    public event EventHandler<string>? OpenRequested;

    /// <summary>Reads the files that differ again, keeping the file chosen; a newer read overtakes an older one.</summary>
    public async Task LoadAsync()
    {
        int load = ++loads;
        stale = false;
        IReadOnlyList<FileChange> changed = [];
        string? unread = null;
        try
        {
            changed = await vcs.ChangesSinceAsync(Compared);
        }
        catch (GitUnreadException failed)
        {
            unread = $"Git could not read this: {failed.Message}";
        }
        if (load != loads)
        {
            return;
        }
        bool first = !read;
        read = true;
        placeholder.Text = vcs.Repository is null ? vcs.NoRepository : unread ?? "No differences";
        placeholder.IsVisible = changed.Count == 0;
        // The same files again leave the rows, their choice and their keys as they are.
        if (!changed.SequenceEqual(files.Files))
        {
            FileChange? chosen = files.Chosen;
            files.Show(changed, Compared.VersionsOf);
            files.Choose(chosen is not null && files.Files.Any(f => PathNames.Same(f.Path, chosen.Path)) ? chosen : files.First);
        }
        else
        {
            files.CountAgain();
        }
        // Opened from a menu whose list went with the tab it was in, the keys come to the first file, as nowhere else has them.
        if (first && files.Files.Count > 0 && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is null or TopLevel)
        {
            ListKeys.Hold(files.List);
        }
    }

    public bool TakesKey(KeyEventArgs e) => files.TakesKey(e);

    /// <summary>Its tab closed: it stops following the working tree.</summary>
    public void Close() => vcs.Changed -= onChanged;
}
