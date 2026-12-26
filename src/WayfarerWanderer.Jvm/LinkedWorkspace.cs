using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>How far the model of an owner may be relied on.</summary>
internal enum SliceState
{
    /// <summary>It is what an evaluation now would find.</summary>
    Current,

    /// <summary>It is older than the build files: the last import gave none, or it was kept from an earlier run and is being read again.</summary>
    Stale,

    /// <summary>There is none: no import gave one since the folder was opened, or was trusted again.</summary>
    Failed,

    /// <summary>It is of the last import, but for some modules that could not be read and are an earlier one's.</summary>
    Retained,

    /// <summary>Another owner has the same folder and comes first, so this one's model is not shown.</summary>
    Conflict,

    /// <summary>Its folder or the opened one is not trusted, so its model is not shown.</summary>
    Untrusted,
}

/// <summary>What is known of an owner's model.</summary>
/// <param name="State">How far it may be relied on.</param>
/// <param name="Reason">Why it is not current, for a person; null for one that is.</param>
/// <param name="LastSuccess">The workspace revision in which the model it has, or had last, was first shown as current or retained; null where none was in this run.
/// An import that finds the same model leaves it: when that was is <see cref="WorkspaceImportSession.ModelHold.AcceptedAt"/>'s to say.</param>
internal sealed record SliceHealth(SliceState State, string? Reason = null, long? LastSuccess = null);

/// <summary>One owner's part of a workspace. Never changed: another takes its place.</summary>
/// <param name="place">Where it comes among the owners: 0 for the opened folder's own build, and the links after it as they were linked.</param>
/// <param name="key">Whose it is, where that is known.</param>
/// <param name="snapshot">Its model, the very one its import session accepted; null where there is none to be shown.</param>
/// <param name="health">What is known of the model.</param>
/// <param name="claims">The folders the model has; null with no model.</param>
/// <param name="root">The owner's canonical folder, for one with no key.</param>
internal sealed class WorkspaceSlice(int place, JvmOwnerKey? key, WorkspaceSnapshot? snapshot, SliceHealth health, LinkAdmission.Holders? claims = null, string? root = null)
{
    public int Place => place;

    /// <summary>Whose it is; null for the opened folder where it could not be told which build it has.</summary>
    public JvmOwnerKey? Key => key;

    /// <summary>The owner's canonical folder.</summary>
    public string Root { get; } = key?.Root ?? root ?? throw new ArgumentNullException(nameof(root));

    public WorkspaceSnapshot? Snapshot => snapshot;

    public SliceHealth Health => health;

    internal LinkAdmission.Holders? Claims { get; } = snapshot is null ? null : claims ?? new([snapshot]);

    /// <summary>For one in <see cref="SliceState.Conflict"/> with another, what it is again once the other lets go.</summary>
    internal WorkspaceSlice? Withheld { get; private init; }

    /// <summary>What the owner itself has, whether or not another comes first.</summary>
    internal WorkspaceSlice Own => Withheld ?? this;

    /// <summary>The same of an owner that comes at another place now.</summary>
    internal WorkspaceSlice MovedTo(int other) => other == place ? this : new(other, key, snapshot, health, Claims, Root);

    internal static WorkspaceSlice InConflict(WorkspaceSlice own, string reason) =>
        new(own.Place, own.Key, null, new(SliceState.Conflict, reason, own.Health.LastSuccess), root: own.Root) { Withheld = own };
}

/// <summary>
/// The opened folder and the builds linked in it, as they stood at one moment. It has no root, build system or build file of its own:
/// each is an owner's, and asked of its slice. Never changed: a change of one owner makes the next revision, in which the other owners'
/// slices are the same objects.
/// </summary>
/// <param name="Revision">Which merge it came of, 0 before the first. Compared with no session's generation.</param>
/// <param name="Opened">The canonical opened folder.</param>
/// <param name="Slices">The owners there is something to say of: the opened folder's own build, if it has one, then the links as they were linked.</param>
internal sealed record LinkedWorkspace(long Revision, string Opened, IReadOnlyList<WorkspaceSlice> Slices)
{
    /// <summary>The place of the opened folder's own build.</summary>
    public const int OwnPlace = 0;

    /// <summary>Why the list of linked builds does not read, so that none is linked, for a person; null where it does, or there is none.</summary>
    public string? ListProblem { get; private init; }

    /// <summary>The builds that are linked, as they were linked: those too that have no slice yet, as none of their imports has ended.</summary>
    public IReadOnlyList<JvmOwnerKey> Links { get; private init; } = [];

    /// <summary>This workspace, with these builds linked; this very one where they are already. Nothing was merged, so the revision is the same.</summary>
    public LinkedWorkspace Linking(IReadOnlyList<JvmOwnerKey> links) => Links.SequenceEqual(links) ? this : this with { Links = links };

    /// <summary>The next workspace, of a list of links that does not read, or does again; this very one where that is so already.</summary>
    public LinkedWorkspace WithList(string? problem) => ListProblem == problem ? this : this with { Revision = Revision + 1, ListProblem = problem };

    /// <summary>The next workspace, whose owners come at other places; the later ones give way as if they had been linked so.</summary>
    /// <param name="places">The place each has now, by the one it had.</param>
    public LinkedWorkspace Moved(IReadOnlyDictionary<int, int> places) =>
        Judged([.. Slices.Select(slice => slice.Own).Select(slice => slice.MovedTo(places.GetValueOrDefault(slice.Place, slice.Place))).OrderBy(slice => slice.Place)]);

    public static LinkedWorkspace Of(string opened) => new(0, LinkAdmission.Folder(opened), []);

    public WorkspaceSlice? At(int place) => Slices.FirstOrDefault(slice => slice.Place == place);

    /// <summary>The next workspace, in which one owner has what is given; this very one where that changes nothing. Which revision the
    /// owner's model was first good in is told here, whatever the given health says of it: a model kept from an earlier run and shown as stale is so once an import finds it again.</summary>
    public LinkedWorkspace With(WorkspaceSlice given)
    {
        WorkspaceSlice? last = At(given.Place)?.Own;
        bool isNew = given.Snapshot is not null && !ReferenceEquals(given.Snapshot, last?.Snapshot);
        SliceHealth health = given.Health with
        {
            LastSuccess = (isNew || given.Snapshot is not null && last?.Health.LastSuccess is null) && given.Health.State is (SliceState.Current or SliceState.Retained) ? Revision + 1 : last?.Health.LastSuccess,
        };
        WorkspaceSlice now = last is not null && last.Key == given.Key && last.Health == health && ReferenceEquals(last.Snapshot, given.Snapshot)
            ? last : new(given.Place, given.Key, given.Snapshot, health, given.Claims, given.Root);
        return Judged([.. Slices.Select(slice => slice.Own).Where(slice => slice.Place != given.Place).Append(now).OrderBy(slice => slice.Place)]);
    }

    /// <summary>The next workspace, without an owner; this very one where it is not there.</summary>
    public LinkedWorkspace Without(int place) => Judged([.. Slices.Select(slice => slice.Own).Where(slice => slice.Place != place)]);

    /// <summary>Of owners that have a folder in common the first stands: the opened folder's own, then the one linked first. One that gave
    /// way to another takes no folder from a third.</summary>
    private LinkedWorkspace Judged(IReadOnlyList<WorkspaceSlice> owners)
    {
        List<WorkspaceSlice> slices = [], standing = [];
        foreach (WorkspaceSlice own in owners)
        {
            string? conflict = own.Health.State == SliceState.Untrusted ? null : standing.Select(first => Conflict(first, own)).FirstOrDefault(why => why is not null);
            if (conflict is null)
            {
                standing.Add(own);
                slices.Add(own);
                continue;
            }
            slices.Add(At(own.Place) is { Withheld: { } withheld } same && ReferenceEquals(withheld, own) && same.Health.Reason == conflict ? same : WorkspaceSlice.InConflict(own, conflict));
        }
        return slices.SequenceEqual(Slices, ReferenceEqualityComparer.Instance) ? this : this with { Revision = Revision + 1, Slices = slices };
    }

    /// <summary>Why two owners cannot both stand: the later one's folder is a build or module of the first's model, or the first's of the
    /// later one's, or both models have a third one. Null where they can.</summary>
    private string? Conflict(WorkspaceSlice first, WorkspaceSlice later)
    {
        if (PathNames.Same(first.Root, later.Root))
        {
            return $"{LinkAdmission.Route(later.Root, Opened)} is imported already.";
        }
        if (first.Claims?.Of(later.Root) is { } holder)
        {
            return LinkAdmission.Covered(LinkAdmission.Route(later.Root, Opened), holder, Opened);
        }
        string route = LinkAdmission.Route(later.Root, Opened);
        if (later.Claims?.Of(first.Root) is not null)
        {
            string whose = first.Place == OwnPlace ? "the opened folder" : $"{LinkAdmission.Route(first.Root, Opened)}, which was linked before it";
            return $"The build in {route} has {whose}, as a part of its own. A folder is imported once.";
        }
        if (later.Claims is { } claims && first.Claims?.SharedWith(claims) is { } shared)
        {
            string both = LinkAdmission.Route(shared.Folder, Opened);
            return $"The build in {route} has {both}, as a part of its own. {LinkAdmission.Covered(both, shared.Holder, Opened)}";
        }
        return null;
    }
}
