using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>How far a look through sources went.</summary>
public sealed class SourceCoverage
{
    /// <summary>Whether it ended at its bound: what it did not find may be in the files it did not come to.</summary>
    public bool Incomplete { get; internal set; }
}

/// <summary>Reads the source files of one snapshot's sets as the disk has them: each folder once however many sets share it, what processors and
/// generators wrote where the set compiles it, and nothing that the build's patterns leave out. Each file is handed on by its canonical path, once, and only
/// where that lies in the project's folder or in the source folder it was found in: a link to anywhere else is passed over, as is a folder that is not
/// there. It lists folders and reads files, so it is for a pool thread (<see cref="RunAsync"/>), and stops as it is cancelled.</summary>
public static class SourceScan
{
    /// <summary>The most files one look hands on, so that a folder of any size ends.</summary>
    private const int MostFiles = 50_000;

    /// <summary>The most files in the flow that sets it, a seam for tests.</summary>
    internal static AsyncLocal<int?> Bound { get; } = new();

    /// <summary>A longer source is passed over: what is looked for is in none that a person wrote.</summary>
    private const int LongestSource = 1 << 20;

    /// <summary>Folders of a build's or a tool's own, passed over where the folders are not told by a model.</summary>
    private static readonly string[] NotSources = ["target", "build", ".wayfarer", ".git", "bin", "obj", ".gradle", "node_modules"];

    /// <summary>Runs a look on a pool thread once the snapshot's answers are made, by which it tells whose a file is; where they cannot be made, it
    /// goes by the folders' paths. <paramref name="cancel"/> ends the wait and the look.</summary>
    public static async Task<T> RunAsync<T>(WorkspaceSnapshot snapshot, Func<T> look, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await snapshot.PrepareQueriesAsync(cancel).WaitAsync(cancel).ConfigureAwait(false);
        return await Task.Run(look, cancel).ConfigureAwait(false);
    }

    /// <summary>The Java and Kotlin files of the sets wanted (every one for null), by canonical path, in the model's order. Whose a file is is told by where it was
    /// found, as the build compiles a link there.</summary>
    /// <param name="snapshot">The snapshot.</param>
    /// <param name="wanted">Which folders of which sets.</param>
    /// <param name="cancel">Stops the look.</param>
    /// <param name="coverage">Told where the look ends at its bound.</param>
    public static IEnumerable<(string Path, JvmFileOwners Owners)> Files(WorkspaceSnapshot snapshot, Func<JvmModule, JvmSourceSet?, JvmSourceKind, bool>? wanted, CancellationToken cancel,
        SourceCoverage? coverage = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        HashSet<string> walked = new(PathNames.Comparer), seen = new(PathNames.Comparer);
        Exclusions excluded = new(snapshot);
        string project = PathNames.Canonical(snapshot.Root);
        int found = 0, most = Bound.Value ?? MostFiles;
        IEnumerable<string> roots = snapshot.Modules.SelectMany(module => module.SourceSets.Count > 0
            ? module.SourceSets.SelectMany(set => JvmSetFolder.Of(module, set).Where(folder => folder is { Role: JvmFileRole.Sources or JvmFileRole.Generated or JvmFileRole.Processed, Kind: { } kind }
                && wanted?.Invoke(module, set, kind) != false).Select(folder => folder.Path))
            : module.SourceRoots.Where(root => root.Kind is not (JvmSourceKind.MainResources or JvmSourceKind.TestResources) && !string.IsNullOrWhiteSpace(root.Path)
                && wanted?.Invoke(module, null, root.Kind) != false).Select(root => root.Path)).Distinct(PathNames.Comparer);
        foreach (string root in roots)
        {
            cancel.ThrowIfCancellationRequested();
            string folder = PathNames.Canonical(root);
            // One inside another that was walked has been.
            if (!Directory.Exists(folder) || walked.Any(had => PathNames.Within(folder, had))) continue;
            foreach (string given in Under(folder, below => !walked.Contains(below) && !excluded.Has(below), cancel))
            {
                JvmFileOwners owners = JvmFileOwners.Of(snapshot, given);
                if (owners.IsLeftOut || Contained(given, project, folder) is not { } file || !seen.Add(file)) continue;
                if (++found > most)
                {
                    coverage?.Incomplete = true;
                    yield break;
                }
                yield return (file, owners);
            }
            walked.Add(folder);
        }
    }

    /// <summary>Where a file found in a folder is, links followed; null for one that is gone, and for one that is neither in the project nor in the folder.</summary>
    private static string? Contained(string given, string project, string folder)
    {
        try
        {
            string file = File.GetAttributes(given).HasFlag(FileAttributes.ReparsePoint) ? PathNames.Canonical(given) : given;
            return File.Exists(file) && (PathNames.IsUnder(file, project) || PathNames.IsUnder(file, folder)) ? file : null;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The Java and Kotlin files under a folder, each folder's by name.</summary>
    private static IEnumerable<string> Under(string folder, Func<string, bool> enters, CancellationToken cancel)
    {
        foreach ((_, IReadOnlyList<string> files) in PathNames.FilesUnder(folder, enters))
        {
            cancel.ThrowIfCancellationRequested();
            foreach (string file in files)
                if (LanguageOf(file) is not null) yield return file;
        }
    }

    /// <summary>The folders of sets of which the build's patterns leave out all there is or may be: they are not walked.</summary>
    private sealed class Exclusions
    {
        /// <summary>Each folder that compilations read, with the excludes of each.</summary>
        private readonly List<(string Folder, string[][] Excludes)> folders = [];

        public Exclusions(WorkspaceSnapshot snapshot)
        {
            foreach (JvmModule module in snapshot.Modules)
            {
                foreach (JvmSourceSet set in module.SourceSets)
                {
                    foreach (JvmSetFolder folder in JvmSetFolder.Of(module, set).Where(folder => folder.Role is JvmFileRole.Sources or JvmFileRole.Generated or JvmFileRole.Processed or JvmFileRole.OtherLanguage))
                    {
                        string[][] excludes = [.. module.Compilations.Where(one => one.Sets.Contains(set.Key) && folder.Feeds(set, one))
                            .Select(one => folder.Patterns ? AntPatterns.Normalized(one.Options?.Excludes).Where(pattern => pattern.EndsWith("**", StringComparison.Ordinal) || pattern.EndsWith('/')).ToArray() : [])];
                        folders.Add((PathNames.Canonical(folder.Path), excludes));
                    }
                }
            }
            if (folders.All(folder => folder.Excludes.All(patterns => patterns.Length == 0))) folders.Clear();
        }

        /// <summary>Whether every compilation that reads a folder around <paramref name="below"/> leaves out whatever is in it: one of its patterns that ends in any
        /// depth takes a name that no pattern has.</summary>
        public bool Has(string below)
        {
            bool any = false;
            foreach ((string folder, string[][] excludes) in folders)
            {
                if (!PathNames.Within(below, folder)) continue;
                string file = (PathNames.Same(below, folder) ? string.Empty : PathNames.Slashed(Path.GetRelativePath(folder, below)) + "/") + "\u0001";
                if (excludes.Length == 0 || !excludes.All(patterns => !AntPatterns.Takes(file, [], patterns))) return false;
                any = true;
            }
            return any;
        }
    }

    /// <summary>The languages, of <c>java</c> and <c>kotlin</c>, that the snapshot's sources are in, by name, and whether all sources were looked at or both were
    /// found.</summary>
    public static (IReadOnlyList<string> Languages, bool Whole) Languages(WorkspaceSnapshot snapshot, CancellationToken cancel)
    {
        HashSet<string> found = [];
        SourceCoverage coverage = new();
        foreach ((string path, _) in Files(snapshot, null, cancel, coverage))
            if (JvmLanguageSession.LanguageOf(path) is { } language && found.Add(language) && found.Count == 2) break;
        return ([.. found.Order(StringComparer.Ordinal)], found.Count == 2 || !coverage.Incomplete);
    }

    /// <summary>The JUnit tests of the snapshot's test sets, whatever those are called: a file several of them compile is each one's.</summary>
    /// <param name="snapshot">The snapshot.</param>
    /// <param name="open">An open file's text by its canonical path; null for one that is not open.</param>
    /// <param name="reads">Whether a file, by its canonical path, may be read.</param>
    /// <param name="cancel">Stops the look.</param>
    public static IReadOnlyList<JunitTestSource> Tests(WorkspaceSnapshot snapshot, Func<string, string?> open, Func<string, bool> reads, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(reads);
        List<JunitTestSource> found = [];
        foreach ((string path, JvmFileOwners owners) in Files(snapshot, HoldsTests, cancel))
        {
            JvmFileOwner[] tested = [.. owners.All.Where(owner => owner.IsTest && Compiles(owners, owner))];
            if (tested.Length == 0 || !reads(path) || (open(path) ?? Read(path)) is not { } text) continue;
            bool kotlin = IsKotlin(path);
            foreach (JvmFileOwner owner in tested)
                found.AddRange(JunitTestDiscovery.Scan(owner.Module.Id, path, text, kotlin).Select(test => test with { SourceSet = owner.Set?.Key.Name ?? string.Empty }));
        }
        return found;
    }

    /// <summary>Whether a set's folders of a kind hold tests: every one of code in a set of tests; in a module made by hand without sets, those of tests.</summary>
    public static bool HoldsTests(JvmModule module, JvmSourceSet? set, JvmSourceKind kind) => set?.IsTest ?? JvmFileOwners.IsTests(kind);

    /// <summary>Whether a set has the file as code: a compilation of it takes the file, or, where none is known of the file's language, a folder of that
    /// language holds it.</summary>
    private static bool Compiles(JvmFileOwners owners, JvmFileOwner owner)
    {
        if (owner.Compiled) return true;
        string? language = JvmLanguageSession.LanguageOf(owners.Path);
        return !owner.Module.Compilations.Any(one => one.Language == language && owner.Set is { } set && one.Sets.Contains(set.Key))
            && owners.RootOf((of, kind) => of == owner && (kind == JvmSourceKind.Generated || kind == (language == "kotlin" ? JvmSourceKind.TestKotlin : JvmSourceKind.TestJava))) is not null;
    }

    /// <summary>Where the source of a test that ran is: its method, else its class, in the module and set it ran of where those are known, and nowhere else: another's
    /// class of the name is another test. One whose module or set is gone, or whose module is not the only one of its id, has none.</summary>
    /// <param name="snapshot">The snapshot; null for none, and <paramref name="root"/> is looked through.</param>
    /// <param name="root">The project's folder.</param>
    /// <param name="ran">The test.</param>
    /// <param name="open">An open file's text by its canonical path; null for one that is not open.</param>
    /// <param name="cancel">Stops the look.</param>
    public static (string Path, int Line)? SourceOf(WorkspaceSnapshot? snapshot, string root, JunitCase ran, Func<string, string?> open, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(ran);
        ArgumentNullException.ThrowIfNull(open);
        if (snapshot is null)
        {
            string folder = PathNames.Canonical(root);
            return In(Under(folder, below => !NotSources.Contains(Path.GetFileName(below), StringComparer.Ordinal), cancel).Select(file => Contained(file, folder, folder)).OfType<string>());
        }
        JvmModule? module = null;
        if (ran.Module is { Length: > 0 } named && (module = snapshot.Only(named)) is null) return null;
        IEnumerable<string> Of(Func<JvmModule, JvmSourceSet?, JvmSourceKind, bool> wanted) =>
            Files(snapshot, (one, of, kind) => (module is null || one.Key == module.Key) && wanted(one, of, kind), cancel).Select(file => file.Path);
        if (module is not null && JvmTarget.SetRan(module, ran.SourceSet) is { } its)
            return module.SourceSets.Count > 0 ? JvmTarget.SetOf(module, its) is { } set ? In(Of((_, of, _) => of?.Key == set.Key)) : null : In(Of((_, _, _) => true));
        // The tests, then the rest: a test may be among the main sources.
        return In(Of(HoldsTests)) ?? In(Of((one, of, kind) => !HoldsTests(one, of, kind)));

        (string Path, int Line)? In(IEnumerable<string> files)
        {
            string wantedClass = ran.ClassName.Replace('$', '.'), wantedMethod = ran.BaseMethodName;
            string reported = ran.SourcePath is { Length: > 0 } said ? Path.GetFileName(said) : string.Empty;
            HashSet<string> outers = [.. wantedClass.Split('.')];
            List<string> all = [.. files.Take(MostFiles)];
            string[] called = [.. all.Where(file => outers.Contains(Path.GetFileNameWithoutExtension(file)) || string.Equals(Path.GetFileName(file), reported, StringComparison.OrdinalIgnoreCase))];
            // A Kotlin class may be in a file of any name.
            foreach (string file in called.Concat(all.Except(called, PathNames.Comparer)))
            {
                cancel.ThrowIfCancellationRequested();
                if ((open(file) ?? Read(file)) is not { } text) continue;
                bool kotlin = IsKotlin(file);
                if (JunitTestDiscovery.Scan(ran.Module ?? string.Empty, file, text, kotlin).FirstOrDefault(test => test.ClassName.Replace('$', '.') == wantedClass && test.MethodName == wantedMethod) is { } method)
                    return (file, method.Line);
                if (JunitTestDiscovery.ScanClasses(ran.Module ?? string.Empty, file, text, kotlin).FirstOrDefault(one => one.ClassName.Replace('$', '.') == wantedClass) is { } declared)
                    return (file, declared.Line);
            }
            return null;
        }
    }

    /// <summary>The first <c>main</c> of the sources under a folder of a snapshot's, by the files' paths, and its file: none that the build leaves out or has in no set;
    /// null for none.</summary>
    public static (JunitMainSource Main, string Path)? MainUnder(WorkspaceSnapshot snapshot, string folder, Func<string, string?> open, CancellationToken cancel)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(open);
        string canonical = PathNames.Canonical(folder), project = PathNames.Canonical(snapshot.Root);
        Exclusions excluded = new(snapshot);
        foreach (string given in Under(canonical, below => !excluded.Has(below), cancel).Take(MostFiles).Order(PathNames.Comparer))
        {
            cancel.ThrowIfCancellationRequested();
            JvmFileOwners owners = JvmFileOwners.Of(snapshot, given);
            if (owners.First is not { } first || owners.IsLeftOut || Contained(given, project, canonical) is not { } file || (open(file) ?? Read(file)) is not { } text) continue;
            if (JunitTestDiscovery.ScanMains(first.Module.Id, given, text, IsKotlin(given)).FirstOrDefault() is { } main) return (main, given);
        }
        return null;
    }

    /// <summary>A source file's text; null for one that is gone, cannot be read or is longer than a person's.</summary>
    public static string? Read(string path)
    {
        try
        {
            FileInfo file = new(path);
            return file.Exists && file.Length <= LongestSource ? File.ReadAllText(path) : null;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? LanguageOf(string path) => JvmLanguageSession.LanguageOf(path) ?? (IsKotlin(path) ? "kotlin" : null);

    /// <summary>Whether a file is Kotlin, a script too.</summary>
    public static bool IsKotlin(string path) => Path.GetExtension(path).ToLowerInvariant() is ".kt" or ".kts";
}
