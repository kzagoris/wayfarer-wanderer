using System.Collections.Concurrent;
using System.Diagnostics;
using System.Xml;
using Passenger.Core;

namespace WayfarerWanderer.Jvm.Coverage;

/// <summary>Coverage that cannot be recorded or read, and why.</summary>
public sealed class CoverageFailure(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>One recording of the code that tests run, by JaCoCo's agent in each of their JVMs, and its reading by JaCoCo's own
/// tool. The agent instruments classes as they load, so the build's files and settings stay as they are.</summary>
public sealed class JvmCoverage
{
    /// <summary>How many modules are read at a time, each in a JVM of its own.</summary>
    private const int Readers = 4;

    /// <summary>Gradle's set of what tests share, which it gives as no test's.</summary>
    private const string TestFixtures = "testFixtures";

    private readonly string agent;
    private readonly string reader;
    private readonly string folder;

    private JvmCoverage(string agent, string reader, string folder) => (this.agent, this.reader, this.folder) = (agent, reader, folder);

    /// <summary>When the recording was made ready, in UTC.</summary>
    public DateTime Started { get; } = DateTime.UtcNow;

    /// <summary>What the agent writes as each JVM ends. Several may, at once or in turn: it adds to what is there.</summary>
    public string Recording => Path.Combine(folder, "tests.exec");

    /// <summary>The option each test JVM is started with.</summary>
    public string JvmArgument => $"-javaagent:{agent}=destfile={Recording},append=true";

    /// <summary>A recording in a folder of its own under <paramref name="parent"/>.</summary>
    /// <exception cref="CoverageFailure">JaCoCo's jars are not beside the app.</exception>
    public static JvmCoverage Prepare(string parent)
    {
        if (JvmPreviewers.Locate("coverage") is not { } reader || Path.Combine(Path.GetDirectoryName(reader)!, "jacoco-agent.jar") is not { } agent || !File.Exists(agent))
        {
            throw new CoverageFailure("Coverage needs JaCoCo's jars, which are missing from Wayfarer's folder (coverage/).");
        }
        string folder = Path.Combine(parent, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return new JvmCoverage(agent, reader, folder);
    }

    /// <summary>Why the tests a selector names cannot be run with coverage, or null.</summary>
    public static string? WhyNot(WorkspaceSnapshot snapshot, TestSelector selector)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(selector);
        return selector.BuildSystem is not (JvmBuildSystem.Maven or JvmBuildSystem.Gradle) ? "IntelliJ projects have no Maven or Gradle JUnit runner"
            : selector.BuildSystem == JvmBuildSystem.Maven && JvmTarget.Named(snapshot, selector.Module).Module is { } module && Profiling.JvmProfilingLaunch.TestsInMaven(snapshot.Root, module)
                ? $"The tests of '{module.Name}' run inside Maven's own JVM (Surefire's forkCount is 0 in its POM), which is not measured. Set forkCount to 1"
            : null;
    }

    /// <summary>The modules whose code the tests of <paramref name="tested"/> may run: it and all it is built with. All of them for the
    /// build's root and for none.</summary>
    internal static IReadOnlyList<JvmModule> Measured(WorkspaceSnapshot snapshot, JvmModule? tested)
    {
        if (tested is null || PathNames.Same(tested.Root, snapshot.Root))
        {
            return snapshot.Modules;
        }
        HashSet<JvmModuleKey> seen = [tested.Key];
        List<JvmModule> found = [tested];
        for (int at = 0; at < found.Count; at++)
        {
            // Maven says which modules one is built with; Gradle's are the sets on its classpaths.
            foreach (JvmModuleKey used in found[at].Siblings.Select(sibling => sibling.Target).OfType<JvmModuleKey>()
                .Concat(found[at].SourceSets.SelectMany(set => set.RuntimeClasspath).Select(entry => entry.Target?.Module ?? entry.Module).OfType<JvmModuleKey>()))
            {
                if (seen.Add(used) && snapshot.Module(used) is { } next)
                {
                    found.Add(next);
                }
            }
        }
        return found;
    }

    /// <summary>Reads what was recorded against the classes the build made and the project's sources.</summary>
    /// <exception cref="CoverageFailure">Nothing was recorded, or it could not be read.</exception>
    public async Task<CoverageReport> ReadAsync(WorkspaceSnapshot snapshot, JvmModule? tested, string title, IChildProcessRunner processes, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(processes);
        if (!File.Exists(Recording))
        {
            throw new CoverageFailure("No coverage was recorded: no test JVM ran to its end.");
        }
        string java = Java(snapshot);
        List<(JvmModule Module, string[] Outputs, string[] Sources)> having = [];
        foreach (JvmModule module in Measured(snapshot, tested))
        {
            JvmSourceSet[] sets = [.. module.SourceSets.Where(set => !set.IsTest && set.Key.Name != TestFixtures)];
            string[] outputs = [.. sets.SelectMany(set => set.Outputs).Where(Path.IsPathFullyQualified).Distinct(PathNames.Comparer).Where(Directory.Exists)];
            if (outputs.Length > 0)
            {
                having.Add((module, outputs, [.. sets.SelectMany(set => set.Roots)
                    .Where(root => root.Kind is not (JvmSourceKind.MainResources or JvmSourceKind.TestResources)).Select(root => root.Path).Distinct(PathNames.Comparer)]));
            }
        }
        if (having.Count == 0)
        {
            throw new CoverageFailure("There is no compiled code to measure outside the tests.");
        }
        // A module at a time: two may have a class of one name, which the tool refuses in one report.
        ConcurrentDictionary<int, (IReadOnlyList<CoveragePackage> Packages, Dictionary<string, IReadOnlyList<CoverageLine>> Files)> read = [];
        await Parallel.ForAsync(0, having.Count, new ParallelOptions { MaxDegreeOfParallelism = Readers, CancellationToken = cancel }, async (at, stop) =>
        {
            (JvmModule module, string[] outputs, string[] sources) = having[at];
            string xml = Path.Combine(folder, at + ".xml");
            List<string> arguments = ["-Djava.awt.headless=true", "-Xmx512m", "-jar", reader, "report", Recording];
            foreach (string output in outputs)
            {
                arguments.AddRange(["--classfiles", output]);
            }
            arguments.AddRange(["--xml", xml, "--quiet"]);
            ProcessStartInfo start = ChildProcesses.Command(java, arguments, folder);
            ProcessResult result = await processes.RunAsync(start, cancellationToken: stop).ConfigureAwait(false);
            if (result.ExitCode != 0 || !File.Exists(xml))
            {
                string said = result.Output.Select(line => line.Line).FirstOrDefault(line => line.Contains("Exception", StringComparison.Ordinal)) ?? $"exit {result.ExitCode}";
                throw new CoverageFailure($"The coverage of '{module.Name}' could not be read: {said}");
            }
            Dictionary<string, IReadOnlyList<CoverageLine>> files = new(PathNames.Comparer);
            try
            {
                await using FileStream stream = File.OpenRead(xml);
                read[at] = (JacocoXmlReader.Read(stream, (package, name) => SourceOf(sources, package, name), files, stop), files);
            }
            catch (XmlException error)
            {
                throw new CoverageFailure($"The coverage of '{module.Name}' could not be read: {error.Message}", error);
            }
        }).ConfigureAwait(false);
        Dictionary<string, IReadOnlyList<CoverageLine>> all = new(PathNames.Comparer);
        List<CoverageModule> modules = [];
        for (int at = 0; at < having.Count; at++)
        {
            foreach ((string path, IReadOnlyList<CoverageLine> lines) in read[at].Files)
            {
                all[path] = lines;
            }
            if (read[at].Packages.Count > 0)
            {
                modules.Add(new(having[at].Module.Name, read[at].Packages));
            }
        }
        return new(title, Started, modules, all);
    }

    /// <summary>Deletes the recording and its reports; one a JVM still holds is left for the next folder's cleaning.</summary>
    public void Delete()
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception held) when (held is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>A source by its package's folder, or by its name at the root, where Kotlin lets a file of any package stand.</summary>
    private static string? SourceOf(string[] roots, string package, string name) =>
        roots.Select(root => Path.Combine([root, .. package.Split('/'), name])).FirstOrDefault(File.Exists)
        ?? (name.EndsWith(".kt", StringComparison.Ordinal) ? roots.Select(root => Path.Combine(root, name)).FirstOrDefault(File.Exists) : null);

    private static string Java(WorkspaceSnapshot snapshot)
    {
        string? home = snapshot.ToolingToolchain.Home;
        if (string.IsNullOrWhiteSpace(home))
        {
            home = JdkEnvironment.Current.FindTooling().Home;
        }
        return Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java");
    }
}
