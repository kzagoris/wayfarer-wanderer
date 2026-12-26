using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// JDT LS compiles Java alone, so Java cannot see what Kotlin, AspectJ, Groovy and Scala declare until something has compiled
/// them. The bridge has the project's wrapper compile the source sets that hold them when sources or build files changed,
/// copies the classes that were not compiled of Java into folders it owns, one for each source set, and gives those to the
/// sets' projects in JDT LS. Each recompile uses a new folder, so JDT LS reindexes it; when nothing changed since the last
/// build, the existing classes are reused without re-running the build. A set that does not compile keeps back its own
/// classes alone. The project tree gains nothing beyond the wrapper's normal output.
/// </summary>
public sealed class LanguageClassBridge : IDisposable
{
    private static readonly byte[] KotlinMetadata = Encoding.ASCII.GetBytes("Lkotlin/Metadata;");
    private readonly JvmBuild build;
    private readonly string state;
    private readonly bool ownsState;
    private readonly SemaphoreSlim gate = new(1);
    private long generation;

    /// <summary>The server that has the classes, and the folder they are in.</summary>
    private JvmLanguageClient? givenTo;
    private string? givenFolder;

    /// <summary>The model whose classes were last compiled, or found compiled, without a failure; null after one.</summary>
    private WorkspaceSnapshot? compiledOf;
    private bool hasFailed;

    /// <summary>The class files that were found to be as they were copied, or to be Java's own, each with its stamp then.</summary>
    private Dictionary<string, (long Written, long Length, bool IsOther)> asCopied = new(PathNames.Comparer);

    /// <summary>How many class files are remembered; for tests.</summary>
    internal int Known => asCopied.Count;

    public LanguageClassBridge(JvmBuild? build = null, string? cacheRoot = null)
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

    /// <summary>Whether a file is a source whose classes Java sees through the bridge.</summary>
    public static bool Compiles(string path) => Path.GetExtension(path).ToLowerInvariant() is ".kt" or ".groovy" or ".scala" or ".aj";

    public static bool Applies(WorkspaceSnapshot snapshot) =>
        snapshot.BuildSystem is JvmBuildSystem.Maven or JvmBuildSystem.Gradle && Candidates(snapshot).Any();

    /// <summary>A source set with another language's sources: Kotlin's plugin names a Kotlin folder in every module it is
    /// applied to, there or not, and the others' their own.</summary>
    internal sealed record Part(JvmModule Module, JvmSourceSet Set)
    {
        /// <summary>The folders its sources are in, Java's among them: Gradle's Kotlin plugin compiles the Kotlin files there
        /// too, and Spring's aspects lie there.</summary>
        public IEnumerable<string> Folders => Set.Roots.Where(root => root.Kind is JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin
                or JvmSourceKind.MainJava or JvmSourceKind.TestJava).Select(root => root.Path)
            .Concat(Set.Languages.SelectMany(language => language.Folders)).Select(Path.GetFullPath).Distinct(PathNames.Comparer);

        public bool Holds(Func<string, bool> file) => Folders.Where(Directory.Exists).Any(folder => Directory.EnumerateFiles(folder, "*", Deep).Any(file));
    }

    private static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true };

    private static IEnumerable<Part> Candidates(WorkspaceSnapshot snapshot) =>
        from module in snapshot.Modules
        // A model made by hand may have roots alone: they are its main set's.
        from set in module.SourceSets.Count > 0 ? module.SourceSets
            : [new JvmSourceSet(module.Id + ":main", "main", false, module.SourceRoots, [], [], []) { Key = new(module.Key, "main") }]
        where set.Languages.Count > 0 || set.Roots.Any(root => root.Kind is JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin)
        select new Part(module, set);

    /// <summary>The sets that hold a file of another language. Those of a main set are compiled here; the rest (tests, which
    /// take the whole of a project with them) give the classes a build has left.</summary>
    internal static Part[] Parts(WorkspaceSnapshot snapshot) => [.. Candidates(snapshot).Where(part => part.Holds(Compiles))];

    /// <summary>The run that compiles the main sets: Maven's <c>compile</c>, or each Gradle set's own tasks
    /// (<c>compileKotlin</c>, <c>compileAspectj</c>), which leave the module's Java uncompiled where they can. One that fails
    /// does not keep the others from theirs. Null where there is nothing to compile.</summary>
    internal static JvmBuildRequest? CompileRequest(WorkspaceSnapshot snapshot, IReadOnlyList<Part> parts)
    {
        Part[] main = [.. parts.Where(part => part.Set.Name == "main")];
        if (main.Length == 0) return null;
        // What compiles a set is of it as it is now: a set or module that is gone as the build is about to start keeps it from starting.
        JvmTarget[] targets = [.. main.Select(part => JvmTarget.To(snapshot, part.Module, part.Set))];
        if (snapshot.BuildSystem != JvmBuildSystem.Gradle)
            return new(snapshot.Root, string.Join(',', main.Select(part => part.Module.Id)), "compile", ["--fail-at-end"]) { Targets = targets };
        List<string> tasks = [];
        foreach (Part part in main)
        {
            if (part.Set.Roots.Any(root => root.Kind == JvmSourceKind.MainKotlin) && part.Holds(file => file.EndsWith(".kt", StringComparison.OrdinalIgnoreCase)))
                tasks.Add(GradleJvmBuildAdapter.TaskPath(JvmTarget.To(snapshot, part.Module, part.Set).Selector, "compileKotlin"));
            foreach (JvmLanguageSources language in part.Set.Languages)
            {
                string extension = language.Language == "aspectj" ? ".aj" : "." + language.Language;
                if (language.Task is { } task && language.Folders.Where(Directory.Exists).Any(folder => Directory.EnumerateFiles(folder, "*" + extension, Deep).Any()))
                    tasks.Add(task);
            }
        }
        return tasks.Count == 0 ? null : new(snapshot.Root, ".", tasks[0], [.. tasks[1..], "--continue"]) { Targets = targets };
    }

    /// <summary>The folders the build writes a set's classes to, as the import read them; where it read none, Maven's.</summary>
    private static IReadOnlyList<string> ClassFolders(Part part) =>
        part.Set.Outputs.Count > 0 ? part.Set.Outputs : [Path.Combine(part.Module.Root, "target", part.Set.IsTest ? "test-classes" : "classes")];

    /// <summary>Compiles the other languages when needed and gives their classes to JDT LS. Returns the roots of the modules
    /// that have some, none where the server could not take them: it then goes on with those it had
    /// (<see cref="JvmLanguageClient.JavaImportProblems"/>). Where part of the build failed, what it did compile is given all
    /// the same before that is thrown.</summary>
    /// <param name="now">The project's snapshot as it is when asked, for who keeps one: the build does not start for one that was replaced
    /// by another without its sets.</param>
    /// <param name="beside">Whether the server has the projects of several builds, this one of them: only its own classes are given then, and only where the
    /// server has not those very ones.</param>
    /// <param name="isReload">Whether a compile is forced only for a project that was read again: none runs then for the very model whose classes there are, with its sources, build files and
    /// what it was compiled against as they were and the classes of other languages those that were copied: a build outside the IDE makes others.</param>
    /// <param name="compiled">Told once nothing more is compiled, before the server is waited for.</param>
    public async Task<IReadOnlyList<string>> RefreshAsync(JvmLanguageClient java, WorkspaceSnapshot snapshot,
        Action<ProcessOutput>? output = null, CancellationToken cancel = default, bool forceCompile = false, Func<WorkspaceSnapshot?>? now = null,
        bool beside = false, Action? compiled = null, bool isReload = false)
    {
        if (!Applies(snapshot)) return [];
        if (java.BundleProblem is { } problem) throw new InvalidOperationException("Java cannot see other languages' classes: " + problem);
        await gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            Part[] parts = Parts(snapshot);
            if (parts.Length == 0) return [];
            (string fingerprint, DateTime newestInputUtc) = ComputeInputFingerprint(snapshot, parts, cancel);
            string stampPath = Path.Combine(state, "stamp.txt");
            (string? cachedFingerprint, string? cachedFolder, string? cachedReads) = ReadStamp(stampPath);

            string? folder = null;
            InvalidOperationException? failed = null;
            (IReadOnlyCollection<string> given, IReadOnlyCollection<string> made) reads = ReadBy(snapshot, parts, cancel);
            // As it is before anything is compiled: what is written meanwhile is another the next time.
            WorkspaceDisk readBefore = WorkspaceDisk.OfFiles(reads.given, cancel);
            string PrintNow() => PrintOf(readBefore, WorkspaceDisk.OfFiles(reads.made, cancel));
            // A link is read again with nothing forced.
            if ((isReload || beside) && !hasFailed && ReferenceEquals(compiledOf, snapshot))
                forceCompile = forceCompile && !isReload || cachedFolder is not null
                    && !(cachedReads is { Length: > 0 } && cachedReads == PrintNow() && await AreAsCopiedAsync(parts, cachedFolder, cancel).ConfigureAwait(false));
            if (!forceCompile && cachedFingerprint == fingerprint && cachedFolder is not null && Directory.Exists(cachedFolder))
            {
                folder = cachedFolder;
            }
            else
            {
                // Until this one made what it is to.
                (compiledOf, hasFailed) = (null, true);
                // Skip the build when no previous stamp flagged an input change and the build's output already holds
                // compiled classes newer than every source and build file.
                bool alreadyFresh = !forceCompile && cachedFingerprint is null
                    && await AreTargetClassesFreshAsync(parts, newestInputUtc, cancel).ConfigureAwait(false);
                if (!alreadyFresh && CompileRequest(snapshot, parts) is { } request)
                {
                    ProcessResult result = await build.RunAsync(snapshot, request, output, cancel, now).ConfigureAwait(false);
                    if (result.ExitCode != 0)
                        failed = new InvalidOperationException("Some classes of Kotlin, AspectJ, Groovy or Scala that Java uses may be missing or old; the wrapper build failed." + Environment.NewLine +
                            string.Join(Environment.NewLine, result.Output.TakeLast(12).Select(line => line.Line)));
                }

                long next = Interlocked.Increment(ref generation);
                folder = Path.Combine(state, next.ToString(CultureInfo.InvariantCulture));
                asCopied.Clear();
                for (int index = 0; index < parts.Length; index++)
                {
                    // The copy keeps only classes that no Java was compiled to: those the server makes itself.
                    string copy = Path.Combine(folder, index.ToString(CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(copy);
                    foreach (string classes in ClassFolders(parts[index]).Where(Directory.Exists))
                    {
                        foreach (string file in Directory.EnumerateFiles(classes, "*.class", SearchOption.AllDirectories))
                        {
                            if (!IsOther(await File.ReadAllBytesAsync(file, cancel).ConfigureAwait(false))) continue;
                            string target = Path.Combine(copy, Path.GetRelativePath(classes, file));
                            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                            File.Copy(file, target, overwrite: true);
                        }
                    }
                }
                // After a failure the next refresh tries again.
                if (failed is null) WriteStamp(stampPath, fingerprint, folder, alreadyFresh ? "" : PrintNow());
                hasFailed = failed is not null;
            }
            compiledOf = hasFailed ? null : snapshot;
            Dictionary<JvmSourceSetKey, string> given = [];
            List<string> attached = [];
            for (int index = 0; index < parts.Length; index++)
            {
                string copy = Path.Combine(folder, index.ToString(CultureInfo.InvariantCulture));
                if (!Directory.Exists(copy) || !Directory.EnumerateFiles(copy, "*.class", SearchOption.AllDirectories).Any()) continue;
                given[parts[index].Set.Key] = copy;
                string root = Path.GetFullPath(parts[index].Module.Root);
                if (!attached.Contains(root, PathNames.Comparer)) attached.Add(root);
            }

            compiled?.Invoke();
            // The folders go with the projects (JdtWorkspaceModel), which the server has once it is ready. Of a snapshot the server
            // has since left for a newer one they are not given: the refresh asked for with that one gives its own.
            await java.WaitUntilReadyAsync(cancel).ConfigureAwait(false);
            if (beside ? !java.HasModelOf(snapshot) : java.Snapshot is { } served && JvmLanguageClient.IsOlder(snapshot, served)) return [];
            bool taken = beside && ReferenceEquals(java, givenTo) && folder == givenFolder && failed is null
                || await java.TakeLanguageClassesAsync(given, cancel, beside ? snapshot.Root : null).ConfigureAwait(false);
            (givenTo, givenFolder) = taken ? (java, folder) : (null, null);
            if (taken)
                foreach (string old in Directory.EnumerateDirectories(state).Where(path => !PathNames.Same(path, folder)))
                    try { Directory.Delete(old, true); } catch (IOException) { }
            if (failed is not null) throw failed;
            return taken ? attached : [];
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

    internal static (string Fingerprint, DateTime NewestInputUtc) ComputeInputFingerprint(
        WorkspaceSnapshot snapshot, Part[] parts, CancellationToken cancel)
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
            if (!input.IsPlatforms) Record(input.Path);
        }
        foreach (Part part in parts)
        {
            foreach (string folder in part.Folders.Where(Directory.Exists))
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*", options))
                {
                    cancel.ThrowIfCancellationRequested();
                    Record(file);
                }
            }
        }
        // What is not compiled here changes with a build of the person's.
        DateTime sources = newest;
        foreach (string classes in parts.Where(part => part.Set.Name != "main").SelectMany(ClassFolders).Where(Directory.Exists))
        {
            foreach (string file in Directory.EnumerateFiles(classes, "*.class", options))
            {
                cancel.ThrowIfCancellationRequested();
                Record(file);
            }
        }
        newest = sources;

        entries.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
        StringBuilder builder = new();
        // The cached copies are by place: each place's set by its whole key, so sets of one id in another order are another cache.
        foreach (Part part in parts)
        {
            builder.Append("S|").Append(part.Set.Id).Append('|').Append(part.Set.Key).Append('\n');
        }
        foreach ((string path, long length, long ticks) in entries)
        {
            builder.Append(path).Append('|').Append(length.ToString(CultureInfo.InvariantCulture))
                .Append('|').Append(ticks.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
        return (hash, newest);
    }

    /// <summary>What the compile of the main sets reads beside their own sources: what is there before it, and what it makes itself on the way, of the other sets of the build that they are compiled against.</summary>
    private static (IReadOnlyCollection<string> Given, IReadOnlyCollection<string> Made) ReadBy(WorkspaceSnapshot snapshot, Part[] parts, CancellationToken cancel)
    {
        HashSet<string> given = new(PathNames.Comparer), made = new(PathNames.Comparer);
        Dictionary<JvmSourceSetKey, Part> sets = [];
        foreach (JvmModule module in snapshot.Modules)
            foreach (JvmSourceSet set in module.SourceSets) sets.TryAdd(set.Key, new(module, set));
        Queue<Part> left = new(parts.Where(part => part.Set.Name == "main"));
        HashSet<JvmSourceSetKey> own = [.. left.Select(part => part.Set.Key)], seen = [.. own];
        while (left.TryDequeue(out Part? part))
        {
            cancel.ThrowIfCancellationRequested();
            foreach (JvmReference used in snapshot.Queries.References(part.Set.Key, "compile"))
            {
                JvmSourceSetKey[] of = used.Set is { } key ? [key] : [.. used.Candidates];
                (of.Length == 0 ? given : made).Add(used.Entry.Path);
                foreach (JvmSourceSetKey other in of)
                    if (sets.TryGetValue(other, out Part? next) && seen.Add(other)) left.Enqueue(next);
            }
            JvmCompilation[] compilations = [.. part.Module.Compilations.Where(one => one.Sets.Contains(part.Set.Key))];
            foreach (JvmCompilation compilation in compilations) given.UnionWith(compilation.Kotlin?.PluginClasspath ?? []);
            given.UnionWith(part.Set.Compiler?.ProcessorPath ?? []);
            foreach (string? home in compilations.SelectMany(one => new[] { one.Jdk?.Home, one.Kotlin?.JdkHome }).Append(part.Set.Jdk?.Home).Append(part.Module.CompileToolchain.Home))
                if (home is { Length: > 0 }) given.Add(Path.Combine(home, "release"));
            // The sources of the sets that are copied are looked at by themselves (ComputeInputFingerprint).
            if (own.Contains(part.Set.Key)) continue;
            foreach (JvmSourceRoot root in part.Set.Roots)
                if (root.Kind is not (JvmSourceKind.MainResources or JvmSourceKind.TestResources)) (root.Kind == JvmSourceKind.Generated ? made : given).Add(root.Path);
            given.UnionWith(part.Set.Languages.SelectMany(language => language.Folders));
        }
        given.ExceptWith(made);
        return (given, made);
    }

    /// <summary>What stands for what a compile read; empty where that is not known, which is the same as nothing.</summary>
    private static string PrintOf(WorkspaceDisk given, WorkspaceDisk made) =>
        given.Doubt is null && made.Doubt is null ? string.Create(CultureInfo.InvariantCulture, $"{given.Print:x}-{given.Files}-{made.Print:x}-{made.Files}") : "";

    /// <summary>The largest class that is read to tell whether it is as it was copied; one that is larger is in doubt.</summary>
    private const int LargestClass = 16 * 1024 * 1024;

    /// <summary>Whether the build's output has the very classes of other languages that were copied from it; not where that cannot be told. A file is read once for as long as its stamp stays.</summary>
    private async Task<bool> AreAsCopiedAsync(Part[] parts, string folder, CancellationToken cancel)
    {
        WorkspaceDisk.Budget budget = new(WorkspaceDisk.MostFiles, cancel);
        // Of the files there are now, and in the place of the last only once all were looked at.
        Dictionary<string, (long Written, long Length, bool IsOther)> now = new(PathNames.Comparer);
        static bool IsClass(string path) => path.EndsWith(".class", StringComparison.OrdinalIgnoreCase);
        try
        {
            for (int index = 0; index < parts.Length; index++)
            {
                string copy = Path.Combine(folder, index.ToString(CultureInfo.InvariantCulture));
                // By its place in the copy, where the last of two is the one there is.
                Dictionary<string, (string File, long Written, long Length)> others = new(PathNames.Comparer);
                foreach (string classes in ClassFolders(parts[index]).Where(Directory.Exists))
                {
                    foreach ((string file, long length, long written) in WorkspaceDisk.FilesUnder(classes, budget))
                    {
                        if (!IsClass(file)) continue;
                        if (length > LargestClass) return false;
                        bool isKnown = asCopied.TryGetValue(file, out (long Written, long Length, bool IsOther) had) && (had.Written, had.Length) == (written, length);
                        if (isKnown ? had.IsOther : IsOther(await File.ReadAllBytesAsync(file, cancel).ConfigureAwait(false))) others[Path.GetRelativePath(classes, file)] = (file, written, length);
                        else now[file] = (written, length, false);
                    }
                }
                if (others.Count != (Directory.Exists(copy) ? WorkspaceDisk.FilesUnder(copy, budget).Count(file => IsClass(file.Path)) : 0)) return false;
                foreach ((string place, (string file, long written, long length)) in others)
                {
                    string copied = Path.Combine(copy, place);
                    if (!File.Exists(copied)) return false;
                    if (!asCopied.TryGetValue(file, out (long Written, long Length, bool IsOther) had) || had != (written, length, true))
                    {
                        if (new FileInfo(copied).Length != length) return false;
                        byte[] there = await File.ReadAllBytesAsync(file, cancel).ConfigureAwait(false), given = await File.ReadAllBytesAsync(copied, cancel).ConfigureAwait(false);
                        if (!there.AsSpan().SequenceEqual(given)) return false;
                    }
                    now[file] = (written, length, true);
                }
            }
        }
        // A folder or a file that cannot be read, a link, or more than are looked at.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        asCopied = now;
        return true;
    }

    private static async Task<bool> AreTargetClassesFreshAsync(Part[] parts, DateTime newestInputUtc, CancellationToken cancel)
    {
        if (newestInputUtc == DateTime.MinValue) return false;
        foreach (Part part in parts.Where(part => part.Set.Name == "main"))
        {
            bool has = false;
            foreach (string file in ClassFolders(part).Where(Directory.Exists)
                .SelectMany(classes => Directory.EnumerateFiles(classes, "*.class", SearchOption.AllDirectories)))
            {
                cancel.ThrowIfCancellationRequested();
                if (!IsOther(await File.ReadAllBytesAsync(file, cancel).ConfigureAwait(false))) continue;
                has = true;
                if (File.GetLastWriteTimeUtc(file) < newestInputUtc)
                {
                    return false;
                }
            }
            if (!has) return false;
        }
        return true;
    }

    /// <summary>What was last copied, of what sources, and what its compile read; empty where that is not known.</summary>
    private static (string? Fingerprint, string? Folder, string? Reads) ReadStamp(string stampPath)
    {
        try
        {
            if (!File.Exists(stampPath)) return (null, null, null);
            string[] lines = File.ReadAllLines(stampPath);
            return lines.Length >= 2 ? (lines[0].Trim(), lines[1].Trim(), lines.ElementAtOrDefault(2)?.Trim()) : (null, null, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (null, null, null);
        }
    }

    private static void WriteStamp(string stampPath, string fingerprint, string folder, string reads)
    {
        try
        {
            File.WriteAllText(stampPath, fingerprint + "\n" + folder + "\n" + reads + "\n");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static bool IsKotlin(ReadOnlySpan<byte> classFile) => classFile.IndexOf(KotlinMetadata) >= 0;

    /// <summary>Whether a class was compiled of something other than Java: its <c>SourceFile</c> says of what. One compiled
    /// without that is Java's unless Kotlin marked it.</summary>
    internal static bool IsOther(ReadOnlySpan<byte> classFile) =>
        IsKotlin(classFile) || ClassFiles.SourceFile(classFile) is { } source && !source.EndsWith(".java", StringComparison.OrdinalIgnoreCase);

    // The gate is left to the collector: a refresh that is being cancelled may still release it.
    public void Dispose()
    {
        if (ownsState)
        {
            try { Directory.Delete(state, true); } catch (IOException) { }
        }
    }
}
