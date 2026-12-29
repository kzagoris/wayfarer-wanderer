// From Passenger 914d39e52 src/Passenger.App/MainWindow.GetFromBranch.cs, MIT (notices/Passenger/LICENSE): English literals
// in place of Words. Wayfarer has no global Undo, so the files are asked about before they take the version (what is
// unsaved saved first, a file the version has none of moved to the Trash), where upstream records one Undo command.
// As upstream's d2808f43b: a file renamed since the last commit is read under its old name, and the action takes the
// Explorer's chosen file as Show History does (EditorWindow.History.cs).
using Passenger.Core;
using Passenger.Text;
using Passenger.Vcs;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Vcs;

namespace WayfarerWanderer.App;

/// <summary>Get from Branch or Tag: files take a branch's, tag's or revision's version whole, once the person agrees.</summary>
public sealed partial class EditorWindow
{
    /// <summary>The question before files take another version, while it is asked.</summary>
    public ConfirmDialog? GetFromQuestion { get; private set; }

    private void AddGetFromBranch() =>
        Actions.Registry.Add(new IdeAction(AppActions.GetFromBranch, "Get from Branch or Tag…", "Git", c => ObserveGit(ShowGetFromBranchAsync(HistoryTarget(c, fileOnly: true)!)))
        {
            WhyNot = c => WhyNotHistory(HistoryTarget(c, fileOnly: true), InExplorer(c), fileOnly: true, tracked: false),
            Words = ["Branch", "Tag", "Version", "Revision"],
        });

    /// <summary>Get from Branch or Tag…: the branches and tags to choose one of, the file then taking the one chosen's
    /// version (<see cref="GetFromAsync"/>).</summary>
    public async Task<RevisionsPopup?> ShowGetFromBranchAsync(string path)
    {
        VcsController vcs = Vcs;
        if (vcs.Repository is null)
        {
            StatusText = vcs.NoRepository;
            return null;
        }
        var asked = Asked();
        (IReadOnlyList<BranchInfo> branches, _) = await vcs.BranchTreeAsync();
        if (!StillAsked(asked))
        {
            return null;
        }
        RevisionsPopup popup = new($"Get {Path.GetFileName(path)} from Branch or Tag", branches);
        ShowSearch(popup, popup, chosen =>
        {
            if (chosen is not null)
            {
                ObserveGit(GetFromAsync(chosen.Ref.FullName, chosen.Name, [(path, path)]));
            }
        });
        return popup;
    }

    /// <summary>Each file takes <paramref name="revision"/>'s text of it (at <c>Then</c>, its path in the revision), written in
    /// that version's encoding and line breaks, the open ones showing it; a file the revision has none of goes to the
    /// Trash. Asked first, what is unsaved saved before; refused, nothing written, where a file is binary in the revision,
    /// a symbolic link in it or here (whose text is a link's target, never a file's) or, in a folder not trusted, stored
    /// through a filter. What came of it, said in the status bar.</summary>
    public async Task<VcsOutcome> GetFromAsync(string revision, string version, IReadOnlyList<(string Path, string Then)> files)
    {
        VcsController vcs = Vcs;
        if (vcs.Repository is not { } repository)
        {
            return Told(false, vcs.NoRepository);
        }
        if (files.Count == 0)
        {
            return Told(false, "No file is chosen");
        }
        // A file of another repository, or outside any, has no version here: git would read nothing and the file would
        // look absent from the branch.
        if (files.Where(f => !repository.IsInside(f.Path) || !repository.IsInside(Path.Combine(repository.Root, f.Then))).Select(f => f.Path).FirstOrDefault() is { } outside)
        {
            return Told(false, $"{Path.GetFileName(outside)} is not in the repository at {PathNames.Shown(repository.Root, null)}: Get from Branch takes this repository's files alone");
        }
        // The revision named once, as one commit every file is read at: a branch moved or gone meanwhile is said, never read
        // as having none of them.
        if (await vcs.CommitAtAsync(revision) is not { } at)
        {
            return Told(false, $"{version} names no commit any more");
        }
        if (await vcs.WhyNotWrittenOutAsync([.. files.Select(f => f.Path)]) is { } filtered)
        {
            return Told(false, filtered);
        }
        List<(string Path, FileText Text)> writes = [];
        List<string> deletes = [];
        // The files git itself says the commit has none of (added since, tracked or not), which alone may go to the Trash.
        HashSet<string>? absent = null;
        string reading = string.Empty;
        try
        {
            foreach ((string path, string named) in files)
            {
                string then = named;
                reading = path;
                if (new FileInfo(path).LinkTarget is not null)
                {
                    return Told(false, $"{Path.GetFileName(path)} is a symbolic link here: Get from Branch takes a text file's version alone");
                }
                // A file renamed since the last commit is found in the version under the name that commit has it by, before its
                // new name, where a file of the version may be another file. A name given for the version is tried first.
                string? origin = vcs.Origin(PathNames.Canonical(path)) is { } before && !PathNames.Same(before, path) ? before : null;
                FileVersion? was = null;
                if (origin is not null && PathNames.Same(Path.GetFullPath(then, repository.Root), path) && await vcs.VersionAsync(at.Hash, origin, path) is { } old)
                {
                    (was, then) = (old, origin);
                }
                was ??= await vcs.VersionAsync(at.Hash, then, path);
                if (was is null && origin is not null && !PathNames.Same(origin, then))
                {
                    (was, then) = (await vcs.VersionAsync(at.Hash, origin, path), origin);
                }
                if (was is not null && await vcs.IsLinkAtAsync(at.Hash, then))
                {
                    return Told(false, $"{Path.GetFileName(path)} is a symbolic link in {version}: Get from Branch takes a text file's version alone");
                }
                if (was is { Stored: null })
                {
                    return Told(false, $"{Path.GetFileName(path)} is binary in {version}: Get from Branch takes a text file's version alone");
                }
                if (was?.Stored is { } stored)
                {
                    writes.Add((path, stored));
                }
                else if (File.Exists(path))
                {
                    absent ??= [.. (await vcs.ChangesSinceAsync(new WorkingTreeComparison(version, at.Hash))).Where(c => c.Kind is ChangeKind.Added).Select(c => c.Path)];
                    if (!absent.Contains(path, PathNames.Comparer))
                    {
                        return Told(false, $"Git could not read {Path.GetFileName(path)} in {version}, nor say it has none: nothing was changed");
                    }
                    deletes.Add(path);
                }
            }
        }
        catch (GitUnreadException unread)
        {
            return Told(false, $"Git could not read {Path.GetFileName(reading)} in {version}: {unread.Message}. Nothing was changed");
        }
        string what = NamesListed(files.Select(f => Path.GetFileName(f.Path)));
        string lost = deletes.Count == 0 ? string.Empty : $" {NamesListed(deletes.Select(Path.GetFileName).OfType<string>())} {(deletes.Count == 1 ? "is" : "are")} not in {version} and {(deletes.Count == 1 ? "goes" : "go")} to the Trash.";
        ConfirmDialog question = new("Get from Branch or Tag",
            $"Replace {what} with {version}'s version? Your changes to {(files.Count == 1 ? "it" : "them")} since the last commit are lost; Wayfarer cannot take this back.{lost}", "Replace");
        GetFromQuestion = question;
        bool agreed;
        try
        {
            agreed = await question.ShowDialog<bool>(this);
        }
        finally
        {
            GetFromQuestion = null;
        }
        if (!agreed)
        {
            return new VcsOutcome(false, "Get from Branch was cancelled");
        }
        if (vcs != Vcs)
        {
            return new VcsOutcome(false, "The window left the folder");
        }
        if (SaveAllModified() is { } unsaved)
        {
            return Told(false, unsaved);
        }
        foreach ((string path, FileText text) in writes)
        {
            try
            {
                FileText.Save(path, text.Text, text.Encoding, text.HasBom, text.CrBreaks);
            }
            catch (Exception refused) when (refused is IOException or UnauthorizedAccessException)
            {
                vcs.ReloadOpenFiles();
                return Told(false, $"{what} did not take {version}'s version: {refused.Message}");
            }
        }
        if (deletes.Count > 0 && await TrashForGitAsync("Get from Branch", deletes) is { Left: [var why, ..] })
        {
            vcs.ReloadOpenFiles();
            return Told(false, $"{what} did not take {version}'s version: {why}");
        }
        foreach (string gone in deletes)
        {
            Forget(gone);
        }
        vcs.ReloadOpenFiles();
        await vcs.RefreshAsync();
        string[] said =
        [
            .. writes.Count == 0 ? [] : new[] { $"{NamesListed(writes.Select(w => Path.GetFileName(w.Path)))} now {(writes.Count == 1 ? "has" : "have")} {version}'s version" },
            .. deletes.Count == 0 ? [] : new[] { $"{NamesListed(deletes.Select(Path.GetFileName).OfType<string>())}, which {version} has not, went to the Trash" },
        ];
        return Told(true, string.Join("; ", said));

        VcsOutcome Told(bool succeeded, string message)
        {
            StatusText = message;
            ActionWork.Tell(succeeded, message);
            return new VcsOutcome(succeeded, message);
        }
    }

    /// <summary>Names as a sentence lists them: "a", "a and b", "a, b and c".</summary>
    private static string NamesListed(IEnumerable<string> names)
    {
        string[] all = [.. names];
        return all.Length <= 1 ? string.Concat(all) : $"{string.Join(", ", all[..^1])} and {all[^1]}";
    }
}
