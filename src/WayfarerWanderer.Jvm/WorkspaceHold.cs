using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>The model of one owner in a <see cref="WorkspaceHold"/>.</summary>
/// <param name="Session">The owner's import session.</param>
/// <param name="Hold">That session's hold of its model.</param>
/// <param name="Shown">The model the workspace showed of the owner then: another than the hold's where that was accepted and not merged yet.</param>
/// <param name="Name">What the owner is called beside others.</param>
internal sealed record HeldOwner(WorkspaceImportSession Session, WorkspaceImportSession.ModelHold Hold, WorkspaceSnapshot Shown, OwnerName Name)
{
    public WorkspaceSnapshot Snapshot => Hold.Snapshot;

    /// <summary>How many imports the session had accepted by then, those among them that found the model there was.</summary>
    private long Taken { get; } = Session.Taken;

    /// <summary>Whether the owner was read again since, if only to be found the same: what is on disk of it may be another.</summary>
    public bool IsReadSince => Session.Taken != Taken;

    public bool IsSame(HeldOwner other) => Hold.IsSame(other.Hold) && ReferenceEquals(Shown, other.Shown);
}

/// <summary>
/// The models of all owners a workspace shows, as they stood when they were taken hold of (<see cref="LinkedImports.Hold"/>): each is its session's own
/// <see cref="WorkspaceImportSession.ModelHold"/>. What is made of them is put in its place only while every one of them stands and no owner came or went.
/// With no link it is the opened folder's hold, and answers as that does.
/// </summary>
/// <param name="source">Whose owners they are; null for one session with no workspace around it, which is as with no link.</param>
/// <param name="revision">The workspace's revision then. Compared with another's of the same source alone, and with no session's number.</param>
/// <param name="isAlone">Whether nothing was linked, so that it is the opened folder's hold and nothing else.</param>
/// <param name="owners">The owners with a model, in the workspace's order; never none.</param>
internal sealed class WorkspaceHold(LinkedImports? source, long revision, bool isAlone, IReadOnlyList<HeldOwner> owners)
{
    /// <summary>One session's own hold.</summary>
    public static implicit operator WorkspaceHold?(WorkspaceImportSession.ModelHold? hold) =>
        hold is null ? null : new(null, 0, true, [new(hold.Session, hold, hold.Snapshot, OwnerName.Alone)]);

    public IReadOnlyList<HeldOwner> Owners => owners;

    internal bool IsAlone => isAlone;

    /// <summary>The opened folder.</summary>
    internal string Opened => isAlone || source is null ? owners[0].Snapshot.Root : source.View.Opened;

    private (LinkedImports? Source, long Revision) Place => (source, revision);

    /// <summary>Whether that one is of the very models of the very owners, whatever else changed of the workspace between them (an owner's health).</summary>
    public bool IsSame(WorkspaceHold other) => ReferenceEquals(source, other.Place.Source) && owners.Count == other.Owners.Count
        && owners.All(owner => other.Owners.Any(owner.IsSame));

    /// <summary>Whether the workspace was so before it was as that one has it: whichever of the two is asked with later. Never of two that are the same.</summary>
    public bool IsBefore(WorkspaceHold other)
    {
        if (!ReferenceEquals(source, other.Place.Source) || IsSame(other)) return false;
        // Two of one revision part where a session accepted a model that was not merged yet. They are taken one at a time, so all owners agree on which was first.
        return !(isAlone && other.IsAlone) && revision != other.Place.Revision ? revision < other.Place.Revision
            : owners.Any(owner => other.Owners.Any(later => owner.Hold.IsBefore(later.Hold)));
    }

    /// <summary>Whether there is another to take its place: a session accepted another model since, or the owners shown are others.</summary>
    public bool IsReplaced => owners.Any(owner => owner.Hold.IsReplaced) || source?.Standing(this) == HoldEnd.Replaced;

    /// <summary>Why nothing of it may be put anywhere any more; <see cref="HoldEnd.None"/> where it may. An owner that was unlinked or lost its trust ends
    /// it, though the workspace goes on: the next hold is without that owner, and is none only once no owner is left.</summary>
    public HoldEnd End
    {
        get
        {
            HoldEnd whole = source?.Standing(this) ?? HoldEnd.None;
            if (whole is HoldEnd.Closed or HoldEnd.Untrusted) return whole;
            HoldEnd[] ends = [.. owners.Select(owner => EndOf(owner, owner.Hold.End))];
            HoldEnd over = ends.FirstOrDefault(end => end is not (HoldEnd.None or HoldEnd.Replaced));
            return over != HoldEnd.None ? over : whole != HoldEnd.None || ends.Contains(HoldEnd.Replaced) ? HoldEnd.Replaced : HoldEnd.None;
        }
    }

    /// <summary>Why the whole is over, so that no hold comes after it: the opened folder was closed, or is not trusted. That a linked build went is no such reason.
    /// With nothing linked it is <see cref="End"/>.</summary>
    internal HoldEnd Over => source is null || isAlone && !source.HasLinks ? End
        : source.Standing(this) is (HoldEnd.Closed or HoldEnd.Untrusted) and var whole ? whole : HoldEnd.None;

    /// <summary>Whether a build it is of is none of the workspace's any more: unlinked, in conflict or not trusted, or linked or trusted anew since. What was made of it is
    /// for nobody then, while one that only has another model by now is as good as any older one. Never with nothing linked.</summary>
    internal bool HasGone => source is not null && (!source.HasAll(this) || !isAlone && owners.Any(owner => owner.Hold.End is HoldEnd.Closed or HoldEnd.Untrusted));

    /// <summary>Whether one of its builds is none of the workspace's any more, as <see cref="HasGone"/> says it of all.</summary>
    internal bool HasLost(HeldOwner owner) => owner.Hold.End is HoldEnd.Closed or HoldEnd.Untrusted || source?.IsShown(owner.Session) == false;

    /// <summary>What the end of an owner's own hold is to the workspace. The session of a link is closed as the link goes or loses its trust, and the folder
    /// stays open: that is no close.</summary>
    private HoldEnd EndOf(HeldOwner owner, HoldEnd end) => end != HoldEnd.Closed || source is null || ReferenceEquals(owner.Session, source.Own) ? end
        : WorkspaceTrust.Trusts(owner.Snapshot.Root) ? HoldEnd.Replaced : HoldEnd.Untrusted;

    /// <summary>The hold of the workspace as it is now.</summary>
    internal WorkspaceHold? Newest() => source?.Hold();

    /// <summary>Whether any of the models may be older than its build files.</summary>
    public bool IsStale => owners.Any(owner => owner.Hold.IsStale);

    /// <summary>Does <paramref name="put"/> with the workspace and every session held as they are, where all of it still stands; else says why not.
    /// It is to be short, as <see cref="WorkspaceImportSession.ModelHold.Put"/> asks, and to wait for nothing that asks the workspace.</summary>
    public HoldEnd Put(Action put) => source is null ? PutHeld(put) : source.Put(this, put);

    /// <summary>Holds one session after the other, then does it.</summary>
    internal HoldEnd PutHeld(Action put, int at = 0)
    {
        if (at == owners.Count)
        {
            put();
            return HoldEnd.None;
        }
        HoldEnd rest = HoldEnd.None;
        HoldEnd own = owners[at].Hold.Put(() => rest = PutHeld(put, at + 1));
        return own != HoldEnd.None ? EndOf(owners[at], own) : rest;
    }
}
