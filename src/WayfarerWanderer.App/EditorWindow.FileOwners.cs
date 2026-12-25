using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>What a file is of, for all the window shows and asks of it (<see cref="JvmFileOwners"/>): one read of the session's model as it stands,
/// which asks nothing of the disk and waits for nothing. What was shown before the model's answers were made is asked again once they are.</summary>
public sealed partial class EditorWindow
{
    /// <summary>What was answered of the files asked for last, as menus, buttons, the gutter and the status bar ask of the shown ones again and again: of one
    /// snapshot, and with its answers made or all without.</summary>
    private readonly Dictionary<string, (JvmFileOwners Owners, bool Ready)> ownersKept = new(StringComparer.Ordinal);

    private (WorkspaceSnapshot? Of, bool Ready) ownersOf;

    /// <summary>What a file is of in the model of its build (<see cref="BuildOf"/>), or, of one in none, in the opened folder's own; null with no model, and where its build cannot be told.</summary>
    internal JvmFileOwners? OwnersOf(string path)
    {
        WorkspaceSnapshot? own = Session?.Snapshot;
        (SelectedBuild? of, string? whyNot) = OwnerAt(path);
        if (whyNot is not null || (of?.Snapshot ?? own) is not { } snapshot)
        {
            return null;
        }
        bool ownReady = own?.ReadyQueries is not null, ready = snapshot.ReadyQueries is not null;
        if (ownersOf.Ready != ownReady || !ReferenceEquals(ownersOf.Of, own) || ownersKept.Count > 50)
        {
            ownersKept.Clear();
            ownersOf = (own, ownReady);
        }
        // Of a linked build, whose model may be another while the opened folder's is not.
        if (ownersKept.TryGetValue(path, out var kept) && ReferenceEquals(kept.Owners.Snapshot, snapshot) && kept.Ready == ready)
        {
            return kept.Owners;
        }
        JvmFileOwners owners = JvmFileOwners.Of(snapshot, path);
        ownersKept[path] = (owners, ready);
        return owners;
    }

    /// <summary>The module the open file is of; null with no file open, and for one of no module.</summary>
    private JvmModule? OpenFileModule() => SourcePath is { } path ? OwnersOf(path)?.Module : null;

    private void ForgetOwners()
    {
        ownersKept.Clear();
        ownersOf = default;
        outsideTheBuild = default;
        profilesOff.Clear();
        explorerTarget = null;
        resolvedTestCases.Clear();
    }

    /// <summary>The model's answers were made: what the window shows of its files is asked again.</summary>
    private void AskOwnersAgain()
    {
        UiThread.Check();
        outsideTheBuild = default;
        ShowLanguage();
        foreach (EditorGroup group in splits.Groups)
        {
            group.RunMarks.Rescan();
        }
        UpdateToolbar();
        IdeErrors.Observe(SayQuickDocFooterAgainAsync());
    }
}
