namespace WayfarerWanderer.Jvm;

/// <summary>What the Java server of a folder with linked builds has its projects of: the models of all of them, as they stood together
/// (<see cref="LinkedImports.JavaModels"/>). What is made of them is given only while they stand.</summary>
public sealed class JavaModels
{
    internal JavaModels(WorkspaceHold hold)
    {
        ArgumentNullException.ThrowIfNull(hold);
        Hold = hold;
        Snapshots = [.. hold.Owners.Select(owner => owner.Snapshot)];
    }

    internal WorkspaceHold Hold { get; }

    /// <summary>Done as a server's extension is made ready, before its process starts: for tests.</summary>
    internal Func<Task>? Readying { get; set; }

    internal IReadOnlyList<WorkspaceSnapshot> Snapshots { get; }

    /// <summary>The opened folder's own; null where it has none.</summary>
    internal WorkspaceSnapshot? Own => Hold.Owners.FirstOrDefault(owner => owner.Name.Folder is null)?.Snapshot;

    /// <summary>Whether those are the very models of the very builds, whatever else changed of a build (whether it was read again in vain).</summary>
    public bool IsSame(JavaModels other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Hold.IsSame(other.Hold);
    }

    /// <summary>What a server is to be started with by now: these, where each of their builds is there still; else those that are left, which with nothing linked any more is the opened
    /// folder's own model. Null where none is left.</summary>
    internal (JavaModels? Several, WorkspaceSnapshot? Own)? Left()
    {
        if (!Hold.HasGone && Hold.Over == HoldEnd.None) return (this, Own);
        if (Hold.Newest() is not { HasGone: false } now) return null;
        if (now.IsAlone) return (null, now.Owners[0].Snapshot);
        JavaModels next = new(now);
        return (next, next.Own);
    }

    /// <summary>The models there are by now, where they stand; null where none do, or where but one build is left with nothing linked.</summary>
    internal JavaModels? Newest() => Hold.Newest() is { IsAlone: false, End: HoldEnd.None } newest ? new(newest) : null;
}
