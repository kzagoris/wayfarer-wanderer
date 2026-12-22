using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A source set that has a file, by the best of its folders that hold it.</summary>
/// <param name="Module">The module.</param>
/// <param name="Set">The set; null in a module made by hand that has folders and no sets, whose folders are its main set's.</param>
/// <param name="Folder">The folder, full.</param>
/// <param name="Compiled">Whether a compilation of the set takes the file: false for one its patterns leave out, and for a file no compiler
/// reads.</param>
/// <param name="Depth">How deep the folder is, as the file is spelled.</param>
public sealed record JvmFileOwner(JvmModule Module, JvmSourceSet? Set, string Folder, bool Compiled, int Depth)
{
    /// <summary>The set's name to the build tool.</summary>
    public string SetName => Set?.Name ?? "main";

    /// <summary>Whether it is code of the build's tests: the set says so, whatever it is called.</summary>
    public bool IsTest { get; internal init; }

    /// <summary>What the folder is to the set: a generator's or processors' is of generated sources; null for one of another language's.</summary>
    public JvmSourceKind? Kind { get; internal init; }

    /// <summary>The way from <see cref="Folder"/> to the file, in forward slashes, as it was matched: by whichever spelling of the folder the file has. Empty for
    /// the folder itself.</summary>
    public string Relative { get; internal init; } = string.Empty;

    /// <summary>The package a folder of the set's is of, dotted; empty for the source folder itself.</summary>
    public string Package => Relative.Replace('/', '.');
}

/// <summary>What a file is of, for everything that shows or asks it: the editor, the Explorer, the Tests window, the previews and an agent's tools.
/// It is the one rule for a file's owner. The sets that have it are in one order: those one of whose compilations takes it (a pattern of the build
/// may leave it out), then the deepest folder's, then a production main's, then by key. A file in no set that lies below a module's folder is
/// that module's, compiled by nothing (<see cref="Around"/>), and a file of no module is of none.
/// <para>It asks nothing of the disk and waits for no answers, so the window's thread may ask. Until the snapshot's answers are made
/// (<see cref="WorkspaceSnapshot.ReadyQueries"/>) it looks through the folders by their paths, in the same order; made, they also know a folder by its
/// other spellings.</para></summary>
public sealed class JvmFileOwners
{
    /// <summary>The most owners named in <see cref="Others"/>.</summary>
    private const int MostNamed = 3;

    /// <summary>The most characters of one name in words made here, and of the words in all: a build may call a thing anything.</summary>
    private const int LongestName = 200, LongestWords = 400;

    private readonly Lazy<JvmModule?> around;

    /// <summary>Every folder of a set that holds the file, in the order of <see cref="All"/>.</summary>
    private readonly IReadOnlyList<JvmFileOwner> held;

    private JvmFileOwners(WorkspaceSnapshot snapshot, string path, string? full, IReadOnlyList<JvmFileOwner> held)
    {
        Snapshot = snapshot;
        Path = path;
        this.held = held;
        All = [.. held.DistinctBy(one => (one.Module.Key, one.Set?.Key))];
        around = new(() => full is null ? null : Deepest(snapshot, full));
    }

    /// <summary>The snapshot it is of.</summary>
    public WorkspaceSnapshot Snapshot { get; }

    /// <summary>The file, as asked for.</summary>
    public string Path { get; }

    /// <summary>Every set that has it, each once, the one to show first.</summary>
    public IReadOnlyList<JvmFileOwner> All { get; }

    /// <summary>The deepest module whose folder is around the file, whether or not a set has it; null outside every module.</summary>
    public JvmModule? Around => around.Value;

    /// <summary>The set to show it as of; null where none has it.</summary>
    public JvmFileOwner? First => All.Count > 0 ? All[0] : null;

    /// <summary>The module to show it as of; null for a file of none.</summary>
    public JvmModule? Module => First is { } first ? first.Module : Around;

    /// <summary>The set to show it as of; null for a file in none.</summary>
    public JvmSourceSet? Set => First?.Set;

    /// <summary>The sets that have it no less than the first: what is run of the file cannot be told by it where there are several.</summary>
    public IReadOnlyList<JvmFileOwner> Alike => First is { } first ? [.. All.Where(one => (one.Compiled, one.Depth) == (first.Compiled, first.Depth))] : [];

    /// <summary>Whether it is a source of the build's that every compilation of its set leaves out by a pattern.</summary>
    public bool IsLeftOut { get; private init; }

    /// <summary>Why nothing is run of the file, in words: it is of no module, in no set, left out by a pattern, or in several sets alike; null where what is run of it
    /// is one set's. Whatever is run, debugged, tested or profiled of a file asks this.</summary>
    public string? WhyNotRun
    {
        get
        {
            string name = System.IO.Path.GetFileName(Path);
            return Module is not { } module ? $"{name} is in no module of this project."
                : All.Count == 0 && module.Failed ? $"Module '{module.Name}' could not be read: {Short(module.Problem ?? string.Empty, LongestName)}"
                : All.Count == 0 ? $"{name} is in no source folder of module '{module.Name}', so the build compiles it nowhere."
                : IsLeftOut ? $"{name} is left out of the build by a pattern of its source folder, so there is nothing of it to run."
                : Alike is { Count: > 1 } equal ? $"{name} is in {equal.Count} source sets alike: {Short(string.Join(", ", equal.Select(one => $"{one.Module.Id}:{one.SetName}")), LongestWords)}. Choose one in a run configuration (module and sourceSet)."
                : null;
        }
    }

    /// <summary>Whether it is a file of a module: of one of its sets, wherever that lies; one that is in no set, of the module around it.</summary>
    public bool IsOf(JvmModuleKey module) => All.Count > 0 ? All.Any(owner => owner.Module.Key == module) : Around?.Key == module;

    /// <summary>The other sets that have it, in words (<c>web, desktop:test and 2 more</c>); null for none.</summary>
    public string? Others
    {
        get
        {
            if (First is not { } first || All.Count < 2) return null;
            string Named(JvmModule module) => All.Any(one => one.Module.Key != module.Key && one.Module.Name == module.Name) ? module.Id : module.Name;
            string[] others = [.. All.Skip(1).Select(one => one.Module.Key == first.Module.Key ? one.SetName
                : one.SetName == "main" ? Named(one.Module) : $"{Named(one.Module)}:{one.SetName}")];
            return Several(others, MostNamed);
        }
    }

    /// <summary>The source folder of a wanted kind that holds the file, of the first set that has one: the deepest of that set's, with what it is and the way
    /// from it to the file; null for none.</summary>
    public JvmFileOwner? RootOf(Func<JvmFileOwner, JvmSourceKind, bool> wanted)
    {
        ArgumentNullException.ThrowIfNull(wanted);
        return All.Select(owner => held.Where(one => one.Module.Key == owner.Module.Key && one.Set?.Key == owner.Set?.Key && one.Kind is { } kind && wanted(one, kind)).MaxBy(one => one.Depth))
            .FirstOrDefault(root => root is not null);
    }

    /// <summary>The source roots of a kind in which what the file names is looked for, as its set is compiled: its own set's, then those of the sets of
    /// its module that are on its classpath, then main's; those of the module's main for a file in no set.</summary>
    public IReadOnlyList<string> Lookup(Func<JvmSourceKind, bool> kind)
    {
        if (Module is not { } module) return [];
        JvmSourceSet? main = JvmTarget.SetOf(module, "main");
        IEnumerable<JvmSourceSet?> uses = (Set?.CompileClasspath ?? []).Select(entry => entry.Target).OfType<JvmSourceSetKey>().Where(key => key.Module == module.Key)
            .Select(key => module.SourceSets.FirstOrDefault(set => set.Key == key));
        JvmSourceSet[] sets = [.. uses.Prepend(Set).Append(main).OfType<JvmSourceSet>().DistinctBy(set => set.Key)];
        return [.. (sets.Length > 0 ? sets.SelectMany(set => set.Roots) : RootsOf(module, null)).Where(root => kind(root.Kind)).Select(root => root.Path).Distinct(PathNames.Comparer)];
    }

    /// <summary>A set's roots; for none, those of a module made by hand without sets.</summary>
    private static IReadOnlyList<JvmSourceRoot> RootsOf(JvmModule module, JvmSourceSet? set) => set?.Roots ?? (module.SourceSets.Count == 0 ? module.SourceRoots : []);

    /// <summary>What a file is of in a snapshot.</summary>
    public static JvmFileOwners Of(WorkspaceSnapshot snapshot, string path)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(path);
        if (WorkspaceQueries.Full(path) is not { } full) return new(snapshot, path, null, []);
        // Asked once: the answers may be made meanwhile, and are not looked at again.
        WorkspaceQueries? answers = snapshot.ReadyQueries;
        bool leftOut = false;
        List<JvmFileOwner> held = answers is not null ? answers.OwnersOf(full, ref leftOut) : ByFolders(snapshot, full, ref leftOut);
        // A module made by hand may have folders and no sets, which the answers do not have.
        foreach (JvmModule module in snapshot.Modules.Where(module => module.SourceSets.Count == 0))
        {
            foreach (JvmSourceRoot root in module.SourceRoots)
                if (WorkspaceQueries.Full(root.Path) is { } folder && PathNames.Within(full, folder)) held.Add(new(module, null, folder, false, folder.Length) { IsTest = IsTests(root.Kind), Kind = root.Kind, Relative = Under(full, folder) });
        }
        JvmFileOwner[] ordered = [.. held.OrderByDescending(one => one.Compiled).ThenByDescending(one => one.Depth).ThenBy(Rank).ThenBy(one => $"{Stable(one.Module)}\n{one.Set?.Key.Name}", StringComparer.Ordinal)];
        return new(snapshot, path, full, ordered) { IsLeftOut = leftOut && !ordered.Any(one => one.Compiled) };
    }

    /// <summary>The deepest module whose folder is around a file; of two of one folder, the first by key.</summary>
    private static JvmModule? Deepest(WorkspaceSnapshot snapshot, string full) =>
        snapshot.Modules.Select(module => (Module: module, Root: WorkspaceQueries.Full(module.Root) ?? module.Root)).Where(at => PathNames.Within(full, at.Root))
            .OrderByDescending(at => at.Root.Length).ThenBy(at => Stable(at.Module), StringComparer.Ordinal).FirstOrDefault().Module;

    private static List<JvmFileOwner> ByFolders(WorkspaceSnapshot snapshot, string full, ref bool leftOut)
    {
        List<JvmFileOwner> held = [];
        string? language = JvmLanguageSession.LanguageOf(full);
        foreach (JvmModule module in snapshot.Modules)
        {
            foreach (JvmSourceSet set in module.SourceSets)
            {
                foreach (JvmSetFolder folder in JvmSetFolder.Of(module, set))
                {
                    if (!PathNames.Within(full, folder.Path)) continue;
                    bool compiled = false;
                    foreach (JvmCompilation compilation in module.Compilations.Where(one => one.Language == language && one.Sets.Contains(set.Key) && folder.Feeds(set, one)))
                    {
                        if (!folder.Patterns || AntPatterns.Takes(Below(full, folder.Path), AntPatterns.Normalized(compilation.Options?.Includes), AntPatterns.Normalized(compilation.Options?.Excludes))) compiled = true;
                        else leftOut = true;
                    }
                    held.Add(new(module, set, folder.Path, compiled, folder.Path.Length) { IsTest = set.IsTest, Kind = folder.Kind, Relative = Under(full, folder.Path) });
                }
            }
        }
        return held;
    }

    private static string Under(string full, string folder) => PathNames.Same(full, folder) ? string.Empty : PathNames.Slashed(System.IO.Path.GetRelativePath(folder, full));

    /// <summary>The way from a folder to a file in it, as patterns read it; the file's name where the folder is the file itself.</summary>
    private static string Below(string full, string folder) =>
        Under(full, folder) is { Length: > 0 } below ? below : System.IO.Path.GetFileName(full);

    /// <summary>A production main first, then other production sets, then tests.</summary>
    private static int Rank(JvmFileOwner one) => one.Set is null ? one.IsTest ? 2 : 0 : WorkspaceQueries.Rank(one.Set);

    /// <summary>The folders a set's generators and annotation processors write to, there or not, full.</summary>
    public static IEnumerable<string> GeneratedFolders(JvmModule module, JvmSourceSet set) =>
        JvmSetFolder.Of(module, set).Where(folder => folder.Role is JvmFileRole.Generator or JvmFileRole.Processed or JvmFileRole.Generated).Select(folder => folder.Path);

    /// <summary>A module's place among others that are as good, whatever order the build gave them in.</summary>
    internal static string Stable(JvmModule module) => $"{module.Key.Build.Root}\n{module.Key.Path}";

    /// <summary>Whether a folder of the kind holds tests' code.</summary>
    internal static bool IsTests(JvmSourceKind kind) => kind is JvmSourceKind.TestJava or JvmSourceKind.TestKotlin;

    /// <summary>The first names of a list and how many more there are, each and all of them cut where they are longer than a person reads.</summary>
    internal static string Several(IReadOnlyList<string> names, int most)
    {
        string[] first = [.. names.Take(most).Select(name => Short(name, LongestName))];
        return Short(names.Count > most ? $"{string.Join(", ", first)} and {names.Count - most} more"
            : first.Length < 2 ? string.Join("", first) : $"{string.Join(", ", first[..^1])} and {first[^1]}", LongestWords);
    }

    /// <summary>A text cut to its first characters, with a mark where it was.</summary>
    internal static string Short(string text, int most) => TextCuts.To(text, most);
}

/// <summary>A folder a file of a set may be in, as the build says it: which compilations of the set read it.</summary>
/// <param name="Path">The folder, full.</param>
/// <param name="Role">What it is.</param>
/// <param name="Language">The language whose compilations read it; null for whichever language a file in it is of.</param>
/// <param name="Patterns">Whether the compilations' patterns are of its files.</param>
internal readonly record struct JvmSetFolder(string Path, JvmFileRole Role, string? Language, bool Patterns)
{
    /// <summary>The kind of source root it is; null for one of another language's sources.</summary>
    public JvmSourceKind? Kind { get; init; }

    /// <summary>Whether a compilation of the set reads the folder, if it is of the language of the file asked for.</summary>
    public bool Feeds(JvmSourceSet set, JvmCompilation compilation) => Role switch
    {
        // A generator's folder holds what it wrote, which only a root of the set compiles.
        JvmFileRole.Resources or JvmFileRole.Generator => false,
        JvmFileRole.Processed => set.Compile == compilation.Key,
        _ => Language is null || compilation.Language == Language,
    };

    /// <summary>A set's folders. A root is had once in each role and language it is of; another folder that is one of them is had as that root.</summary>
    public static IEnumerable<JvmSetFolder> Of(JvmModule module, JvmSourceSet set)
    {
        Dictionary<string, List<string>> taken = new(PathNames.Comparer);
        List<JvmSetFolder> folders = [];
        void Add(string? path, JvmFileRole role, JvmSourceKind? kind, string? language, bool patterns, string? root = null)
        {
            if (path is null || WorkspaceQueries.Full(path) is not { } full) return;
            if (taken.TryGetValue(full, out List<string>? marks))
            {
                if (root is null || marks.Contains(root)) return;
                marks.Add(root);
            }
            else taken[full] = [root ?? "-"];
            folders.Add(new(full, role, language, patterns) { Kind = kind });
        }
        foreach (JvmSourceRoot root in set.Roots)
        {
            // A root feeds the compilations of its own language; a generated one, whichever its files are in.
            (JvmFileRole role, string? language) = root.Kind switch
            {
                JvmSourceKind.MainResources or JvmSourceKind.TestResources => (JvmFileRole.Resources, "none"),
                JvmSourceKind.Generated => (JvmFileRole.Generated, null),
                JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin => (JvmFileRole.Sources, "kotlin"),
                _ => (JvmFileRole.Sources, "java"),
            };
            Add(root.Path, role, root.Kind, language, patterns: true, $"{role}/{language}");
        }
        foreach (JvmLanguageSources language in set.Languages)
            foreach (string folder in language.Folders) Add(folder, JvmFileRole.OtherLanguage, null, language.Language, patterns: true);
        foreach (JvmGenerator generator in set.Generators) Add(generator.Path, JvmFileRole.Generator, JvmSourceKind.Generated, null, patterns: false);
        Add(set.Compiler?.GeneratedSources, JvmFileRole.Processed, JvmSourceKind.Generated, null, patterns: false);
        Add(GeneratedRoots.SourceOutput(module, set.Compiler), JvmFileRole.Processed, JvmSourceKind.Generated, null, patterns: false);
        return folders;
    }
}
