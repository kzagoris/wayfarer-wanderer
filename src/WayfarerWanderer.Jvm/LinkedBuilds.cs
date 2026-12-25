using System.Text.Json;

namespace WayfarerWanderer.Jvm;

/// <summary>A build inside the opened folder that is imported beside it, on its own.</summary>
/// <param name="Root">Its canonical folder (<see cref="Passenger.Core.PathNames.Canonical"/>), as it was when it was linked.</param>
/// <param name="Path">Where it lies in the opened folder, with forward slashes. Where it was linked through a symlink or junction that
/// is that link's path, so that a link led elsewhere since is seen.</param>
/// <param name="System">The build system it was linked as.</param>
/// <param name="EntryFile">The file it starts at, with forward slashes from its folder.</param>
internal sealed record LinkedBuild(string Root, string Path, JvmBuildSystem System, string EntryFile)
{
    /// <summary>The key a model of it has.</summary>
    public JvmOwnerKey Key => new(System, Root, EntryFile);
}

/// <summary>An entry of the registry: a link, or one that does not read.</summary>
/// <param name="Build">The link; null for an entry that does not read.</param>
/// <param name="Name">What a person knows it by: its path in the opened folder, or its place in the list.</param>
/// <param name="Problem">Why it does not read; null for a link.</param>
/// <param name="Entry">The entry as the file has it, which a later write keeps.</param>
internal sealed record KeptLink(LinkedBuild? Build, string Name, string? Problem, JsonElement Entry);

/// <summary>What the registry holds. With a <paramref name="Problem"/> there are no links, and the file is not written.</summary>
internal sealed record KeptLinks(IReadOnlyList<KeptLink> Links, string? Problem)
{
    public static KeptLinks None { get; } = new([], null);
}

/// <summary>Why a folder is not linked.</summary>
internal enum LinkRefusalKind
{
    /// <summary>The path is none, or longer than any kept.</summary>
    BadPath,

    /// <summary>It is the opened folder, or linked already, by whatever name.</summary>
    Duplicate,

    /// <summary>Its canonical folder is not inside the opened one.</summary>
    Outside,

    /// <summary>No folder is there.</summary>
    Missing,

    /// <summary>The folder or the file that says which build it has does not read.</summary>
    Unreadable,

    /// <summary>The path of a kept link leads to another folder than the one linked.</summary>
    Moved,

    /// <summary>The opened folder or this one is not trusted.</summary>
    Untrusted,

    /// <summary>The build's wrapper, which an import and a build of it run, lies outside the opened folder or where nothing is trusted.</summary>
    WrapperOutside,

    /// <summary>The folder has no build.</summary>
    NoBuild,

    /// <summary>The folder's build is of another system than the one asked for or kept.</summary>
    OtherSystem,

    /// <summary>The folder leads elsewhere or has another build than was shown.</summary>
    Changed,

    /// <summary>An accepted model has the folder as a build or module of its own.</summary>
    Covered,

    /// <summary>The kept entry does not read.</summary>
    BadEntry,

    /// <summary>As many builds are linked as may be.</summary>
    TooMany,

    /// <summary>The registry does not read or could not be written.</summary>
    Registry,
}

/// <summary>Why a folder is not linked, typed and as a sentence for a person.</summary>
internal sealed record LinkRefusal(LinkRefusalKind Kind, string Reason)
{
    /// <summary>Whose the folder is, where it is refused as <see cref="LinkRefusalKind.Covered"/>.</summary>
    public LinkHolder? By { get; init; }
}

/// <summary>What of an accepted model a folder is: a build of it, or a module of that build.</summary>
internal sealed record LinkHolder(JvmBuildKey Build, JvmModuleKey? Module);

/// <summary>A folder taken as a link, or refused: one of the two is null.</summary>
internal sealed record LinkDecision(LinkedBuild? Link, LinkRefusal? Refusal);

/// <summary>A kept link looked at again: as it is now (its entry file may be another), or refused. It stays in the registry either way.</summary>
internal sealed record RestoredLink(KeptLink Kept, LinkedBuild? Link, LinkRefusal? Refusal);

/// <summary>What links are judged by. Each judgement asks both functions anew.</summary>
/// <param name="Opened">The opened folder, by any of its paths.</param>
/// <param name="Trusts">Whether a canonical folder is trusted (<see cref="Passenger.Core.WorkspaceTrust.Trusts"/>). Nothing here widens trust.</param>
/// <param name="Accepted">The models accepted so far, the opened folder's own and the links'.</param>
internal sealed record LinkScope(string Opened, Func<string, bool> Trusts, Func<IReadOnlyList<WorkspaceSnapshot>> Accepted)
{
    /// <summary>Whether the person's kept answer for a canonical folder that is to be linked is that it is not trusted. A link there is already is held to it by its trust.</summary>
    public Func<string, bool> Refuses { get; init; } = _ => false;

    /// <summary>The build that was shown, which alone is linked; null for whatever is there.</summary>
    public LinkCandidate? Shown { get; init; }

    /// <summary>Ends the judgement between two reads of the disk; one that has begun is waited for.</summary>
    public CancellationToken Stop { get; init; }
}
