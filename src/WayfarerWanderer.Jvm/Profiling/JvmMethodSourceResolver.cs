using Passenger.Core;

namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>A symbol a language server offered for a profiled method.</summary>
/// <param name="Name">The symbol's name.</param>
/// <param name="Container">The type or file that holds it, when the server said.</param>
/// <param name="Path">The file on disk.</param>
/// <param name="Line">The line, counting from 1.</param>
public readonly record struct JvmSymbolHit(string Name, string? Container, string Path, int Line);

/// <summary>Asks a language server which file a name is declared in. Empty when no server is running.</summary>
public delegate Task<IReadOnlyList<JvmSymbolHit>> JvmSymbolLookup(string query, CancellationToken cancel);

/// <summary>Where a profiled method's source is. The line counts from 1, 0 where none is known. <see cref="Ambiguous"/> is
/// set when more than one file matched as well: <see cref="Candidates"/> lists them, the one chosen first.</summary>
public sealed record JvmSourceHit(string Path, int Line, bool Ambiguous)
{
    /// <summary>Every file that matched as well as this one, this one first.</summary>
    public IReadOnlyList<JvmSourceCandidate> Candidates { get; init; } = [new(Path, Line)];

    public bool Equals(JvmSourceHit? other) =>
        other is not null && Path == other.Path && Line == other.Line && Ambiguous == other.Ambiguous && Candidates.SequenceEqual(other.Candidates);

    public override int GetHashCode() => HashCode.Combine(Path, Line, Ambiguous);
}

/// <summary>One file a method may be in, and the line there, 0 where none is known.</summary>
public readonly record struct JvmSourceCandidate(string Path, int Line);

/// <summary>Finds the source file for a profiled method. The first try is the file's name under the module's source roots:
/// the name the frame or the class file's <c>SourceFile</c> attribute gives, and only without one a name guessed from the
/// class. It needs no language server. The second try asks <c>workspace/symbol</c> when a lookup was given.
/// <para>A recording is a file from anywhere, so its names are not trusted: one that is no plain package, class or file
/// name is refused, and no file is read or answered that does not lie, links followed, in a source root, an output folder
/// or the workspace.</para></summary>
public sealed class JvmMethodSourceResolver
{
    private const int MaxClassFileBytes = 16 * 1024 * 1024;

    /// <summary>How many of a workspace's folders are looked in for modules before its model has been read.</summary>
    private const int MaxGuessedModules = 200;

    /// <summary>What no name in a path may hold on any system: a recording made on one is opened on another.</summary>
    private static readonly char[] Forbidden = ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    private readonly IReadOnlyList<string> sourceRoots;
    private readonly IReadOnlyList<string> outputDirs;
    private readonly JvmSymbolLookup? symbols;
    private readonly Lazy<string[]> authorized;

    public JvmMethodSourceResolver(WorkspaceSnapshot? snapshot, JvmSymbolLookup? symbols = null)
        : this(snapshot, null, symbols)
    {
    }

    /// <summary>One over a workspace's modules. With no snapshot, as while the workspace is being read, the customary
    /// Maven and Gradle roots under <paramref name="workspaceRoot"/> stand in for them.</summary>
    public JvmMethodSourceResolver(WorkspaceSnapshot? snapshot, string? workspaceRoot, JvmSymbolLookup? symbols = null)
        : this(Roots(snapshot, workspaceRoot), Outputs(snapshot), symbols, workspaceRoot ?? snapshot?.Root)
    {
    }

    /// <summary>One over several builds, for a method that may be of any: it is in as many files as they have for it.</summary>
    public static JvmMethodSourceResolver OfAll(IReadOnlyList<WorkspaceSnapshot> snapshots, string workspaceRoot, JvmSymbolLookup? symbols = null) =>
        new([.. snapshots.SelectMany(snapshot => Roots(snapshot, null))], [.. snapshots.SelectMany(Outputs)], symbols, workspaceRoot);

    public JvmMethodSourceResolver(IReadOnlyList<string> sourceRoots, IReadOnlyList<string> outputDirs, JvmSymbolLookup? symbols = null)
        : this(sourceRoots, outputDirs, symbols, null)
    {
    }

    private JvmMethodSourceResolver(IReadOnlyList<string> sourceRoots, IReadOnlyList<string> outputDirs, JvmSymbolLookup? symbols, string? workspaceRoot)
    {
        ArgumentNullException.ThrowIfNull(sourceRoots);
        ArgumentNullException.ThrowIfNull(outputDirs);
        this.sourceRoots = [.. sourceRoots.Where(root => !string.IsNullOrWhiteSpace(root))];
        this.outputDirs = [.. outputDirs.Where(output => !string.IsNullOrWhiteSpace(output))];
        this.symbols = symbols;
        authorized = new(() => [.. this.sourceRoots.Append(workspaceRoot).OfType<string>().Where(root => root.Length > 0).Select(PathNames.Canonical).Distinct()]);
    }

    /// <summary>The file and line, from source roots and class files only.</summary>
    public JvmSourceHit? TryResolve(JvmExecutionLocation location)
    {
        if (Folders(location.Method.BinaryClassName) is not { } folders || !TryNames(location, folders, out IReadOnlyList<string> names))
        {
            return null;
        }
        string package = Path.Combine([.. folders[..^1]]);
        int line = Math.Max(0, location.Line);
        List<JvmSourceCandidate> found = [];
        HashSet<string> seen = new(PathNames.Comparer);
        foreach (string name in names)
        {
            foreach (string root in sourceRoots)
            {
                string path = Path.GetFullPath(Path.Combine(root, package, name));
                if (File.Exists(path) && Authorized(path) && seen.Add(PathNames.Canonical(path)))
                {
                    found.Add(new JvmSourceCandidate(path, line));
                }
            }
        }
        return Hit(found.OrderByDescending(candidate => Rank(candidate.Path)));
    }

    /// <summary>As <see cref="TryResolve"/>, and when that finds nothing, the symbol lookup.</summary>
    public async Task<JvmSourceHit?> ResolveAsync(JvmExecutionLocation location, CancellationToken cancel = default)
    {
        JvmSourceHit? found = TryResolve(location);
        if (found is not null || symbols is null || Folders(location.Method.BinaryClassName) is not { } folders || !TryNames(location, folders, out IReadOnlyList<string> names))
        {
            return found;
        }
        List<JvmSymbolHit> hits = [];
        foreach (string query in Queries(location.Method))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                hits.AddRange(await symbols(query, cancel).ConfigureAwait(false));
            }
            // Not that there is none: the caller says so.
            catch (KotlinAnswerNotCurrentException) { throw; }
            catch (Exception) when (!cancel.IsCancellationRequested)
            {
                return null;
            }
        }
        return ChooseSymbols(location, folders, names, hits);
    }

    /// <summary>Maven and Gradle source roots of <paramref name="workspaceRoot"/> and of the modules in the folders right
    /// under it, used before a model has been read.</summary>
    public static IReadOnlyList<string> CustomaryRoots(string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        List<string> modules = [workspaceRoot];
        try
        {
            modules.AddRange(new DirectoryInfo(workspaceRoot).EnumerateDirectories()
                .Where(folder => folder.LinkTarget is null && Directory.Exists(Path.Combine(folder.FullName, "src")))
                .Take(MaxGuessedModules).Select(folder => folder.FullName).Order(StringComparer.Ordinal));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        return [.. modules.SelectMany(module => new[] { "main", "test" }.SelectMany(set => new[] { "java", "kotlin" }.Select(language => Path.Combine(module, "src", set, language))))];
    }

    /// <summary>Whether a file lies, links followed, in a source root or the workspace.</summary>
    private bool Authorized(string path)
    {
        string canonical = PathNames.Canonical(path);
        return authorized.Value.Any(root => PathNames.IsUnder(canonical, root));
    }

    /// <summary>A class's package folders and its own name last, or null where one of them could name a place outside the
    /// folder it is looked for in: a rooted name, a step up, an empty part, a drive or another character no name holds.</summary>
    private static string[]? Folders(string binaryClassName)
    {
        string[] parts = binaryClassName.Split('/');
        return parts.All(IsPlainName) ? parts : null;
    }

    private static bool IsPlainName(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(Forbidden) < 0 && !name.Any(char.IsControl) && name.Trim() == name;

    /// <summary>The names its source may have: the one the frame or the class file gives alone, else those guessed from the
    /// class. False where the name given is no plain file name.</summary>
    private bool TryNames(JvmExecutionLocation location, string[] folders, out IReadOnlyList<string> names)
    {
        string? given = string.IsNullOrWhiteSpace(location.SourceFile) ? SourceFileOf(folders) : location.SourceFile;
        names = given is null ? Guessed(location.Method.BinaryClassName, folders[^1]) : [given];
        return given is null || IsPlainName(given);
    }

    /// <summary>The <c>SourceFile</c> of the class's own file in an output folder.</summary>
    private string? SourceFileOf(string[] folders)
    {
        string relative = Path.Combine(folders) + ".class";
        foreach (string output in outputDirs)
        {
            string path = Path.GetFullPath(Path.Combine(output, relative));
            try
            {
                if (new FileInfo(path) is { Exists: true, Length: <= MaxClassFileBytes } && PathNames.IsUnder(PathNames.Canonical(path), PathNames.Canonical(output))
                    && ClassFiles.SourceFile(File.ReadAllBytes(path)) is { } named && !string.IsNullOrWhiteSpace(named))
                {
                    return named;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
        return null;
    }

    /// <summary>The names the source of a class usually has: its outermost class's, and for a Kotlin file's own class the
    /// file's without its <c>Kt</c>.</summary>
    private static IReadOnlyList<string> Guessed(string binaryClassName, string simple)
    {
        string outer = Outer(simple);
        List<string> names = [outer + ".java", outer + ".kt"];
        if (JvmProfiledNames.IsKotlinFileFacade(binaryClassName) && outer.Length > 2 && outer.EndsWith("Kt", StringComparison.Ordinal))
        {
            names.Insert(0, outer[..^2] + ".kt");
        }
        return names;
    }

    /// <summary>The best of the symbols offered that are of the method's class: a hit that only shares the method's name, or
    /// is of a class of that name in another package, is no answer.</summary>
    private JvmSourceHit? ChooseSymbols(JvmExecutionLocation location, string[] folders, IReadOnlyList<string> names, IReadOnlyList<JvmSymbolHit> hits)
    {
        string package = string.Join('/', folders[..^1]);
        string outer = Outer(folders[^1]);
        string inner = folders[^1][(folders[^1].LastIndexOf('$') + 1)..];
        (JvmSymbolHit Hit, int Score)[] scored = [.. hits
            .Where(hit => !string.IsNullOrWhiteSpace(hit.Path) && Path.IsPathFullyQualified(hit.Path) && File.Exists(hit.Path) && Authorized(hit.Path))
            .Select(hit => (hit, Score(hit)))
            .Where(row => row.Item2 > 0)
            .OrderByDescending(row => row.Item2)
            .ThenByDescending(row => Rank(row.hit.Path))
            .ThenBy(row => row.hit.Path, StringComparer.Ordinal)
            .ThenBy(row => row.hit.Line)];
        return Hit(scored.TakeWhile(row => row.Score == scored[0].Score)
            .DistinctBy(row => PathNames.Canonical(row.Hit.Path), PathNames.Comparer)
            .Select(row => new JvmSourceCandidate(Path.GetFullPath(row.Hit.Path), location.Line > 0 ? location.Line : Math.Max(0, row.Hit.Line))));

        int Score(JvmSymbolHit hit)
        {
            string container = hit.Container?.Replace('.', '/').Replace('$', '/') ?? string.Empty;
            bool file = names.Contains(Path.GetFileName(hit.Path), StringComparer.OrdinalIgnoreCase);
            bool type = hit.Name == outer || hit.Name == inner || container.Split('/').Contains(outer);
            if (!file && !type)
            {
                return 0;
            }
            bool packaged = $"/{Path.GetDirectoryName(hit.Path)?.Replace('\\', '/')}".EndsWith("/" + package, StringComparison.Ordinal)
                || container == package || container.StartsWith(package + "/", StringComparison.Ordinal);
            // Kotlin files need not lie in their package's folders, so one of the right name whose package nothing tells may be it.
            if (package.Length > 0 && !packaged && !(file && container.Length == 0 && hit.Path.EndsWith(".kt", StringComparison.OrdinalIgnoreCase)))
            {
                return 0;
            }
            return (file ? 8 : 0) + (packaged ? 4 : 0) + (type ? 1 : 0) + (hit.Name == JvmProfiledNames.DisplayMethodName(location.Method.MethodName) ? 2 : 0);
        }
    }

    private static JvmSourceHit? Hit(IEnumerable<JvmSourceCandidate> best)
    {
        JvmSourceCandidate[] found = [.. best];
        return found.Length == 0 ? null : new JvmSourceHit(found[0].Path, found[0].Line, found.Length > 1) { Candidates = found };
    }

    private static IEnumerable<string> Queries(JvmMethodId method)
    {
        string outer = Outer(method.BinaryClassName[(method.BinaryClassName.LastIndexOf('/') + 1)..]);
        yield return outer;
        if (JvmProfiledNames.IsKotlinFileFacade(method.BinaryClassName) && outer.EndsWith("Kt", StringComparison.Ordinal) && outer.Length > 2)
        {
            yield return outer[..^2];
        }
        if (!string.IsNullOrWhiteSpace(method.MethodName) && method.MethodName is not ("<init>" or "<clinit>"))
        {
            yield return JvmProfiledNames.DisplayMethodName(method.MethodName);
        }
    }

    private static string Outer(string simple) => simple.IndexOf('$') is > 0 and var dollar ? simple[..dollar] : simple;

    /// <summary>The program's own sources before its tests', and both before any other.</summary>
    private static int Rank(string path)
    {
        string normalized = path.Replace('\\', '/');
        return normalized.Contains("/src/main/", StringComparison.OrdinalIgnoreCase) ? 2 : normalized.Contains("/src/test/", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static IReadOnlyList<string> Roots(WorkspaceSnapshot? snapshot, string? workspaceRoot)
    {
        string[] roots = [.. snapshot?.Modules.SelectMany(module => module.SourceRoots).Select(root => root.Path).Where(path => !string.IsNullOrWhiteSpace(path)) ?? []];
        workspaceRoot ??= snapshot?.Root;
        return roots.Length > 0 ? roots : string.IsNullOrWhiteSpace(workspaceRoot) ? [] : CustomaryRoots(workspaceRoot);
    }

    private static IReadOnlyList<string> Outputs(WorkspaceSnapshot? snapshot) =>
        [.. snapshot?.Modules.SelectMany(module => module.SourceSets.SelectMany(set => set.Outputs).Concat(
        [
            Path.Combine(module.Root, "target", "classes"),
            Path.Combine(module.Root, "target", "test-classes"),
            Path.Combine(module.Root, "build", "classes", "java", "main"),
            Path.Combine(module.Root, "build", "classes", "java", "test"),
            Path.Combine(module.Root, "build", "classes", "kotlin", "main"),
            Path.Combine(module.Root, "build", "classes", "kotlin", "test"),
        ])) ?? []];
}
