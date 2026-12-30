using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.App;

/// <summary>What an agent's build, run, test and Hot Reload tools ask of <see cref="ProjectSession"/> and the window's
/// tool windows: resolving modules and run configurations, checking JDKs, discovering JUnit tests from source roots, and
/// keeping the Build, Run and Tests tool windows showing what the agent started.</summary>
public sealed partial class EditorWindow
{
    /// <summary>A test hold after an agent's launch preparation, before it saves files or starts work.</summary>
    internal Func<Task>? AgentLaunchPrepared { get; set; }

    /// <summary>Where builds are linked, between what is to be written into a build file and the last look before it is: for tests, which change something there.</summary>
    internal Func<Task>? BuildFileEditing { get; set; }

    /// <summary>Resolves a launch target for an agent's run or debug_start: a saved Gradle configuration (run only), a
    /// module:class or class name from the snapshot, or the window's current selection when <paramref name="configuration"/>
    /// is null. Optional <paramref name="arguments"/> replace the configuration's program arguments.</summary>
    internal async Task<(GradleRunConfiguration? Gradle, JvmLaunchConfiguration? Main, string Label)> ResolveAgentLaunchAsync(
        string? configuration, string? arguments, bool forDebug, CancellationToken cancel)
    {
        UiThread.Check();
        await ShellReady.Landed.WaitAsync(cancel);
        ProjectSession session = Session ?? throw new InvalidOperationException(Refusals.NoFolder);
        if (AgentShellRun(configuration) is { } shell)
        {
            throw new InvalidOperationException($"'{shell.Name}' runs a shell command, which run alone starts: name a main class configuration instead");
        }
        if (session.Linked.Builds.Count == 0)
        {
            throw NotImported(session);
        }
        IReadOnlyList<string>? parsedArgs = arguments is null ? null : VmOptionsLine.Split(arguments);
        GradleRunConfigurations.Contents? gradleRuns = HasGradleRuns(session) ? session.GradleRuns.Read() : null;

        if (string.IsNullOrWhiteSpace(configuration))
        {
            if (WhyNotChosenRun() is { } unread)
            {
                throw new InvalidOperationException(unread);
            }
            if (SelectedGradleRun() is { } selectedGradle)
            {
                if (forDebug)
                {
                    throw new InvalidOperationException($"'{selectedGradle.Name}' is a Gradle task configuration, which supports run rather than debug_start: name a main class configuration instead");
                }
                CheckGradleRun(session, selectedGradle);
                GradleRunConfiguration adjusted = parsedArgs is null ? selectedGradle : selectedGradle with { Arguments = [.. parsedArgs] };
                return (adjusted, null, selectedGradle.Name);
            }
            if (WhyNotCurrentFile() is { } alike)
            {
                throw new InvalidOperationException(alike);
            }
            JvmLaunchConfiguration current = await CurrentLaunchAsync(cancel)
                ?? throw new InvalidOperationException("No main class was found in this workspace");
            JvmLaunchConfiguration adjustedMain = parsedArgs is null ? current : current with { Arguments = parsedArgs };
            return (null, adjustedMain, session.Linked.HasLinks && ModelOf(session, current) is { } model
                && session.Linked.Builds.FirstOrDefault(build => ReferenceEquals(build.Snapshot, model)) is { } its && model.Module(current.Module) is { } module ? $"{Said(its, module)}: {current.MainClass}" : current.MainClass);
        }

        string wanted = configuration.Trim();
        (GradleRunConfiguration? saved, wanted) = GradleRunNamed(session, gradleRuns, wanted);
        if (saved is { } namedGradle)
        {
            if (forDebug)
            {
                throw new InvalidOperationException($"'{namedGradle.Name}' is a Gradle task configuration, which supports run rather than debug_start: name a main class configuration instead");
            }
            CheckGradleRun(session, namedGradle);
            GradleRunConfiguration adjusted = parsedArgs is null ? namedGradle : namedGradle with { Arguments = [.. parsedArgs] };
            return (adjusted, null, namedGradle.Name);
        }

        if (session.GradleRuns.WhyNotRead is { } runsUnread && !wanted.Contains(':', StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Whether '{wanted}' is a saved Gradle run cannot be told. {runsUnread} A main class is named as module: class.");
        }
        if (session.Linked.Builds.All(build => build.Snapshot.MainClasses.Count == 0))
        {
            throw new InvalidOperationException("No main class was found in this workspace");
        }
        SelectedBuild of = session.Linked.Builds[0];
        JvmLaunchConfiguration? called = null;
        if (!session.Linked.HasLinks)
        {
            called = MainCalled(of.Snapshot, wanted);
        }
        else if (LinkedMain(session, wanted) is { } main)
        {
            (of, called) = main;
        }
        if (called is not { } unsaved)
        {
            IReadOnlyList<string> known = AgentRunConfigurations();
            throw new ArgumentException(known.Count == 0
                ? $"No run configuration '{wanted}' was found"
                : $"No run configuration '{wanted}' was found; workspace lists: {string.Join(", ", known)}");
        }
        JvmLaunchConfiguration baseConfig = JvmTarget.Saved(await session.Launches.ListAsync(cancel), of.Snapshot, unsaved, session.Linked) ?? unsaved;
        JvmLaunchConfiguration finalConfig = parsedArgs is null ? baseConfig : baseConfig with { Arguments = parsedArgs };
        return (null, finalConfig, $"{Said(of, of.Snapshot.Module(unsaved.Module)!)}: {unsaved.MainClass}");
    }

    /// <summary>Refuses a saved Gradle run whose build is gone or cannot be told, before anything is made ready for it.</summary>
    private static void CheckGradleRun(ProjectSession session, GradleRunConfiguration run)
    {
        if (session.Linked.Selected(WorkSelection.OfTask(run.Owner, run.OwnerProblem, run.Task)).WhyNot is { } whyNot)
        {
            throw new InvalidOperationException(whyNot);
        }
    }

    private static InvalidOperationException NotImported(ProjectSession session) => new(session.WhyNoBuild ?? $"{session.Name}'s project has not been imported yet");

    /// <summary>A module as an agent is told it, and may give it back: by its name, with its build's in brackets where builds are linked and another has one that reads alike.</summary>
    internal static string Said(SelectedBuild of, JvmModule module) => of.Owner is null ? module.Name : of.Label(of.Snapshot.Called(module.Name) is [var only] && ReferenceEquals(only, module) ? module.Name : module.Id);

    /// <summary>The build that work of an agent's which names no module is of (<see cref="ProjectBuild"/>).</summary>
    internal SelectedBuild AgentProjectBuild(ProjectSession session)
    {
        UiThread.Check();
        (SelectedBuild? of, string? whyNot) = ProjectBuild();
        return of ?? throw (whyNot is null ? NotImported(session) : session.Linked.Builds.Count > 1 ? new InvalidOperationException($"{whyNot.TrimEnd('.')}, or name a module of it") : new InvalidOperationException(whyNot));
    }

    /// <summary>The build that what an agent names is of.</summary>
    /// <exception cref="ArgumentException">It cannot be told, or there is none: with the names to give where several have it.</exception>
    internal static SelectedBuild AgentBuild(ProjectSession session, WorkSelection asked, string name)
    {
        (SelectedBuild? of, string? whyNot) = session.Linked.Selected(asked);
        IReadOnlyList<string> labels = of is null ? session.Linked.Labels(asked, name) : [];
        return of ?? throw new ArgumentException(whyNot is null ? NotImported(session).Message : labels.Count > 0 ? $"{whyNot} Name it as {string.Join(" or ", labels)}." : whyNot);
    }

    /// <summary>Refuses a module's name that is as well how a source set of another module is told (<c>core:test</c>).</summary>
    /// <exception cref="ArgumentException">It is both.</exception>
    private static void CheckNoSet(ProjectSession session, string name, WorkSelection asked)
    {
        (string Module, string Set)[] cuts = Cuts(name);
        if (cuts.Length == 0) return;
        string[] having = [.. session.Linked.Builds.Where(build => build.Snapshot.Called(name).Count > 0).Select(build => $"{name} ({build.Called})")];
        if (having.Length == 0 && session.Linked.Selected(asked).Build is null) return;
        if (cuts.FirstOrDefault(cut => HasSet(session, cut.Module, cut.Set)) is { Module: { } module, Set: var set })
        {
            throw new ArgumentException($"Which '{name}' is meant cannot be told: a module is called that, and a module '{module}' has a source set '{set}'. Name the module as {string.Join(" or ", having.DefaultIfEmpty(name))}.");
        }
    }

    /// <summary>What a name says where it is a module's and its source set's, the last colon first: both may have colons (<c>lib:core</c>, <c>execution:main</c>). None of a name longer than any is.</summary>
    private static (string Module, string Set)[] Cuts(string name) => name.Length > 2000 ? []
        : [.. Enumerable.Range(1, Math.Max(0, name.Length - 1)).Reverse().Where(at => name[at] == ':').Select(at => (name[..at], name[(at + 1)..]))];

    /// <summary>Whether a build has a module of that name, or the one of that label is a module, with a source set of that key.</summary>
    private static bool HasSet(ProjectSession session, string module, string set)
    {
        bool Has(SelectedBuild build, string name) => build.Snapshot.Called(name).Any(one => one.SourceSets.Any(its => its.Key.Name == set));
        return session.Linked.Builds.Any(build => Has(build, module)) || session.Linked.Selected(WorkSelection.OfModule(null, module)).Build is { } labelled && Has(labelled, labelled.Name);
    }

    /// <summary>Where builds are linked, the module an agent names as workspace or tests_list does, alone or with its build (<c>core (server)</c>) and its source set (<c>core (server):test</c>).</summary>
    /// <exception cref="ArgumentException">It cannot be told, or there is none.</exception>
    internal static (SelectedBuild Of, JvmModule Module, string? Set) AgentModule(ProjectSession session, string name)
    {
        WorkSelection asked = WorkSelection.OfModule(null, name);
        string? set = null;
        CheckNoSet(session, name, asked);
        if (session.Linked.Selected(asked).Build is null && session.Linked.Labels(asked, name).Count == 0)
        {
            // Those that several builds have the module of are told below that it is not known which.
            bool IsOfSeveral((string Module, string Set) cut) => session.Linked.Labels(WorkSelection.OfModule(null, cut.Module), string.Empty).Count > 0;
            (string Module, string Set)[] cuts = Cuts(name);
            (string Module, string Set)[] having = [.. cuts.Where(cut => HasSet(session, cut.Module, cut.Set) && (IsOfSeveral(cut) || session.Linked.Selected(WorkSelection.OfModule(null, cut.Module)).Build is not null))];
            if (having.Length > 1)
            {
                throw new ArgumentException($"Which source set '{name}' is cannot be told: {having.Length} modules have it");
            }
            if (having.Concat(cuts.Where(IsOfSeveral)).FirstOrDefault() is { Module: { } module } its)
            {
                (asked, set, name) = (WorkSelection.OfModule(null, module), its.Set, module);
            }
        }
        SelectedBuild of;
        try
        {
            of = AgentBuild(session, asked, name);
        }
        catch (ArgumentException none) when (session.Linked.Labels(asked, name).Count == 0)
        {
            throw new ArgumentException($"{none.Message} workspace lists: {string.Join(", ", session.Linked.Builds.SelectMany(build => build.Snapshot.Modules.Select(module => Said(build, module))))}");
        }
        return of.Snapshot.Called(of.Name) is [var only] ? (of, only, set) : throw new ArgumentException($"Which module '{name}' is cannot be told.{of.Snapshot.Meant(of.Name)}");
    }

    /// <summary>The saved Gradle run of a name, and the name without what workspace adds to it. Where builds are linked a run is taken by all it is told by, as it stands in workspace's list
    /// too, and refused where that tells another as well.</summary>
    /// <exception cref="ArgumentException">Several have it.</exception>
    private static (GradleRunConfiguration? Run, string Wanted) GradleRunNamed(ProjectSession session, GradleRunConfigurations.Contents? runs, string wanted)
    {
        if (!session.Linked.HasLinks)
        {
            return (runs?.Configurations.FirstOrDefault(run => string.Equals(run.Name, wanted, StringComparison.OrdinalIgnoreCase)), wanted);
        }
        string plain = wanted.EndsWith(ChosenRun, StringComparison.Ordinal) ? wanted[..^ChosenRun.Length] : wanted;
        bool Is(string text) => string.Equals(text, wanted, StringComparison.OrdinalIgnoreCase) || string.Equals(text, plain, StringComparison.OrdinalIgnoreCase);
        GradleRunConfiguration[] named = [.. (runs?.Configurations ?? []).Where(run => Is(run.Name) || Is(GradleRunSaid(session, runs!, run)) || Is(GradleRunListed(session, runs!, run)))];
        string[] mains = [.. LinkedMains(session).Select(one => one.Said).Where(Is)];
        return named.Length + (mains.Length > 0 ? 1 : 0) > 1
            ? throw new ArgumentException($"More than one run configuration is named '{wanted}': {string.Join(", ", [.. named.Select(run => GradleRunListed(session, runs!, run)), .. mains])}")
            : (named.FirstOrDefault(), mains.Length > 0 ? plain : wanted);
    }

    /// <summary>A saved Gradle run as workspace lists it where builds are linked: with its task and the names of its arguments, but no value of one.</summary>
    private static string GradleRunListed(ProjectSession session, GradleRunConfigurations.Contents runs, GradleRunConfiguration run)
    {
        List<string> shown = [];
        bool isValue = false;
        foreach (string argument in run.Arguments)
        {
            int equals = argument.IndexOf('=', StringComparison.Ordinal);
            shown.Add(equals >= 0 ? argument[..(equals + 1)] + CommandLineSecrets.Hidden : isValue ? CommandLineSecrets.Hidden : argument);
            isValue = argument == "--args";
        }
        return $"{GradleRunSaid(session, runs, run)} (Gradle: {CommandLineSecrets.Redact(string.Join(' ', [run.Task, .. shown]))})";
    }

    /// <summary>The main classes of every build, each as an agent is told it.</summary>
    private static IEnumerable<(SelectedBuild Of, JvmModule Module, JvmMainClass Main, string Said)> LinkedMains(ProjectSession session) =>
        session.Linked.Builds.SelectMany(build => build.Snapshot.Modules.SelectMany(module => module.MainClasses.Select(main => (build, module, main, $"{Said(build, module)}: {main.ClassName}"))));

    /// <summary>The links that an agent's module or run configuration names: by a label, or as a saved Gradle run of one.</summary>
    private static IReadOnlyList<JvmOwnerKey> AgentLinksNamed(ProjectSession session, string name)
    {
        GradleRunConfigurations.Contents? runs = HasGradleRuns(session) ? session.GradleRuns.Read() : null;
        GradleRunConfiguration[] called = [.. (runs?.Configurations ?? []).Where(run => string.Equals(run.Name, name, StringComparison.OrdinalIgnoreCase))];
        return called is [{ Owner: { } owner }] && SelectionOwners.OfLink(session.Linked, owner) is { } link ? [link] : session.Linked.Named(name);
    }

    private static string GradleRunSaid(ProjectSession session, GradleRunConfigurations.Contents runs, GradleRunConfiguration run) =>
        runs.Configurations.Any(other => other.Id != run.Id && string.Equals(other.Name, run.Name, StringComparison.OrdinalIgnoreCase)) ? $"{run.Name} ({SelectionOwners.Called(session.Linked, run.Owner)})" : run.Name;

    /// <summary>The run configurations where builds are linked: those of each build, its modules as <see cref="Said"/> has them.</summary>
    private IReadOnlyList<string> LinkedRunConfigurations(ProjectSession session)
    {
        GradleRunConfigurations.Contents? runs = HasGradleRuns(session) ? session.GradleRuns.Read() : null;
        JvmLaunchConfiguration? current = SelectedShellRun() is null && WhyNotChosenRun() is null ? CurrentLaunch() : null;
        return RunConfigurationsOf(runs, run => GradleRunListed(session, runs!, run), LinkedMains(session).Select(one =>
            (one.Said, current is not null && SelectionOwners.Same(current.Owner, one.Of.Owner) && current.Module == one.Module.Id && current.MainClass == one.Main.ClassName)));
    }

    /// <summary>Where builds are linked, the run of a main class said as <see cref="MainCalled"/> takes it, its module as <see cref="AgentModule"/> does, and the build it is of; null where none is called so.</summary>
    /// <exception cref="ArgumentException">Several are, or the module or its build cannot be told.</exception>
    private static (SelectedBuild Of, JvmLaunchConfiguration Launch)? LinkedMain(ProjectSession session, string wanted)
    {
        int colon = wanted.LastIndexOf(':');
        string named = colon > 0 ? wanted[..colon].Trim() : string.Empty, type = wanted[(colon + 1)..].Trim();
        IReadOnlyList<SelectedBuild> having = session.Linked.Builds;
        if (named.Length > 0)
        {
            // A module that several builds have is told by the class where one of them has that.
            having = [.. having.Where(build => build.Snapshot.Called(named).Count > 0)];
            CheckNoSet(session, named, WorkSelection.OfModule(null, named));
            if (having.Count < 2 || session.Linked.Named(named).Count > 0)
            {
                (SelectedBuild its, JvmModule module, string? set) = AgentModule(session, named);
                return MainCalled(its.Snapshot, $"{module.Id}{(set is null ? string.Empty : ":" + set)}: {type}") is { } launch ? (its, launch with { Owner = its.Owner }) : null;
            }
        }
        (SelectedBuild Of, JvmModule Module, JvmMainClass Main)[] called = Called([.. having.SelectMany(build => (named.Length > 0 ? build.Snapshot.Called(named) : build.Snapshot.Modules)
            .SelectMany(module => module.MainClasses.Select(main => (build, module, main))))], one => one.main.ClassName, type);
        if (called.Length == 0)
        {
            return null;
        }
        if (called.Length > 1)
        {
            throw new ArgumentException($"More than one main class matches '{wanted}': {string.Join(", ", called.Select(one => $"{Said(one.Of, one.Module)}{(called.Count(other => other.Module == one.Module && other.Main.ClassName == one.Main.ClassName) > 1 ? ":" + (JvmTarget.SetOf(one.Module, one.Main)?.Key.Name ?? one.Main.SourceSet) : string.Empty)}: {one.Main.ClassName}"))}");
        }
        // A build that could not be asked may have it too.
        JvmLaunchConfiguration only = LaunchFor(called[0].Module, called[0].Main);
        return (AgentBuild(session, WorkSelection.Of(only), $"{only.Module}"), only with { Owner = called[0].Of.Owner });
    }

    /// <summary>Those of a class name: whole, else whole in another case, else by the simple name.</summary>
    private static T[] Called<T>(IReadOnlyList<T> listed, Func<T, string> className, string name)
    {
        T[] called = [.. listed.Where(one => string.Equals(className(one), name, StringComparison.Ordinal))];
        if (called.Length == 0) called = [.. listed.Where(one => string.Equals(className(one), name, StringComparison.OrdinalIgnoreCase))];
        return called.Length > 0 ? called : [.. listed.Where(one => string.Equals(SimpleName(className(one)), name, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>The model a rename in a file is of: the opened folder's own, and where builds are linked that of the file's build.</summary>
    private WorkspaceSnapshot? RenamedIn(ProjectSession session, string file)
    {
        if (!session.Linked.HasLinks)
        {
            return session.Snapshot;
        }
        (SelectedBuild? of, string? whyNot) = session.Linked.BuildOfFile(file);
        return (whyNot ?? of?.Older) is { } refused ? throw new InvalidOperationException($"Rename was not applied: {refused}") : of?.Snapshot;
    }

    /// <summary>The run of a main class said as <c>module: class</c>, <c>module:set: class</c> for one of several source sets that have it, or by
    /// the class's name alone; of the set the import lists it in where none is said, and null where none is called so. A module is meant
    /// as it is everywhere (<see cref="JvmTarget.Named"/>), by its exact id first.</summary>
    /// <exception cref="ArgumentException">Several are, or the module cannot be told.</exception>
    internal static JvmLaunchConfiguration? MainCalled(WorkspaceSnapshot snapshot, string wanted)
    {
        // A class has no colon, and a module's id may ("lib:core").
        int colon = wanted.LastIndexOf(':');
        if (colon > 0)
        {
            string modPart = wanted[..colon].Trim(), classPart = wanted[(colon + 1)..].Trim();
            (JvmModule? module, string? whyNot) = JvmTarget.Named(snapshot, modPart);
            JvmSourceSet? set = null;
            if (module is null && snapshot.Called(modPart).Count == 0)
            {
                (JvmModule Module, JvmSourceSet Set)[] named = [.. snapshot.Modules.SelectMany(one => one.SourceSets
                    .Where(of => $"{one.Id}:{of.Key.Name}" == modPart).Select(of => (one, of)))];
                if (named.Length > 1) throw new ArgumentException($"Which source set '{modPart}' is cannot be told: {named.Length} modules have it");
                if (named.Length == 0) return null;
                (module, set) = named[0];
            }
            if (module is null) throw new ArgumentException(whyNot);
            // Of a set that is named, what the import lists in it; a class it has beside another is listed there alone.
            JvmMainClass[] mains = [.. module.MainClasses.Where(main => set is not null && JvmTarget.SetOf(module, main)?.Key == set.Key)];
            JvmLaunchConfiguration? its = (mains.Length > 0 ? Only([.. mains.Select(main => (module, main))], classPart, wanted) : null)
                ?? Only([.. module.MainClasses.Select(main => (module, main))], classPart, wanted);
            return its is not null && set is not null ? its with { SourceSet = set.Key.Name } : its;
        }
        return Only([.. snapshot.Modules.SelectMany(module => module.MainClasses.Select(main => (module, main)))], wanted, wanted);
    }

    /// <summary>The run of the one class of a name, whole or simple, among those listed; null for none.</summary>
    private static JvmLaunchConfiguration? Only(IReadOnlyList<(JvmModule Module, JvmMainClass Main)> listed, string name, string wanted)
    {
        (JvmModule Module, JvmMainClass Main)[] called = Called(listed, one => one.Main.ClassName, name);
        // With the set where one module has the class in two.
        string Said((JvmModule Module, JvmMainClass Main) one) => called.Count(other => other.Module == one.Module && other.Main.ClassName == one.Main.ClassName) > 1
            ? $"{one.Module.Id}:{JvmTarget.SetOf(one.Module, one.Main)?.Key.Name ?? one.Main.SourceSet}: {one.Main.ClassName}" : $"{one.Module.Id}: {one.Main.ClassName}";
        return called.Length switch
        {
            0 => null,
            1 => LaunchFor(called[0].Module, called[0].Main),
            _ => throw new ArgumentException($"More than one main class matches '{wanted}': {string.Join(", ", called.Select(Said))}"),
        };
    }

    private static string SimpleName(string className) =>
        className.LastIndexOf('.') is int dot and >= 0 ? className[(dot + 1)..] : className;

    internal async Task WaitForAgentLaunchPreparedAsync(CancellationToken cancel)
    {
        if (AgentLaunchPrepared is { } prepared)
        {
            await prepared();
            cancel.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Checks that the launch configuration's configured JDK is ready, throwing a clear refusal if not.</summary>
    internal void EnsureAgentLaunchJdkReady(ProjectSession session, JvmLaunchConfiguration configuration)
    {
        UiThread.Check();
        if (!LaunchJdkReady(session, configuration, out string? refused))
        {
            throw new InvalidOperationException(refused
                ?? (launchMissing is { } missing ? JdkEnvironment.Current.SayMissing([missing]) : "The launch JDK is not ready"));
        }
    }

    /// <summary>Runs a saved Gradle configuration through <see cref="ProjectSession"/> and keeps toolbar state synced.</summary>
    internal Task<ProcessResult> StartGradleRunForAgentAsync(ProjectSession session, GradleRunConfiguration configuration)
    {
        UiThread.Check();
        ToolDock.ShowBehind(ToolWindowIds.Build);
        lastLaunch = LaunchMode.Run;
        RemembersTask(session, configuration);
        Task<ProcessResult> running = session.RunGradleAsync(configuration);
        UpdateToolbar();
        _ = running.ContinueWith(_ => UiThread.Post(UpdateToolbar), TaskScheduler.Default);
        return running;
    }

    /// <summary>Starts a main class run through <see cref="ProjectSession"/> and keeps toolbar and tool windows synced.</summary>
    internal Task<ProcessResult> StartMainRunForAgentAsync(ProjectSession session, JvmLaunchConfiguration configuration)
    {
        UiThread.Check();
        ToolDock.ShowBehind(RunStartWindow(session, configuration));
        lastLaunch = LaunchMode.Run;
        lastOfBuild = configuration.Owner is null ? null : configuration;
        MainRunPage().Console.Reset();
        Task<ProcessResult> running = session.RunAsync(configuration);
        UpdateToolbar();
        _ = running.ContinueWith(_ => UiThread.Post(UpdateToolbar), TaskScheduler.Default);
        return running;
    }

    /// <summary>Starts a debug session through <see cref="ProjectSession"/> and keeps toolbar and tool windows synced.</summary>
    internal Task StartDebugForAgentAsync(ProjectSession session, JvmLaunchConfiguration configuration)
    {
        UiThread.Check();
        ToolDock.ShowBehind(ToolWindowIds.Debug);
        lastLaunch = LaunchMode.Debug;
        lastOfBuild = configuration.Owner is null ? null : configuration;
        MainDebugPage().Console.Reset();
        Task running = session.DebugAsync(configuration, useGiven: true);
        UpdateToolbar();
        _ = running.ContinueWith(_ => UiThread.Post(UpdateToolbar), TaskScheduler.Default);
        return running;
    }

    /// <summary>Stops any active build, run, test, debug or import in the current session, waits for a program asked to end
    /// to do so, and refreshes the toolbar: how it went, in words; null where nothing ran.</summary>
    /// <param name="cancel">Ends the wait.</param>
    /// <param name="program">The one program to stop, by its name; null for all that runs.</param>
    internal async Task<string?> StopForAgentAsync(CancellationToken cancel, string? program = null)
    {
        UiThread.Check();
        if (Session is not { } session || (!session.HasRunning && !session.IsImporting))
        {
            return null;
        }
        IReadOnlyList<ProgramRun> running = session.ActiveRuns;
        if (!string.IsNullOrWhiteSpace(program))
        {
            running = [RunNamed(running, program)];
        }
        // Its name and Stop before it ends: another start may have its place by then.
        (string Name, ProgramStop? Stop)[] stopped = [.. running.Select(run => (run.Name, run.Stop))];
        if (string.IsNullOrWhiteSpace(program))
        {
            await StopAllNowAsync(session);
        }
        else
        {
            running[0].RestartWaits = null;
            if (!running[0].IsBeside) rerunWaits = null;
            await session.StopRunAsync(running[0]);
        }
        await Task.WhenAll(stopped.Select(one => one.Stop?.Finished ?? Task.CompletedTask)).WaitAsync(cancel);
        UpdateToolbar();
        return stopped.Length > 1 ? string.Join("\n", stopped.Select(one => $"{one.Name}: {HowItStopped(one.Stop)}")) : HowItStopped(stopped.Length == 1 ? stopped[0].Stop : null);

        static string HowItStopped(ProgramStop? stop) => stop?.Way switch
        {
            StopWay.Asked => $"Stopped. The program shut down as asked{(stop.ExitCode is int code ? $", with exit code {code}" : string.Empty)}",
            StopWay.Overran => $"Stopped. The program still ran {stop.Limit.TotalSeconds:0} s after it was asked to end, so it was ended",
            StopWay.Ended => "Stopped. The program was ended at once",
            _ => "Stopped",
        };
    }

    /// <summary>The program whose console an agent names: the one of that name that runs, else the one that has ended; null where there is none.</summary>
    /// <exception cref="ArgumentException">Run and Debug each have an ended one of that name.</exception>
    internal ProgramRun? ProgramCalled(string name)
    {
        ProgramRun[] called = [.. Session?.Runs.Where(run => run.Program.Length > 0 && run.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) ?? []];
        if (called.Where(run => run.IsActive).ToArray() is { Length: > 0 } running) called = running;
        return called.Length > 1 ? throw new ArgumentException($"More than one program is called '{name}': ask for the console of run or of debug") : called.FirstOrDefault();
    }

    /// <summary>The program an agent names, as its tab does.</summary>
    /// <exception cref="ArgumentException">There is none of that name, or more than one.</exception>
    internal static T RunNamed<T>(IReadOnlyList<T> runs, string name)
        where T : ProgramRun
    {
        T[] called = [.. runs.Where(run => run.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))];
        return called switch
        {
            [{ } one] => one,
            [] => throw new ArgumentException(runs.Count == 0 ? $"No '{name}': nothing is running" : $"No '{name}'; there are {string.Join(", ", runs.Select(run => run.Name))}"),
            _ => throw new ArgumentException($"More than one program is called '{name}'"),
        };
    }

    /// <summary>The JUnit test methods (<c>@Test</c>, <c>@ParameterizedTest</c>, <c>@RepeatedTest</c>, <c>@TestFactory</c>) of the snapshot's test sets, whatever
    /// those are called, reading open documents where open. The files are read off the window's thread. Where the project was read again meanwhile the tests are
    /// looked for in the model there is then; another folder ends the look. They are those of each build there is, or of <paramref name="only"/>.</summary>
    internal async Task<IReadOnlyList<(SelectedBuild Of, IReadOnlyList<JunitTestSource> Tests)>> DiscoverTestsForAgentAsync(ProjectSession session, CancellationToken cancel, SelectedBuild? only = null)
    {
        UiThread.Check();
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, semanticLifetime.Token);
        while (true)
        {
            SelectedBuild[] Asked() => [.. session.Linked.Builds.Where(build => only is null || SelectionOwners.Same(build.Owner, only.Owner))];
            SelectedBuild[] builds = Asked();
            if (builds.Length == 0)
            {
                throw only?.WhyLeft() is { } left ? new InvalidOperationException(left) : NotImported(session);
            }
            string? folder = Folder;
            Func<string, string?> open = OpenSourcesNow();
            List<(SelectedBuild Of, IReadOnlyList<JunitTestSource> Tests)> found = [];
            try
            {
                foreach (SelectedBuild build in builds)
                {
                    WorkspaceSnapshot snapshot = build.Snapshot;
                    found.Add((build, await SourceScan.RunAsync(snapshot, () => SourceScan.Tests(snapshot, open, file => Mcp.AgentReach.Reads(file, folder), linked.Token), linked.Token)));
                }
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                // The folder was let go of.
            }
            if (Session != session || linked.IsCancellationRequested)
            {
                throw new InvalidOperationException("The open folder changed meanwhile");
            }
            if (Asked().Select(build => build.Snapshot).SequenceEqual(builds.Select(build => build.Snapshot), ReferenceEqualityComparer.Instance))
            {
                return found;
            }
            // Read again while an import runs, the project has its model once that ends.
            if (session.IsImporting)
            {
                await session.WaitForImportAsync(linked.Token);
            }
        }
    }
}
