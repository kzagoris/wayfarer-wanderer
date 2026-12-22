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
    private readonly Dictionary<string, JvmFileOwners> ownersKept = new(StringComparer.Ordinal);

    private (WorkspaceSnapshot? Of, bool Ready) ownersOf;

    /// <summary>What a file is of in the session's model; null with none.</summary>
    internal JvmFileOwners? OwnersOf(string path)
    {
        if (Session?.Snapshot is not { } snapshot)
        {
            return null;
        }
        bool ready = snapshot.ReadyQueries is not null;
        if (ownersOf.Ready != ready || !ReferenceEquals(ownersOf.Of, snapshot) || ownersKept.Count > 50)
        {
            ownersKept.Clear();
            ownersOf = (snapshot, ready);
        }
        return ownersKept.TryGetValue(path, out JvmFileOwners? kept) ? kept : ownersKept[path] = JvmFileOwners.Of(snapshot, path);
    }

    /// <summary>The module the open file is of; null with no file open, and for one of no module.</summary>
    private JvmModule? OpenFileModule() => SourcePath is { } path ? OwnersOf(path)?.Module : null;

    private void ForgetOwners()
    {
        ownersKept.Clear();
        ownersOf = default;
        outsideTheBuild = default;
        profilesOff = default;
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
