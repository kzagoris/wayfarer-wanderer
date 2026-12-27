using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>What the Java server's projects are made of, worked out here so its extension (<c>Jdtls/WorkspaceModel.java</c>)
/// only carries it out: one Eclipse project for each source set that holds Java, with what the build compiles it with.</summary>
internal sealed record JdtWorkspaceModel(long Revision, string Session, IReadOnlyList<JdtProject> Projects);

/// <summary>One source set as an Eclipse project. <see cref="Module"/> and <see cref="ModuleRoot"/> are whose it is, as the
/// project itself lies in the server's own workspace.</summary>
internal sealed record JdtProject(string Name, string Set, string Module, string ModuleRoot, bool Test)
{
    public IReadOnlyList<JdtRoot> Roots { get; init; } = [];

    /// <summary>The classpath in the build's order, then what the set only runs with, closed to its code: Eclipse's
    /// compiler asks for types javac does not, one a library's class only mentions.</summary>
    public IReadOnlyList<JdtEntry> Entries { get; init; } = [];

    public string? Jdk { get; init; }

    public int? Level { get; init; }

    public bool Release { get; init; }

    public bool Preview { get; init; }

    public bool Parameters { get; init; }

    public string? Encoding { get; init; }

    /// <summary>Whether the sources are a named module, which sees only what its descriptor requires.</summary>
    public bool Modular { get; init; }

    public IReadOnlyList<string> AddExports { get; init; } = [];

    public IReadOnlyList<string> AddReads { get; init; } = [];

    /// <summary>The annotation processors the server runs; null where it runs none.</summary>
    public JdtProcessing? Processing { get; init; }
}

/// <summary>A source root. One another project owns (<see cref="Shared"/>) is linked deeper, as the server gives a file
/// found twice to the project that has it at the shorter path.</summary>
internal sealed record JdtRoot(string Path, IReadOnlyList<string> Includes, IReadOnlyList<string> Excludes, bool Generated = false, bool Shared = false);

/// <summary>A classpath entry: another project by name, or a jar or class folder by path.</summary>
internal sealed record JdtEntry(string? Project, string? Path, string? Sources = null, bool Closed = false, bool Module = false);

internal sealed record JdtProcessing(IReadOnlyList<string> Path, IReadOnlyList<string> Processors, IReadOnlyDictionary<string, string> Options);

/// <summary>The projects for the Java server, and what it was given a choice of and what it took, said for a person: a set compiled by
/// several compilations, a folder in several sets.</summary>
internal sealed record JdtProjection(IReadOnlyList<JdtProject> Projects, IReadOnlyList<string> Notes)
{
    /// <summary>What a person knows the module in a folder by: its name, with its owner's where a module of another owner has the same.</summary>
    public IReadOnlyDictionary<string, string> Modules { get; init; } = new Dictionary<string, string>();
}

/// <summary>One owner's part of a projection: its answers, with what was observed for them, and what it is called.</summary>
internal sealed record JdtOwner(WorkspaceQueries Queries, OwnerName Name);

/// <summary>Makes a <see cref="JdtWorkspaceModel"/> of a snapshot's answers (<see cref="WorkspaceQueries"/>) and what was observed on
/// disk with them (<see cref="JvmObserved"/>): which set an entry is, which build a module is of and the JDK that compiles a set are
/// theirs; what is Eclipse's own (runtime entries closed, the module path, Lombok, processors or their folder, other languages'
/// classes, folders inside folders) is decided here.</summary>
internal static partial class JdtWorkspaceModels
{
    /// <summary>The most notes said of one projection; the rest are counted.</summary>
    internal const int MostNotes = 20;

    /// <summary>The projects for <paramref name="snapshot"/> as its disk is now, with <paramref name="classes"/>, the folders of the classes
    /// compiled of a set's other languages (<see cref="LanguageClassBridge"/>). It walks folders: never on the window's thread.</summary>
    public static IReadOnlyList<JdtProject> Projects(WorkspaceSnapshot snapshot, IReadOnlyDictionary<JvmSourceSetKey, string>? classes = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Of(snapshot.Queries.Observing(JvmObserved.Read(snapshot, classes: classes))).Projects;
    }

    /// <summary>The projects of <paramref name="queries"/>, with what they observed. It asks the disk: never on the window's thread.</summary>
    public static JdtProjection Of(WorkspaceQueries queries)
    {
        ArgumentNullException.ThrowIfNull(queries);
        return Of([new(queries, OwnerName.Alone)]);
    }

    /// <summary>One projection of several builds, each answered for by its own queries: an owner's projects are made as they are without the others, and
    /// called by <see cref="OwnerName.Project"/>. Only where one declares the very file another names is that entry its project (<see cref="Declared"/>).
    /// A folder two of them have goes by the rule for folders that sets share. It asks the disk: never on the window's thread.</summary>
    public static JdtProjection Of(IReadOnlyList<JdtOwner> owners)
    {
        ArgumentNullException.ThrowIfNull(owners);
        List<Part> parts = [];
        List<Held> all = [];
        foreach (JdtOwner owner in owners)
        {
            Held held = new(owner);
            all.Add(held);
            WorkspaceQueries queries = owner.Queries;
            WorkspaceSnapshot snapshot = queries.Snapshot;
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (JvmModule module in snapshot.Modules)
            {
                foreach (JvmSourceSet set in module.SourceSets)
                {
                    JvmContext? context = set.Compile is { } own ? queries.Context(own) : null;
                    Part part = new(held, module, set, owner.Name.Project(NameOf(module, set, names)), Processing(queries, module, set, context), snapshot.BuildSystem == JvmBuildSystem.Maven)
                    {
                        Context = context,
                        Compiled = queries.Observed.Classes.GetValueOrDefault(set.Key),
                    };
                    part.Roots = Roots(queries, module, set, part.Processing is not null);
                    parts.Add(part);
                    held.ByKey.TryAdd(set.Key, part);
                }
            }
        }
        HashSet<string> alike = Alike(all, held => held.ByKey.Values.Select(part => part.Set.Id));
        foreach (Part part in parts) part.Said = Said(part.Of, part.Set.Id, alike);
        Notes notes = new();
        Own(parts, notes);
        foreach (Part part in parts.Where(part => part.Roots.Count > 0))
        {
            part.Modular = IsModule(part);
            Alternatives(part, notes);
        }
        Declared declared = new(all);
        JdtProject[] projects = [.. parts.Where(part => part.Roots.Count > 0).Select(part => Project(part, declared))];
        return new(projects, notes.Said) { Modules = Modules(all) };
    }

    /// <summary>The names that more than one owner has, as a person reads them.</summary>
    private static HashSet<string> Alike(IReadOnlyList<Held> owners, Func<Held, IEnumerable<string>> names) => owners.Count == 1 ? []
        : new(owners.SelectMany(owner => names(owner).Distinct(StringComparer.OrdinalIgnoreCase)).GroupBy(name => name, StringComparer.OrdinalIgnoreCase).Where(name => name.Count() > 1).Select(name => name.Key),
            StringComparer.OrdinalIgnoreCase);

    private static string Said(Held owner, string name, HashSet<string> alike) => alike.Contains(name) ? $"{name} ({owner.Name.Called})" : name;

    /// <summary>What each module with a project is called (<see cref="JdtProjection.Modules"/>), by its folder: of several in one folder the first.</summary>
    private static Dictionary<string, string> Modules(IReadOnlyList<Held> owners)
    {
        HashSet<string> alike = Alike(owners, owner => owner.Queries.Snapshot.Modules.Select(module => module.Name));
        Dictionary<string, string> called = new(PathNames.Comparer);
        foreach (Held owner in owners)
        {
            HashSet<string> made = new(owner.ByKey.Values.Where(part => part.Roots.Count > 0).Select(part => Path.GetFullPath(part.Module.Root)), PathNames.Comparer);
            foreach (JvmModule module in owner.Queries.Snapshot.Modules)
                if (Path.GetFullPath(module.Root) is { } root && made.Contains(root)) called.TryAdd(root, Said(owner, module.Name, alike));
        }
        return called;
    }

    /// <summary>Whether a jar is one that a set's build made, by where it lies: in the folder its module builds into, and in no repository there. That a model names a set for a jar does
    /// not say so: one resolved from a repository is named so too, and any build may have that.</summary>
    internal static bool IsMadeBy(JvmModule module, JvmSourceSet set, string jar)
    {
        string? at = Path.GetDirectoryName(jar), artifact = Path.GetDirectoryName(at);
        // As a repository has it: <artifact>/<version>/<artifact>-<version>….jar.
        const string snapshot = "-SNAPSHOT";
        string version = Path.GetFileName(at) ?? "", released = version.EndsWith(snapshot, StringComparison.OrdinalIgnoreCase) ? version[..^snapshot.Length] : version;
        if (artifact is not null && Path.GetFileName(artifact) is { Length: > 0 } name && Path.GetFileName(jar).StartsWith($"{name}-{released}", StringComparison.OrdinalIgnoreCase)) return false;
        return set.Outputs.Any(output => BuildFolder(module.Root, Path.GetFullPath(output)) is { } folder && Inside(folder, jar) is not null);
    }

    /// <summary>The folder a module builds into, by one of its outputs: the first below the module's own, or where it builds elsewhere the one that has the classes' folder.</summary>
    private static string? BuildFolder(string module, string output)
    {
        if (Inside(module, output) is { } inside) return Path.Combine(Path.GetFullPath(module), inside.Split(Path.DirectorySeparatorChar)[0]);
        for (string? at = output; at is not null; at = Path.GetDirectoryName(at))
            if (Path.GetFileName(at) == "classes") return Path.GetDirectoryName(at);
        return null;
    }

    /// <summary>A path from a folder it lies in; null for one that lies elsewhere, and for the folder itself.</summary>
    private static string? Inside(string folder, string path) =>
        Path.GetRelativePath(Path.GetFullPath(folder), path) is var way && way != "." && way != ".." && !way.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(way) ? way : null;

    /// <summary>One owner on the way to its projects. A set's key is looked for in its own owner alone.</summary>
    private sealed class Held(JdtOwner owner)
    {
        public WorkspaceQueries Queries => owner.Queries;
        public OwnerName Name => owner.Name;
        public Dictionary<JvmSourceSetKey, Part> ByKey { get; } = [];

        /// <summary>The jars the owner's model says are made of one of its sets, as another of its sets uses them.</summary>
        private Dictionary<string, HashSet<JvmSourceSetKey>> Artifacts => field ??= Made();

        /// <summary>The sets whose output or artifact the model declares a file to be.</summary>
        public IEnumerable<JvmSourceSetKey> Declaring(string file) => Queries.OwnersOf(file).Concat(Artifacts.GetValueOrDefault(file) ?? []).Distinct();

        private Dictionary<string, HashSet<JvmSourceSetKey>> Made()
        {
            Dictionary<string, HashSet<JvmSourceSetKey>> made = new(PathNames.Comparer);
            foreach (JvmReference reference in ByKey.Keys.SelectMany(set => Queries.References(set, "compile").Concat(Queries.References(set, "runtime"))))
            {
                if (reference is not { Kind: JvmReferenceKind.Target, Set: { } key } || !IsArchive(reference.Entry.Path)) continue;
                string file = Path.GetFullPath(reference.Entry.Path);
                if (!ByKey.TryGetValue(key, out Part? maker) || !IsMadeBy(maker.Module, maker.Set, file)) continue;
                if (!made.TryGetValue(file, out HashSet<JvmSourceSetKey>? of)) made[file] = of = [];
                of.Add(key);
            }
            return made;
        }
    }

    /// <summary>Whose file an entry is among all owners, by its path alone: what one of them declares its set's output or artifact. Coordinates and
    /// names say nothing of another build.</summary>
    private sealed class Declared(IReadOnlyList<Held> owners)
    {
        private readonly Dictionary<string, Part?> known = new(PathNames.Comparer);

        /// <summary>The project of another owner that a file is made of; null for one no other declares, or more than one set does, and for a set that has
        /// no project: such a file is itself.</summary>
        public Part? OfAnother(Part asking, string path)
        {
            if (owners.Count == 1) return null;
            string file = Path.GetFullPath(path);
            if (!known.TryGetValue(file, out Part? part)) known[file] = part = Find(file) ?? Find(PathNames.Canonical(file));
            return part is { Roots.Count: > 0 } && !ReferenceEquals(part.Of, asking.Of) ? part : null;
        }

        private Part? Find(string file) => owners.SelectMany(owner => owner.Declaring(file).Select(key => owner.ByKey.GetValueOrDefault(key))).OfType<Part>().Take(2).ToArray() is [var only] ? only : null;
    }

    /// <summary>Notes as they come, at most <see cref="MostNotes"/> made into words: the rest are only counted.</summary>
    private sealed class Notes
    {
        private readonly List<string> said = [];
        private int unsaid;

        public void Add(Func<string> note)
        {
            if (said.Count < MostNotes) said.Add(note());
            else unsaid++;
        }

        public IReadOnlyList<string> Said => unsaid == 0 ? said : [.. said, $"{unsaid} more such choices are not said."];
    }

    /// <summary>A source set on its way to a project; one with no Java on disk gets none.</summary>
    private sealed class Part(Held of, JvmModule module, JvmSourceSet set, string name, JdtProcessing? processing, bool maven)
    {
        public Held Of { get; } = of;
        public bool Maven { get; } = maven;
        public JvmModule Module { get; } = module;
        public JvmSourceSet Set { get; } = set;
        public string Name { get; } = name;
        public JdtProcessing? Processing { get; } = processing;

        /// <summary>Its own compilation as the workspace has it; null where the build runs none for it.</summary>
        public JvmContext? Context { get; init; }

        public List<JdtRoot> Roots { get; set; } = [];
        public string? Compiled { get; init; }
        public bool Modular { get; set; }

        /// <summary>The set as a note names it.</summary>
        public string Said { get; set; } = set.Id;
    }

    private static JdtProject Project(Part part, Declared declared)
    {
        JvmCompilerSettings? compiler = part.Set.Compiler;
        string? jdk = JdkOf(part.Module, part.Set, part.Context);
        return new JdtProject(part.Name, part.Set.Id, part.Module.Id, Path.GetFullPath(part.Module.Root), part.Set.IsTest)
        {
            Roots = part.Roots,
            Entries = Entries(part, declared),
            Jdk = jdk,
            Level = compiler?.Level ?? part.Module.CompileToolchain.LanguageVersion ?? (jdk is null ? null : JdkRelease.FeatureAt(jdk)),
            Release = compiler?.Release is not null,
            Preview = compiler?.Preview ?? false,
            Parameters = compiler?.Parameters ?? false,
            Encoding = compiler?.Encoding,
            Modular = part.Modular,
            AddExports = compiler?.AddExports ?? [],
            AddReads = compiler?.AddReads ?? [],
            Processing = part.Processing,
        };
    }

    /// <summary>The JDK that compiles a set: its own compilation's, else as the build would compile it (<see cref="JvmModule.CompileHome"/>).</summary>
    private static string? JdkOf(JvmModule module, JvmSourceSet set, JvmContext? own) => own?.CompileHome() ?? module.CompileHome(set.Jdk);

    /// <summary>What a set is compiled by besides its own compilation, which the server does not read it as: one note, naming at most three.</summary>
    private static void Alternatives(Part part, Notes notes)
    {
        JvmCompilation[] others = [.. part.Module.Compilations.Where(compilation => compilation.Language == "java" && compilation.Sets.Contains(part.Set.Key)
            && compilation.Key != part.Set.Compile && compilation.Options?.Processing != JvmProcessing.Only).OrderBy(compilation => compilation.Key.Name, StringComparer.Ordinal)];
        if (others.Length == 0) return;
        static string Said(JvmCompilation compilation) => compilation.Options?.Level is int level ? $"{compilation.Key.Name} (Java {level})" : compilation.Key.Name;
        notes.Add(() =>
        {
            string named = string.Join(", ", others.Take(3).Select(Said)) + (others.Length > 3 ? $" and {others.Length - 3} more" : "");
            string chosen = part.Context is { } own ? $"as {Said(own.Compilation)} compiles it" : "as its build says it is compiled";
            return $"The Java server reads {part.Said} {chosen}, and not as {named} {(others.Length == 1 ? "does" : "do")}.";
        });
    }

    private static List<JdtEntry> Entries(Part part, Declared declared)
    {
        WorkspaceQueries queries = part.Of.Queries;
        Dictionary<JvmSourceSetKey, Part> byKey = part.Of.ByKey;
        List<JdtEntry> entries = [];
        HashSet<string> taken = new(PathNames.Comparer);
        // The files that stand for a project already there: another entry of the same file is that project, and goes.
        HashSet<string> standing = new(PathNames.Comparer);
        HashSet<Part> through = [];
        HashSet<Part> packagedUsed = [];
        Func<string, bool> onModulePath = part.Modular ? OnModulePath(part) : _ => false;
        IReadOnlyList<JvmReference> compile = queries.References(part.Set.Key, "compile"), runtime = queries.References(part.Set.Key, "runtime");
        if (part.Compiled is { } own) Add(new JdtEntry(null, own));
        foreach (JvmReference entry in compile) Take(entry, closed: false);
        foreach (JvmReference entry in runtime) Take(entry, closed: true);
        // What the sets it uses were compiled with and keep to themselves: their classes name such types, which javac never
        // looks up and Eclipse's compiler gives up for want of (Elasticsearch's server and hppc), the rest of the set with it.
        // Of a library that is there already no other version comes.
        HashSet<string> libraries = [.. compile.Concat(runtime).Select(entry => LibraryOf(entry.Entry)).OfType<string>()];
        HashSet<object> seen = [];
        foreach (Part used in compile.Where(entry => entry.Kind == JvmReferenceKind.Target).Select(entry => entry.Set!).Distinct()
            .Select(key => byKey.GetValueOrDefault(key)).OfType<Part>().Where(used => !ReferenceEquals(used, part) && !packagedUsed.Contains(used)))
        {
            // In a module each is where that set has it: the module that needs it finds it there.
            if (part.Modular) onModulePath = used.Modular ? OnModulePath(used) : _ => false;
            foreach (JvmReference entry in queries.References(used.Set.Key, "compile"))
                if (seen.Add((object?)entry.Entry.Target ?? entry.Entry.Path) && (LibraryOf(entry.Entry) is not { } library || libraries.Add(library))) Take(entry, closed: true);
        }
        return entries;

        void Take(JvmReference reference, bool closed)
        {
            JvmClasspathEntry entry = reference.Entry;
            // A folder another set compiles into is that set, however the build came to name it: jadx-gui's tests name
            // jadx-core's test classes as plain files. One that several sets compile into is none of them.
            // So is one that another build declares its set's. What several sets of this build declare is not looked for in another.
            Part? used = reference is { Kind: JvmReferenceKind.Target or JvmReferenceKind.Output, Set: { } key } ? byKey.GetValueOrDefault(key)
                : reference.Candidates.Count == 0 ? declared.OfAnother(part, entry.Path) : null;
            if (used is not null)
            {
                if (ReferenceEquals(used, part)) return;
                // The same file named before, by a classpath that did not say whose it is (Elasticsearch's build-tools-internal names an
                // included build's jar both ways): it is had once, where it came first.
                string file = Path.GetFullPath(entry.Path);
                if (taken.Contains(file)) return;
                // A packaged/shaded jar (not the set's plain classes): once built, it carries both the project's own classes
                // and everything shaded into it (with its own manifest/Automatic-Module-Name and any relocated packages);
                // before a build, fall through to the project and its libraries open. Of another build a jar is what Gradle
                // substitutes for the project, which is the project.
                bool packaged = reference.Packaged && part.Module.Key.Build == used.Module.Key.Build;
                if (packaged)
                {
                    string jar = Path.GetFullPath(entry.Path);
                    if (File.Exists(jar))
                    {
                        packagedUsed.Add(used);
                        Add(new JdtEntry(null, jar, Sources(jar), closed, onModulePath(jar)));
                        return;
                    }
                }
                // Of a Java and a Kotlin class of one name (Spring Boot's examples), the one the build finds first.
                // One with no source (or an unbuilt shaded jar) is made of libraries too: they are what it gives.
                if ((packaged || used.Roots.Count == 0 && used.Compiled is null) && through.Add(used))
                {
                    Func<string, bool> before = onModulePath;
                    if (part.Modular && used.Modular) onModulePath = OnModulePath(used);
                    foreach (JvmReference library in queries.References(used.Set.Key, "compile").Concat(queries.References(used.Set.Key, "runtime"))) Take(library, closed);
                    onModulePath = before;
                }
                if (OthersFirst(used)) AddCompiled();
                if (used.Roots.Count > 0)
                {
                    Add(new JdtEntry(used.Name, null, Closed: closed, Module: part.Modular && used.Modular));
                    standing.Add(file);
                }
                AddCompiled();
                return;

                void AddCompiled()
                {
                    if (used.Compiled is { } classes) Add(new JdtEntry(null, classes, Closed: closed));
                }
            }
            string path = Path.GetFullPath(entry.Path);
            if (standing.Contains(path)) return;
            if (Directory.Exists(path) || IsArchive(path) && File.Exists(path))
                Add(new JdtEntry(null, path, Sources(path), closed, onModulePath(path)));
        }

        void Add(JdtEntry entry)
        {
            if (taken.Add(entry.Project is { } project ? "project:" + project : entry.Path!)) entries.Add(entry);
        }
    }

    /// <summary>Which libraries a module's compile has on its module path. The build's own list where it gives one
    /// (Elasticsearch turns Gradle's inference off, and jars named by their file alone are modules there: hppc, jopt-simple),
    /// else as its build tool splits them: both take a jar that names itself, and Maven also one that the module requires by
    /// the name its file gives it.</summary>
    private static Func<string, bool> OnModulePath(Part part)
    {
        if (part.Set.Compiler?.ModulePath is { } given)
        {
            HashSet<string> files = new(given.Select(path => Path.GetFullPath(path, Path.GetFullPath(part.Module.Root))), PathNames.Comparer);
            return files.Contains;
        }
        HashSet<string> required = part.Maven ? Required(part.Roots) : [];
        return path => Jars.Read(path).Named || required.Contains(AutomaticModules.NameOf(path));
    }

    /// <summary>The modules a set's module-info.java requires.</summary>
    private static HashSet<string> Required(IReadOnlyList<JdtRoot> roots)
    {
        foreach (string file in roots.Select(root => Path.Combine(root.Path, "module-info.java")))
        {
            try
            {
                if (File.Exists(file))
                    return new(Requires().Matches(Comments().Replace(File.ReadAllText(file), " ")).Select(match => match.Groups[1].Value), StringComparer.Ordinal);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return [];
    }

    [GeneratedRegex(@"\brequires\s+(?:(?:transitive|static)\s+)*([\w.]+)\s*;")]
    private static partial Regex Requires();

    [GeneratedRegex(@"/\*.*?\*/|//[^\r\n]*", RegexOptions.Singleline)]
    private static partial Regex Comments();

    /// <summary>Whether the classes of a set's other languages stand before its Java ones on a classpath, as its outputs do:
    /// Gradle keeps each language's in a folder of its own (<c>classes/kotlin/main</c>), Java's mostly first; Maven's share one.</summary>
    private static bool OthersFirst(Part part) =>
        part.Set.Outputs.Count > 1 && Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(part.Set.Outputs[0])))) is "kotlin" or "groovy" or "scala" or "aspectj";

    /// <summary>The library an entry is a version of (<c>group:artifact[:classifier]</c>); null for none.</summary>
    private static string? LibraryOf(JvmClasspathEntry entry) =>
        entry.Coordinates?.Split(':') is { Length: >= 3 } parts ? string.Join(':', parts.Where((_, index) => index != 2)) : null;

    internal static bool IsArchive(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jar" or ".zip";

    /// <summary>The jar of a library's sources: beside it, as Maven's repository and a project's own lib folder keep it, or in
    /// Gradle's cache, which gives each file a folder named by its hash.</summary>
    internal static string? Sources(string jar)
    {
        if (!jar.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) return null;
        string name = Path.GetFileName(jar)[..^4] + "-sources.jar";
        string beside = Path.Combine(Path.GetDirectoryName(jar)!, name);
        if (File.Exists(beside)) return beside;
        if (Directory.GetParent(jar)?.Parent is not { } version || version.Parent?.Parent?.Parent is not { Name: "files-2.1" }) return null;
        string? cached = version.EnumerateDirectories().Select(hash => Path.Combine(hash.FullName, name)).FirstOrDefault(File.Exists);
        if (cached is not null) return cached;
        // One the Java server fetched when asked for it is in Maven's repository, whoever resolved the jar.
        string maven = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".m2", "repository",
            version.Parent.Parent.Name.Replace('.', Path.DirectorySeparatorChar), version.Parent.Name, version.Name, name);
        return File.Exists(maven) ? maven : null;
    }

    /// <summary>The set's Java roots on disk. A folder processors write to is one only where the server runs none: it makes
    /// the same types itself, and each would then be there twice.</summary>
    private static List<JdtRoot> Roots(WorkspaceQueries queries, JvmModule module, JvmSourceSet set, bool processes)
    {
        WorkspaceSnapshot snapshot = queries.Snapshot;
        JvmCompilerSettings? compiler = set.Compiler;
        string[] includes = AntPatterns.Normalized(compiler?.Includes), excludes = AntPatterns.Normalized(compiler?.Excludes);
        string? unused = compiler?.GeneratedSources is { } folder ? Path.GetFullPath(folder) : null;
        string? processed = GeneratedRoots.Processed(module, compiler);
        List<JdtRoot> roots = [];
        HashSet<string> taken = new(PathNames.Comparer);
        bool written = processed is not null && !processes && HasJava(processed);
        if (written) taken.Add(processed!);
        // An earlier build's, from before its processors were given another folder.
        if (unused is not null && !PathNames.Same(unused, processed!)) taken.Add(unused);
        foreach (JvmSourceRoot root in set.Roots)
        {
            bool generated = root.Kind == JvmSourceKind.Generated;
            // Maven's are the folders under target/generated-sources, guessed at by name; those it compiled are below.
            if (root.Kind is not (JvmSourceKind.MainJava or JvmSourceKind.TestJava or JvmSourceKind.Generated)
                || generated && snapshot.BuildSystem == JvmBuildSystem.Maven) continue;
            Add(root.Path, generated);
        }
        // As they were observed with the answers (JvmObserved), which one projection reads once.
        if (snapshot.BuildSystem == JvmBuildSystem.Maven && set.Name is "main" or "test")
            foreach (string root in queries.Observed.Generated.GetValueOrDefault(set.Key) ?? []) Add(root, generated: true);
        // Compiled whatever the set's patterns take of its sources. The last, as it comes with a build: the server numbers the
        // folders, and what it said of the files of one that is given another number would stand.
        if (written) roots.Add(new JdtRoot(processed!, [], [], Generated: true));
        return roots;

        void Add(string path, bool generated)
        {
            string full = Path.GetFullPath(path);
            if (generated && processes && processed is not null && PathNames.Same(full, processed)) return;
            if (Directory.Exists(full) && taken.Add(full)) roots.Add(new JdtRoot(full, includes, excludes, generated));
        }
    }

    private static bool HasJava(string folder) => Directory.Exists(folder)
        && Directory.EnumerateFiles(folder, "*.java", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Any();

    /// <summary>Gives every source folder one project to open its files in: a folder inside another is left out of the
    /// outer one, and of the sets that share one a production main set owns it, then another production set, then by key. Each
    /// folder that is shared is a note.</summary>
    private static void Own(List<Part> parts, Notes notes)
    {
        Dictionary<string, Part> owners = new(PathNames.Comparer);
        Dictionary<string, List<Part>> sharing = new(PathNames.Comparer);
        foreach (Part part in parts.OrderBy(part => part.Set.IsTest ? 2 : part.Set.Key.Name == "main" ? 0 : 1)
            .ThenBy(part => $"{part.Set.Key.Module.Build.Root}\n{part.Set.Key.Module.Path}\n{part.Set.Key.Name}", StringComparer.Ordinal))
        {
            foreach (JdtRoot root in part.Roots)
            {
                if (owners.TryAdd(root.Path, part)) sharing[root.Path] = [part];
                else if (!sharing[root.Path].Contains(part)) sharing[root.Path].Add(part);
            }
        }
        foreach ((string folder, List<Part> sets) in sharing.Where(shared => shared.Value.Count > 1))
            notes.Add(() => $"The folder {folder} is in {sets.Count} source sets ({string.Join(", ", sets.Take(3).Select(set => set.Said))}{(sets.Count > 3 ? $" and {sets.Count - 3} more" : "")}): "
                + $"the Java server opens its files in {sets[0].Said}.");
        string[] all = [.. owners.Keys];
        foreach (Part part in parts)
        {
            part.Roots = [.. part.Roots.Select(root => root with
            {
                Shared = !ReferenceEquals(owners[root.Path], part),
                Excludes = [.. root.Excludes, .. all.Where(inner => !PathNames.Same(inner, root.Path) && PathNames.Within(inner, root.Path))
                    .Select(inner => Path.GetRelativePath(root.Path, inner).Replace('\\', '/') + "/")],
            })];
        }
    }

    /// <summary>Whether the set's own compile takes in a module-info.java: Guava's main compile leaves out the one a second
    /// compile, for Java 9, has. Tests without one are compiled on the classpath.</summary>
    private static bool IsModule(Part part) => (part.Set.Compiler?.Level ?? 9) >= 9 && part.Roots.Any(root =>
        File.Exists(Path.Combine(root.Path, "module-info.java")) && AntPatterns.Takes("module-info.java", root.Includes, root.Excludes));

    /// <summary>The processors the build runs over the set, as the server is to run them; null for none. Lombok is the server's
    /// agent (<see cref="JdtlsLombok"/>), and a javac plugin (Error Prone) is no processor.</summary>
    private static JdtProcessing? Processing(WorkspaceQueries queries, JvmModule module, JvmSourceSet set, JvmContext? own)
    {
        if (set.Compiler is not { Processing: not JvmProcessing.Off } compiler) return null;
        // What the build's processors wrote where it has them write is kept beside the sources, and is the types as the build
        // has them: run here too they would make each a second time, and a processor may work in javac alone (Elasticsearch's
        // esql names a package by its text). With nothing there the server's own are the only ones, as for any other set.
        if (GeneratedRoots.SourceOutput(module, compiler) is { } written && HasJava(written)) return null;
        IEnumerable<string> path;
        if (compiler.ProcessorPath is { } named) path = named;
        else
        {
            int? jdk = JdkOf(module, set, own) is { } home ? JdkRelease.FeatureAt(home) : null;
            if (compiler.Processing == JvmProcessing.Default && jdk >= 23) return null;
            // The libraries: what names no set of the workspace, known or not.
            path = queries.References(set.Key, "compile").Where(entry => entry.Entry is { Target: null, Unresolved: null }).Select(entry => entry.Entry.Path);
        }
        string[] files = [.. path.Where(file => JdtlsLombok.VersionOf(file) is null && IsArchive(file) && File.Exists(file)).Distinct(PathNames.Comparer)];
        string[] found = [.. files.SelectMany(file => Jars.Read(file).Processors).Distinct(StringComparer.Ordinal)];
        // One the build names needs no service entry, as javac loads it by its name.
        string[] run = compiler.Processors.Count == 0 ? found
            : [.. compiler.Processors.Where(name => found.Contains(name, StringComparer.Ordinal) || files.Any(file => Jars.Holds(file, name)))];
        return run.Length == 0 ? null : new JdtProcessing(files, compiler.Processors.Count == 0 ? [] : run, compiler.ProcessorOptions);
    }

    /// <summary>A project's name: the set's id with what a file name cannot hold made dots, told apart where two come out
    /// alike, by a hash of the id and not by order, so a module added elsewhere renames none; where the ids are alike too (sets of two
    /// builds), by a hash of the set's key.</summary>
    private static string NameOf(JvmModule module, JvmSourceSet set, HashSet<string> taken)
    {
        string name = PlainNameOf(module, set);
        if (taken.Add(name)) return name;
        JvmSourceSetKey key = set.Key;
        foreach (string by in new[] { set.Id, $"{key.Module.Build.Root}\n{key.Module.Path}\n{key.Name}" })
        {
            string told = $"{name}~{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(by)))[..8]}";
            if (taken.Add(told)) return told;
        }
        // Two sets of one key, which no import gives: each is had once all the same.
        for (int at = 2; ; at++)
            if (taken.Add($"{name}~{at}")) return $"{name}~{at}";
    }

    /// <summary>The set's id with what a file name cannot hold made dots; another set may have the same.</summary>
    internal static string PlainNameOf(JvmModule module, JvmSourceSet set) =>
        NotInAName().Replace(set.Id.StartsWith(".:", StringComparison.Ordinal) ? module.Name + set.Id[1..] : set.Id, ".").Trim('.');

    [GeneratedRegex(@"[^\w\-.~]+")]
    private static partial Regex NotInAName();
}

/// <summary>Ant's path patterns, which both build tools select sources by: <c>**</c> any folders, <c>*</c> and <c>?</c>
/// within a name, a trailing slash everything below.</summary>
internal static class AntPatterns
{
    private static readonly ConcurrentDictionary<string, Regex> Made = new(StringComparer.Ordinal);

    /// <summary>Patterns as the build tools read them: forward slashes, none leading, and none empty.</summary>
    public static string[] Normalized(IReadOnlyList<string>? patterns) =>
        patterns is null ? [] : [.. patterns.Select(pattern => pattern.Replace('\\', '/').TrimStart('/')).Where(pattern => pattern.Length > 0)];

    /// <summary>Whether a file, by its path under the root with forward slashes, is taken: matched by an include, or there
    /// are none, and by no exclude.</summary>
    public static bool Takes(string path, IReadOnlyList<string> includes, IReadOnlyList<string> excludes) =>
        (includes.Count == 0 || includes.Any(pattern => Matches(path, pattern))) && !excludes.Any(pattern => Matches(path, pattern));

    private static bool Matches(string path, string pattern) => Made.GetOrAdd(pattern, Make).IsMatch(path);

    private static Regex Make(string pattern)
    {
        if (pattern.EndsWith('/')) pattern += "**";
        StringBuilder regex = new("^");
        for (int i = 0; i < pattern.Length; i++)
        {
            if (pattern.AsSpan(i).StartsWith("**/")) { regex.Append("(?:[^/]+/)*"); i += 2; }
            else if (pattern.AsSpan(i).StartsWith("**")) { regex.Append(".*"); i++; }
            else if (pattern[i] == '*') regex.Append("[^/]*");
            else if (pattern[i] == '?') regex.Append("[^/]");
            else regex.Append(Regex.Escape(pattern[i].ToString()));
        }
        return new Regex(regex.Append('$').ToString(), RegexOptions.CultureInvariant);
    }
}

/// <summary>The module name Java gives a jar that names none, from its file (<c>ModuleFinder.of</c>): the version off, and what
/// is no letter or digit made a dot.</summary>
internal static partial class AutomaticModules
{
    public static string NameOf(string jar)
    {
        string name = Path.GetFileNameWithoutExtension(jar);
        if (Version().Match(name) is { Success: true } version) name = name[..version.Index];
        return Dots().Replace(Other().Replace(name, "."), ".").Trim('.');
    }

    [GeneratedRegex(@"-(\d+(\.|$))")]
    private static partial Regex Version();

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex Other();

    [GeneratedRegex(@"\.{2,}")]
    private static partial Regex Dots();
}

/// <summary>What a jar says of itself, read once while it stands as it was: the annotation processors it offers, and
/// whether it is a named module.</summary>
internal static class Jars
{
    internal sealed record Said(IReadOnlyList<string> Processors, bool Named);

    private static readonly Said Nothing = new([], false);
    private static readonly ConcurrentDictionary<(string Path, long Written, long Length), Said> Known = new();

    public static Said Read(string path)
    {
        FileInfo file = new(path);
        return file.Exists ? Known.GetOrAdd((path, file.LastWriteTimeUtc.Ticks, file.Length), key => Open(key.Path)) : Nothing;
    }

    /// <summary>Whether a jar has the class of this binary name.</summary>
    public static bool Holds(string path, string type)
    {
        try
        {
            using ZipEntries jar = ZipEntries.Open(path);
            return jar.Entry(type.Replace('.', '/') + ".class") is not null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static Said Open(string path)
    {
        try
        {
            using ZipEntries jar = ZipEntries.Open(path);
            string[] processors = jar.Entry("META-INF/services/javax.annotation.processing.Processor") is { } services
                ? [.. Text(services).Split('\n').Select(line => line.Split('#')[0].Trim()).Where(line => line.Length > 0)] : [];
            bool named = jar.Entry("module-info.class") is not null
                || jar.Entry("META-INF/MANIFEST.MF") is { } manifest && Text(manifest) is { } said
                    && (said.Contains("Automatic-Module-Name:", StringComparison.OrdinalIgnoreCase)
                        || said.Contains("Multi-Release: true", StringComparison.OrdinalIgnoreCase)
                            && Enumerable.Range(9, 25).Any(release => jar.Entry($"META-INF/versions/{release}/module-info.class") is not null));
            return new(processors, named);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Nothing;
        }
    }

    private static string Text(ZipEntry entry)
    {
        using StreamReader reader = new(entry.Open(ZipEntries.MostManifest));
        return reader.ReadToEnd();
    }
}
