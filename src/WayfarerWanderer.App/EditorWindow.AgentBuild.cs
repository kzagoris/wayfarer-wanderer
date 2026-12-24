using Passenger.Core;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.App;

/// <summary>What an agent's build, run, test and Hot Reload tools ask of <see cref="ProjectSession"/> and the window's
/// tool windows: resolving modules and run configurations, checking JDKs, discovering JUnit tests from source roots, and
/// keeping the Build, Run and Tests tool windows showing what the agent started.</summary>
public sealed partial class EditorWindow
{
    /// <summary>A test hold after an agent's launch preparation, before it saves files or starts work.</summary>
    internal Func<Task>? AgentLaunchPrepared { get; set; }

    /// <summary>Resolves a launch target for an agent's run or debug_start: a saved Gradle configuration (run only), a
    /// module:class or class name from the snapshot, or the window's current selection when <paramref name="configuration"/>
    /// is null. Optional <paramref name="arguments"/> replace the configuration's program arguments.</summary>
    internal async Task<(GradleRunConfiguration? Gradle, JvmLaunchConfiguration? Main, string Label)> ResolveAgentLaunchAsync(
        string? configuration, string? arguments, bool forDebug, CancellationToken cancel)
    {
        UiThread.Check();
        await ShellReady.Landed.WaitAsync(cancel);
        ProjectSession session = Session ?? throw new InvalidOperationException(Refusals.NoFolder);
        WorkspaceSnapshot snapshot = session.Snapshot ?? throw new InvalidOperationException(session.WhyNoBuild ?? $"{session.Name}'s project has not been imported yet");
        IReadOnlyList<string>? parsedArgs = arguments is null ? null : VmOptionsLine.Split(arguments);
        GradleRunConfigurations.Contents? gradleRuns = snapshot.BuildSystem == JvmBuildSystem.Gradle ? session.GradleRuns.Read() : null;

        if (string.IsNullOrWhiteSpace(configuration))
        {
            if (gradleRuns is not null && gradleRuns.Configurations.FirstOrDefault(c => c.Id == gradleRuns.Selected) is { } selectedGradle)
            {
                if (forDebug)
                {
                    throw new InvalidOperationException($"'{selectedGradle.Name}' is a Gradle task configuration, which supports run rather than debug_start: name a main class configuration instead");
                }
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
            return (null, adjustedMain, current.MainClass);
        }

        string wanted = configuration.Trim();
        if (gradleRuns is not null && gradleRuns.Configurations.FirstOrDefault(c => string.Equals(c.Name, wanted, StringComparison.OrdinalIgnoreCase)) is { } namedGradle)
        {
            if (forDebug)
            {
                throw new InvalidOperationException($"'{namedGradle.Name}' is a Gradle task configuration, which supports run rather than debug_start: name a main class configuration instead");
            }
            GradleRunConfiguration adjusted = parsedArgs is null ? namedGradle : namedGradle with { Arguments = [.. parsedArgs] };
            return (adjusted, null, namedGradle.Name);
        }

        if (snapshot.MainClasses.Count == 0)
        {
            throw new InvalidOperationException("No main class was found in this workspace");
        }
        if (MainCalled(snapshot, wanted) is not { } unsaved)
        {
            IReadOnlyList<string> known = AgentRunConfigurations();
            throw new ArgumentException(known.Count == 0
                ? $"No run configuration '{wanted}' was found"
                : $"No run configuration '{wanted}' was found; workspace lists: {string.Join(", ", known)}");
        }
        JvmLaunchConfiguration baseConfig = JvmTarget.Saved(await session.Launches.ListAsync(cancel), snapshot, unsaved) ?? unsaved;
        JvmLaunchConfiguration finalConfig = parsedArgs is null ? baseConfig : baseConfig with { Arguments = parsedArgs };
        return (null, finalConfig, $"{snapshot.Module(unsaved.Module)!.Name}: {unsaved.MainClass}");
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
        (JvmModule Module, JvmMainClass Main)[] called = [.. listed.Where(one => string.Equals(one.Main.ClassName, name, StringComparison.Ordinal))];
        if (called.Length == 0) called = [.. listed.Where(one => string.Equals(one.Main.ClassName, name, StringComparison.OrdinalIgnoreCase))];
        if (called.Length == 0) called = [.. listed.Where(one => string.Equals(SimpleName(one.Main.ClassName), name, StringComparison.OrdinalIgnoreCase))];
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
        Task<ProcessResult> running = session.RunSavedGradleTaskAsync(configuration.Task, configuration.Arguments, $"Running {configuration.Name}…");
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
        RunTool.Console.Reset();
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
        DebugTool.Console.Reset();
        Task running = session.DebugAsync(configuration, useGiven: true);
        UpdateToolbar();
        _ = running.ContinueWith(_ => UiThread.Post(UpdateToolbar), TaskScheduler.Default);
        return running;
    }

    /// <summary>Stops any active build, run, test, debug or import in the current session, waits for a program asked to end
    /// to do so, and refreshes the toolbar: how it went, in words; null where nothing ran.</summary>
    internal async Task<string?> StopForAgentAsync(CancellationToken cancel)
    {
        UiThread.Check();
        if (Session is not { } session || (!session.IsRunning && !session.IsImporting))
        {
            return null;
        }
        ProgramStop? stop = session.RunningStop;
        await StopNowAsync(session);
        if (stop is not null) await stop.Finished.WaitAsync(cancel);
        UpdateToolbar();
        return stop?.Way switch
        {
            StopWay.Asked => $"Stopped. The program shut down as asked{(stop.ExitCode is int code ? $", with exit code {code}" : string.Empty)}",
            StopWay.Overran => $"Stopped. The program still ran {stop.Limit.TotalSeconds:0} s after it was asked to end, so it was ended",
            StopWay.Ended => "Stopped. The program was ended at once",
            _ => "Stopped",
        };
    }

    /// <summary>The JUnit test methods (<c>@Test</c>, <c>@ParameterizedTest</c>, <c>@RepeatedTest</c>, <c>@TestFactory</c>) of the snapshot's test sets, whatever
    /// those are called, reading open documents where open. The files are read off the window's thread. Where the project was read again meanwhile the tests are
    /// looked for in the model there is then; another folder ends the look.</summary>
    internal async Task<(WorkspaceSnapshot Of, IReadOnlyList<JunitTestSource> Tests)> DiscoverTestsForAgentAsync(ProjectSession session, CancellationToken cancel)
    {
        UiThread.Check();
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, semanticLifetime.Token);
        while (true)
        {
            WorkspaceSnapshot snapshot = session.Snapshot ?? throw new InvalidOperationException(session.WhyNoBuild ?? $"{session.Name}'s project has not been imported yet");
            string? folder = Folder;
            Func<string, string?> open = OpenSourcesNow();
            IReadOnlyList<JunitTestSource> found = [];
            try
            {
                found = await SourceScan.RunAsync(snapshot, () => SourceScan.Tests(snapshot, open, file => Mcp.AgentReach.Reads(file, folder), linked.Token), linked.Token);
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                // The folder was let go of.
            }
            if (Session != session || linked.IsCancellationRequested)
            {
                throw new InvalidOperationException("The open folder changed meanwhile");
            }
            if (ReferenceEquals(session.Snapshot, snapshot))
            {
                return (snapshot, found);
            }
            // Read again while an import runs, the project has its model once that ends.
            if (session.IsImporting)
            {
                await session.WaitForImportAsync(linked.Token);
            }
        }
    }
}
