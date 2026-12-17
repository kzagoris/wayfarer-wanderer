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

/// <summary>Makes a <see cref="JdtWorkspaceModel"/> of a snapshot and what a build has left on disk since.</summary>
internal static partial class JdtWorkspaceModels
{
    /// <summary>The projects for <paramref name="snapshot"/>. <paramref name="compiled"/> has the folder of the
    /// classes compiled of a set's other languages, by the set's id (<see cref="LanguageClassBridge"/>).</summary>
    public static IReadOnlyList<JdtProject> Projects(WorkspaceSnapshot snapshot, IReadOnlyDictionary<string, string>? compiled = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        List<Part> parts = [];
        Dictionary<string, Part> byId = new(StringComparer.Ordinal), byOutput = new(PathNames.Comparer);
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (JvmModule module in snapshot.Modules)
        {
            foreach (JvmSourceSet set in module.SourceSets)
            {
                Part part = new(module, set, NameOf(module, set, names), Processing(module, set), snapshot.BuildSystem == JvmBuildSystem.Maven);
                part.Roots = Roots(snapshot, module, set, part.Processing is not null);
                part.Compiled = compiled?.GetValueOrDefault(set.Id);
                parts.Add(part);
                byId.TryAdd(set.Id, part);
                foreach (string output in set.Outputs) byOutput.TryAdd(Path.GetFullPath(output), part);
            }
        }
        Own(parts);
        foreach (Part part in parts.Where(part => part.Roots.Count > 0)) part.Modular = IsModule(part);
        return [.. parts.Where(part => part.Roots.Count > 0).Select(part => Project(part, byId, byOutput))];
    }

    /// <summary>A source set on its way to a project; one with no Java on disk gets none.</summary>
    private sealed class Part(JvmModule module, JvmSourceSet set, string name, JdtProcessing? processing, bool maven)
    {
        public bool Maven { get; } = maven;
        public JvmModule Module { get; } = module;
        public JvmSourceSet Set { get; } = set;
        public string Name { get; } = name;
        public JdtProcessing? Processing { get; } = processing;
        public List<JdtRoot> Roots { get; set; } = [];
        public string? Compiled { get; set; }
        public bool Modular { get; set; }
    }

    private static JdtProject Project(Part part, Dictionary<string, Part> byId, Dictionary<string, Part> byOutput)
    {
        JvmCompilerSettings? compiler = part.Set.Compiler;
        string? jdk = JdkOf(part.Module, part.Set);
        return new JdtProject(part.Name, part.Set.Id, part.Module.Id, Path.GetFullPath(part.Module.Root), part.Set.IsTest)
        {
            Roots = part.Roots,
            Entries = Entries(part, byId, byOutput),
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

    /// <summary>The JDK that compiles a set: its own, its module's, else the one the import ran on.</summary>
    private static string? JdkOf(JvmModule module, JvmSourceSet set) =>
        new[] { set.Jdk?.Home, module.CompileToolchain.Home, module.ImportToolchain.Home }.FirstOrDefault(home => home is { Length: > 0 } && Directory.Exists(home));

    private static List<JdtEntry> Entries(Part part, Dictionary<string, Part> byId, Dictionary<string, Part> byOutput)
    {
        List<JdtEntry> entries = [];
        HashSet<string> taken = new(PathNames.Comparer);
        HashSet<Part> through = [];
        HashSet<Part> packagedUsed = [];
        Func<string, bool> onModulePath = part.Modular ? OnModulePath(part) : _ => false;
        if (part.Compiled is { } own) Add(new JdtEntry(null, own));
        foreach (JvmClasspathEntry entry in part.Set.CompileClasspath) Take(entry, closed: false);
        foreach (JvmClasspathEntry entry in part.Set.RuntimeClasspath) Take(entry, closed: true);
        // What the sets it uses were compiled with and keep to themselves: their classes name such types, which javac never
        // looks up and Eclipse's compiler gives up for want of (Elasticsearch's server and hppc), the rest of the set with it.
        // Of a library that is there already no other version comes.
        HashSet<string> libraries = [.. part.Set.CompileClasspath.Concat(part.Set.RuntimeClasspath).Select(LibraryOf).OfType<string>()];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (Part used in part.Set.CompileClasspath.Select(entry => entry.ModuleRef).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(id => byId.GetValueOrDefault(id)).OfType<Part>().Where(used => !ReferenceEquals(used, part) && !packagedUsed.Contains(used)))
        {
            // In a module each is where that set has it: the module that needs it finds it there.
            if (part.Modular) onModulePath = used.Modular ? OnModulePath(used) : _ => false;
            foreach (JvmClasspathEntry entry in used.Set.CompileClasspath)
                if (seen.Add(entry.ModuleRef ?? entry.Path) && (LibraryOf(entry) is not { } library || libraries.Add(library))) Take(entry, closed: true);
        }
        return entries;

        void Take(JvmClasspathEntry entry, bool closed)
        {
            // A folder another set compiles into is that set, however the build came to name it: jadx-gui's tests name
            // jadx-core's test classes as plain files.
            if (entry.ModuleRef is { } id && byId.TryGetValue(id, out Part? used) || entry.Coordinates is null && byOutput.TryGetValue(Path.GetFullPath(entry.Path), out used))
            {
                if (ReferenceEquals(used, part)) return;
                // A packaged/shaded jar (not the set's plain classes): once built, it carries both the project's own classes
                // and everything shaded into it (with its own manifest/Automatic-Module-Name and any relocated packages);
                // before a build, fall through to the project and its libraries open.
                bool packaged = IsArchive(entry.Path) && SameBuild(part, used) && !used.Set.Outputs.Any(o => PathNames.Same(o, entry.Path));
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
                    foreach (JvmClasspathEntry library in used.Set.CompileClasspath.Concat(used.Set.RuntimeClasspath)) Take(library, closed);
                    onModulePath = before;
                }
                if (OthersFirst(used)) AddCompiled();
                if (used.Roots.Count > 0) Add(new JdtEntry(used.Name, null, Closed: closed, Module: part.Modular && used.Modular));
                AddCompiled();
                return;

                void AddCompiled()
                {
                    if (used.Compiled is { } classes) Add(new JdtEntry(null, classes, Closed: closed));
                }
            }
            string path = Path.GetFullPath(entry.Path);
            if (Directory.Exists(path) || IsArchive(path) && File.Exists(path))
                Add(new JdtEntry(null, path, Sources(path), closed, onModulePath(path)));
        }

        static bool SameBuild(Part a, Part b) => BuildPrefix(a.Module.Id) == BuildPrefix(b.Module.Id);

        static string BuildPrefix(string moduleId) => moduleId.IndexOf(':') is int at && at >= 0 ? moduleId[..at] : "";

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

    private static bool IsArchive(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jar" or ".zip";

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
    private static List<JdtRoot> Roots(WorkspaceSnapshot snapshot, JvmModule module, JvmSourceSet set, bool processes)
    {
        JvmCompilerSettings? compiler = set.Compiler;
        string[] includes = Patterns(compiler?.Includes), excludes = Patterns(compiler?.Excludes);
        string? unused = compiler?.GeneratedSources is { } folder ? Path.GetFullPath(folder) : null;
        string? processed = SourceOutput(module, compiler) ?? unused;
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
        if (snapshot.BuildSystem == JvmBuildSystem.Maven && set.Name is "main" or "test")
            foreach (string root in GeneratedRoots.Compiled(set, processed)) Add(root, generated: true);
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

    /// <summary>The folder the build has processors write to with <c>-s</c>; null where it names none.</summary>
    internal static string? SourceOutput(JvmModule module, JvmCompilerSettings? compiler) =>
        compiler?.SourceOutput is { } folder ? Path.GetFullPath(folder, Path.GetFullPath(module.Root)) : null;

    private static bool HasJava(string folder) => Directory.Exists(folder)
        && Directory.EnumerateFiles(folder, "*.java", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Any();

    /// <summary>Gives every source folder one project to open its files in: a folder inside another is left out of the
    /// outer one, and of the sets that share one the first main set owns it.</summary>
    private static void Own(List<Part> parts)
    {
        Dictionary<string, Part> owners = new(PathNames.Comparer);
        foreach (Part part in parts.OrderBy(part => part.Set.IsTest ? 2 : part.Set.Name == "main" ? 0 : 1))
            foreach (JdtRoot root in part.Roots) owners.TryAdd(root.Path, part);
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

    private static string[] Patterns(IReadOnlyList<string>? patterns) =>
        patterns is null ? [] : [.. patterns.Select(pattern => pattern.Replace('\\', '/').TrimStart('/')).Where(pattern => pattern.Length > 0)];

    /// <summary>The processors the build runs over the set, as the server is to run them; null for none. Lombok is the server's
    /// agent (<see cref="JdtlsLombok"/>), and a javac plugin (Error Prone) is no processor.</summary>
    private static JdtProcessing? Processing(JvmModule module, JvmSourceSet set)
    {
        if (set.Compiler is not { Processing: not JvmProcessing.Off } compiler) return null;
        // What the build's processors wrote where it has them write is kept beside the sources, and is the types as the build
        // has them: run here too they would make each a second time, and a processor may work in javac alone (Elasticsearch's
        // esql names a package by its text). With nothing there the server's own are the only ones, as for any other set.
        if (SourceOutput(module, compiler) is { } written && HasJava(written)) return null;
        IEnumerable<string> path;
        if (compiler.ProcessorPath is { } named) path = named;
        else
        {
            int? jdk = JdkOf(module, set) is { } home ? JdkRelease.FeatureAt(home) : null;
            if (compiler.Processing == JvmProcessing.Default && jdk >= 23) return null;
            path = set.CompileClasspath.Where(entry => entry.ModuleRef is null).Select(entry => entry.Path);
        }
        string[] files = [.. path.Where(file => JdtlsLombok.VersionOf(file) is null && IsArchive(file) && File.Exists(file)).Distinct(PathNames.Comparer)];
        string[] found = [.. files.SelectMany(file => Jars.Read(file).Processors).Distinct(StringComparer.Ordinal)];
        // One the build names needs no service entry, as javac loads it by its name.
        string[] run = compiler.Processors.Count == 0 ? found
            : [.. compiler.Processors.Where(name => found.Contains(name, StringComparer.Ordinal) || files.Any(file => Jars.Holds(file, name)))];
        return run.Length == 0 ? null : new JdtProcessing(files, compiler.Processors.Count == 0 ? [] : run, compiler.ProcessorOptions);
    }

    /// <summary>A project's name: the set's id with what a file name cannot hold made dots, told apart where two come out
    /// alike, by a hash of the id and not by order, so a module added elsewhere renames none.</summary>
    private static string NameOf(JvmModule module, JvmSourceSet set, HashSet<string> taken)
    {
        string id = set.Id.StartsWith(".:", StringComparison.Ordinal) ? module.Name + set.Id[1..] : set.Id;
        string name = NotInAName().Replace(id, ".").Trim('.');
        return taken.Add(name) ? name : Told();

        string Told()
        {
            string told = $"{name}~{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(set.Id)))[..8]}";
            taken.Add(told);
            return told;
        }
    }

    [GeneratedRegex(@"[^\w\-.~]+")]
    private static partial Regex NotInAName();
}

/// <summary>Ant's path patterns, which both build tools select sources by: <c>**</c> any folders, <c>*</c> and <c>?</c>
/// within a name, a trailing slash everything below.</summary>
internal static class AntPatterns
{
    private static readonly ConcurrentDictionary<string, Regex> Made = new(StringComparer.Ordinal);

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
