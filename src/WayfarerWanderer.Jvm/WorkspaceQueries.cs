using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>Whether what a context is drawn from is the import's own now.</summary>
public enum JvmFreshness
{
    /// <summary>Of the import that made the snapshot, evaluated whole.</summary>
    Current,

    /// <summary>Of an earlier import, as the module's build file is wrong now (<see cref="WorkspaceSnapshot.Retained"/>).</summary>
    Retained,

    /// <summary>Of this import, which evaluated the module in part only (<see cref="JvmModule.Problem"/>): what failed may be missing.</summary>
    Failed,
}

/// <summary>What a folder a file lies in is to the build.</summary>
public enum JvmFileRole
{
    /// <summary>A Java or Kotlin source folder of a set.</summary>
    Sources,

    /// <summary>A resource folder of a set.</summary>
    Resources,

    /// <summary>A folder of generated sources the build declares as a set's.</summary>
    Generated,

    /// <summary>A folder of a set's sources in another JVM language (<see cref="JvmLanguageSources"/>).</summary>
    OtherLanguage,

    /// <summary>A folder a generator of the set writes (<see cref="JvmGenerator"/>).</summary>
    Generator,

    /// <summary>The folder the set's annotation processors write to.</summary>
    Processed,

    /// <summary>A folder of generated sources found on disk since the import (<see cref="JvmObserved"/>).</summary>
    Observed,

    /// <summary>The folder of a module that could not be evaluated at all: its files are the build's, and nothing more is known.</summary>
    FailedModule,
}

/// <summary>Why a file of the build is compiled by none of its compilations.</summary>
public enum JvmUncompiled
{
    /// <summary>The include and exclude patterns of every compilation of its language leave it out.</summary>
    Excluded,

    /// <summary>No compilation of its set compiles a file of its kind: a set of sources only, or a file no compiler takes.</summary>
    NoCompilation,

    /// <summary>It is in a resource folder.</summary>
    Resource,

    /// <summary>It is below a module that could not be evaluated.</summary>
    FailedModule,
}

/// <summary>How a classpath entry is known for what it is.</summary>
public enum JvmReferenceKind
{
    /// <summary>The build named the source set it is made of (<see cref="JvmClasspathEntry.Target"/>).</summary>
    Target,

    /// <summary>It is the declared output of one source set, and of no other.</summary>
    Output,

    /// <summary>A jar or a folder that is no set's declared output: a library, or a project's packaged, shaded or classified jar.</summary>
    Archive,

    /// <summary>Which set it is is not known: why, and which sets it may be, are said.</summary>
    Unresolved,
}

/// <summary>A folder of the build that holds a file, and whose it is.</summary>
/// <param name="Module">The module.</param>
/// <param name="Set">The set the folder is of; null below a module that failed.</param>
/// <param name="Folder">The folder, as the build gave it, made full.</param>
/// <param name="Role">What the folder is.</param>
public sealed record JvmMembership(JvmModule Module, JvmSourceSet? Set, string Folder, JvmFileRole Role);

/// <summary>A classpath entry as the workspace knows it, in its place in the set's ordered classpath.</summary>
/// <param name="Entry">The entry as the build gave it.</param>
/// <param name="Kind">How it is known.</param>
/// <param name="Set">The source set it is made of; null for an archive and where that is not known.</param>
public sealed record JvmReference(JvmClasspathEntry Entry, JvmReferenceKind Kind, JvmSourceSetKey? Set)
{
    /// <summary>Why it is not known which set it is; null where it is, and for an archive.</summary>
    public string? Unresolved { get; init; }

    /// <summary>The sets whose declared output it is, where there are several and none is chosen.</summary>
    public IReadOnlyList<JvmSourceSetKey> Candidates { get; init; } = [];

    /// <summary>Whether it is a jar of the set's that is no output it declares (packaged or shaded), which has more than the set's classes.</summary>
    public bool Packaged { get; init; }
}

/// <summary>One compilation as a file is compiled in it: the sets it takes, what it compiles and runs with in order, its options,
/// JDK and outputs, whose it is and how fresh.</summary>
/// <param name="Module">The module whose compilation it is.</param>
/// <param name="Compilation">The compilation.</param>
/// <param name="Sets">The sets of the module it takes, in the build's order.</param>
/// <param name="Compile">The compile classpath of the set whose own compilation it is (else of its first set), never a union.</param>
/// <param name="Runtime">That set's runtime classpath.</param>
/// <param name="Freshness">Whether its module is the import's own now.</param>
public sealed record JvmContext(JvmModule Module, JvmCompilation Compilation, IReadOnlyList<JvmSourceSet> Sets, IReadOnlyList<JvmReference> Compile,
    IReadOnlyList<JvmReference> Runtime, JvmFreshness Freshness)
{
    /// <summary>What it compiles with; null where that is not known.</summary>
    public JvmCompilerSettings? Options => Compilation.Options;

    /// <summary>The JDK it runs on: its own, else its module's.</summary>
    public JvmToolchain Jdk => Compilation.Jdk ?? Module.CompileToolchain;

    /// <summary>The folder of the JDK it compiles with, as <see cref="JvmModule.CompileHome"/> finds it: it asks the disk.</summary>
    public string? CompileHome() => Module.CompileHome(Compilation.Jdk);

    /// <summary>The folders it writes classes to.</summary>
    public IReadOnlyList<string> Outputs => Compilation.Outputs;

    /// <summary>The build it is of.</summary>
    public JvmBuildKey Build => Module.Key.Build;

    /// <summary>Classes compiled of its sets' other languages since the import (<see cref="JvmObserved.Classes"/>).</summary>
    public IReadOnlyList<string> Classes { get; init; } = [];
}

/// <summary>What a file is to the build: the folders of it that hold the file, and each compilation that compiles it, most likely
/// first.</summary>
/// <param name="Path">The file, as asked for.</param>
/// <param name="Members">The folders that hold it: the most specific first, then a production main set's, then by key.</param>
/// <param name="Contexts">The compilations that compile it, in the same order, an active target first where it is one of them.</param>
public sealed record JvmFileContexts(string Path, IReadOnlyList<JvmMembership> Members, IReadOnlyList<JvmContext> Contexts)
{
    /// <summary>Whether the build has the file.</summary>
    public bool IsMember => Members.Count > 0;

    /// <summary>Why a file the build has is compiled by none of its compilations; null where one compiles it, and for a file the build has not.</summary>
    public JvmUncompiled? Uncompiled { get; init; }
}

/// <summary>A source set that uses another on a classpath: by which scopes, <c>compile</c> and <c>runtime</c>.</summary>
public sealed record JvmDependent(JvmSourceSetKey Set, IReadOnlyList<string> Scopes);

/// <summary>What the disk has now that the import did not declare: Maven's generated source folders, as builds write them, and the
/// classes compiled of a set's other languages. Each reading is of one snapshot, has a revision of its own, keeps copies of what it
/// was given, and changes nothing of the snapshot.</summary>
/// <param name="Snapshot">The snapshot it was read of; null for <see cref="None"/>.</param>
/// <param name="Revision">Which reading it is; 0 for none.</param>
public sealed record JvmObserved(WorkspaceSnapshot? Snapshot, long Revision)
{
    /// <summary>Nothing observed.</summary>
    public static JvmObserved None { get; } = new(null, 0);

    /// <summary>The generated source folders found on disk, by set.</summary>
    public IReadOnlyDictionary<JvmSourceSetKey, IReadOnlyList<string>> Generated
    {
        get;
        init => field = value.ToFrozenDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)[.. pair.Value]);
    } = FrozenDictionary<JvmSourceSetKey, IReadOnlyList<string>>.Empty;

    /// <summary>The folder of classes compiled of a set's other languages, by set (<see cref="LanguageClassBridge"/>).</summary>
    public IReadOnlyDictionary<JvmSourceSetKey, string> Classes
    {
        get;
        init => field = value.ToFrozenDictionary();
    } = FrozenDictionary<JvmSourceSetKey, string>.Empty;

    /// <summary>What the disk has now, after <paramref name="previous"/>: Maven's generated folders of main and test sets as
    /// <see cref="GeneratedRoots.Compiled"/> finds them, and <paramref name="classes"/>. It walks folders: never on the window's thread.</summary>
    public static JvmObserved Read(WorkspaceSnapshot snapshot, JvmObserved? previous = null, IReadOnlyDictionary<JvmSourceSetKey, string>? classes = null,
        CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Dictionary<JvmSourceSetKey, IReadOnlyList<string>> generated = [];
        foreach (JvmModule module in snapshot.Modules)
        {
            foreach (JvmSourceSet set in module.SourceSets)
            {
                cancel.ThrowIfCancellationRequested();
                if (snapshot.BuildSystem == JvmBuildSystem.Maven && set.Name is "main" or "test"
                    && GeneratedRoots.Compiled(set, GeneratedRoots.Processed(module, set.Compiler)) is { Count: > 0 } found)
                    generated[set.Key] = found;
            }
        }
        return new(snapshot, (previous?.Revision ?? 0) + 1) { Generated = generated, Classes = classes ?? FrozenDictionary<JvmSourceSetKey, string>.Empty };
    }
}

/// <summary>Answers of one snapshot, read off indexes made once (<see cref="WorkspaceSnapshot.Queries"/>): which folders of the
/// build hold a file and which compilations compile it, what a compilation is compiled and run with, and what uses a set or an
/// output.
/// <para>A question asks nothing of the disk: no folder is listed, no file is checked, no jar is read and no path is made canonical.
/// A path is looked up as the caller gives it, through its folders one after the other, in the case the platform compares names in,
/// as each folder said it does when the indexes were made. <see cref="ContextsThroughLinks"/> alone makes a path canonical, and only
/// where the path as given is in no folder of the build: the path as given wins, so a link inside one set's folder to another set's
/// folder is answered as the first set's file.</para>
/// <para>Making the indexes of folders and outputs makes each canonical, a call or two into the system where its folder is there, and
/// asks each folder whether it tells case apart: <see cref="WorkspaceImportSession"/> has them made on a pool thread as it publishes
/// a snapshot (<see cref="WorkspaceSnapshot.PrepareQueriesAsync"/>), and the window's thread only takes them once they are made
/// (<see cref="WorkspaceSnapshot.ReadyQueries"/>). A set's classpaths are resolved, and what uses what is indexed, when first asked
/// for, of what was made then: neither asks the disk.</para></summary>
public sealed class WorkspaceQueries
{
    private readonly Index index;
    private readonly Folders? observed;

    internal WorkspaceQueries(WorkspaceSnapshot snapshot, CancellationToken cancel = default)
        : this(new Index(snapshot, cancel), JvmObserved.None, null)
    {
    }

    private WorkspaceQueries(Index index, JvmObserved said, Folders? observed)
    {
        this.index = index;
        Observed = said;
        this.observed = observed;
    }

    /// <summary>Making a snapshot's answers failed; said without the users of addresses, for the IDE's log.</summary>
    public static event Action<string>? Failed;

    internal static void Report(Exception error) =>
        Failed?.Invoke($"The workspace's answers could not be made ({error.GetType().Name}): {Secrets.WithoutUsers(error.Message)}");

    /// <summary>Counts the indexes made in the flow that sets it, a seam for tests.</summary>
    internal static AsyncLocal<StrongBox<int>?> Counting { get; } = new();

    /// <summary>Called as an index begins, with what cancels it, in the flow that sets it: a seam for tests.</summary>
    internal static AsyncLocal<Action<CancellationToken>?> Starting { get; } = new();

    /// <summary>The snapshot it answers of.</summary>
    public WorkspaceSnapshot Snapshot => index.Snapshot;

    /// <summary>What the disk had at the reading these answers take in; <see cref="JvmObserved.None"/> for the imported declarations alone.</summary>
    public JvmObserved Observed { get; }

    /// <summary>Whether each folder of the model (of builds, modules, sources and outputs) is still the one it was as these were made, by its canonical path; not where that cannot be told. It asks the
    /// disk: never on the window's thread.</summary>
    internal bool IsWhereItWas(CancellationToken cancel)
    {
        Resolver now = new(cancel);
        return index.Places.All(place => place.Value is { } was && string.Equals(now.CanonicalOf(place.Key), was, StringComparison.Ordinal));
    }

    /// <summary>These answers with <paramref name="reading"/> of this snapshot taken in, and the indexes of the snapshot shared: this one
    /// answers as it did. Its folders are made canonical here, so it is not for the window's thread.</summary>
    public WorkspaceQueries Observing(JvmObserved reading, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(reading);
        if (!ReferenceEquals(reading.Snapshot, Snapshot) && !ReferenceEquals(reading, JvmObserved.None))
            throw new ArgumentException("The reading is of another snapshot.", nameof(reading));
        Folders folders = new(new Resolver(cancel));
        foreach ((JvmSourceSetKey key, IReadOnlyList<string> roots) in reading.Generated)
        {
            if (!index.Sets.TryGetValue(key, out Index.Owned? owned)) continue;
            Compiler[] java = [.. index.CompilersOf(key).Where(compiler => compiler.Compilation.Language == "java")];
            foreach (string root in roots) folders.Add(root, new Folder(root, owned.Module, owned.Set, JvmFileRole.Observed, java, Patterns: true));
        }
        folders.Seal();
        return new(index, reading, folders);
    }

    /// <summary>Which folders of the build hold <paramref name="path"/>, as it is given, and which compilations compile it.</summary>
    /// <param name="path">The file.</param>
    /// <param name="active">The compilation the person chose to work in, first where it compiles the file.</param>
    public JvmFileContexts ContextsFor(string path, JvmCompilationKey? active = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (Full(path) is not { } full) return new(path, [], []);
        List<Match> found = [];
        Walk(full, found);
        return Answer(path, full, found, active);
    }

    /// <summary>As <see cref="ContextsFor"/>, and where the path as given is in no folder of the build, as its canonical path is: a file
    /// reached through a link from outside the build's folders. The path as given wins where it is in any. It asks the disk: not for
    /// the window's thread.</summary>
    public JvmFileContexts ContextsThroughLinks(string path, JvmCompilationKey? active = null)
    {
        JvmFileContexts given = ContextsFor(path, active);
        if (given.IsMember || Full(path) is not { } full) return given;
        string canonical;
        try
        {
            canonical = Trimmed(PathNames.Canonical(full));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return given;
        }
        if (string.Equals(canonical, full, StringComparison.Ordinal)) return given;
        List<Match> found = [];
        Walk(canonical, found);
        return Answer(path, canonical, found, active);
    }

    private JvmFileContexts Answer(string path, string full, List<Match> found, JvmCompilationKey? active)
    {
        if (found.Count == 0) return new(path, [], []);
        string? language = JvmLanguageSession.LanguageOf(full);
        bool excluded = false, code = false, resources = false;
        Dictionary<JvmCompilationKey, (JvmCompilation Compilation, int Depth)> compiling = [];
        foreach (Match match in found)
        {
            Folder folder = match.Folder;
            code |= folder.Role is not (JvmFileRole.Resources or JvmFileRole.FailedModule);
            resources |= folder.Role == JvmFileRole.Resources;
            foreach (Compiler compiler in folder.Compiles)
            {
                if (compiler.Compilation.Language != language) continue;
                if (!Takes(match, compiler))
                {
                    excluded = true;
                    continue;
                }
                if (!compiling.TryGetValue(compiler.Compilation.Key, out var had) || had.Depth < match.Depth) compiling[compiler.Compilation.Key] = (compiler.Compilation, match.Depth);
            }
        }
        List<JvmContext> contexts = [.. compiling.Values.OrderByDescending(one => one.Depth).ThenBy(one => Rank(one.Compilation)).ThenBy(one => Stable(one.Compilation.Key), StringComparer.Ordinal)
            .Select(one => Context(one.Compilation.Key)!)];
        if (active is { } chosen && contexts.FindIndex(context => context.Compilation.Key == chosen) is > 0 and int at)
        {
            JvmContext first = contexts[at];
            contexts.RemoveAt(at);
            contexts.Insert(0, first);
        }
        JvmMembership[] members = [.. found.DistinctBy(match => (object)match.Folder, ReferenceEqualityComparer.Instance).OrderByDescending(match => match.Depth).ThenBy(match => Rank(match.Folder.Set))
            .ThenBy(match => match.Folder.Set is { } set ? Stable(set.Key) : string.Empty, StringComparer.Ordinal)
            .Select(match => new JvmMembership(match.Folder.Module, match.Folder.Set, match.Folder.Path, match.Folder.Role))];
        JvmUncompiled? uncompiled = contexts.Count > 0 ? null
            : excluded ? JvmUncompiled.Excluded
            : resources && language is null ? JvmUncompiled.Resource
            : code ? JvmUncompiled.NoCompilation
            : resources ? JvmUncompiled.Resource
            : JvmUncompiled.FailedModule;
        return new(path, members, contexts) { Uncompiled = uncompiled };
    }

    /// <summary>The sets a folder of which holds a file by its full path, for <see cref="JvmFileOwners"/>, which orders them: a set is there once for each
    /// folder of it. <paramref name="leftOut"/> is set where a pattern leaves the file out of a compilation.</summary>
    internal List<JvmFileOwner> OwnersOf(string full, ref bool leftOut)
    {
        List<Match> found = [];
        Walk(full, found);
        string? language = JvmLanguageSession.LanguageOf(full);
        List<JvmFileOwner> owners = [];
        foreach (Match match in found)
        {
            if (match.Folder.Set is not { } set) continue;
            bool compiled = false;
            foreach (Compiler compiler in match.Folder.Compiles.Where(one => one.Compilation.Language == language))
            {
                if (Takes(match, compiler)) compiled = true;
                else leftOut = true;
            }
            owners.Add(new(match.Folder.Module, set, match.Folder.Path, compiled, match.Depth) { IsTest = set.IsTest, Kind = match.Folder.Kind, Relative = match.Relative });
        }
        return owners;
    }

    private static bool Takes(Match match, Compiler compiler) => !match.Folder.Patterns
        || AntPatterns.Takes(match.Relative.Length > 0 ? match.Relative : System.IO.Path.GetFileName(match.File), compiler.Includes, compiler.Excludes);

    /// <summary>Whether the build has a file, as the path is given: it is in a folder of one of its sets, or below a module that failed.</summary>
    public bool Has(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Full(path) is { } full && (Any(full, index.Folders) || Any(full, observed));
    }

    /// <summary>Whether a file is in a source or resource folder a set declares, as the path is given.</summary>
    public bool InSourceFolder(string path) =>
        Full(path) is { } full && Any(full, index.Folders, folder => folder.Set is not null && folder.Role is JvmFileRole.Sources or JvmFileRole.Resources or JvmFileRole.Generated);

    /// <summary>Whether a file is in a folder the build writes sources to, as the path is given: where processors write, or Maven's
    /// <c>generated-sources</c>, of which the Java server may have no project yet.</summary>
    public bool InGeneratedFolder(string path) =>
        Full(path) is { } full && Any(full, index.Written);

    /// <summary>A compilation as a file is compiled in it; null for one the snapshot has not.</summary>
    public JvmContext? Context(JvmCompilationKey compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        if (index.Contexts.GetValueOrDefault(compilation)?.Value is not { } context) return null;
        if (Observed.Classes.Count == 0) return context;
        string[] classes = [.. context.Sets.Select(set => Observed.Classes.GetValueOrDefault(set.Key)).OfType<string>()];
        return classes.Length == 0 ? context : context with { Classes = classes };
    }

    /// <summary>The source set of a key, and its module; null for one the snapshot has not.</summary>
    public (JvmModule Module, JvmSourceSet Set)? Set(JvmSourceSetKey key) =>
        index.Sets.TryGetValue(key, out Index.Owned? owned) ? (owned.Module, owned.Set) : null;

    /// <summary>A set's classpath of a scope (<c>compile</c> or <c>runtime</c>) as the workspace knows it, in its order and with what is there twice.</summary>
    public IReadOnlyList<JvmReference> References(JvmSourceSetKey set, string scope)
    {
        ArgumentNullException.ThrowIfNull(set);
        if (!index.Sets.TryGetValue(set, out Index.Owned? owned)) return [];
        return scope switch
        {
            "compile" => owned.Compile,
            "runtime" => owned.Runtime,
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "a scope is compile or runtime"),
        };
    }

    /// <summary>The sets that declare a folder or jar their output, by any spelling of it the index knows (as declared, its canonical
    /// path, a classpath's spelling through a link): every one of them, in the snapshot's order.</summary>
    public IReadOnlyList<JvmSourceSetKey> OwnersOf(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return Full(output) is { } full ? index.OwnersOf(full) : [];
    }

    /// <summary>The sets whose classpaths have the set's classes, as the build named them or by its one output; with
    /// <paramref name="transitive"/>, those that have theirs in turn, nearest first. A set is not its own dependent, and a cycle ends
    /// where it comes round. The first question of what uses what resolves every set's classpaths, a fraction of a second in a build
    /// of hundreds of modules.</summary>
    public IReadOnlyList<JvmDependent> DependentsOf(JvmSourceSetKey set, bool transitive = false)
    {
        ArgumentNullException.ThrowIfNull(set);
        IReadOnlyDictionary<JvmSourceSetKey, IReadOnlyList<JvmDependent>> dependents = index.Uses.Dependents;
        IReadOnlyList<JvmDependent> direct = dependents.GetValueOrDefault(set) ?? [];
        if (!transitive) return direct;
        List<JvmDependent> all = [];
        HashSet<JvmSourceSetKey> seen = [set];
        Queue<JvmSourceSetKey> next = new([set]);
        while (next.TryDequeue(out JvmSourceSetKey? at))
        {
            foreach (JvmDependent dependent in dependents.GetValueOrDefault(at) ?? [])
            {
                if (!seen.Add(dependent.Set)) continue;
                all.Add(dependent);
                next.Enqueue(dependent.Set);
            }
        }
        return all;
    }

    /// <summary>The sets whose classpaths name a file or folder: by its path as given, or, for a set's output, by any spelling of the
    /// output (<see cref="OwnersOf"/>), whichever set it is or is not known to be. Made as <see cref="DependentsOf(JvmSourceSetKey, bool)"/>'s answers are.</summary>
    public IReadOnlyList<JvmSourceSetKey> DependentsOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (Full(path) is not { } full) return [];
        return index.Uses.Users.Find(Key(index.IdentityOf(full) ?? full)) ?? [];
    }

    /// <summary>What this snapshot has otherwise than <paramref name="previous"/>, an earlier revision of the same owner; all of it where there is none.
    /// What the disk was observed to have is not compared.</summary>
    public WorkspaceChanges ChangesSince(WorkspaceSnapshot? previous) => WorkspaceChanges.Between(previous, Snapshot);

    private void Walk(string full, List<Match> found)
    {
        index.Folders.Walk(full, found);
        observed?.Walk(full, found);
    }

    private static bool Any(string full, Folders? folders, Func<Folder, bool>? which = null)
    {
        if (folders is null) return false;
        List<Match> found = [];
        folders.Walk(full, found);
        return which is null ? found.Count > 0 : found.Exists(match => which(match.Folder));
    }

    /// <summary>A production main first, then other production sets, then tests.</summary>
    private static int Rank(JvmCompilation compilation) => compilation.IsTest ? 2 : compilation.Sets.Any(set => set.Name == "main") ? 0 : 1;

    internal static int Rank(JvmSourceSet? set) => set is null ? 3 : set.IsTest ? 2 : set.Key.Name == "main" ? 0 : 1;

    private static string Stable(JvmCompilationKey key) => $"{key.Module.Build.Root}\n{key.Module.Path}\n{key.Name}";

    private static string Stable(JvmSourceSetKey key) => $"{key.Module.Build.Root}\n{key.Module.Path}\n{key.Name}";

    /// <summary>A path made full, with no separator at its end (the root of all stays itself); null for one that names nothing.</summary>
    internal static string? Full(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (IsFull(path)) return Trimmed(path);
        try
        {
            return Trimmed(System.IO.Path.GetFullPath(path));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>Whether a path is full and spelled as <see cref="System.IO.Path.GetFullPath(string)"/> would spell it, as a build's
    /// paths mostly are: no other separator, none twice, and no name that starts with a dot, which may be <c>.</c> or <c>..</c>.</summary>
    private static bool IsFull(string path)
    {
        if (!System.IO.Path.IsPathFullyQualified(path) || path.Contains(System.IO.Path.AltDirectorySeparatorChar) && System.IO.Path.AltDirectorySeparatorChar != System.IO.Path.DirectorySeparatorChar) return false;
        char separator = System.IO.Path.DirectorySeparatorChar;
        for (int at = 1; at < path.Length; at++)
        {
            if (path[at - 1] == separator && (path[at] == separator || path[at] == '.') || path[at] is ' ' or '.' && (at == path.Length - 1 || path[at + 1] == separator)) return false;
        }
        return true;
    }

    /// <summary>Without separators at the end; the root of all stays itself.</summary>
    private static string Trimmed(string path) => path.TrimEnd(Separators) is { Length: > 0 } trimmed ? trimmed : path;

    /// <summary>A path as a table keys it: without separators at the end, as <see cref="PathNames.Above"/> spells the folders over a path,
    /// so the root of all is empty.</summary>
    private static string Key(string path) => path.TrimEnd(Separators);

    private static readonly char[] Separators = PathNames.Separators.ToArray();

    /// <summary>A compilation of a folder's files, with its patterns made as the build tools read them.</summary>
    private sealed record Compiler(JvmCompilation Compilation, IReadOnlyList<string> Includes, IReadOnlyList<string> Excludes);

    /// <summary>A folder of the build, and what compiles the files in it.</summary>
    private sealed record Folder(string Path, JvmModule Module, JvmSourceSet? Set, JvmFileRole Role, IReadOnlyList<Compiler> Compiles, bool Patterns, JvmSourceKind? Kind = null);

    /// <summary>A folder that holds a file: <paramref name="Depth"/> is the length of its spelling, <paramref name="Relative"/> the way to the
    /// file in forward slashes, <paramref name="File"/> the path that was looked up.</summary>
    private readonly record struct Match(Folder Folder, int Depth, string Relative, string File);

    /// <summary>What is asked of the disk while indexes are made: each path's canonical one and whether it is there, each folder whether
    /// it tells case apart. Below a folder that is not there nothing more is asked. Let go of once they are made.</summary>
    private sealed class Resolver(CancellationToken cancel)
    {
        private readonly Dictionary<string, (string Canonical, bool There)> canonical = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> folding = new(StringComparer.Ordinal);

        /// <summary>The path made canonical, as <see cref="PathNames.Canonical"/> makes it; null where it cannot be.</summary>
        public string? CanonicalOf(string full) => Resolved(full)?.Canonical;

        private (string Canonical, bool There)? Resolved(string full)
        {
            if (canonical.TryGetValue(full, out (string Canonical, bool There) known)) return known;
            cancel.ThrowIfCancellationRequested();
            string? parent = System.IO.Path.GetDirectoryName(full);
            try
            {
                // A drive's own folder is spelled with its separator, as without it is the drive's current folder.
                string asked = full.EndsWith(':') ? full + System.IO.Path.DirectorySeparatorChar : full;
                if (parent is not null && Resolved(parent) is { There: false } missing) known = (System.IO.Path.Join(missing.Canonical, System.IO.Path.GetFileName(full)), false);
                else if (System.IO.Path.Exists(asked)) known = (Trimmed(PathNames.Canonical(asked)), true);
                else known = (parent is not null && Resolved(parent) is { } above ? System.IO.Path.Join(above.Canonical, System.IO.Path.GetFileName(full)) : full, false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
            canonical[full] = known;
            return known;
        }

        /// <summary>Whether a spelling of <paramref name="key"/> in another case names it: every folder over it ignores case.</summary>
        public bool Folds(string key)
        {
            if (!CaseFolded) return false;
            foreach (ReadOnlySpan<char> above in PathNames.Above(key))
            {
                string folder = above.ToString();
                if (!folding.TryGetValue(folder, out bool ignores))
                {
                    cancel.ThrowIfCancellationRequested();
                    folding[folder] = ignores = PathNames.CaseIgnoredIn(folder);
                }
                if (!ignores) return false;
            }
            return true;
        }

        public void Clear()
        {
            canonical.Clear();
            canonical.TrimExcess();
            folding.Clear();
            folding.TrimExcess();
        }
    }

    /// <summary>Whether names may be alike but for case on this platform's volumes (Windows', macOS's).</summary>
    private static readonly bool CaseFolded = PathNames.Comparer is PathComparer;

    /// <summary>Values by path, found by a path in the case the platform compares names in, as each key's folders said they do when it
    /// was added: a look-up asks nothing of the disk. Two keys alike but for case in folders that tell it apart are two.</summary>
    private sealed class PathTable<T>
    {
        private sealed class Entry(string key, bool folds)
        {
            public string Key { get; } = key;

            public bool Folds { get; } = folds;

            public List<T> Values { get; } = [];
        }

        private readonly Dictionary<string, List<Entry>> byPath = new(CaseFolded ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        public bool IsEmpty => byPath.Count == 0;

        /// <summary>The values of a key, added if it is new; <paramref name="folds"/> says whether another case of it names it.</summary>
        public List<T> Values(string key, bool folds)
        {
            key = Key(key);
            if (!byPath.TryGetValue(key, out List<Entry>? entries)) byPath[key] = entries = [];
            Entry? entry = entries.Find(one => string.Equals(one.Key, key, StringComparison.Ordinal));
            if (entry is null) entries.Add(entry = new(key, folds));
            return entry.Values;
        }

        /// <summary>The values of the key spelled so, else of one alike but for case that folds it; null for none.</summary>
        public IReadOnlyList<T>? Find(string key)
        {
            if (!byPath.TryGetValue(key, out List<Entry>? entries)) return null;
            foreach (Entry entry in entries)
                if (string.Equals(entry.Key, key, StringComparison.Ordinal)) return entry.Values;
            foreach (Entry entry in entries)
                if (entry.Folds) return entry.Values;
            return null;
        }
    }

    /// <summary>Folders by their full and canonical paths, looked up by the folders over a path.</summary>
    private sealed class Folders(Resolver resolver)
    {
        private readonly PathTable<Folder> byPath = new();

        public void Seal() => resolver.Clear();

        public void Add(string given, Folder folder)
        {
            if (Full(given) is not { } full) return;
            Put(full, folder);
            if (resolver.CanonicalOf(full) is { } other && !string.Equals(other, full, StringComparison.Ordinal)) Put(other, folder);
        }

        private void Put(string key, Folder folder)
        {
            List<Folder> folders = byPath.Values(key, resolver.Folds(key));
            if (!folders.Exists(one => ReferenceEquals(one, folder))) folders.Add(folder);
        }

        /// <summary>Adds the folders that hold <paramref name="full"/>: the path itself, then each folder over it.</summary>
        public void Walk(string full, List<Match> found)
        {
            if (byPath.IsEmpty) return;
            Take(Key(full), full, found);
            foreach (ReadOnlySpan<char> above in PathNames.Above(full))
                Take(above.ToString(), full, found);
        }

        private void Take(string at, string full, List<Match> found)
        {
            if (byPath.Find(at) is not { } folders) return;
            string relative = at.Length >= full.Length ? string.Empty : PathNames.Slashed(full[(at.Length + 1)..]);
            foreach (Folder folder in folders) found.Add(new(folder, at.Length, relative, full));
        }
    }

    /// <summary>The indexes of one snapshot, made once and never changed.</summary>
    private sealed class Index
    {
        /// <summary>A set and its module, with its classpaths as the workspace knows them, resolved when first asked for.</summary>
        public sealed class Owned(JvmModule module, JvmSourceSet set, Func<JvmClasspathEntry, JvmReference> resolve)
        {
            private readonly Lazy<(IReadOnlyList<JvmReference> Compile, IReadOnlyList<JvmReference> Runtime)> references =
                new(() => ([.. set.CompileClasspath.Select(resolve)], [.. set.RuntimeClasspath.Select(resolve)]), LazyThreadSafetyMode.ExecutionAndPublication);

            public JvmModule Module { get; } = module;

            public JvmSourceSet Set { get; } = set;

            public IReadOnlyList<JvmReference> Compile => references.Value.Compile;

            public IReadOnlyList<JvmReference> Runtime => references.Value.Runtime;
        }

        /// <summary>What uses each set, and each file by its path or its output's identity: made of every set's classpaths when first asked for.</summary>
        public sealed record Reverse(IReadOnlyDictionary<JvmSourceSetKey, IReadOnlyList<JvmDependent>> Dependents, PathTable<JvmSourceSetKey> Users);

        private readonly Dictionary<JvmSourceSetKey, List<Compiler>> compilers = [];

        /// <summary>Each spelling of an output the index knows, with its identity: its canonical path, which every spelling of one folder has.</summary>
        private readonly PathTable<string> identities = new();

        /// <summary>The sets that declare an output, by its identity.</summary>
        private readonly Dictionary<string, List<JvmSourceSetKey>> owners = new(StringComparer.Ordinal);

        private readonly Lazy<Reverse> reverse;

        public Index(WorkspaceSnapshot snapshot, CancellationToken cancel)
        {
            if (Counting.Value is { } counted) Interlocked.Increment(ref counted.Value);
            Starting.Value?.Invoke(cancel);
            cancel.ThrowIfCancellationRequested();
            Snapshot = snapshot;
            Resolver resolver = new(cancel);
            Folders = new(resolver);
            Written = new(resolver);
            Dictionary<JvmCompilationKey, (JvmModule Module, JvmCompilation Compilation)> compilations = [];
            foreach (JvmModule module in snapshot.Modules)
            {
                foreach (JvmCompilation compilation in module.Compilations)
                {
                    if (!compilations.TryAdd(compilation.Key, (module, compilation))) continue;
                    Compiler compiler = new(compilation, AntPatterns.Normalized(compilation.Options?.Includes), AntPatterns.Normalized(compilation.Options?.Excludes));
                    foreach (JvmSourceSetKey set in compilation.Sets)
                    {
                        if (!compilers.TryGetValue(set, out List<Compiler>? of)) compilers[set] = of = [];
                        of.Add(compiler);
                    }
                }
            }
            foreach (JvmModule module in snapshot.Modules)
            {
                cancel.ThrowIfCancellationRequested();
                if (module.Failed) Folders.Add(module.Root, new Folder(module.Root, module, null, JvmFileRole.FailedModule, [], Patterns: false));
                foreach (JvmSourceSet set in module.SourceSets)
                {
                    if (!Sets.TryAdd(set.Key, new(module, set, Resolve))) continue;
                    IReadOnlyList<Compiler> compiles = CompilersOf(set.Key);
                    foreach (JvmSetFolder folder in JvmSetFolder.Of(module, set))
                        Folders.Add(folder.Path, new Folder(folder.Path, module, set, folder.Role, [.. compiles.Where(compiler => folder.Feeds(set, compiler.Compilation))], folder.Patterns, folder.Kind));
                    string?[] processed = [set.Compiler?.GeneratedSources, GeneratedRoots.SourceOutput(module, set.Compiler)];
                    foreach (string? folder in processed.Append(snapshot.BuildSystem == JvmBuildSystem.Maven ? GeneratedRoots.Folder(set) : null))
                        if (folder is not null) Written.Add(folder, new Folder(folder, module, set, JvmFileRole.Processed, [], Patterns: false));
                    foreach (string output in set.Outputs) Own(output, set.Key, resolver);
                }
            }
            // A classpath's folder spelled otherwise than any output is declared, through a link, is that output.
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (Owned owned in Sets.Values)
            {
                cancel.ThrowIfCancellationRequested();
                foreach (JvmClasspathEntry entry in owned.Set.CompileClasspath.Concat(owned.Set.RuntimeClasspath))
                {
                    if (IsArchive(entry.Path) || !seen.Add(entry.Path) || Full(entry.Path) is not { } full || IdentityOf(full) is not null) continue;
                    if (resolver.CanonicalOf(full) is { } canonical && owners.ContainsKey(canonical)) identities.Values(full, resolver.Folds(full)).Add(canonical);
                }
            }
            foreach (JvmWorkspaceBuild build in snapshot.Builds) Place(build.Key.Root);
            foreach (JvmModule module in snapshot.Modules)
            {
                cancel.ThrowIfCancellationRequested();
                Place(module.Root);
                foreach (JvmSourceSet set in module.SourceSets.Concat(module.Platforms?.SourceSets ?? []))
                {
                    foreach (JvmSetFolder folder in JvmSetFolder.Of(module, set)) Place(folder.Path);
                    foreach (string output in set.Outputs) Place(output);
                    foreach (JvmClasspathEntry entry in set.CompileClasspath.Concat(set.RuntimeClasspath))
                        if (!IsArchive(entry.Path)) Place(entry.Path);
                }
            }
            void Place(string path)
            {
                if (Full(path) is { } full && !Places.ContainsKey(full)) Places[full] = resolver.CanonicalOf(full);
            }
            Folders.Seal();
            foreach ((JvmCompilationKey key, (JvmModule module, JvmCompilation compilation)) in compilations)
            {
                Contexts[key] = new(() =>
                {
                    JvmSourceSet[] sets = [.. compilation.Sets.Select(set => Sets.GetValueOrDefault(set)?.Set).OfType<JvmSourceSet>()];
                    Owned? classpath = (sets.FirstOrDefault(set => set.Compile == key) ?? sets.FirstOrDefault()) is { } by ? Sets[by.Key] : null;
                    JvmFreshness freshness = snapshot.Retained.Contains(module.Key) ? JvmFreshness.Retained : module.Problem is not null ? JvmFreshness.Failed : JvmFreshness.Current;
                    return new JvmContext(module, compilation, sets, classpath?.Compile ?? [], classpath?.Runtime ?? [], freshness);
                }, LazyThreadSafetyMode.ExecutionAndPublication);
            }
            reverse = new(Reversed, LazyThreadSafetyMode.ExecutionAndPublication);
        }

        public WorkspaceSnapshot Snapshot { get; }

        /// <summary>The folders of the model by their full paths, each with the canonical one it had; null for one that could not be told.</summary>
        public Dictionary<string, string?> Places { get; } = new(StringComparer.Ordinal);

        public Folders Folders { get; }

        /// <summary>The folders the build writes sources to: where processors write, and Maven's <c>generated-sources</c>, which holds
        /// no sources of its own until a build.</summary>
        public Folders Written { get; }

        public Dictionary<JvmSourceSetKey, Owned> Sets { get; } = [];

        /// <summary>Each compilation as a file is compiled in it, made when first asked for.</summary>
        public Dictionary<JvmCompilationKey, Lazy<JvmContext>> Contexts { get; } = [];

        /// <summary>What uses each set and each file, made of every set's classpaths.</summary>
        public Reverse Uses => reverse.Value;

        public IReadOnlyList<Compiler> CompilersOf(JvmSourceSetKey set) => compilers.GetValueOrDefault(set) ?? [];

        /// <summary>The identity of an output by a spelling of it the index knows; null for a path that is no output.</summary>
        public string? IdentityOf(string full) => identities.Find(Key(full)) is [{ } identity, ..] ? identity : null;

        public IReadOnlyList<JvmSourceSetKey> OwnersOf(string full) => IdentityOf(full) is { } identity ? owners[identity] : [];

        /// <summary>Keeps a set as an owner of an output, under the output's identity, which its declared spelling and its canonical
        /// path both name.</summary>
        private void Own(string output, JvmSourceSetKey set, Resolver resolver)
        {
            if (Full(output) is not { } full) return;
            string identity = IdentityOf(full) ?? resolver.CanonicalOf(full) ?? full;
            foreach (string spelling in new[] { full, identity })
            {
                List<string> named = identities.Values(spelling, resolver.Folds(spelling));
                if (named.Count == 0) named.Add(identity);
            }
            if (!owners.TryGetValue(identity, out List<JvmSourceSetKey>? of)) owners[identity] = of = [];
            if (!of.Contains(set)) of.Add(set);
        }

        private Reverse Reversed()
        {
            Dictionary<JvmSourceSetKey, List<JvmDependent>> dependents = [];
            PathTable<JvmSourceSetKey> users = new();
            foreach (Owned owned in Sets.Values)
            {
                foreach ((string scope, IReadOnlyList<JvmReference> references) in new[] { ("compile", owned.Compile), ("runtime", owned.Runtime) })
                {
                    foreach (JvmReference reference in references)
                    {
                        if (Full(reference.Entry.Path) is { } path)
                        {
                            // A set's entries come together, so a set had already is the last one. An output is had by its identity;
                            // another case of a path names it where the platform's volumes ignore case, as no folder is asked here.
                            List<JvmSourceSetKey> naming = users.Values(IdentityOf(path) ?? path, CaseFolded);
                            if (naming.Count == 0 || naming[^1] != owned.Set.Key) naming.Add(owned.Set.Key);
                        }
                        if (reference.Set is not { } used || used == owned.Set.Key) continue;
                        if (!dependents.TryGetValue(used, out List<JvmDependent>? of)) dependents[used] = of = [];
                        if (of.Count == 0 || of[^1].Set != owned.Set.Key) of.Add(new(owned.Set.Key, [scope]));
                        else if (!of[^1].Scopes.Contains(scope)) of[^1] = of[^1] with { Scopes = [.. of[^1].Scopes, scope] };
                    }
                }
            }
            return new(dependents.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<JvmDependent>)pair.Value), users);
        }

        /// <summary>An entry as the workspace knows it: by the target the build named, else by the one set whose declared output it
        /// is, by any spelling of it; several such sets leave it unresolved, and a file no set declares is an archive.</summary>
        private JvmReference Resolve(JvmClasspathEntry entry)
        {
            string? full = Full(entry.Path);
            if (entry.Target is { } target)
            {
                // A jar of the set's that is no output it declares has more than its classes: packaged, or shaded.
                bool declared = full is not null && IdentityOf(full) is { } identity && owners[identity].Contains(target);
                return Sets.ContainsKey(target)
                    ? new(entry, JvmReferenceKind.Target, target) { Packaged = IsArchive(entry.Path) && !declared }
                    : new(entry, JvmReferenceKind.Unresolved, null) { Unresolved = $"the source set {target.Name} of {target.Module.Path} is not in the model" };
            }
            IReadOnlyList<JvmSourceSetKey> owning = full is not null ? OwnersOf(full) : [];
            if (owning.Count == 1) return new(entry, JvmReferenceKind.Output, owning[0]);
            if (owning.Count > 1)
                return new(entry, JvmReferenceKind.Unresolved, null) { Unresolved = entry.Unresolved ?? $"{owning.Count} source sets declare it their output", Candidates = owning };
            return entry.Unresolved is { } why ? new(entry, JvmReferenceKind.Unresolved, null) { Unresolved = why } : new(entry, JvmReferenceKind.Archive, null);
        }

        private static bool IsArchive(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".jar" or ".zip";
    }
}
