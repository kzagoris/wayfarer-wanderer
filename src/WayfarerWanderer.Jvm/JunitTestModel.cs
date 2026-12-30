using Passenger.Core;

namespace WayfarerWanderer.Jvm;

public enum TestSelectorScope
{
    Module,
    Class,
    Method,
    Package,
    Multi,
}

/// <summary>One test class, or one method of it, in a multi-target selector (Rerun Failed runs several at once).</summary>
public sealed record TestTarget(string ClassName, string? MethodName = null)
{
    public string FullName => MethodName is null ? ClassName : $"{ClassName}.{MethodName}";

    /// <summary>This target as the build tool's filter writes it: Maven <c>Class#method</c>, Gradle <c>Class.method</c>.</summary>
    public string Argument(JvmBuildSystem buildSystem) => MethodName is null
        ? ClassName
        : buildSystem == JvmBuildSystem.Maven ? $"{ClassName}#{MethodName}" : $"{ClassName}.{MethodName}";
}

public sealed record TestSelector(
    JvmBuildSystem BuildSystem,
    string Module,
    string ClassName,
    string? MethodName = null,
    string? Package = null,
    IReadOnlyList<TestTarget>? Targets = null)
{
    /// <summary>The source set the class or classes are run of, by the build tool's name of it, where that is known: a file's own. Empty for
    /// the one that has the class.</summary>
    public string SourceSet { get; init; } = string.Empty;

    /// <summary>The build the module is of, where that was stated: one of several in the opened folder.</summary>
    public JvmOwnerKey? Owner { get; init; }

    public TestSelectorScope Scope => Targets is { Count: > 0 }
        ? TestSelectorScope.Multi
        : !string.IsNullOrWhiteSpace(Package)
            ? TestSelectorScope.Package
            : MethodName is null
                ? ClassName.Length == 0 ? TestSelectorScope.Module : TestSelectorScope.Class
                : TestSelectorScope.Method;

    /// <summary>The package this selector runs every test in, when it is a package selector.</summary>
    public string? PackageName => Scope == TestSelectorScope.Package ? Package : null;

    /// <summary>The single-class argument: a class or method as the build tool writes it, a package as its wildcard,
    /// and several targets as Maven writes them joined by commas.</summary>
    public string BuildArgument => Scope switch
    {
        TestSelectorScope.Package => BuildSystem == JvmBuildSystem.Maven ? $"{Package}.**.*" : $"{Package}.*",
        TestSelectorScope.Multi => MavenMultiArgument,
        _ => MethodName is null
            ? ClassName
            : BuildSystem == JvmBuildSystem.Maven
                ? $"{ClassName}#{MethodName}"
                : $"{ClassName}.{MethodName}",
    };

    public static TestSelector ForModule(JvmBuildSystem buildSystem, string module) =>
        new(buildSystem, module, string.Empty);

    public static TestSelector ForClass(JvmBuildSystem buildSystem, string module, string className) =>
        new(buildSystem, module, className);

    public static TestSelector ForMethod(JvmBuildSystem buildSystem, string module, string className, string methodName) =>
        new(buildSystem, module, className, methodName);

    /// <summary>Every test in <paramref name="packageName"/>: Maven <c>-Dtest=pkg.**.*</c>, Gradle <c>--tests pkg.*</c>.</summary>
    public static TestSelector ForPackage(JvmBuildSystem buildSystem, string module, string packageName) =>
        new(buildSystem, module, string.Empty, Package: packageName);

    /// <summary>Several classes or methods at once (Rerun Failed): Maven joins each class's methods with <c>+</c> and
    /// the classes with <c>,</c>; Gradle takes one <c>--tests</c> per target.</summary>
    public static TestSelector ForTargets(JvmBuildSystem buildSystem, string module, IReadOnlyList<TestTarget> targets) =>
        new(buildSystem, module, string.Empty, Targets: targets);

    public IReadOnlyList<string> Arguments() => Scope switch
    {
        TestSelectorScope.Module => [],
        TestSelectorScope.Multi => BuildSystem == JvmBuildSystem.Gradle
            ? [.. Targets!.SelectMany(target => new[] { "--tests", target.Argument(BuildSystem) })]
            : ["-Dtest=" + BuildArgument],
        _ => BuildSystem == JvmBuildSystem.Gradle
            ? ["--tests", BuildArgument]
            : ["-Dtest=" + BuildArgument],
    };

    /// <summary>Several targets as Maven reads them: one class's methods in one <c>#a+b</c> group, the groups
    /// joined by commas (<c>Cls1#m1+m2,Cls2#m3</c>); a class targeted whole stands alone.</summary>
    private string MavenMultiArgument
    {
        get
        {
            List<string> parts = [];
            foreach (IGrouping<string, TestTarget> group in Targets!.GroupBy(target => target.ClassName, StringComparer.Ordinal))
            {
                List<TestTarget> targets = [.. group];
                parts.Add(targets.Any(target => target.MethodName is null)
                    ? group.Key
                    : $"{group.Key}#{string.Join("+", targets.Select(target => target.MethodName))}");
            }
            return string.Join(",", parts);
        }
    }
}

public sealed record TestRunResult(
    Guid InvocationId,
    string WorkspaceRoot,
    TestSelector Selector,
    int ExitCode,
    IReadOnlyList<JunitCase> Cases,
    bool WasCancelled)
{
    /// <summary>The suites whose report was there but could not be read (cut short, or not a JUnit report), so their
    /// tests are missing from <see cref="Cases"/> and the run is no pass whatever its exit code. Always empty for a
    /// cancelled run, where a report cut short is what stopping the test JVM leaves.</summary>
    public IReadOnlyList<string> UnreadableSuites { get; init; } = [];

    /// <summary>Whether the run shows that the tests failed, or cannot show that they passed.</summary>
    public bool Failed => ExitCode != 0 || UnreadableSuites.Count > 0 || Cases.Any(test => test.Outcome == TestOutcome.Failed);
}

public sealed class TestInvocation
{
    private readonly string resultsRoot;
    private readonly IReadOnlyList<(string ModuleId, string ModuleRoot)> modules;
    private readonly object cacheGate = new();
    private readonly Dictionary<string, (long ModifiedTicks, long Length, IReadOnlyList<JunitCase> Cases)> parsedReports = [];

    public Guid Id { get; } = Guid.NewGuid();

    public string ReportDirectory { get; }

    public TestSelector Selector { get; }

    public string WorkspaceRoot { get; }

    /// <summary>The workspace modules a report path is matched back to its originating module against, when known.</summary>
    public IReadOnlyList<(string ModuleId, string ModuleRoot)> Modules => modules;

    private string ReportNameSuffix => "wayfarer-" + Id.ToString("N");

    public TestInvocation(string resultsRoot, string workspaceRoot, TestSelector selector)
        : this(resultsRoot, workspaceRoot, selector, null)
    {
    }

    public TestInvocation(string resultsRoot, string workspaceRoot, TestSelector selector,
        IReadOnlyList<(string ModuleId, string ModuleRoot)>? modules)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resultsRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        this.resultsRoot = Path.GetFullPath(resultsRoot);
        WorkspaceRoot = Path.GetFullPath(workspaceRoot);
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        this.modules = modules ?? [];
        ReportDirectory = Directory.CreateDirectory(Path.Combine(this.resultsRoot, Id.ToString("N"))).FullName;
    }

    public TestInvocation(string resultsRoot)
        : this(resultsRoot, resultsRoot, new TestSelector(JvmBuildSystem.Gradle, string.Empty, string.Empty))
    {
    }

    /// <summary>Maven reports are marked by this invocation rather than deleting shared build output.</summary>
    public void Prepare()
    {
    }

    /// <summary>The report files this invocation's run writes (or, for Maven, has written under its suffix in the
    /// workspace), in a stable order.</summary>
    private List<string> ReportFiles()
    {
        List<string> files = [];
        try
        {
            if (Directory.Exists(ReportDirectory))
            {
                files.AddRange(Directory.EnumerateFiles(ReportDirectory, "TEST-*.xml", SearchOption.AllDirectories)
                    .Order(StringComparer.Ordinal));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The build is churning its folders; the next poll enumerates again.
        }
        if (Selector.BuildSystem == JvmBuildSystem.Maven)
        {
            try
            {
                if (Directory.Exists(WorkspaceRoot))
                {
                    files.AddRange(Directory.EnumerateFiles(
                        WorkspaceRoot, $"TEST-*-{ReportNameSuffix}.xml", SearchOption.AllDirectories)
                        .Where(path => !PathNames.IsUnder(path, ReportDirectory))
                        .Order(StringComparer.Ordinal));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The build is churning its folders; the next poll enumerates again.
            }
        }
        return files;
    }

    /// <summary>The cases of the suites that have finished so far, read while the run is still going: a suite's report
    /// appears whole when it ends, and one still being written is skipped until a later poll reads it clean. A report
    /// whose stamps have not changed since it was last parsed is served from the cache, never reparsed.</summary>
    public IReadOnlyList<JunitCase> ReadAvailableCases()
    {
        List<JunitCase> cases = [];
        foreach (string path in ReportFiles())
        {
            cases.AddRange(ReadReportCached(path, ModuleForReportPath(path)));
        }
        return cases;
    }

    /// <summary>The source set whose tests a report is of: in Gradle the task that wrote it, whose folder it lies in, as the task that runs a
    /// set's tests is called what the set is (<see cref="JvmTarget.ForTests(WorkspaceSnapshot, TestSelector)"/>); null for Maven, which runs those of <c>test</c>.</summary>
    private string? SetForReportPath(string path) => Selector.BuildSystem == JvmBuildSystem.Gradle && PathNames.IsUnder(path, ReportDirectory)
        && Path.GetDirectoryName(path) is { } folder && !PathNames.Same(folder, ReportDirectory) ? Path.GetFileName(folder) : null;

    private IReadOnlyList<JunitCase> ReadReport(TextReader report, string path)
    {
        IReadOnlyList<JunitCase> read = JunitResults.Read(report, ModuleForReportPath(path));
        string? set = SetForReportPath(path);
        return set is null && Selector.Owner is null ? read : [.. read.Select(test => test with { SourceSet = set, Owner = Selector.Owner })];
    }

    private IReadOnlyList<JunitCase> ReadReportCached(string path, string? module)
    {
        (long ticks, long length) stamps;
        try
        {
            FileInfo info = new(path);
            stamps = (info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        string key = path + "\n" + module;
        lock (cacheGate)
        {
            if (parsedReports.TryGetValue(key, out var cached) && cached.ModifiedTicks == stamps.ticks && cached.Length == stamps.length)
            {
                return cached.Cases;
            }
        }
        try
        {
            using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using TextReader report = new StreamReader(stream);
            IReadOnlyList<JunitCase> read = ReadReport(report, path);
            lock (cacheGate)
            {
                // The file may have been rewritten while it was read; only a report whose stamps still stand is cached.
                try
                {
                    FileInfo now = new(path);
                    if (now.LastWriteTimeUtc.Ticks == stamps.ticks && now.Length == stamps.length)
                    {
                        parsedReports[key] = (stamps.ticks, stamps.length, read);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }
            return read;
        }
        catch (Exception error) when (IsUnreadable(error))
        {
            // The suite is still writing this report; the next poll reads it whole.
            return [];
        }
    }

    private string? Module => Selector.Module is { Length: > 0 } module && module is not ("." or ":") ? module : null;

    /// <summary>The originating module of one report file: for Gradle the module whose task directory the report sits
    /// under (<c>&lt;module&gt;/test/TEST-…</c> below the invocation's folder, the root project's reports straight under
    /// it), for Maven the module whose root holds the report (the longest matching root, so a nested module wins over
    /// the root holding it); the selector's own module when none matches, or it is one of several that match alike; null, as not
    /// known, for several alike otherwise.</summary>
    public string? ModuleForReportPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        if (modules.Count == 0)
        {
            return Module;
        }
        if (Selector.BuildSystem == JvmBuildSystem.Gradle && PathNames.IsUnder(full, ReportDirectory))
        {
            string relative = Path.GetRelativePath(ReportDirectory, full);
            int Matched(string moduleId, string moduleRoot)
            {
                // test-reports.gradle writes reports by the task's path in the tree of builds,
                // i.e. the logical Gradle project path (:app -> app/..., :services:billing -> services/billing/...),
                // even when settings.gradle maps that project to a different folder on disk.
                string logical = moduleId.Trim().TrimStart(':');
                if (logical.Length == 0 || logical == ".")
                {
                    return 0;
                }
                string moduleRelative = Path.GetRelativePath(WorkspaceRoot, Path.GetFullPath(moduleRoot));
                return Math.Max(Prefix(logical.Replace(':', Path.DirectorySeparatorChar)), moduleRelative is "." or "" ? -1 : Prefix(moduleRelative));
            }
            int Prefix(string folder)
            {
                string prefix = folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return relative.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? prefix.Length : -1;
            }
            return Longest(modules.Select(module => (module.ModuleId, Matched(module.ModuleId, module.ModuleRoot))));
        }
        return Longest(modules.Select(module => (module.ModuleId, Path.GetFullPath(module.ModuleRoot) is var root && PathNames.IsUnder(full, root) ? root.Length : -1)));
    }

    /// <summary>The module matched by the longest part of a report's path; the selector's own where none is, and of several matched alike only where it is one
    /// of them: otherwise which it is is not known.</summary>
    private string? Longest(IEnumerable<(string Id, int Length)> matched)
    {
        (string Id, int Length)[] held = [.. matched.Where(module => module.Length >= 0)];
        if (held.Length == 0)
        {
            return Module;
        }
        int longest = held.Max(module => module.Length);
        string[] alike = [.. held.Where(module => module.Length == longest).Select(module => module.Id)];
        return alike.Length == 1 ? alike[0] : alike.Count(id => id == Module) == 1 ? Module : null;
    }

    public TestRunResult Complete(int exitCode, bool wasCancelled = false)
    {
        // Each report to read with the path that names its originating module: a Maven report copied into this
        // invocation's folder loses its module folder, so its source path is what its cases are matched by.
        List<(string ReadPath, string ModulePath)> reports = [];
        List<string> unreadable = [];
        try
        {
            if (Directory.Exists(ReportDirectory))
            {
                foreach (string path in Directory.EnumerateFiles(ReportDirectory, "TEST-*.xml", SearchOption.AllDirectories)
                    .Order(StringComparer.Ordinal))
                {
                    reports.Add((path, path));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        if (Selector.BuildSystem == JvmBuildSystem.Maven)
        {
            int index = 0;
            try
            {
                foreach (string source in Directory.EnumerateFiles(
                    WorkspaceRoot, $"TEST-*-{ReportNameSuffix}.xml", SearchOption.AllDirectories)
                    .Where(path => !PathNames.IsUnder(path, ReportDirectory))
                    .Order(StringComparer.Ordinal))
                {
                    string copy = Path.Combine(ReportDirectory, $"{index++:D4}-{Path.GetFileName(source)}");
                    try
                    {
                        File.Copy(source, copy, overwrite: true);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        unreadable.Add(SuiteOf(source));
                        continue;
                    }
                    reports.Add((copy, source));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        List<JunitCase> cases = [];
        foreach ((string readPath, string modulePath) in reports)
        {
            try
            {
                using TextReader report = File.OpenText(readPath);
                cases.AddRange(ReadReport(report, modulePath));
            }
            catch (Exception error) when (IsUnreadable(error))
            {
                // A test JVM killed while it wrote its report leaves it cut short: the other reports still count.
                unreadable.Add(SuiteOf(modulePath));
            }
        }
        return new TestRunResult(Id, WorkspaceRoot, Selector, exitCode, cases, wasCancelled)
        {
            UnreadableSuites = wasCancelled ? [] : unreadable,
        };
    }

    private static bool IsUnreadable(Exception error) =>
        error is IOException or UnauthorizedAccessException or System.Xml.XmlException or InvalidDataException;

    /// <summary>The suite a report file is named for: <c>TEST-example.AppTest.xml</c>, with or without this
    /// invocation's suffix, gives <c>example.AppTest</c>.</summary>
    private string SuiteOf(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        name = name.StartsWith("TEST-", StringComparison.Ordinal) ? name["TEST-".Length..] : name;
        string suffix = "-" + ReportNameSuffix;
        return name.EndsWith(suffix, StringComparison.Ordinal) ? name[..^suffix.Length] : name;
    }

    /// <summary>The build request that runs this invocation's tests. With <paramref name="debugPort"/>, the test JVM
    /// starts suspended waiting for a debugger on that loopback port: Maven's surefire debug agent (one fork, so the
    /// port is sure), or Gradle's test task debug options through <c>test-reports.gradle</c>. With
    /// <paramref name="profiling"/>, the selected module's test task runs in one fork started with those JVM options too, beside the
    /// build's own: Surefire adds <c>maven.surefire.debug</c> to the <c>argLine</c> it has, where setting
    /// <c>argLine</c> here would replace the project's or be ignored for it. The module and the task are those of
    /// <paramref name="target"/> (<see cref="JvmTarget.ForTests"/>); of none, the selector's module as it is called, and <c>test</c>.
    /// With <paramref name="coverage"/>, every JVM of those tests is started with that option, however many the build starts, and
    /// the JaCoCo a project applies itself is left out of this run: two of its agents in one JVM read each other's changed classes.</summary>
    public JvmBuildRequest BuildRequest(int? debugPort = null, IReadOnlyList<string>? profiling = null, JvmTarget? target = null, string? coverage = null)
    {
        string task = target?.Task ?? "test", module = target?.Selector ?? Selector.Module;
        if (debugPort is not null && profiling is not null)
        {
            throw new ArgumentException("Tests are debugged or profiled, not both at once.", nameof(profiling));
        }
        if (coverage is not null && (debugPort is not null || profiling is not null))
        {
            throw new ArgumentException("Tests are run with coverage alone, not debugged or profiled too.", nameof(coverage));
        }
        List<string> arguments = [.. Selector.Arguments()];
        if (Selector.BuildSystem == JvmBuildSystem.Gradle)
        {
            string reportsScript = Path.Combine(AppContext.BaseDirectory, "Gradle", "test-reports.gradle");
            arguments.AddRange(["-I", reportsScript, "-Dwayfarer.testReports=" + ReportDirectory]);
            if (debugPort is int gradlePort)
            {
                arguments.Add("-Dwayfarer.testDebugPort=" + gradlePort);
                // Never another test task that this one depends on, whose JVM would wait for a debugger too. All of the project's
                // tests are of no one task.
                if (module is not "") arguments.Add("-Dwayfarer.testTask=" + GradleJvmBuildAdapter.TaskPath(module is "." ? ":" : module, task));
            }
            if (coverage is not null)
            {
                arguments.Add("-Dwayfarer.testCoverage=" + System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(coverage)));
                if (module is not "") arguments.Add("-Dwayfarer.testTask=" + GradleJvmBuildAdapter.TaskPath(module is "." ? ":" : module, task));
            }
            if (profiling is not null)
            {
                arguments.Add("-Dwayfarer.testJvmArgs=" + System.Buffers.Text.Base64Url.EncodeToString(
                    System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(profiling)));
                // Never another test task that this one depends on.
                arguments.Add("-Dwayfarer.testTask=" + GradleJvmBuildAdapter.TaskPath(module is "" or "." ? ":" : module, task));
            }
        }
        else
        {
            arguments.Add("-Dsurefire.reportNameSuffix=" + ReportNameSuffix);
            if (Selector.Scope != TestSelectorScope.Module)
            {
                arguments.Add("-Dsurefire.failIfNoSpecifiedTests=false");
            }
            if (debugPort is int mavenPort)
            {
                arguments.Add("-Dmaven.surefire.debug=-agentlib:jdwp=transport=dt_socket,server=y,suspend=y,address=127.0.0.1:" + mavenPort);
                arguments.Add("-DforkCount=1");
                // One fork serves every class in the invocation, so the single suspended JDWP JVM is the one
                // Wayfarer attaches to; a fresh fork per class would suspend again with nobody to attach.
                arguments.Add("-DreuseForks=true");
            }
            if (coverage is not null)
            {
                arguments.Add("-Dmaven.surefire.debug=" + SurefireQuoted(coverage));
                arguments.Add("-Djacoco.skip=true");
            }
            if (profiling is not null)
            {
                arguments.Add("-Dmaven.surefire.debug=" + string.Join(' ', profiling.Select(SurefireQuoted)));
                arguments.Add("-DforkCount=1");
                arguments.Add("-DreuseForks=true");
            }
        }
        return new JvmBuildRequest(WorkspaceRoot, module, task, arguments) { Targets = target is null ? [] : [target], Owner = Selector.Owner };
    }

    /// <summary>A JVM option as Surefire splits a line of them: whole in the quotes it does not hold.</summary>
    private static string SurefireQuoted(string option) =>
        !option.Contains('\'') ? $"'{option}'"
        : !option.Contains('"') ? $"\"{option}\""
        : throw new Profiling.ProfilerFailure($"Maven cannot be given a JVM option that holds both kinds of quotes: {option}");

    public void Delete()
    {
        if (Directory.Exists(ReportDirectory))
        {
            Directory.Delete(ReportDirectory, recursive: true);
        }
    }
}
