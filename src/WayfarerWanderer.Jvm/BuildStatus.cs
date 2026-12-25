namespace WayfarerWanderer.Jvm;

/// <summary>What there is to say of a build in the opened folder.</summary>
public enum BuildCondition
{
    /// <summary>No import of it ended yet, or its only ones were cancelled.</summary>
    NotImported,

    /// <summary>Its model is what an import now would find.</summary>
    Current,

    /// <summary>Its model is older than its build files.</summary>
    Stale,

    /// <summary>Some modules of its model are an earlier one's.</summary>
    Retained,

    /// <summary>Its import failed, and there is no model.</summary>
    Failed,

    /// <summary>Another build has the same folder and comes first.</summary>
    Conflict,

    /// <summary>Its folder or the opened one is not trusted.</summary>
    Untrusted,

    /// <summary>Its folder is not there, cannot be read or is another than the one linked.</summary>
    Unavailable,

    /// <summary>Its entry in the list of linked builds does not read.</summary>
    Unread,
}

/// <summary>What a page says of one of the builds in the opened folder. It has no model in it.</summary>
/// <param name="Called">What the build is called among them.</param>
/// <param name="Root">Its folder; the opened one for an entry that does not read.</param>
/// <param name="System">Its build system; null where that is not known.</param>
/// <param name="Condition">How it stands, whether or not an import runs.</param>
/// <param name="Reason">Why it is not current; null for one that is, or that was never imported.</param>
public sealed record BuildStatus(string Called, string Root, JvmBuildSystem? System, BuildCondition Condition, string? Reason)
{
    /// <summary>Whose it is; null for the opened folder where that is not known, and for an entry that does not read.</summary>
    public JvmOwnerKey? Owner { get; init; }

    /// <summary>Whether it is the opened folder's own, which is no link.</summary>
    public bool IsOwn { get; init; }

    /// <summary>Whether an import of it runs, waits for its turn or is about to begin.</summary>
    public bool IsImporting { get; init; }

    /// <summary>When that began; null where none has yet.</summary>
    public DateTimeOffset? ImportingSince { get; init; }

    /// <summary>Whether there is a model of it that is used.</summary>
    public bool HasModel { get; init; }

    /// <summary>When that came; null for one of an earlier run, and with none.</summary>
    public DateTimeOffset? ImportedAt { get; init; }

    /// <summary>Whether the last import that was not cancelled failed.</summary>
    public bool HasFailed { get; init; }

    /// <summary>The JDK its last import could not start without; null where it could, and while it is not to be read.</summary>
    public JdkRequirement? MissingJdk { get; init; }

    /// <summary>Its entry in the list of links; null for the opened folder's own.</summary>
    internal KeptLink? Kept { get; init; }

    /// <summary>What is said of a link that is there no more.</summary>
    public const string NotLinked = "The build is not linked any more";

    /// <summary>Which link it is, in this window: another once the folder was unlinked and linked again, or has another build in the list, and the same however often it is imported. 0 for
    /// one that is no link that reads.</summary>
    public long Instance { get; init; }

    /// <summary>What tells it from every other build, whatever becomes of it, one linked later in the same folder too.</summary>
    public string Id => IsOwn ? "own" : Kept is { Build: null } entry ? $"entry {entry.Entry.GetRawText()}" : $"link {Instance}";
}

/// <summary>What was found in a folder that may be linked: its build, or why it is refused.</summary>
/// <param name="Path">The folder from the opened one, with forward slashes; null where it is refused.</param>
/// <param name="System">Its build system.</param>
/// <param name="EntryFile">The file the build starts at, from the folder.</param>
/// <param name="WhyNot">Why it is not linked; null where it can be.</param>
public sealed record LinkCandidate(string? Path, JvmBuildSystem? System, string? EntryFile, string? WhyNot)
{
    /// <summary>Why a build that was shown is not linked: the folder leads elsewhere or has another build by now.</summary>
    public const string Changed = "The build changed since it was shown";

    /// <summary>The canonical folder; null where it is refused.</summary>
    public string? Root { get; init; }
}
