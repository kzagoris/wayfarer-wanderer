using System.Text.RegularExpressions;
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

    /// <summary>A JUnit test method discovered from a module's test source roots before or alongside a test run.</summary>
    internal sealed record DiscoveredTest(string ModuleId, string ClassName, string MethodName, string Path, int Line)
    {
        public string FullName => $"{ClassName}.{MethodName}";
    }

    /// <summary>Resolves a launch target for an agent's run or debug_start: a saved Gradle configuration (run only), a
    /// module:class or class name from the snapshot, or the window's current selection when <paramref name="configuration"/>
    /// is null. Optional <paramref name="arguments"/> replace the configuration's program arguments.</summary>
    internal async Task<(GradleRunConfiguration? Gradle, JvmLaunchConfiguration? Main, string Label)> ResolveAgentLaunchAsync(
        string? configuration, string? arguments, bool forDebug, CancellationToken cancel)
    {
        UiThread.Check();
        ProjectSession session = Session ?? throw new InvalidOperationException(Refusals.NoFolder);
        WorkspaceSnapshot snapshot = session.Snapshot ?? throw new InvalidOperationException($"{session.Name}'s project has not been imported yet");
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

        List<(JvmModule Module, JvmMainClass Main)> candidates = [.. snapshot.Modules.SelectMany(m => m.MainClasses.Select(main => (m, main)))];
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException("No main class was found in this workspace");
        }

        (JvmModule Module, JvmMainClass Main)? matched = null;
        int colon = wanted.IndexOf(':');
        if (colon > 0)
        {
            string modPart = wanted[..colon].Trim();
            string classPart = wanted[(colon + 1)..].Trim();
            List<(JvmModule Module, JvmMainClass Main)> scoped = [.. candidates.Where(c =>
                (string.Equals(c.Module.Name, modPart, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Module.Id, modPart, StringComparison.OrdinalIgnoreCase))
                && (string.Equals(c.Main.ClassName, classPart, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(SimpleName(c.Main.ClassName), classPart, StringComparison.OrdinalIgnoreCase)))];
            if (scoped.Count == 1)
            {
                matched = scoped[0];
            }
            else if (scoped.Count > 1)
            {
                throw new ArgumentException($"More than one main class matches '{wanted}': {string.Join(", ", scoped.Select(s => $"{s.Module.Name}: {s.Main.ClassName}"))}");
            }
        }
        if (matched is null)
        {
            List<(JvmModule Module, JvmMainClass Main)> exact = [.. candidates.Where(c =>
                string.Equals(c.Main.ClassName, wanted, StringComparison.OrdinalIgnoreCase))];
            if (exact.Count == 0)
            {
                exact = [.. candidates.Where(c => string.Equals(SimpleName(c.Main.ClassName), wanted, StringComparison.OrdinalIgnoreCase))];
            }
            if (exact.Count == 1)
            {
                matched = exact[0];
            }
            else if (exact.Count > 1)
            {
                throw new ArgumentException($"More than one main class matches '{wanted}': {string.Join(", ", exact.Select(s => $"{s.Module.Name}: {s.Main.ClassName}"))}");
            }
        }
        if (matched is not { } chosen)
        {
            IReadOnlyList<string> known = AgentRunConfigurations();
            throw new ArgumentException(known.Count == 0
                ? $"No run configuration '{wanted}' was found"
                : $"No run configuration '{wanted}' was found; workspace lists: {string.Join(", ", known)}");
        }

        IReadOnlyList<JvmLaunchConfiguration> saved = await session.Launches.ListAsync(cancel);
        JvmLaunchConfiguration baseConfig = saved.FirstOrDefault(item =>
            item.MainClass == chosen.Main.ClassName && snapshot.Module(item.Module) == chosen.Module)
            ?? LaunchFor(chosen.Module, chosen.Main);
        JvmLaunchConfiguration finalConfig = parsedArgs is null ? baseConfig : baseConfig with { Arguments = parsedArgs };
        return (null, finalConfig, $"{chosen.Module.Name}: {chosen.Main.ClassName}");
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
        lastLaunchDebugs = false;
        string guard = Path.Combine(AppContext.BaseDirectory, "Gradle", "saved-task.gradle");
        Task<ProcessResult> running = session.BuildAsync(".", configuration.Task,
            ["-I", guard, $"-Dwayfarer.savedTask={configuration.Task}", .. configuration.Arguments],
            heading: $"Running {configuration.Name}…");
        UpdateToolbar();
        _ = running.ContinueWith(_ => UiThread.Post(UpdateToolbar), TaskScheduler.Default);
        return running;
    }

    /// <summary>Starts a main class run through <see cref="ProjectSession"/> and keeps toolbar and tool windows synced.</summary>
    internal Task<ProcessResult> StartMainRunForAgentAsync(ProjectSession session, JvmLaunchConfiguration configuration)
    {
        UiThread.Check();
        ToolDock.ShowBehind(ToolWindowIds.Build);
        lastLaunchDebugs = false;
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
        lastLaunchDebugs = true;
        DebugTool.Console.Reset();
        Task running = session.DebugAsync(configuration, Breakpoints.Snapshot(), useGiven: true);
        UpdateToolbar();
        _ = running.ContinueWith(_ => UiThread.Post(UpdateToolbar), TaskScheduler.Default);
        return running;
    }

    /// <summary>Stops any active build, run, test, debug or import in the current session and refreshes the toolbar.</summary>
    internal async Task<bool> StopForAgentAsync()
    {
        UiThread.Check();
        if (Session is not { } session || (!session.IsRunning && !session.IsImporting))
        {
            return false;
        }
        await session.CancelAsync();
        UpdateToolbar();
        return true;
    }

    /// <summary>Scans the snapshot's Java and Kotlin test roots for JUnit test methods (<c>@Test</c>,
    /// <c>@ParameterizedTest</c>, <c>@RepeatedTest</c>, <c>@TestFactory</c>), reading open documents where open.</summary>
    internal IReadOnlyList<DiscoveredTest> DiscoverTestsForAgent(WorkspaceSnapshot snapshot)
    {
        List<DiscoveredTest> discovered = [];
        foreach (JvmModule module in snapshot.Modules)
        {
            foreach (JvmSourceRoot root in module.SourceRoots.Where(r => r.Kind is JvmSourceKind.TestJava or JvmSourceKind.TestKotlin))
            {
                if (!Directory.Exists(root.Path))
                {
                    continue;
                }
                string ext = root.Kind == JvmSourceKind.TestKotlin ? "*.kt" : "*.java";
                foreach (string candidate in Directory.EnumerateFiles(root.Path, ext, SearchOption.AllDirectories).Order(PathNames.Comparer))
                {
                    string file = PathNames.Canonical(candidate);
                    if (!Mcp.AgentReach.Reads(file, Folder))
                    {
                        continue;
                    }
                    string text;
                    if (OpenText(file) is { } open)
                    {
                        text = open.ToString();
                    }
                    else
                    {
                        try
                        {
                            text = File.ReadAllText(file);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            continue;
                        }
                    }
                    discovered.AddRange(ScanTestsInSource(module.Id, file, text, root.Kind == JvmSourceKind.TestKotlin));
                }
            }
        }
        return discovered;
    }

    private static IReadOnlyList<DiscoveredTest> ScanTestsInSource(string moduleId, string path, string text, bool kotlin)
    {
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        string packageName = string.Empty;
        string? className = null;
        bool pendingTest = false;
        List<DiscoveredTest> found = [];

        for (int i = 0; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("/*", StringComparison.Ordinal) || trimmed.StartsWith('*'))
            {
                continue;
            }
            if (packageName.Length == 0 && PackagePattern().Match(trimmed) is { Success: true } pkg)
            {
                packageName = pkg.Groups["name"].Value;
                continue;
            }
            if (ClassPattern().Match(trimmed) is { Success: true } cls)
            {
                string simple = cls.Groups["name"].Value;
                className = packageName.Length > 0 ? $"{packageName}.{simple}" : simple;
                pendingTest = false;
                continue;
            }
            if (TestAnnotationPattern().IsMatch(trimmed))
            {
                pendingTest = true;
                // Annotation and method declaration may share one line (e.g. `@Test void foo()`).
                Match inline = kotlin ? KotlinMethodPattern().Match(trimmed) : JavaMethodPattern().Match(trimmed);
                if (inline.Success && className is not null)
                {
                    found.Add(new DiscoveredTest(moduleId, className, inline.Groups["name"].Value, path, i + 1));
                    pendingTest = false;
                }
                continue;
            }
            if (pendingTest)
            {
                if (trimmed.StartsWith('@'))
                {
                    continue;
                }
                Match method = kotlin ? KotlinMethodPattern().Match(trimmed) : JavaMethodPattern().Match(trimmed);
                if (method.Success)
                {
                    string owner = className ?? (packageName.Length > 0 ? $"{packageName}.{Path.GetFileNameWithoutExtension(path)}" : Path.GetFileNameWithoutExtension(path));
                    found.Add(new DiscoveredTest(moduleId, owner, method.Groups["name"].Value, path, i + 1));
                    pendingTest = false;
                }
                else if (trimmed.Contains(';') || trimmed.Contains('{'))
                {
                    pendingTest = false;
                }
            }
        }
        return found;
    }

    [GeneratedRegex(@"^package\s+(?<name>[\w.]+)\s*;?")]
    private static partial Regex PackagePattern();

    [GeneratedRegex(@"\b(?:class|object)\s+(?<name>[A-Za-z_][\w$]*)")]
    private static partial Regex ClassPattern();

    [GeneratedRegex(@"@(?:org\.junit\.jupiter\.api\.|org\.junit\.)?(?:Test|ParameterizedTest|RepeatedTest|TestFactory)\b")]
    private static partial Regex TestAnnotationPattern();

    [GeneratedRegex(@"\bfun\s+(?:`(?<name>[^`]+)`|(?<name>[A-Za-z_][\w$]*))\s*\(")]
    private static partial Regex KotlinMethodPattern();

    [GeneratedRegex(@"\b(?:void|[A-Za-z_][\w$<>, ?\[\]]*)\s+(?<name>[A-Za-z_][\w$]*)\s*\(")]
    private static partial Regex JavaMethodPattern();
}
