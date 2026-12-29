// From Passenger 914d39e52 src/Passenger.App/MainWindow.ExistingItems.cs and MainWindow.Compare.cs, MIT
// (notices/Passenger/LICENSE): English literals; a folder of the open folder takes the files in (Wayfarer's projects list
// no items, so nothing is written into a project file), Add as Link a symbolic link in the folder to the file where it is,
// and the whole add one step of the Explorer's Undo (it has no command history over files); Compare Files opens the
// window's diff.
using Avalonia.Platform.Storage;
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.Vcs;
using WayfarerWanderer.App.Shell.Workspace;
using A = WayfarerWanderer.App.Shell.AppActions;

namespace WayfarerWanderer.App;

/// <summary>The Explorer's Add › Existing Item… and Compare Files: the files the person picks in the system's panel come
/// into a folder, those already in it said so, the rest copied in or linked from where they are by one answer for them all,
/// as one step the Explorer's Undo takes back whole; and two files chosen together, or the row's file and one picked, side
/// by side in a diff.</summary>
public sealed partial class EditorWindow
{
    /// <summary>Add Existing Item's answer that copies the files into the folder.</summary>
    public const string CopyHereAnswer = "Copy Here";

    /// <summary>Add Existing Item's answer that links them from where they are.</summary>
    public const string AddAsLinkAnswer = "Add as Link";

    /// <summary>Stands in for the system's panel in a test: the files it picks for a title, none to cancel.</summary>
    public Func<string, Task<IReadOnlyList<string>>>? PickFilesInstead { get; set; }

    /// <summary>Stands in for Add Existing Item's question in a test: its answer for the files outside the folder.</summary>
    public Func<IReadOnlyList<string>, string?>? CopyOrLinkInstead { get; set; }

    private void AddExistingItemActions()
    {
        Row(A.AddExistingItem, "Existing Item…", row => IdeErrors.Observe(AddExistingItemsAsync(row.Into!)),
            row => row.Into is null ? $"Nothing new goes in {row.Name}" : null);
        Actions.Registry.Add(new IdeAction(A.CompareFiles, "Compare Files", ExplorerGroup, c => IdeErrors.Observe(CompareAsync(RowOf(c)!)))
        {
            WhyNot = c => RowOf(c) is not { } row ? NoRow : row is { Kind: NodeKind.File, Path: not null } ? null : "Choose a file in the Project tool window",
            TitleIn = c => RowOf(c) is { } row && ComparedPair(row) is not null ? "Compare Files" : "Compare With…",
            KeysOf = () => AppActions.KeysIn(A.CompareFiles) is var keys && keys != A.CompareFiles ? keys : null,
            Words = ["Compare With", "Diff Files"],
        });
    }

    /// <summary>The files the system's panel picks, none where it was given up.</summary>
    private async Task<IReadOnlyList<string>> PickFilesAsync(string title, bool many)
    {
        if (PickFilesInstead is { } instead)
        {
            return await instead(title);
        }
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = many,
            SuggestedStartLocation = Session is null ? null : await StorageProvider.TryGetFolderFromPathAsync(Session.Root),
        });
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }

    /// <summary>Add Existing Item on a folder: the files picked come into it, those already there said so, the rest asked of
    /// once, copied in or linked.</summary>
    private async Task AddExistingItemsAsync(string into)
    {
        string named = Path.GetFileName(Path.TrimEndingDirectorySeparator(into));
        IReadOnlyList<string> picked = await PickFilesAsync($"Add Existing Item to '{named}'", many: true);
        if (picked.Count == 0)
        {
            return;
        }
        string canonical = PathNames.Canonical(into);
        List<string> outside = [.. picked.Select(PathNames.Canonical).Distinct(PathNames.Comparer).Where(f => !PathNames.Within(f, canonical))];
        bool link = false;
        if (outside.Count > 0)
        {
            string? answer = CopyOrLinkInstead is { } instead ? instead(outside)
                : await new ChoiceDialog("Add Existing Item",
                    $"Copy {Plural.Listed([.. outside.Select(Path.GetFileName).OfType<string>()])} into {named}, or link {(outside.Count == 1 ? "it" : "them")} from where {(outside.Count == 1 ? "it is" : "they are")}?",
                    [CopyHereAnswer, AddAsLinkAnswer], CopyHereAnswer).ShowDialog<string?>(this);
            if (answer is null)
            {
                return;
            }
            link = answer == AddAsLinkAnswer;
        }
        await AddExistingItemsAsync(into, picked, link);
    }

    /// <summary>Files taken into a folder of the open folder: one inside it already said so; the rest copied in (a name
    /// taken there replaced only once the person agrees, the file replaced to the Trash) or, as <paramref name="link"/> says,
    /// linked from where they are by a symbolic link of the file's name (a name taken there refused). One step of the
    /// Explorer's Undo takes back the whole add: what it made to the Trash, what it replaced back. The last added is chosen
    /// in the Explorer, the line under its rows saying what came in and what not. Answers with what it added.</summary>
    public async Task<IReadOnlyList<string>> AddExistingItemsAsync(string into, IReadOnlyList<string> files, bool link)
    {
        into = PathNames.Canonical(into);
        string named = Path.GetFileName(Path.TrimEndingDirectorySeparator(into));
        List<string> added = [];
        List<Trashed> replaced = [];
        List<string> said = [];
        HashSet<string> going = new(PathNames.NamesIn(into));
        foreach (string file in files.Select(PathNames.Canonical).Distinct(PathNames.Comparer))
        {
            string name = Path.GetFileName(file);
            if (PathNames.Within(file, into))
            {
                said.Add($"{name} is in {named} already");
                continue;
            }
            if (!File.Exists(file))
            {
                said.Add($"{name} is not there");
                continue;
            }
            if (!going.Add(name))
            {
                said.Add($"{name} is the name of another file added");
                continue;
            }
            string target = Path.Combine(into, name);
            bool replacing = Stands(target);
            if (replacing)
            {
                if (link || Directory.Exists(target))
                {
                    said.Add($"{name} is already in {named}");
                    continue;
                }
                // An open file's unsaved edits are never thrown away by a replace that only the disk's version comes back from.
                if (documents.TryGetValue(target, out OpenDocument? open) && open.Text.IsModified)
                {
                    said.Add($"{name} in {named} has unsaved changes: save or close it first");
                    continue;
                }
                if (!await ConfirmAsync("Add Existing Item", $"{name} is already in {named}. Replace it? It goes to the {TrashName}.", "Replace"))
                {
                    said.Add($"{name} was kept as it was");
                    continue;
                }
            }
            if (link)
            {
                try
                {
                    File.CreateSymbolicLink(target, file);
                    added.Add(target);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                {
                    said.Add($"{name} could not be linked: {error.Message}");
                }
                continue;
            }
            // The copy is made beside the file it replaces first, so a source gone or a copy failing leaves that file as it was.
            string staged = Path.Combine(into, $".{name}.{Guid.NewGuid():N}.adding");
            try
            {
                await BackgroundWork.Run(() => File.Copy(file, staged, overwrite: false));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                TryDelete(staged);
                said.Add($"{name} could not be copied: {error.Message}");
                continue;
            }
            Trashed? went = null;
            try
            {
                if (replacing)
                {
                    CaptureForHistory(target);
                    went = Trash.Move(target);
                    Forget(target);
                }
                File.Move(staged, target, overwrite: false);
                if (went is not null)
                {
                    replaced.Add(went);
                }
                added.Add(target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                TryDelete(staged);
                if (went is not null && !Stands(target))
                {
                    try
                    {
                        Trash.PutBack(went);
                    }
                    catch (Exception again) when (again is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
                    {
                        replaced.Add(went);
                    }
                }
                said.Add($"{name} could not be {(replacing ? "replaced" : "copied")}: {error.Message}");
            }
        }
        Did(new ExplorerStep(replaced, [.. added.Select(ExplorerItem.Of)]));
        if (added.Count > 0 || replaced.Count > 0)
        {
            CameOrWent([.. added, .. replaced.Select(r => r.From)]);
        }
        if (added.Count > 0)
        {
            Explorer.Reveal(added[^1]);
            said.Insert(0, $"{(link ? "Linked" : "Copied")} {Plural.Listed([.. added.Select(Path.GetFileName).OfType<string>()])} into {named}");
        }
        Explorer.Say(string.Join("; ", said));
        StatusText = Explorer.Said;
        return added;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            IdeErrors.Write($"Add Existing Item: {path} could not be removed: {error.Message}");
        }
    }

    /// <summary>The two files chosen together with a row, the row's among them, in the order chosen; null for any other choice.</summary>
    private (string Left, string Right)? ComparedPair(ExplorerNode row)
    {
        List<string> files = [.. Explorer.SelectedNodes.Where(n => n is { Kind: NodeKind.File, Path: not null }).Select(n => n.Path!)];
        return files.Count == 2 && row.Path is { } own && files.Contains(own, PathNames.Comparer) ? (files[0], files[1]) : null;
    }

    /// <summary>Compare Files on two files chosen together, Compare With… on one and a file the person picks: the first on
    /// the left, the other on the right.</summary>
    private async Task CompareAsync(ExplorerNode row)
    {
        if (ComparedPair(row) is var (left, right))
        {
            await CompareFilesAsync(left, right);
            return;
        }
        IReadOnlyList<string> picked = await PickFilesAsync($"Compare {row.Name} With", many: false);
        if (picked.Count > 0)
        {
            await CompareFilesAsync(row.Path!, PathNames.Canonical(picked[0]));
        }
    }

    /// <summary>Two files side by side in a diff, each change tinted and joined as Show Diff's are, the left's text as the
    /// editor shows it where it is open. The right side is the file's own text, open in a tab or not
    /// (<see cref="WorkingFile"/>), so an edit there is the file's. A binary file has no lines to compare, which the status line says.</summary>
    public async Task<DiffWindow?> CompareFilesAsync(string left, string right)
    {
        foreach (string path in (string[])[left, right])
        {
            if (!File.Exists(path) && !documents.ContainsKey(path))
            {
                StatusText = $"{Path.GetFileName(path)} is not there";
                return null;
            }
        }
        string? before = documents.TryGetValue(left, out OpenDocument? leftOpen) ? leftOpen.Text.Snapshot.ToString() : ReadText(left);
        (OpenDocument? open, IDisposable? lent) = WorkingFile(right);
        using IDisposable? lending = lent;
        string? after = open is null ? ReadText(right) : null;
        if (before is null || (open is null && after is null))
        {
            StatusText = $"{Path.GetFileName(before is null ? left : right)} is binary or cannot be read, so it has no lines to compare";
            return null;
        }
        TextDocument mine = open?.Text ?? new TextDocument(after!);
        TextSnapshot text = mine.Snapshot;
        FileDiff diff = await BackgroundWork.Run(() => FileDiff.Compare(before, text));
        if (open is not null && !documents.ContainsValue(open))
        {
            open = null;
        }
        string leftName = Shown(left), rightName = Shown(right);
        (string Left, string Right) titles = (leftName, open is not null ? rightName : $"{rightName} (read-only)");
        return ShowDiff(new DiffContent($"{Path.GetFileName(left)} and {Path.GetFileName(right)}", $"compare\n{left}\n{right}", right, open,
            () => Diffs.ForFile(Path.GetFileName(right), diff, mine, open, titles, left, right, (FilePlace(left), FilePlace(right)))));

        string Shown(string path) => Session?.Root is { } root && PathNames.Within(path, root) ? Path.GetRelativePath(root, path) : path;
    }
}
