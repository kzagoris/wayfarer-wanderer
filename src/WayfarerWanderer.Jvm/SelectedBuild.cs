using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>What a build, a run or tests are asked of, before it is known which of the builds in the opened folder that means
/// (<see cref="LinkedImports.SelectedAsync"/>).</summary>
public sealed class WorkSelection
{
    private readonly Func<LinkedWorkspace, OwnerChoice> choose;

    private WorkSelection(JvmOwnerKey? owner, Func<LinkedWorkspace, OwnerChoice> choose) => (Owner, this.choose) = (owner, choose);

    /// <summary>The opened folder's own build, whatever is linked.</summary>
    public static WorkSelection Opened { get; } = new(null, workspace => SelectionOwners.OfTests(workspace, TestSelector.ForModule(JvmBuildSystem.Gradle, string.Empty)));

    /// <summary>The owner it states; null for none.</summary>
    internal JvmOwnerKey? Owner { get; }

    /// <summary>What a run configuration starts.</summary>
    public static WorkSelection Of(JvmLaunchConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new(configuration.Owner, workspace => SelectionOwners.OfLaunch(workspace, configuration));
    }

    /// <summary>The tests a selector names.</summary>
    public static WorkSelection Of(TestSelector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return new(selector.Owner, workspace => SelectionOwners.OfTests(workspace, selector));
    }

    /// <summary>A module of the owner stated, or of whichever build has it.</summary>
    public static WorkSelection OfModule(JvmOwnerKey? owner, string module) => new(owner, workspace => SelectionOwners.OfModule(workspace, owner, module));

    /// <summary>A Gradle task of the owner stated, or of the build that has its project.</summary>
    /// <param name="owner">The owner stated.</param>
    /// <param name="problem">Why the owner a file names is none; null where it names one or says nothing.</param>
    /// <param name="task">The task, as Gradle is given it.</param>
    public static WorkSelection OfTask(JvmOwnerKey? owner, string? problem, string task) => new(owner, workspace => SelectionOwners.OfTask(workspace, owner, problem, task));

    /// <summary>A whole build: the opened folder's own where no owner is stated.</summary>
    public static WorkSelection OfBuild(JvmOwnerKey? owner) => owner is null ? Opened : OfModule(owner, "the build");

    /// <summary>Whatever build a file is of.</summary>
    public static WorkSelection OfFile(string path) => new(null, workspace => SelectionOwners.OfFile(workspace, path));

    internal OwnerChoice In(LinkedWorkspace workspace) => choose(workspace);
}

/// <summary>One of the builds in the opened folder, its own or a linked one, for one piece of work: the model the work goes by, and the way to
/// ask, just before a process starts, for the one there is by then (<see cref="Now"/>). It is the window's one way to a linked build's model.</summary>
public sealed record SelectedBuild
{
    private readonly LinkedImports imports;
    private readonly SliceHealth? health;

    /// <param name="imports">The opened folder's builds.</param>
    /// <param name="slice">A link's slice; null for the opened folder's own build.</param>
    /// <param name="snapshot">Its model.</param>
    /// <param name="owner">Its owner, as a selection states it: null where nothing is linked.</param>
    internal SelectedBuild(LinkedImports imports, WorkspaceSlice? slice, WorkspaceSnapshot snapshot, JvmOwnerKey? owner)
    {
        this.imports = imports;
        health = slice?.Health;
        IsLink = slice is not null;
        Snapshot = snapshot;
        Owner = owner;
    }

    /// <summary>Whether it is a linked build, and not the opened folder's own.</summary>
    public bool IsLink { get; }

    /// <summary>Its model as it was chosen, whose root is the folder its wrapper is run in.</summary>
    public WorkspaceSnapshot Snapshot { get; }

    /// <summary>What a new selection of it states: null where nothing is linked, so that what is kept of it is what it was before there were links.</summary>
    public JvmOwnerKey? Owner { get; }

    /// <summary>The module or task that was asked for, without the label it may have been given with (<c>core</c> of <c>core (server)</c>).</summary>
    public string Name { get; internal init; } = string.Empty;

    /// <summary>What the build is called among those in the opened folder.</summary>
    public string Called => SelectionOwners.Called(imports, Owner);

    /// <summary>A module's name, with the build's in brackets where another build has one that reads alike.</summary>
    public string Label(string module)
    {
        LinkedWorkspace view = imports.View;
        return view.Slices.FirstOrDefault(slice => IsLink ? SelectionOwners.Same(slice.Key, Owner) : slice.Place == LinkedWorkspace.OwnPlace) is { } its ? SelectionOwners.Label(view, its, module) : module;
    }

    /// <summary>What is said of a linked build whose last import gave no model, so that an older one is used; null for a current one, and for the opened folder's own,
    /// of which its session tells.</summary>
    public string? Older => health is { State: SliceState.Stale } ? $"The last import of the linked build {Called} failed: this uses the model of the last import that read the build files." : null;

    /// <summary>Why nothing more of a linked build is started, once its link was taken away or it gave way to a build that has the same folder; null while neither is so, whatever became of
    /// its last import, and for the opened folder's own build. Trust is asked elsewhere (<see cref="WorkspaceTrust.Watch"/>).</summary>
    public string? WhyLeft()
    {
        if (!IsLink) return null;
        LinkedWorkspace view = imports.View;
        bool isLinked = view.Links.Any(link => PathNames.Same(link.Root, Owner!.Root));
        return isLinked && view.Slices.FirstOrDefault(slice => PathNames.Same(slice.Root, Owner!.Root)) is not { Health.State: SliceState.Conflict } ? null
            : SelectionOwners.OfModule(view, Owner, Name.Length > 0 ? Name : "the build").WhyNot;
    }

    /// <summary>Why files of the build are not edited now, for the last look before one is written: it is not there to run anything of either (<see cref="Now"/>), its model or a part of
    /// it is older than its build files, or a file of a linked build lies elsewhere than in its folder, as the disk has it. Null where they may be, and with nothing linked, where edits
    /// have rules of their own.</summary>
    /// <param name="files">The files to be written, there yet or not.</param>
    public string? WhyNotEdit(params IEnumerable<string> files)
    {
        if (Owner is null) return null;
        try
        {
            if (Now() is null) return $"The build of {Called} has no model now, so it is not edited.";
            if (!IsLink) WorkspaceTrust.Check(imports.View.Opened);
        }
        catch (Exception gone) when (gone is TargetChangedException or UntrustedFolderException)
        {
            return gone.Message;
        }
        SliceState? state = imports.View.Slices.FirstOrDefault(slice => IsLink ? SelectionOwners.Same(slice.Key, Owner) : slice.Place == LinkedWorkspace.OwnPlace)?.Health.State;
        return state switch
        {
            SliceState.Stale when IsLink => $"The last import of the linked build {Called} failed: its model is older than its build files, so they are not edited.",
            SliceState.Stale => $"The last import of {Called} failed: its model is older than its build files, so they are not edited.",
            SliceState.Retained => $"Some modules of {Called} could not be read, and what is known of them is of an earlier import: its build files are not edited.",
            _ => IsLink && files.FirstOrDefault(file => !PathNames.Within(PathNames.Canonical(file), Owner.Root)) is { } outside ? $"{outside} is outside the folder of the linked build {Called}, so it is not edited as a file of it." : null,
        };
    }

    /// <summary>The same for edits made from a model that was shown for a while: the build may have been read again since, but has to have the same modules, in the same files.</summary>
    /// <param name="files">The files to be written, there yet or not.</param>
    public string? WhyNotEditAsShown(IEnumerable<string> files)
    {
        if (WhyNotEdit(files) is { } whyNot) return whyNot;
        return Owner is null || imports.Builds.FirstOrDefault(build => build.IsLink == IsLink && SelectionOwners.Same(build.Owner, Owner))?.Snapshot is { } now && Shape(now).SequenceEqual(Shape(Snapshot)) ? null
            : $"The modules of {Called} are others since it was read again: open Project Structure again.";

        static IEnumerable<(JvmModuleKey, string)> Shape(WorkspaceSnapshot of) => of.Modules.Select(module => (module.Key, JvmProjectStructure.ImlOf(module)));
    }

    /// <summary>The build's model as it is when asked, for the last look before a process starts. A linked build has to be linked still, shown, trusted and in the
    /// folder it was, as has the opened folder to be trusted; null where the opened folder's own build has no model.</summary>
    /// <exception cref="TargetChangedException">The linked build is not there to run anything of, and why.</exception>
    /// <exception cref="UntrustedFolderException">Its folder or the opened one is not trusted now.</exception>
    public WorkspaceSnapshot? Now()
    {
        if (!IsLink)
        {
            return imports.Snapshot;
        }
        LinkedWorkspace view = imports.View;
        JvmOwnerKey owner = Owner!;
        OwnerChoice now = SelectionOwners.OfModule(view, owner, SelectionOwners.Called(view, owner.Root));
        if (now.Slice?.Snapshot is not { } snapshot)
        {
            throw new TargetChangedException(now.WhyNot!);
        }
        // Last, and by the disk as it is: trust may be taken back before the imports heard of it, and the folder be another by now.
        WorkspaceTrust.Check(view.Opened);
        WorkspaceTrust.Check(owner.Root);
        return PathNames.Same(PathNames.Canonical(owner.Root), owner.Root) ? snapshot
            : throw new TargetChangedException($"The folder of the linked build {SelectionOwners.Called(view, owner.Root)} leads elsewhere now, so nothing of it is run.");
    }
}

/// <summary>The build a selection is of cannot be told, or nothing of it can be run, and why: nothing was started.</summary>
public sealed class SelectionRefusedException(string whyNot) : InvalidOperationException(whyNot);

/// <summary>What is said of one of the builds in the opened folder; it has no model in it.</summary>
/// <param name="Called">What the build is called among them.</param>
/// <param name="Root">Its folder.</param>
/// <param name="System">Its build system; null where that is not known.</param>
/// <param name="State">How far its model may be relied on: current, stale, retained, failed, conflict, untrusted or importing.</param>
/// <param name="Reason">Why it is not current; null for one that is.</param>
public sealed record BuildStanding(string Called, string Root, JvmBuildSystem? System, string State, string? Reason);
