// From Passenger 494009d7 src/Passenger.App/Vcs/WorkingTreeComparison.cs, MIT (notices/Passenger/LICENSE).
using Passenger.Vcs;

namespace WayfarerWanderer.App.Shell.Vcs;

/// <summary>What a tab of Show Diff with Working Tree compares the working tree with: a branch or tag, by its ref, or a
/// stash, by its commit; its name as it was when the tab opened.</summary>
public sealed record WorkingTreeComparison(string Name, string Revision, StashInfo? Stash = null)
{
    public static WorkingTreeComparison Of(BranchInfo branch) => new(branch.Name, branch.Ref.FullName);

    public static WorkingTreeComparison Of(StashInfo stash) => new($"stash@{{{stash.Index}}}", stash.Commit, stash);

    /// <summary>The revision that holds a listed file as the comparison has it: a stash's files git did not track are in
    /// its third parent.</summary>
    public string RevisionOf(FileChange file) => Stash is not null && file.Kind == ChangeKind.Unversioned ? $"{Revision}^3" : Revision;

    /// <summary>The two versions a listed file's diff shows, its own of the comparison beside the file now: a branch's where
    /// the file was, a stash's as the stash has it, beside no file where the
    /// working tree has none.</summary>
    public FileVersions? VersionsOf(FileChange file)
    {
        if (Stash is null || !FileVersions.HasLines(file))
        {
            return FileVersions.Between(file, Revision, FileVersions.WorkingTree);
        }
        string local = LocalOf(file);
        return new FileVersions(file.Kind is ChangeKind.Deleted ? null : RevisionOf(file), file.Path, Path.Exists(local) ? FileVersions.WorkingTree : null, local);
    }

    /// <summary>Where the working tree has a listed file: a file a stash renamed is still at its old name until it is applied.</summary>
    public string LocalOf(FileChange file) =>
        Stash is not null && file is { Kind: ChangeKind.Renamed, From: { } from } && !File.Exists(file.Path) ? from : file.Path;

    /// <summary>What the tab says above its files.</summary>
    public string Explanation => Stash is { } stash
        ? $"Files that {Name} changes (\"{stash.Message}\"), each to compare with the working tree"
        : $"Files that differ between {Name} and the working tree";
}
