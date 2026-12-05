namespace WayfarerWanderer.Jvm;

public enum TestSelectorScope
{
    Module,
    Class,
    Method,
}

public sealed record TestSelector(
    JvmBuildSystem BuildSystem,
    string Module,
    string ClassName,
    string? MethodName = null)
{
    public TestSelectorScope Scope => MethodName is null
        ? ClassName.Length == 0 ? TestSelectorScope.Module : TestSelectorScope.Class
        : TestSelectorScope.Method;

    public string BuildArgument => MethodName is null
        ? ClassName
        : BuildSystem == JvmBuildSystem.Maven
            ? $"{ClassName}#{MethodName}"
            : $"{ClassName}.{MethodName}";

    public IReadOnlyList<string> Arguments() => Scope == TestSelectorScope.Module
        ? []
        : BuildSystem == JvmBuildSystem.Gradle
            ? ["--tests", BuildArgument]
            : ["-Dtest=" + BuildArgument];
}

public sealed record TestRunResult(
    Guid InvocationId,
    string WorkspaceRoot,
    TestSelector Selector,
    int ExitCode,
    IReadOnlyList<JunitCase> Cases,
    bool WasCancelled);

public sealed class TestInvocation
{
    private readonly string resultsRoot;

    public Guid Id { get; } = Guid.NewGuid();

    public string ReportDirectory { get; }

    public TestSelector Selector { get; }

    public string WorkspaceRoot { get; }

    public TestInvocation(string resultsRoot, string workspaceRoot, TestSelector selector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resultsRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        this.resultsRoot = Path.GetFullPath(resultsRoot);
        WorkspaceRoot = Path.GetFullPath(workspaceRoot);
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        ReportDirectory = Directory.CreateDirectory(Path.Combine(this.resultsRoot, Id.ToString("N"))).FullName;
    }

    public TestInvocation(string resultsRoot)
        : this(resultsRoot, resultsRoot, new TestSelector(JvmBuildSystem.Gradle, string.Empty, string.Empty))
    {
    }

    /// <summary>Clears any stale Maven surefire XML reports in the tested scope before a run starts so a failed compile
    /// never surfaces an older run's results (Maven Surefire 3.x has no CLI property to redirect <c>reportsDirectory</c>).</summary>
    public void Prepare()
    {
        if (Selector.BuildSystem != JvmBuildSystem.Maven)
        {
            return;
        }
        foreach (string reportDir in MavenSurefireDirectories())
        {
            foreach (string file in Directory.EnumerateFiles(reportDir, "TEST-*.xml", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    public TestRunResult Complete(int exitCode, bool wasCancelled = false)
    {
        List<string> files = [.. Directory.EnumerateFiles(ReportDirectory, "TEST-*.xml", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)];
        if (files.Count == 0 && Selector.BuildSystem == JvmBuildSystem.Maven)
        {
            int index = 0;
            foreach (string reportDir in MavenSurefireDirectories())
            {
                foreach (string source in Directory.EnumerateFiles(reportDir, "TEST-*.xml", SearchOption.TopDirectoryOnly)
                    .Order(StringComparer.Ordinal))
                {
                    string copy = Path.Combine(ReportDirectory, $"{index++:D4}-{Path.GetFileName(source)}");
                    File.Copy(source, copy, overwrite: true);
                    files.Add(copy);
                }
            }
        }
        List<JunitCase> cases = [];
        foreach (string path in files)
        {
            using TextReader report = File.OpenText(path);
            cases.AddRange(JunitResults.Read(report));
        }
        return new TestRunResult(Id, WorkspaceRoot, Selector, exitCode, cases, wasCancelled);
    }

    private IEnumerable<string> MavenSurefireDirectories()
    {
        if (!Directory.Exists(WorkspaceRoot))
        {
            yield break;
        }
        if (Selector.Module.Length > 0 && Selector.Module is not ("." or ":"))
        {
            string scoped = Path.Combine(WorkspaceRoot, Selector.Module, "target", "surefire-reports");
            if (Directory.Exists(scoped))
            {
                yield return scoped;
            }
            yield break;
        }
        string rootReports = Path.Combine(WorkspaceRoot, "target", "surefire-reports");
        if (Directory.Exists(rootReports))
        {
            yield return rootReports;
        }
        foreach (string child in Directory.EnumerateDirectories(WorkspaceRoot))
        {
            string name = Path.GetFileName(child);
            if (name is ".git" or ".wayfarer" or "target" or "build" or "out")
            {
                continue;
            }
            string nested = Path.Combine(child, "target", "surefire-reports");
            if (Directory.Exists(nested))
            {
                yield return nested;
            }
        }
    }

    public JvmBuildRequest BuildRequest(string task = "test")
    {
        List<string> arguments = [.. Selector.Arguments()];
        if (Selector.BuildSystem == JvmBuildSystem.Gradle)
        {
            string reportsScript = Path.Combine(AppContext.BaseDirectory, "Gradle", "test-reports.gradle");
            arguments.AddRange(["-I", reportsScript, "-Dwayfarer.testReports=" + ReportDirectory]);
        }
        else
        {
            arguments.Add("-Dsurefire.reportsDirectory=" + ReportDirectory);
            if (Selector.Scope != TestSelectorScope.Module)
            {
                arguments.Add("-Dsurefire.failIfNoSpecifiedTests=false");
            }
        }
        return new JvmBuildRequest(
            WorkspaceRoot,
            Selector.Module,
            task,
            arguments);
    }

    public void Delete()
    {
        if (Directory.Exists(ReportDirectory))
        {
            Directory.Delete(ReportDirectory, recursive: true);
        }
    }
}
