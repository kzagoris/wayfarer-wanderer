using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>Whether it is known whose a selection is, and if not, why not.</summary>
internal enum OwnerAnswer
{
    /// <summary>One owner's, which has a model.</summary>
    Found,

    /// <summary>No owner has what it names.</summary>
    None,

    /// <summary>It names no owner, and it may be more than one's.</summary>
    Ambiguous,

    /// <summary>The owner it names is not linked now.</summary>
    Unlinked,

    /// <summary>The folder of the owner it names has another build system now.</summary>
    OtherSystem,

    /// <summary>Its owner has no model: it failed, is in conflict, is not trusted or is still being imported.</summary>
    NoModel,

    /// <summary>What a file says of its owner names none.</summary>
    BadOwner,
}

/// <summary>Whose a selection is.</summary>
/// <param name="Answer">Whether that is known.</param>
/// <param name="Slice">The owner's slice, with a model; null for every answer but <see cref="OwnerAnswer.Found"/>.</param>
/// <param name="WhyNot">Why there is none, for a person. Null for one that is found, and where nothing is linked and the opened folder has no
/// model: the caller says that as it does without links.</param>
internal sealed record OwnerChoice(OwnerAnswer Answer, WorkspaceSlice? Slice, string? WhyNot)
{
    /// <summary>The module or task without the label it was given with (<c>core</c> of <c>core (server)</c>).</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>For <see cref="OwnerAnswer.Ambiguous"/>, the owners it may be of that have a model, in the workspace's order.</summary>
    public IReadOnlyList<WorkspaceSlice> Candidates { get; init; } = [];
}

/// <summary>
/// Whose a selection is: of the opened folder's own build or of one linked in it. Pure functions of a <see cref="LinkedWorkspace"/>, which
/// never ask the disk. An owner that was stated is that one or none. Where none was, the one owner that has what is named is meant, and
/// where several may have it nobody is: the opened folder's own comes before no other. What the names mean inside the owner is for
/// <see cref="JvmTarget"/>. With nothing linked each is of the opened folder's own build, as it was before there were links.
/// What is public gives names and keys and no model: the window comes by a linked build's model in no way yet.
/// </summary>
public static class SelectionOwners
{
    private const string OpenedFolder = "opened folder";

    /// <summary>Whether a build is linked, whatever is known of it.</summary>
    internal static bool IsLinked(LinkedWorkspace workspace) => workspace.Links.Count > 0 || workspace.Slices.Any(slice => slice.Place != LinkedWorkspace.OwnPlace);

    /// <summary>The owner a new selection states: the slice's while a build is linked, else none, so that what is kept of it is what it was before
    /// there were links.</summary>
    internal static JvmOwnerKey? Stated(LinkedWorkspace workspace, WorkspaceSlice slice) => IsLinked(workspace) ? slice.Key : null;

    /// <summary>Whether two selections state one owner, or both none. The folder tells, and the build system; the entry file does not, as a file does
    /// not say it.</summary>
    public static bool Same(JvmOwnerKey? one, JvmOwnerKey? other) => one is null || other is null ? one is null && other is null : one.System == other.System && PathNames.Same(one.Root, other.Root);

    /// <summary>A stated owner, but null for the opened folder's own build, which a selection may name or not.</summary>
    public static JvmOwnerKey? OfLink(LinkedImports linked, JvmOwnerKey? owner)
    {
        ArgumentNullException.ThrowIfNull(linked);
        return owner is null || !OwnerInFiles.IsLink(owner, linked.View.Opened) ? null : owner;
    }

    /// <summary>What an owner is called, beside a name that two have; null is the opened folder's own build.</summary>
    public static string Called(LinkedImports linked, JvmOwnerKey? owner)
    {
        ArgumentNullException.ThrowIfNull(linked);
        LinkedWorkspace workspace = linked.View;
        return Called(workspace, owner?.Root ?? workspace.Opened);
    }

    /// <summary>What a run of a main class is called among all the builds there are.</summary>
    /// <param name="linked">The opened folder's builds.</param>
    /// <param name="snapshot">The model the run was made of.</param>
    /// <param name="launch">The run.</param>
    public static string LaunchLabel(LinkedImports linked, WorkspaceSnapshot snapshot, JvmLaunchConfiguration launch)
    {
        ArgumentNullException.ThrowIfNull(linked);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(launch);
        return LaunchLabel(linked.View, snapshot, launch);
    }

    /// <summary>What a run of a main class is called in one build alone.</summary>
    public static string LaunchLabel(WorkspaceSnapshot snapshot, JvmLaunchConfiguration launch)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(launch);
        return LaunchLabel((LinkedWorkspace?)null, snapshot, launch);
    }

    /// <summary>The source set that tests of a linked build's module ran of, as <see cref="JvmTarget.SetRan"/> tells it by that build's model.</summary>
    public static string? SetRan(LinkedImports linked, JvmOwnerKey owner, string? module, string? reported)
    {
        ArgumentNullException.ThrowIfNull(linked);
        return JvmTarget.SetRan(module is { Length: > 0 } ? linked.View.Slices.FirstOrDefault(slice => Same(slice.Key, owner))?.Snapshot?.Only(module) : null, reported);
    }

    /// <summary>Whose main class a run configuration starts.</summary>
    internal static OwnerChoice OfLaunch(LinkedWorkspace workspace, JvmLaunchConfiguration configuration)
    {
        string module = configuration.Module;
        // Every build has a root module, so that names nothing.
        string what = module is "." or ":" ? configuration.MainClass : module;
        // A module that could not be read may have the class. A class no import lists is run all the same, where one owner has the module.
        return Choose(workspace, configuration.Owner, configuration.OwnerProblem, what, NoModule(module), _ => true,
            [model => JvmTarget.Called(model, module).Any(one => one.Failed || one.MainClasses.Any(main => main.ClassName == configuration.MainClass)), model => JvmTarget.Called(model, module).Count > 0]) with { Name = module };
    }

    /// <summary>Whose tests a selector names. One that names no module is of the opened folder's own build, unless it states another.</summary>
    internal static OwnerChoice OfTests(LinkedWorkspace workspace, TestSelector selector) =>
        selector.Module.Length > 0 || selector.Owner is not null ? OfModule(workspace, selector.Owner, selector.Module) : OfOwn(workspace, "The tests");

    /// <summary>Whose module a name means. It may be said as it is labelled, <c>core (server)</c>; where that is a module's very name too, or what two owners are
    /// called, it is refused.</summary>
    internal static OwnerChoice OfModule(LinkedWorkspace workspace, JvmOwnerKey? owner, string module)
    {
        if (owner is null && IsLinked(workspace) && Labelled(workspace, module) is { Count: > 0 } read)
        {
            WorkspaceSlice[] called = [.. workspace.Slices.Where(slice => slice.Snapshot is { } model && JvmTarget.Called(model, module).Count > 0)];
            (string Plain, string Root)[] meant = Meant(workspace, read);
            if (meant.Length > 1 || meant.Length > 0 && called.Length > 0)
            {
                return new(OwnerAnswer.Ambiguous, null, $"Which '{LinkAdmission.Shown(module)}' is meant cannot be told: more than one module is told by that name.") { Name = module, Candidates = called };
            }
            if (called.Length == 0)
            {
                (string plain, string root) = meant.Length > 0 ? meant[0] : read[0];
                OwnerChoice of = OfOwner(workspace, root, null, plain);
                return (of.Slice is not { Snapshot: { } its } slice || JvmTarget.Called(its, plain).Count > 0 ? of
                    : new(OwnerAnswer.None, null, $"Module '{plain}' is not in {Described(workspace, slice.Root, slice.Key?.System)}.")) with { Name = plain };
            }
        }
        return Choose(workspace, owner, null, module, NoModule(module), _ => true, [model => JvmTarget.Called(model, module).Count > 0]) with { Name = module };
    }

    /// <summary>Those of a label's readings that may be so: the owner has the module, or has no model to tell by.</summary>
    private static (string Plain, string Root)[] Meant(LinkedWorkspace workspace, IReadOnlyList<(string Plain, string Root)> read) => [.. read.Where(one =>
        workspace.Slices.FirstOrDefault(slice => PathNames.Same(slice.Root, one.Root)) is { } slice ? slice.Snapshot is not { } model || JvmTarget.Called(model, one.Plain).Count > 0
            : workspace.Links.Any(link => PathNames.Same(link.Root, one.Root)))];

    /// <summary>The folders of the owners that a text names by their labels: <c>core (server)</c>, alone or before a colon.</summary>
    internal static IReadOnlyList<string> Named(LinkedWorkspace workspace, string text)
    {
        const int longest = 2000;
        return text.Length > longest || !IsLinked(workspace) ? [] : [.. Enumerable.Range(0, text.Length).Where(at => text[at] == ')' && (at + 1 == text.Length || text[at + 1] is ':' or ' '))
            .SelectMany(at => Labelled(workspace, text[..(at + 1)])).Select(one => one.Root).Distinct(PathNames.Comparer)];
    }

    /// <summary>Whose task a Gradle run is of. The one Gradle build with the task's project is meant; a task without a project path, or of a project no
    /// model lists, may be any Gradle build's.</summary>
    /// <param name="workspace">The workspace.</param>
    /// <param name="owner">The owner that was stated; null for none.</param>
    /// <param name="problem">Why the owner a file names is none; null where it names one or says nothing.</param>
    /// <param name="task">The task, as Gradle is given it.</param>
    internal static OwnerChoice OfTask(LinkedWorkspace workspace, JvmOwnerKey? owner, string? problem, string task)
    {
        string project = task.LastIndexOf(':') is > 0 and var end ? task[..end].Trim(':') : string.Empty;
        List<Func<WorkspaceSnapshot, bool>> has = [_ => true];
        if (project.Length > 0)
        {
            has.Insert(0, model => model.Modules.Any(module => JvmTarget.SelectorOf(model, module).Trim(':') == project));
        }
        if (owner is { System: not JvmBuildSystem.Gradle })
        {
            return new(OwnerAnswer.OtherSystem, null, $"'{LinkAdmission.Shown(task)}' is a task of Gradle, and it was chosen of a build of {Said(owner.System)}. Choose it again.") { Name = task };
        }
        return Choose(workspace, owner, problem, task, "No Gradle build is open here.", system => system is JvmBuildSystem.Gradle or null, has) with { Name = task };
    }

    /// <summary>Whose a file is: of the owner that has it in a source set, else of the one whose module lies nearest around it. One that sets of
    /// several owners have is refused, as nothing tells which is meant.</summary>
    internal static OwnerChoice OfFile(LinkedWorkspace workspace, string path)
    {
        string name = Path.GetFileName(path);
        if (!IsLinked(workspace))
        {
            return OfOwn(workspace, name);
        }
        (WorkspaceSlice Slice, JvmFileOwners Owners)[] all = [.. workspace.Slices.Where(slice => slice.Snapshot is not null).Select(slice => (slice, JvmFileOwners.Of(slice.Snapshot!, path)))];
        WorkspaceSlice[] having = [.. all.Where(one => one.Owners.All.Count > 0).Select(one => one.Slice)];
        if (having.Length > 1)
        {
            return new(OwnerAnswer.Ambiguous, null, $"Which build {name} is of cannot be told. {Several(workspace, having)} Choose a configuration that names one.") { Name = name, Candidates = having };
        }
        if (having is [var only])
        {
            return new(OwnerAnswer.Found, only, null) { Name = name };
        }
        // What a build without a model has is not known: a file in its folder is not another's for lying in that one's too.
        if (workspace.Slices.Where(slice => slice.Snapshot is null).Select(slice => (slice.Root, System: slice.Key?.System)).Concat(Awaited(workspace).Select(link => (link.Root, System: (JvmBuildSystem?)link.System)))
            .Where(one => PathNames.IsUnder(path, one.Root)).OrderByDescending(one => one.Root.Length).Take(1).ToArray() is [var without]
            && !all.Any(one => PathNames.IsUnder(one.Slice.Root, without.Root) && PathNames.IsUnder(path, one.Slice.Root)))
        {
            return OfOwner(workspace, without.Root, without.System, name) with { Name = name };
        }
        // One in a linked folder and in no module of its build is not of the module that build lies in.
        WorkspaceSlice? nearest = all.Select(one => one.Slice).Where(slice => PathNames.IsUnder(path, slice.Root)).MaxBy(slice => slice.Root.Length);
        WorkspaceSlice? around = all.Where(one => one.Owners.Around is { } module && !(nearest is not null && nearest != one.Slice && PathNames.IsUnder(nearest.Root, module.Root)))
            .OrderByDescending(one => one.Owners.Around!.Root.Length).Select(one => one.Slice).FirstOrDefault();
        return (around is not null ? new OwnerChoice(OwnerAnswer.Found, around, null) : new(OwnerAnswer.None, null, $"{name} is in no module of this project.")) with { Name = name };
    }

    /// <summary>What an owner is called: the folder of a link from the opened one, and the opened folder's own name for its own build, unless
    /// a link is called that.</summary>
    /// <param name="workspace">The workspace.</param>
    /// <param name="root">The owner's canonical folder.</param>
    internal static string Called(LinkedWorkspace workspace, string root)
    {
        if (!PathNames.Same(root, workspace.Opened))
        {
            return LinkAdmission.Route(root, workspace.Opened);
        }
        string own = LinkAdmission.Shown(Path.GetFileName(Path.TrimEndingDirectorySeparator(workspace.Opened)));
        return own.Length == 0 || workspace.Slices.Where(slice => slice.Place != LinkedWorkspace.OwnPlace).Select(slice => slice.Root).Concat(workspace.Links.Select(link => link.Root))
            .Any(link => LinkAdmission.Route(link, workspace.Opened).Equals(own, PathNames.Comparison)) ? OpenedFolder : own;
    }

    /// <summary>A module by its name, with its owner's (<see cref="Called"/>) in brackets where another owner has one that reads alike.</summary>
    internal static string Label(LinkedWorkspace workspace, WorkspaceSlice slice, string module) =>
        Others(workspace, slice).Any(other => other.Modules.Any(one => one.Name.Equals(module, StringComparison.OrdinalIgnoreCase) || one.Id.Equals(module, StringComparison.OrdinalIgnoreCase)))
            || Meant(workspace, Labelled(workspace, module)).Length > 0 ? $"{module} ({Called(workspace, slice.Root)})" : module;

    /// <summary>A run of a main class: its simple name where no other main class has that, else with its module's before it, and the owner's in
    /// brackets where that reads alike in another owner.</summary>
    /// <param name="workspace">The workspace; null for one owner alone.</param>
    /// <param name="snapshot">The model of the launch's owner; one that is no slice's stands alone.</param>
    /// <param name="launch">The run.</param>
    internal static string LaunchLabel(LinkedWorkspace? workspace, WorkspaceSnapshot snapshot, JvmLaunchConfiguration launch)
    {
        string simple = Simple(launch.MainClass);
        WorkspaceSlice? slice = workspace is null || !IsLinked(workspace) ? null : SliceOf(workspace, launch.Owner, snapshot);
        WorkspaceSnapshot of = slice?.Snapshot ?? snapshot;
        WorkspaceSnapshot[] others = slice is null ? [] : [.. Others(workspace!, slice)];
        if (others.Prepend(of).Sum(model => model.MainClasses.Count(main => Simple(main.ClassName) == simple)) <= 1)
        {
            return simple;
        }
        string label = Of(of.Module(launch.Module)?.Name ?? launch.Module);
        return slice is not null && others.Any(model => model.Modules.Any(module => module.MainClasses.Any(main => Simple(main.ClassName) == simple) && Of(module.Name) == label))
            ? $"{label} ({Called(workspace!, slice.Root)})" : label;

        string Of(string module) => string.IsNullOrEmpty(module) || module == "." ? simple : $"{module} · {simple}";
    }

    /// <summary>The slice a selection that was made of a model is of: the owner's it states, else the one whose model that is; null for neither.</summary>
    internal static WorkspaceSlice? SliceOf(LinkedWorkspace workspace, JvmOwnerKey? owner, WorkspaceSnapshot snapshot) => workspace.Slices.FirstOrDefault(slice =>
        owner is not null ? Same(slice.Key, owner) : slice.Snapshot is { } model && PathNames.Same(model.Root, snapshot.Root));

    private static string Simple(string className) => className[(className.LastIndexOf('.') + 1)..];

    private static string NoModule(string module) => $"Module '{module}' is not in this project.";

    private static IEnumerable<WorkspaceSnapshot> Others(LinkedWorkspace workspace, WorkspaceSlice slice) =>
        workspace.Slices.Where(other => other.Place != slice.Place).Select(other => other.Snapshot).OfType<WorkspaceSnapshot>();

    /// <summary>The links nothing is known of yet, as none of their imports has ended.</summary>
    private static IEnumerable<JvmOwnerKey> Awaited(LinkedWorkspace workspace) => workspace.Links.Where(link => !workspace.Slices.Any(slice => PathNames.Same(slice.Root, link.Root)));

    /// <param name="workspace">The workspace.</param>
    /// <param name="owner">The owner stated.</param>
    /// <param name="problem">Why what a file says of it names none.</param>
    /// <param name="what">What is chosen, for a person.</param>
    /// <param name="none">What is said where no owner has it.</param>
    /// <param name="may">Whether an owner of a build system may have it at all; asked with null for one that is not known.</param>
    /// <param name="has">Whether a model has it, the surest way first: a later one is asked where no model has it by those before.</param>
    private static OwnerChoice Choose(LinkedWorkspace workspace, JvmOwnerKey? owner, string? problem, string what, string none, Func<JvmBuildSystem?, bool> may, IReadOnlyList<Func<WorkspaceSnapshot, bool>> has)
    {
        if (owner is not null)
        {
            return OfOwner(workspace, owner.Root, owner.System, what);
        }
        if (problem is not null)
        {
            return new(OwnerAnswer.BadOwner, null, problem);
        }
        if (!IsLinked(workspace))
        {
            return OfOwn(workspace, what);
        }
        WorkspaceSlice[] models = [.. workspace.Slices.Where(slice => slice.Snapshot is { } model && may(model.BuildSystem))];
        string[] unknown = [.. workspace.Slices.Where(slice => slice.Snapshot is null && may(slice.Key?.System)).Select(slice => $"{Described(workspace, slice.Root, slice.Key?.System)} {Lacking(slice.Health)}"),
            .. Awaited(workspace).Where(link => may(link.System)).Select(link => $"{Described(workspace, link.Root, link.System)} is still being imported")];
        WorkspaceSlice[] having = [.. has.Select(way => models.Where(slice => way(slice.Snapshot!)).ToArray()).FirstOrDefault(found => found.Length > 0) ?? []];
        string shown = LinkAdmission.Shown(what), missing = string.Join("; ", unknown);
        return having.Length switch
        {
            0 => new(OwnerAnswer.None, null, unknown.Length == 0 ? none : $"{none} It may be in another build: {Ended(missing)}"),
            1 when unknown.Length == 0 => new(OwnerAnswer.Found, having[0], null),
            1 => new(OwnerAnswer.Ambiguous, null, $"Which '{shown}' is meant cannot be told. {Described(workspace, having[0])} has it, but these builds could not be checked: {Ended(missing)} Choose it again.") { Candidates = having },
            _ => new(OwnerAnswer.Ambiguous, null, $"Which '{shown}' is meant cannot be told. {Several(workspace, having)} Choose it again.") { Candidates = having },
        };
    }

    /// <summary>The opened folder's own build, for what was never chosen of another.</summary>
    private static OwnerChoice OfOwn(LinkedWorkspace workspace, string what) => workspace.At(LinkedWorkspace.OwnPlace) is { Snapshot: not null } own ? new(OwnerAnswer.Found, own, null)
        : IsLinked(workspace) ? OfOwner(workspace, workspace.Opened, null, what) : new(OwnerAnswer.NoModel, null, null);

    /// <param name="workspace">The workspace.</param>
    /// <param name="root">The owner's folder.</param>
    /// <param name="system">The build system it was stated with; null for whichever it has.</param>
    /// <param name="what">What is chosen, for a person.</param>
    private static OwnerChoice OfOwner(LinkedWorkspace workspace, string root, JvmBuildSystem? system, string what)
    {
        WorkspaceSlice? slice = workspace.Slices.FirstOrDefault(one => PathNames.Same(one.Root, root));
        JvmOwnerKey? key = slice is not null ? slice.Key : workspace.Links.FirstOrDefault(link => PathNames.Same(link.Root, root));
        bool isOwn = PathNames.Same(root, workspace.Opened);
        string shown = LinkAdmission.Shown(what), build = isOwn ? "The opened folder's own build" : $"The build in {LinkAdmission.Route(root, workspace.Opened)}";
        if (slice is null && key is null)
        {
            return isOwn ? new(OwnerAnswer.NoModel, null, $"The opened folder has no model of a build of its own, so '{shown}' cannot be run.")
                : new(OwnerAnswer.Unlinked, null, $"{build} is not linked now, so '{shown}' cannot be run. Link it again, or choose another.{(workspace.ListProblem is { } list ? " " + list : "")}");
        }
        if (system is { } stated && key is not null && key.System != stated)
        {
            return new(OwnerAnswer.OtherSystem, null, $"'{shown}' was chosen of a build of {Said(stated)}. {build} is of {Said(key.System)} now. Choose it again.");
        }
        return slice is null ? new(OwnerAnswer.NoModel, null, $"{build} is still being imported, so '{shown}' cannot be run yet.")
            : slice.Snapshot is null ? new(OwnerAnswer.NoModel, null, $"{build} {Ended(Lacking(slice.Health))}")
            : new(OwnerAnswer.Found, slice, null);
    }

    /// <summary>Why a slice has no model, as the end of a sentence without its stop.</summary>
    private static string Lacking(SliceHealth health)
    {
        string because = health.Reason?.TrimEnd('.', ' ') is { Length: > 0 } reason ? $": {reason}" : string.Empty;
        return health.State switch
        {
            SliceState.Failed => $"could not be imported{because}",
            SliceState.Conflict => $"is left out{because}",
            SliceState.Untrusted => "is not trusted, so nothing of it is run",
            _ => $"has no model{because}",
        };
    }

    private static string Ended(string sentence) => sentence.TrimEnd('.') + ".";

    private static string Several(LinkedWorkspace workspace, IReadOnlyList<WorkspaceSlice> having) => $"{having.Count} builds have it: {string.Join(", ", having.Select(slice => Described(workspace, slice)))}.";

    private static string Described(LinkedWorkspace workspace, WorkspaceSlice slice) => Described(workspace, slice.Root, slice.Snapshot?.BuildSystem ?? slice.Key?.System);

    private static string Described(LinkedWorkspace workspace, string root, JvmBuildSystem? system) => Called(workspace, root) + (system is { } known ? $" ({Said(known)})" : string.Empty);

    private static string Said(JvmBuildSystem system) => system switch
    {
        JvmBuildSystem.Maven => "Maven",
        JvmBuildSystem.Gradle => "Gradle",
        _ => "IntelliJ",
    };

    /// <summary>A name taken apart in every way that <see cref="Label"/> may have made it, where an owner is called what is in its brackets; a folder's name may have
    /// brackets too, and two folders may be shown alike.</summary>
    private static IReadOnlyList<(string Plain, string Root)> Labelled(LinkedWorkspace workspace, string name)
    {
        if (!name.EndsWith(')')) return [];
        (string Root, string Called)[] owners = [.. workspace.Slices.Select(slice => slice.Root).Concat(workspace.Links.Select(link => link.Root)).Append(workspace.Opened).Distinct(PathNames.Comparer).Select(root => (root, Called(workspace, root)))];
        List<(string Plain, string Root)> read = [];
        for (int at = name.IndexOf(" (", StringComparison.Ordinal); at >= 0; at = name.IndexOf(" (", at + 1, StringComparison.Ordinal))
        {
            string called = name[(at + 2)..^1];
            if (at > 0) read.AddRange(owners.Where(owner => owner.Called.Equals(called, PathNames.Comparison)).Select(owner => (name[..at], owner.Root)));
        }
        return read;
    }
}
