using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// Maven modules reach JDT LS through m2e and Gradle ones through Buildship, and neither compiles Kotlin, so Java cannot
/// see Kotlin declarations: not at all on Maven, and on Gradle not until a build has run (a fresh clone has none).
/// The bridge compiles the Kotlin modules with the project's wrapper when sources or build files changed, copies
/// only the Kotlin classes into a folder it owns, and attaches that folder to each module through the JDT LS
/// extension. Each recompile uses a new folder, so JDT LS reindexes it; when nothing changed since the last build,
/// the existing classes are reused without re-running the build. The project tree gains nothing beyond the wrapper's
/// normal output.
/// </summary>
public sealed class KotlinClassBridge : IDisposable
{
    public const string Command = "wayfarer.kotlinClassFolders";

    private static readonly byte[] KotlinMetadata = Encoding.ASCII.GetBytes("Lkotlin/Metadata;");
    private readonly JvmBuild build;
    private readonly string state;
    private readonly bool ownsState;
    private readonly SemaphoreSlim gate = new(1);
    private long generation;

    public KotlinClassBridge(JvmBuild? build = null, string? cacheRoot = null)
    {
        this.build = build ?? new JvmBuild();
        if (!string.IsNullOrWhiteSpace(cacheRoot))
        {
            try
            {
                state = Path.Combine(cacheRoot, "kotlin-classes");
                Directory.CreateDirectory(state);
                ownsState = false;
                generation = NextGeneration(state);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        state = Directory.CreateTempSubdirectory("wayfarer-kotlin-classes-").FullName;
        ownsState = true;
    }

    public static bool Applies(WorkspaceSnapshot snapshot) =>
        snapshot.BuildSystem is JvmBuildSystem.Maven or JvmBuildSystem.Gradle && KotlinModules(snapshot).Length > 0;

    private static JvmModule[] KotlinModules(WorkspaceSnapshot snapshot) =>
        [.. snapshot.Modules.Where(module => module.SourceRoots.Any(root => root.Kind == JvmSourceKind.MainKotlin))];

    /// <summary>The modules that hold a Kotlin file to compile. Gradle's Kotlin plugin names a Kotlin folder in every
    /// module it is applied to, there or not, and compiles the Kotlin files among the Java ones too (<c>src/main/java</c>).</summary>
    internal static JvmModule[] ModulesToCompile(WorkspaceSnapshot snapshot) =>
        snapshot.BuildSystem != JvmBuildSystem.Gradle ? KotlinModules(snapshot)
            : [.. KotlinModules(snapshot).Where(module => MainRoots(module)
                .Any(root => Directory.Exists(root.Path)
                    && Directory.EnumerateFiles(root.Path, "*.kt", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Any()))];

    // Gradle's other source sets (jmh, testFixtures) are not compiled by compileKotlin.
    private static IEnumerable<JvmSourceRoot> MainRoots(JvmModule module) =>
        (module.SourceSet("main")?.Roots ?? module.SourceRoots).Where(root => root.Kind is JvmSourceKind.MainKotlin or JvmSourceKind.MainJava);

    /// <summary>The run that compiles the modules' main Kotlin classes: Maven's <c>compile</c>, or each Gradle module's own
    /// <c>compileKotlin</c>, which leaves the module's Java uncompiled.</summary>
    internal static JvmBuildRequest CompileRequest(WorkspaceSnapshot snapshot, IReadOnlyList<JvmModule> modules)
    {
        if (snapshot.BuildSystem != JvmBuildSystem.Gradle)
            return new(snapshot.Root, string.Join(',', modules.Select(module => module.Id)), "compile", []);
        string[] tasks = [.. modules.Select(module => module.Id is "." or ":" ? ":compileKotlin" : $":{module.Id.Trim(':')}:compileKotlin")];
        return new(snapshot.Root, ".", tasks[0], tasks[1..]);
    }

    /// <summary>The folders the build writes a module's main classes to: Gradle's as the import read them (one per
    /// language), Maven's default.</summary>
    private static IReadOnlyList<string> ClassFolders(WorkspaceSnapshot snapshot, JvmModule module) =>
        snapshot.BuildSystem == JvmBuildSystem.Gradle
            ? module.SourceSet("main")?.Outputs ?? []
            : [Path.Combine(module.Root, "target", "classes")];

    /// <summary>Compiles the Kotlin modules when needed and attaches their classes to JDT LS. Returns the attached module roots.</summary>
    public async Task<IReadOnlyList<string>> RefreshAsync(JvmLanguageClient java, WorkspaceSnapshot snapshot,
        Action<ProcessOutput>? output = null, CancellationToken cancel = default, bool forceCompile = false)
    {
        if (!Applies(snapshot)) return [];
        if (java.BundleProblem is { } problem) throw new InvalidOperationException(problem);
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            JvmModule[] modules = ModulesToCompile(snapshot);
            if (modules.Length == 0) return [];
            (string fingerprint, DateTime newestInputUtc) = ComputeInputFingerprint(snapshot, modules, cancel);
            string stampPath = Path.Combine(state, "stamp.txt");
            (string? cachedFingerprint, string? cachedFolder) = ReadStamp(stampPath);

            string? folder = null;
            List<string> arguments = [];

            if (!forceCompile && cachedFingerprint == fingerprint && cachedFolder is not null
                && TryReuseCachedFolder(cachedFolder, modules, arguments))
            {
                folder = cachedFolder;
            }
            else
            {
                // Skip the build when no previous stamp flagged an input change and the build's output already holds
                // compiled Kotlin classes newer than every source and build file.
                bool alreadyFresh = !forceCompile && cachedFingerprint is null
                    && await AreTargetClassesFreshAsync(snapshot, modules, newestInputUtc, cancel).ConfigureAwait(false);
                if (!alreadyFresh)
                {
                    ProcessResult result = await build.RunAsync(snapshot, CompileRequest(snapshot, modules), output, cancel).ConfigureAwait(false);
                    if (result.ExitCode != 0)
                        throw new InvalidOperationException("Kotlin classes for Java were not refreshed; the wrapper build failed." + Environment.NewLine +
                            string.Join(Environment.NewLine, result.Output.TakeLast(12).Select(line => line.Line)));
                }

                long next = Interlocked.Increment(ref generation);
                folder = Path.Combine(state, next.ToString(CultureInfo.InvariantCulture));
                for (int index = 0; index < modules.Length; index++)
                {
                    // The copy keeps only classes the Kotlin compiler wrote.
                    string copy = Path.Combine(folder, index.ToString(CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(copy);
                    foreach (string classes in ClassFolders(snapshot, modules[index]).Where(Directory.Exists))
                    {
                        foreach (string file in Directory.EnumerateFiles(classes, "*.class", SearchOption.AllDirectories))
                        {
                            if (!IsKotlin(await File.ReadAllBytesAsync(file, cancel).ConfigureAwait(false))) continue;
                            string target = Path.Combine(copy, Path.GetRelativePath(classes, file));
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            File.Copy(file, target, overwrite: true);
                        }
                    }
                    arguments.Add(Path.GetFullPath(modules[index].Root));
                    arguments.Add(copy);
                }
                WriteStamp(stampPath, fingerprint, folder);
            }

            // JDT LS may still be importing; wait until every module project exists.
            await java.WaitUntilReadyAsync(cancel).ConfigureAwait(false);
            IReadOnlyList<string> attached = JvmLanguageClient.OwnImport
                ? await java.TakeKotlinClassesAsync(arguments.Chunk(2).ToDictionary(pair => pair[0], pair => pair[1], PathNames.Comparer), cancel).ConfigureAwait(false) : [];
            for (int attempt = 0; !JvmLanguageClient.OwnImport && attempt < 30; attempt++)
            {
                var reply = await java.RequestAsync("workspace/executeCommand", new { command = Command, arguments }, cancel).ConfigureAwait(false);
                attached = [.. reply.EnumerateArray().Select(root => root.GetString()!)];
                if (attached.Count == modules.Length) break;
                await Task.Delay(TimeSpan.FromSeconds(1), cancel).ConfigureAwait(false);
            }
            if (attached.Count != modules.Length)
                throw new InvalidOperationException($"JDT LS imported {attached.Count} of {modules.Length} Kotlin modules; Java may not see Kotlin declarations.");

            foreach (string old in Directory.EnumerateDirectories(state).Where(path => !PathNames.Same(path, folder)))
                try { Directory.Delete(old, true); } catch (IOException) { }
            return attached;
        }
        finally { gate.Release(); }
    }

    private static long NextGeneration(string state)
    {
        long max = 0;
        foreach (string dir in Directory.EnumerateDirectories(state))
        {
            if (long.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out long value) && value > max)
            {
                max = value;
            }
        }
        return max;
    }

    private static (string Fingerprint, DateTime NewestInputUtc) ComputeInputFingerprint(
        WorkspaceSnapshot snapshot, JvmModule[] modules, CancellationToken cancel)
    {
        List<(string Path, long Length, long ModifiedTicks)> entries = [];
        DateTime newest = DateTime.MinValue;
        HashSet<string> seen = new(PathNames.Comparer);
        EnumerationOptions options = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };

        void Record(string path)
        {
            string full = Path.GetFullPath(path);
            if (!seen.Add(full)) return;
            FileInfo info = new(full);
            if (!info.Exists)
            {
                entries.Add((full, -1, 0));
                return;
            }
            DateTime write = info.LastWriteTimeUtc;
            if (write > newest) newest = write;
            entries.Add((full, info.Length, write.Ticks));
        }

        foreach (JvmBuildInput input in snapshot.BuildInputs)
        {
            cancel.ThrowIfCancellationRequested();
            Record(input.Path);
        }
        foreach (JvmModule module in modules)
        {
            foreach (JvmSourceRoot root in module.SourceRoots)
            {
                if (root.Kind is not (JvmSourceKind.MainKotlin or JvmSourceKind.MainJava) || !Directory.Exists(root.Path))
                {
                    continue;
                }
                foreach (string file in Directory.EnumerateFiles(root.Path, "*", options))
                {
                    cancel.ThrowIfCancellationRequested();
                    Record(file);
                }
            }
        }

        entries.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
        StringBuilder builder = new();
        foreach (JvmModule module in modules)
        {
            builder.Append("M|").Append(Path.GetFullPath(module.Root)).Append('\n');
        }
        foreach ((string path, long length, long ticks) in entries)
        {
            builder.Append(path).Append('|').Append(length.ToString(CultureInfo.InvariantCulture))
                .Append('|').Append(ticks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
        return (hash, newest);
    }

    private static async Task<bool> AreTargetClassesFreshAsync(WorkspaceSnapshot snapshot, JvmModule[] modules, DateTime newestInputUtc, CancellationToken cancel)
    {
        if (newestInputUtc == DateTime.MinValue) return false;
        foreach (JvmModule module in modules)
        {
            bool hasKotlin = false;
            foreach (string file in ClassFolders(snapshot, module).Where(Directory.Exists)
                .SelectMany(classes => Directory.EnumerateFiles(classes, "*.class", SearchOption.AllDirectories)))
            {
                cancel.ThrowIfCancellationRequested();
                if (!IsKotlin(await File.ReadAllBytesAsync(file, cancel).ConfigureAwait(false))) continue;
                hasKotlin = true;
                if (File.GetLastWriteTimeUtc(file) < newestInputUtc)
                {
                    return false;
                }
            }
            if (!hasKotlin) return false;
        }
        return true;
    }

    private static bool TryReuseCachedFolder(string folder, JvmModule[] modules, List<string> arguments)
    {
        if (!Directory.Exists(folder)) return false;
        List<string> candidate = [];
        for (int index = 0; index < modules.Length; index++)
        {
            string copy = Path.Combine(folder, index.ToString(CultureInfo.InvariantCulture));
            if (!Directory.Exists(copy) || !Directory.EnumerateFiles(copy, "*.class", SearchOption.AllDirectories).Any())
            {
                return false;
            }
            candidate.Add(Path.GetFullPath(modules[index].Root));
            candidate.Add(copy);
        }
        arguments.AddRange(candidate);
        return true;
    }

    private static (string? Fingerprint, string? Folder) ReadStamp(string stampPath)
    {
        try
        {
            if (!File.Exists(stampPath)) return (null, null);
            string[] lines = File.ReadAllLines(stampPath);
            return lines.Length >= 2 ? (lines[0].Trim(), lines[1].Trim()) : (null, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (null, null);
        }
    }

    private static void WriteStamp(string stampPath, string fingerprint, string folder)
    {
        try
        {
            File.WriteAllText(stampPath, fingerprint + "\n" + folder + "\n");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static bool IsKotlin(ReadOnlySpan<byte> classFile) => classFile.IndexOf(KotlinMetadata) >= 0;

    // The gate is left to the collector: a refresh that is being cancelled may still release it.
    public void Dispose()
    {
        if (ownsState)
        {
            try { Directory.Delete(state, true); } catch (IOException) { }
        }
    }
}
