using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

// An experiment (docs/todo.md, "Kotlin server"): what the Kotlin server would be given in place of importing the build again. Nothing of the
// IDE makes or writes one yet, and what the server is started with has none of it.

/// <summary>A workspace in kotlin-lsp's own format (<c>workspace.json</c>), as its importer reads it: a key it does not know is an error there,
/// and one of those it needs that is not there is too.</summary>
internal sealed record KotlinWorkspace(IReadOnlyList<KotlinModule> Modules, IReadOnlyList<KotlinLibrary> Libraries, IReadOnlyList<KotlinSdk> Sdks,
    IReadOnlyList<KotlinModuleSettings> KotlinSettings, IReadOnlyList<KotlinJavaSettings> JavaSettings)
{
    /// <summary>As the server reads it: names as here with a small first letter, and nothing for what is null unless the format needs it said.</summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
}

internal sealed record KotlinModule(string Name, IReadOnlyList<KotlinDependency> Dependencies, IReadOnlyList<KotlinContentRoot> ContentRoots);

/// <summary>One of a module's dependencies, in the order they are looked through: <c>module</c>, <c>library</c>, <c>sdk</c>, or
/// <c>moduleSource</c> for its own code. The scope is <c>compile</c>, <c>provided</c> (compiled with alone) or <c>runtime</c> (run with alone).</summary>
internal sealed record KotlinDependency(string Type, string? Name = null, string? Scope = null, string? Kind = null)
{
    public static KotlinDependency Own { get; } = new("moduleSource");
}

internal sealed record KotlinContentRoot(string Path, IReadOnlyList<KotlinSourceRoot> SourceRoots);

/// <summary>A source folder: <c>java-source</c> or <c>java-test</c>, of Kotlin too, and <c>java-resource</c> or <c>java-test-resource</c>.</summary>
internal sealed record KotlinSourceRoot(string Path, string Type, bool Generated = false);

internal sealed record KotlinLibrary(string Name, IReadOnlyList<KotlinLibraryRoot> Roots)
{
    public string Type => "COMPILE";
}

/// <summary>A file of a library: its classes, or its sources (<c>SOURCES</c>).</summary>
internal sealed record KotlinLibraryRoot(string Path, string? Type = null);

internal sealed record KotlinSdk(string Name, string Version, string HomePath)
{
    public const string Kind = "JavaSDK";

    public string Type => Kind;

    public string AdditionalData => "";
}

/// <summary>How a module's Kotlin is compiled. What has one value here is what the server's own import gives for the JVM.</summary>
internal sealed record KotlinModuleSettings(string Module, IReadOnlyList<string> SourceRoots, bool IsTestModule,
    IReadOnlyList<string> AdditionalVisibleModuleNames, [property: JsonIgnore] KotlinCompilerArguments Compiler)
{
    public string Name => "Kotlin";

    public string ExternalProjectId => Module;

    /// <summary>The compiler's settings that the format has a place for, as it holds them: JSON in a string, after the letter that says so.</summary>
    public string CompilerArguments => "J" + JsonSerializer.Serialize(Compiler, KotlinWorkspace.Json);

    /// <summary>The other arguments, one after the other.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? AdditionalArguments { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? TargetPlatform => Compiler.JvmTarget is { } target ? $"JVM [{target}]" : null;

    public IReadOnlyList<string> ConfigFileItems => [];
    public bool UseProjectSettings => false;
    public IReadOnlyList<string> ImplementedModuleNames => [];
    public IReadOnlyList<string> DependsOnModuleNames => [];
    public IReadOnlyList<string> SourceSetNames => [];
    public bool IsHmppEnabled => true;
    public IReadOnlyList<string> PureKotlinSourceFolders => [];
    public string Kind => "default";
    public IReadOnlyList<string> ExternalSystemRunTasks => [];
    public int Version => 5;
    public bool FlushNeeded => false;

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public string? ProductionOutputPath => null;
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public string? TestOutputPath => null;
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public string? ScriptTemplates => null;
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public string? ScriptTemplatesClasspath => null;
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public string? OutputDirectoryForJsLibraryFiles => null;
}

internal sealed record KotlinCompilerArguments(string? ApiVersion, string? LanguageVersion, string? JvmTarget, IReadOnlyList<string> PluginOptions,
    IReadOnlyList<string> PluginClasspaths, IReadOnlyList<string> OptIn);

internal sealed record KotlinJavaSettings(string Module, IReadOnlyList<string> CompilerOutputs, string LanguageLevelId)
{
    public bool InheritedCompilerOutput => false;
    public bool ExcludeOutput => false;
    public IReadOnlyDictionary<string, string> ManifestAttributes { get; } = new Dictionary<string, string>();
}

/// <summary>Something of the build that the Kotlin server is not told as the build has it: of which module, of which of its compilations or
/// sets (null for the module whole), and why, in words that have no value that may be a secret.</summary>
internal sealed record KotlinGap(JvmModuleKey Module, string? Of, string Why)
{
    public override string ToString() => $"{Secrets.WithoutAny(Module.Path)}{(Of is null ? "" : " " + Of)}: {Why}";
}

/// <summary>What a snapshot is to the Kotlin server.</summary>
/// <param name="Workspace">The workspace; null where the build compiles no Kotlin, and the server has nothing to be told.</param>
/// <param name="Gaps">What it lacks or has otherwise than the build.</param>
/// <param name="Awaited">The source folders of the build that are not on disk, which are left out of it: the server does not find a folder made after
/// it was told of it, and does once it is told of it again. When one is there the workspace is to be made again.</param>
internal sealed record KotlinProjection(KotlinWorkspace? Workspace, IReadOnlyList<KotlinGap> Gaps, IReadOnlyList<string> Awaited);

/// <summary>What the projection asks of the disk.</summary>
internal sealed record KotlinDisk(Func<string, bool> HasFolder, Func<string, bool> HasFile, Func<string, string?> SourcesOf)
{
    public static KotlinDisk Real { get; } = new(Directory.Exists, File.Exists, JdtWorkspaceModels.Sources);

    /// <summary>The Java a JDK's folder has; null for none.</summary>
    public Func<string, int?> FeatureOf { get; init; } = JdkRelease.FeatureAt;

    /// <summary>A folder as the system names it, whatever link or spelling it was given by.</summary>
    public Func<string, string> Canonical { get; init; } = PathNames.Canonical;
}

/// <summary>What becomes of one of the settings of a Kotlin compile.</summary>
internal enum KotlinTold
{
    /// <summary>The workspace has it.</summary>
    Told,

    /// <summary>The workspace lacks it, and the server answers no differently for that.</summary>
    NeedsNone,

    /// <summary>The workspace lacks it, and a gap says so wherever it makes a difference.</summary>
    Gap,
}

/// <summary>Makes a <see cref="KotlinWorkspace"/> of a snapshot's answers: one module for each source set, as the server's own import has Gradle's
/// (it has a Maven module's main code and tests in one, which leaves the tests' own settings and friends no place).
/// <para>The one list of dependencies is the compile classpath in its order, and after it what is only run with, in the order of the runtime
/// classpath. Where the build runs with the entries of both in another order that is not told, and is no gap: the server compiles and runs
/// nothing, and looks names up through what is compiled with alone.</para></summary>
internal static partial class KotlinWorkspaceModels
{
    /// <summary>The workspace of <paramref name="queries"/>, with what they observed. It asks the disk: never on the window's thread.</summary>
    public static KotlinProjection Of(WorkspaceQueries queries, KotlinDisk? disk = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(queries);
        return new Maker(queries, disk ?? KotlinDisk.Real).Make(cancel);
    }

    /// <summary>What becomes of every setting, and why: a new one has no place here until someone has thought of it.</summary>
    internal static IReadOnlyDictionary<JvmKotlinOption, (KotlinTold How, string Why)> Tellings { get; } = new Dictionary<JvmKotlinOption, (KotlinTold, string)>
    {
        [JvmKotlinOption.PluginVersion] = (KotlinTold.Told, "its language, where nothing names one"),
        [JvmKotlinOption.LanguageVersion] = (KotlinTold.Told, "the compiler's languageVersion"),
        [JvmKotlinOption.ApiVersion] = (KotlinTold.Told, "the compiler's apiVersion"),
        [JvmKotlinOption.JvmTarget] = (KotlinTold.Told, "the compiler's jvmTarget, and the platform"),
        [JvmKotlinOption.ModuleName] = (KotlinTold.Told, "an argument: the names that internal declarations have in classes end in it"),
        [JvmKotlinOption.JdkHome] = (KotlinTold.Told, "the module's JDK"),
        [JvmKotlinOption.JdkRelease] = (KotlinTold.Told, "an argument"),
        [JvmKotlinOption.NoJdk] = (KotlinTold.Told, "a module with no JDK"),
        [JvmKotlinOption.NoStdlib] = (KotlinTold.Gap, "the server adds no library of its own, so where the compiler would and the classpath has none, one is missing"),
        [JvmKotlinOption.NoReflect] = (KotlinTold.Gap, "as the standard library"),
        [JvmKotlinOption.JavaParameters] = (KotlinTold.NeedsNone, "it adds the names of parameters to the classes written, and the server writes none"),
        [JvmKotlinOption.Progressive] = (KotlinTold.Told, "an argument"),
        [JvmKotlinOption.JvmDefault] = (KotlinTold.Told, "an argument"),
        [JvmKotlinOption.AllWarningsAsErrors] = (KotlinTold.Told, "an argument"),
        [JvmKotlinOption.OptIn] = (KotlinTold.Told, "the compiler's optIn"),
        [JvmKotlinOption.Arguments] = (KotlinTold.Told, "those that no other setting says, as arguments"),
        [JvmKotlinOption.PluginClasspath] = (KotlinTold.Told, "the compiler's pluginClasspaths"),
        [JvmKotlinOption.PluginOptions] = (KotlinTold.Told, "the compiler's pluginOptions"),
        [JvmKotlinOption.Friends] = (KotlinTold.Told, "the modules whose internals are visible"),
        [JvmKotlinOption.Generated] = (KotlinTold.Told, "source folders"),
        [JvmKotlinOption.JavaOutputs] = (KotlinTold.Gap, "the server reads the Java of its source sets as sources, so classes that are none of a set's are missing"),
    };

    /// <summary>A source set on its way to a module.</summary>
    private sealed record Part(JvmModule Module, JvmSourceSet Set, string Name)
    {
        public JvmCompilation? Kotlin { get; set; }
        public List<(string Path, JvmSourceKind Kind)> Roots { get; } = [];
    }

    /// <summary>A JDK that a compile asks for: its folder and its Java, as far as either is known.</summary>
    private readonly record struct Asked(string? Home, int? Feature)
    {
        public static Asked Of(JvmToolchain toolchain) => new(toolchain.Home, toolchain.LanguageVersion ?? toolchain.Requirement?.Feature);
    }

    private sealed class Maker(WorkspaceQueries queries, KotlinDisk disk)
    {
        private readonly List<KotlinGap> gaps = [];
        private readonly SortedSet<string> awaited = new(StringComparer.Ordinal);
        private readonly Dictionary<JvmSourceSetKey, Part> parts = [];
        private readonly Dictionary<string, KotlinLibrary?> libraries = new(PathNames.Comparer);
        private readonly HashSet<string> libraryNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, KotlinSdk> sdks = new(PathNames.Comparer);
        private readonly string? root = Full(queries.Snapshot.Root);

        public KotlinProjection Make(CancellationToken cancel)
        {
            WorkspaceSnapshot snapshot = queries.Snapshot;
            // A project of Java alone has nothing for the Kotlin server, and one whose Kotlin module failed says so.
            bool any = snapshot.Modules.Any(module => module.Compilations.Any(compilation => compilation.Language == "kotlin"));
            foreach (JvmModule module in snapshot.Modules)
            {
                if (module.Failed) Say(module, null, "it could not be imported, so the server has none of it");
                else if (snapshot.Retained.Contains(module.Key)) Say(module, null, "it is as an earlier import had it, as its build file is wrong now");
                else if (module.Problem is not null) Say(module, null, "it could be imported in part only, and what is missing is not known");
                if (module.AbsentLibraries.Count > 0) Say(module, null, $"{module.AbsentLibraries.Count} of the files of its libraries are not there");
            }
            if (!any) return new(null, gaps, []);
            Named(snapshot);
            foreach (JvmModule module in snapshot.Modules) Compilers(module);
            foreach (Part part in parts.Values) Roots(part);
            Own();
            List<KotlinModule> modules = [];
            List<KotlinModuleSettings> kotlin = [];
            List<KotlinJavaSettings> java = [];
            foreach (Part part in parts.Values)
            {
                cancel.ThrowIfCancellationRequested();
                (KotlinSdk? sdk, string? level) = Sdk(part);
                KotlinDependency[] jdk = sdk is null ? [] : [new("sdk", sdk.Name, Kind: KotlinSdk.Kind)];
                List<KotlinDependency> uses = Dependencies(part);
                // As the server's own import of each has it: Gradle's classpath comes before a module's own code, Maven's after it.
                modules.Add(new(part.Name, snapshot.BuildSystem == JvmBuildSystem.Gradle ? [.. uses, KotlinDependency.Own, .. jdk] : [.. jdk, KotlinDependency.Own, .. uses],
                    [.. part.Roots.Select(root => new KotlinContentRoot(PathNames.Slashed(root.Path), [new(PathNames.Slashed(root.Path), RootType(root.Kind, part.Set.IsTest), root.Kind == JvmSourceKind.Generated)]))]));
                if (Settings(part) is { } settings) kotlin.Add(settings);
                if (level is not null) java.Add(new(part.Name, [.. Places(part.Module, part.Set.Id, part.Set.Outputs, "folders its classes go to").Select(PathNames.Slashed)], level));
            }
            return new(new(modules, [.. libraries.Values.OfType<KotlinLibrary>()], [.. sdks.Values], kotlin, java), gaps, [.. awaited]);
        }

        /// <summary>Everything that is said of the build, whoever wrote the words: what may be a secret in it is not.</summary>
        private void Say(JvmModule module, string? of, string why) => gaps.Add(new(module.Key, of is null ? null : Secrets.WithoutAny(of), Secrets.WithoutAny(why)));

        private void Withheld(JvmModule module, string of, int count, string what)
        {
            if (count > 0) Say(module, of, $"{count} of {what} may hold a secret and {(count == 1 ? "is" : "are")} withheld");
        }

        /// <summary>A path made full, with no separator at its end; null for one that names no place.</summary>
        private static string? Full(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
            try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
            catch (Exception unusable) when (unusable is ArgumentException or NotSupportedException or IOException) { return null; }
        }

        /// <summary>Whether a path may hold a secret below the project's own folder, which the server is told of as its workspace.</summary>
        private bool Hides(string full) => Secrets.IsSecret("", root is not null && PathNames.Within(full, root) ? full[root.Length..] : full);

        /// <summary>Those of some paths that name a place and hold no secret, in order; what is left out is said.</summary>
        private List<string> Places(JvmModule module, string of, IEnumerable<string> paths, string what)
        {
            List<string> places = [];
            int nowhere = 0, secret = 0;
            foreach (string path in paths)
            {
                if (Full(path) is not { } full) nowhere++;
                else if (Hides(full)) secret++;
                else places.Add(full);
            }
            if (nowhere > 0) Say(module, of, $"{nowhere} of the {what} {(nowhere == 1 ? "names" : "name")} no place on a disk");
            Withheld(module, of, secret, "the " + what);
            return places;
        }

        /// <summary>Names each set's module: by its id where no other has it, and each of those that share one with a hash of its whole key too, so a
        /// name is the same in whatever order the modules come.</summary>
        private void Named(WorkspaceSnapshot snapshot)
        {
            Dictionary<JvmSourceSetKey, (JvmModule Module, JvmSourceSet Set, string Plain)> sets = [];
            foreach (JvmModule module in snapshot.Modules)
                foreach (JvmSourceSet set in module.SourceSets)
                {
                    string plain = JdtWorkspaceModels.PlainNameOf(module, set);
                    // The id as the build has it, too: made a name, an address is none any more.
                    bool isSecret = Secrets.IsSecret("", set.Id) || Secrets.IsSecret("", plain);
                    if (sets.TryAdd(set.Key, (module, set, isSecret || plain.Length == 0 ? "module" : plain)) && isSecret) Say(module, null, "its name may hold a secret, and the server is told another");
                }
            Dictionary<string, int> plains = sets.Values.GroupBy(one => one.Plain, StringComparer.OrdinalIgnoreCase).ToDictionary(same => same.Key, same => same.Count(), StringComparer.OrdinalIgnoreCase);
            Dictionary<JvmSourceSetKey, string> hashes = sets.Where(one => plains[one.Value.Plain] > 1).ToDictionary(one => one.Key, one => Hash(one.Key));
            string Told(JvmSourceSetKey key, string plain, int length) => $"{plain}~{hashes[key][..length]}";
            int length = 8;
            while (length < 64 && (hashes.Keys.Select(key => Told(key, sets[key].Plain, length)).ToArray() is var told
                && (told.Distinct(StringComparer.OrdinalIgnoreCase).Count() < told.Length || told.Any(plains.ContainsKey)))) length += 8;
            foreach ((JvmSourceSetKey key, (JvmModule module, JvmSourceSet set, string plain)) in sets)
                parts.Add(key, new(module, set, hashes.ContainsKey(key) ? Told(key, plain, length) : plain));

            static string Hash(JvmSourceSetKey key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
                key.Module.Build.Owner.System, key.Module.Build.Owner.Root, key.Module.Build.Owner.EntryFile, key.Module.Build.Root, key.Module.Path, key.Name))));
        }

        /// <summary>Judges each Kotlin compilation of a module by itself, then gives each set the one its module is read as: one that is known whole before
        /// one that is not, then one of that set alone. What is of none is said, and so is a set that is left with none.</summary>
        private void Compilers(JvmModule module)
        {
            List<JvmCompilation> told = [];
            JvmCompilation[] all = [.. module.Compilations.Where(compilation => compilation.Language == "kotlin")];
            foreach (JvmCompilation compilation in all)
            {
                string of = compilation.Key.Name;
                if (compilation.Target != "jvm") { Say(module, of, $"it compiles for {compilation.Target}, and only what is for the JVM is told"); continue; }
                if (compilation.Kotlin is null) { Say(module, of, $"nothing of how it is compiled is known: {compilation.Unknown ?? "the import does not say why"}"); continue; }
                if (compilation.Unknown is { } unknown) Say(module, of, $"not all of how it is compiled is known, and what is not is the server's own default: {unknown}");
                if (compilation.Unplaced is not null) Say(module, of, "some of what it compiles is in no source set");
                if (compilation.Sets.Count > 1) Say(module, of, $"it compiles {compilation.Sets.Count} source sets as one ({string.Join(", ", compilation.Sets.Select(set => set.Name))}), and the server has each by itself");
                told.Add(compilation);
            }
            foreach (JvmSourceSet set in module.SourceSets)
            {
                if (!parts.TryGetValue(set.Key, out Part? part) || !all.Any(compilation => compilation.Sets.Contains(set.Key))) continue;
                JvmCompilation[] own = [.. told.Where(compilation => compilation.Sets.Contains(set.Key)).OrderBy(compilation => compilation.Unknown is not null).ThenBy(compilation => compilation.Sets.Count)];
                part.Kotlin = own.FirstOrDefault();
                if (part.Kotlin is null) Say(module, set.Id, "none of what compiles its Kotlin can be told, so the server has no Kotlin settings of it");
                foreach (JvmCompilation other in own.Skip(1)) Say(module, other.Key.Name, $"it compiles {set.Id} too, which the server reads as {part.Kotlin!.Key.Name} compiles it");
            }
        }

        private void Roots(Part part)
        {
            HashSet<string> taken = new(PathNames.Comparer);
            void Add(string full, JvmSourceKind kind)
            {
                if (!taken.Add(full)) return;
                if (disk.HasFolder(full)) part.Roots.Add((full, kind));
                else awaited.Add(full);
            }
            // What a generator writes is said to be generated, though the set has the folder as its own.
            HashSet<string> written = new(Places(part.Module, part.Kotlin?.Key.Name ?? part.Set.Id, (part.Kotlin?.Kotlin?.Generated ?? []).Concat(queries.Observed.Generated.GetValueOrDefault(part.Set.Key) ?? []),
                "folders its generators write to"), PathNames.Comparer);
            foreach (JvmSourceRoot own in part.Set.Roots)
                foreach (string full in Places(part.Module, part.Set.Id, [own.Path], "folders of its sources")) Add(full, written.Contains(full) ? JvmSourceKind.Generated : own.Kind);
            foreach (string path in written) Add(path, JvmSourceKind.Generated);
            if (GeneratedRoots.Processed(part.Module, part.Set.Compiler) is { } processed)
                foreach (string full in Places(part.Module, part.Set.Id, [processed], "folders its annotation processors write to")) Add(full, JvmSourceKind.Generated);
            if (part.Set.Compiler is { } java && java.Includes.Count + java.Excludes.Count > 0)
                Say(part.Module, part.Set.Compile?.Name ?? part.Set.Id, "it leaves out some of its files by patterns, and the server is told of whole folders");
        }

        /// <summary>A folder in several sets is one module's, as the server opens a file in one: a production main set's, then another production set's.</summary>
        private void Own()
        {
            Dictionary<string, Part> owners = new(PathNames.Comparer);
            foreach (Part part in parts.Values.OrderBy(part => WorkspaceQueries.Rank(part.Set)).ThenBy(part => part.Name, StringComparer.Ordinal))
                part.Roots.RemoveAll(root =>
                {
                    if (owners.TryAdd(root.Path, part)) return false;
                    Say(part.Module, part.Set.Id, $"its folder {root.Path} is in {owners[root.Path].Set.Id} too, and the server has its files there alone");
                    return true;
                });
        }

        private List<KotlinDependency> Dependencies(Part part)
        {
            List<KotlinDependency> made = [];
            HashSet<string> taken = new(StringComparer.Ordinal) { "module " + part.Name };
            IReadOnlyList<JvmReference> compile = queries.References(part.Set.Key, "compile"), runtime = queries.References(part.Set.Key, "runtime");
            // A module is run with where any of its set's classes are; a file where that very file is, whichever set it was made of.
            HashSet<JvmSourceSetKey> runSets = [.. runtime.Select(entry => entry.Set).OfType<JvmSourceSetKey>()];
            HashSet<string> runFiles = new(runtime.Select(entry => Full(entry.Entry.Path)).OfType<string>(), PathNames.Comparer);
            Classes(part, "compile");
            foreach (JvmReference entry in compile)
                Take(entry, entry.Set is { } key && runSets.Contains(key) ? "compile" : "provided", Full(entry.Entry.Path) is { } file && runFiles.Contains(file) ? "compile" : "provided");
            foreach (JvmReference entry in runtime) Take(entry, "runtime", "runtime");
            foreach (JvmUnresolvedEntry unknown in part.Set.Unresolved)
                Say(part.Module, part.Set.Id, $"a dependency to {unknown.Scope} it with{(unknown.Coordinates is { } name ? $" ({name})" : "")} is not known: {unknown.Why}");
            return made;

            void Take(JvmReference reference, string moduleScope, string fileScope)
            {
                JvmClasspathEntry entry = reference.Entry;
                if (reference.Kind == JvmReferenceKind.Archive) { Library(entry.Path, entry.Coordinates, fileScope); return; }
                if (reference.Set is not { } key || !parts.TryGetValue(key, out Part? used))
                {
                    if (taken.Add("unresolved " + entry.Path)) Say(part.Module, part.Set.Id, $"{NameOf(entry.Path)} on its classpath is not known for what it is: {reference.Unresolved ?? "no source set has it"}");
                    return;
                }
                if (ReferenceEquals(used, part)) return;
                if (taken.Add("module " + used.Name)) made.Add(new("module", used.Name, moduleScope));
                Classes(used, moduleScope);
                // A shaded jar has more than the project's own classes, which come first to be read as sources.
                if (reference.Packaged && key.Module.Build == part.Module.Key.Build) Library(entry.Path, null, fileScope);
            }

            // What the set's Groovy or Scala was compiled to, which the server cannot read as sources.
            void Classes(Part of, string scope)
            {
                if (of.Set.Languages.Count > 0 && queries.Observed.Classes.GetValueOrDefault(of.Set.Key) is { } folder) Library(folder, null, scope);
            }

            void Library(string path, string? coordinates, string scope)
            {
                if (!taken.Add("file " + path)) return;
                foreach (string full in Places(part.Module, part.Set.Id, [path], "files on its classpath"))
                {
                    if (LibraryAt(full, coordinates) is not { } library || !taken.Add("library " + library.Name)) return;
                    made.Add(new("library", library.Name, scope));
                    if (!disk.HasFile(full) && !disk.HasFolder(full)) Say(part.Module, part.Set.Id, $"{Path.GetFileName(full)} on its classpath is not there");
                }
            }
        }

        private static string NameOf(string path) => path.Split('/', '\\')[^1];

        private KotlinLibrary? LibraryAt(string full, string? coordinates)
        {
            if (libraries.TryGetValue(full, out KotlinLibrary? had)) return had;
            // Coordinates that may hold a secret are only a name, and the file is one too.
            string plain = Word(coordinates) is { } said && !Secrets.IsSecret("", said) ? said : PathNames.Slashed(full), name = plain;
            // Two files of one library's name: each by its own.
            for (int at = 2; !libraryNames.Add(name); at++) name = $"{plain} ({at})";
            KotlinLibraryRoot[] sources = disk.SourcesOf(full) is { } jar ? [new(PathNames.Slashed(jar), "SOURCES")] : [];
            return libraries[full] = new(name, [new(PathNames.Slashed(full)), .. sources]);
        }

        /// <summary>The JDK whose classes the set is compiled against, and IntelliJ's word for the level its Java is read at; null for either that is not
        /// known. The JDK is the one its Kotlin compile asks for, else its Java's; another in its place is said, with both.</summary>
        private (KotlinSdk? Sdk, string? Level) Sdk(Part part)
        {
            JvmKotlinSettings? kotlin = part.Kotlin?.Kotlin;
            JvmToolchain module = part.Module.CompileToolchain;
            JvmCompilerSettings? java = part.Set.Compiler;
            Asked javas = Known(Asked.Of(part.Set.Jdk ?? module)), asked = part.Kotlin is null ? javas : Known(Word(kotlin?.JdkHome) is { } named ? new(named, null) : Asked.Of(part.Kotlin.Jdk ?? module));
            string of = part.Kotlin?.Key.Name ?? part.Set.Compile?.Name ?? part.Set.Id;
            int? feature = null;
            KotlinSdk? sdk = null;
            if (kotlin?.NoJdk != true)
            {
                Asked? given = There(asked.Home) is not null ? asked
                    : new[] { module, part.Module.ImportToolchain }.Select(one => Known(Asked.Of(one))).Where(one => There(one.Home) is not null).Select(one => (Asked?)one).FirstOrDefault();
                if (given is null) Say(part.Module, of, $"it is compiled with {Shown(asked)}, which is not on this machine, and there is no other");
                else
                {
                    if (given != asked) Say(part.Module, of, $"it is compiled with {Shown(asked)}, which is not on this machine, and is read with {Shown(given.Value)}");
                    feature = given.Value.Feature;
                    string home = There(given.Value.Home)!;
                    if (Hides(home)) Say(part.Module, of, "the folder of its JDK may hold a secret and is withheld, so it is read with none");
                    else sdk = SdkAt(home, feature);
                }
                if (part.Kotlin is not null && java is not null && asked.Feature is { } one && javas.Feature is { } other && one != other)
                    Say(part.Module, of, $"it is compiled with JDK {one} and the Java beside it with JDK {other}, and the server has the first for both");
            }
            int? level = java?.Level ?? javas.Feature ?? feature;
            if (level > feature) Say(part.Module, part.Set.Compile?.Name ?? part.Set.Id, $"its Java is of level {level}, and the JDK it is read with is {feature}'s");
            return (sdk, level is null ? null : (level <= 8 ? $"JDK_1_{level}" : $"JDK_{level}") + (java?.Preview == true ? "_PREVIEW" : ""));

            // What the folder says it is, where there is one, before what the import was told.
            Asked Known(Asked one) => There(one.Home) is { } home ? one with { Feature = disk.FeatureOf(home) ?? one.Feature } : one;
            static string Shown(Asked one) => (one.Feature is { } java ? $"JDK {java}" : "a JDK of no known version") + (Word(one.Home) is { } home ? $" ({home})" : "");
        }

        /// <summary>The folder of a JDK as the system names it, so that one JDK is one however the build spells it; null where it is not there.</summary>
        private string? There(string? home) => Full(home) is { } full && disk.HasFolder(full) ? disk.Canonical(full) : null;

        private KotlinSdk SdkAt(string home, int? feature)
        {
            if (sdks.TryGetValue(home, out KotlinSdk? had)) return had;
            string version = feature?.ToString(CultureInfo.InvariantCulture) ?? "unknown", name = version;
            for (int at = 2; sdks.Values.Any(sdk => sdk.Name == name); at++) name = $"{version} ({at})";
            return sdks[home] = new(name, "JDK_" + version, PathNames.Slashed(home));
        }

        private KotlinModuleSettings? Settings(Part part)
        {
            if (part.Kotlin is not { Kotlin: { } kotlin } compilation) return null;
            string of = compilation.Key.Name;
            void Said(string why) => Say(part.Module, of, why);
            // A word of the build's: null for none, and for one that is withheld, which is said.
            string? Kept(string? said, string what)
            {
                if (Word(said) is not { } word || !Secrets.IsSecret("", word)) return Word(said);
                Said($"its {what} may hold a secret and is withheld");
                return null;
            }
            // The compiler of the build's own version has its own language where nothing names one, and the server's compiler is another.
            string? language = Kept(kotlin.LanguageVersion, "language version") ?? LanguageOf(kotlin.PluginVersion), target = Kept(kotlin.JvmTarget, "JVM target");
            if (language is null) Said("neither its language version nor its compiler's is known, so it is read as the server's own newest");
            if (Word(kotlin.JvmTarget) is null) Said("the Java it is compiled for is not known");
            List<string> options = [], optIns = [], plugins = [];
            int secret = 0, nameless = 0;
            foreach (JvmKotlinPluginOption option in kotlin.PluginOptions ?? [])
            {
                if (Secrets.IsSecret(option.Key, option.Value) || Secrets.IsSecret("", option.Plugin)) secret++;
                else if (option.Plugin.Length == 0) nameless++;
                else options.Add($"plugin:{option.Plugin}:{option.Key}={option.Value}");
            }
            Withheld(part.Module, of, secret, "the options of its compiler plugins");
            if (nameless > 0) Said($"{nameless} of the options of its compiler plugins {(nameless == 1 ? "names" : "name")} no plugin, for which there is no place");
            foreach (string marker in kotlin.OptIn ?? []) if (!Secrets.IsSecret("", marker)) optIns.Add(marker);
            Withheld(part.Module, of, (kotlin.OptIn?.Count ?? 0) - optIns.Count, "its opt-ins");
            foreach (string file in kotlin.PluginClasspath ?? []) if (!Hides(file)) plugins.Add(PathNames.Slashed(file));
            Withheld(part.Module, of, (kotlin.PluginClasspath?.Count ?? 0) - plugins.Count, "the files of its compiler plugins");
            if (kotlin.NoStdlib == false && !Has("kotlin-stdlib")) Said("the compiler adds a standard library of its own, and the server none");
            if (kotlin.NoReflect == false && !Has("kotlin-reflect")) Said("the compiler adds Kotlin's reflection library of its own, and the server none");
            foreach (string classes in kotlin.JavaOutputs ?? [])
                if (Full(classes) is not { } full || !queries.OwnersOf(full).Any(parts.ContainsKey) && !part.Set.Outputs.Any(output => Full(output) is { } own && PathNames.Within(full, own)))
                    Said($"it is compiled with the classes in {(NameOf(classes) is { Length: > 0 } name ? name : "a folder with no name")}, which are no source set's");
            // One folder may be the set's of Java and of Kotlin both.
            HashSet<string> folders = new(part.Set.Roots.Where(root => root.Kind is JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin).Select(root => root.Path).Concat(kotlin.Generated ?? [])
                .Select(Full).OfType<string>(), PathNames.Comparer);
            return new(part.Name, [.. part.Roots.Where(root => folders.Contains(root.Path)).Select(root => PathNames.Slashed(root.Path))],
                part.Set.IsTest, Friends(part, kotlin, Said), new(Kept(kotlin.ApiVersion, "API version") ?? language, language, target, options, plugins, optIns))
            {
                AdditionalArguments = Arguments(kotlin, Kept, Said),
            };

            bool Has(string library) => queries.References(part.Set.Key, "compile").Any(entry => NameOf(entry.Entry.Path).StartsWith(library, StringComparison.Ordinal));
        }

        private static string? Word(string? said) => string.IsNullOrEmpty(said) ? null : said;

        /// <summary>The language of a compiler's version: <c>2.4</c> of <c>2.4.20</c>.</summary>
        private static string? LanguageOf(string? version) => version?.Split('.', '-') is [{ Length: 1 or 2 } major, { Length: 1 or 2 } minor, ..] && major.All(char.IsAsciiDigit) && minor.All(char.IsAsciiDigit) ? $"{major}.{minor}" : null;

        /// <summary>The modules whose internal declarations the set sees: those the build says, and none for being tests.</summary>
        private string[] Friends(Part part, JvmKotlinSettings kotlin, Action<string> said)
        {
            JvmKotlinFriend[] friends = [.. kotlin.Friends ?? []];
            Part[] seen = [.. friends.SelectMany(friend => friend.Sets).Distinct().Select(key => parts.GetValueOrDefault(key)).OfType<Part>().Where(friend => !ReferenceEquals(friend, part))];
            foreach (JvmKotlinFriend friend in friends)
            {
                if (friend.Sets.Count == 0 ? !IsSeen(friend.Path) : !friend.Sets.Any(parts.ContainsKey))
                    said($"it sees the internal declarations of {NameOf(friend.Path)}, which is no source set's");
            }
            return [.. seen.Select(friend => friend.Name).Distinct(StringComparer.Ordinal)];

            // Whether a file with no set is a friend's all the same: its output, what the classpath has of it, or the jar that Gradle makes of it,
            // which is passed beside its classes.
            bool IsSeen(string path) => Full(path) is { } full && seen.Any(friend => queries.OwnersOf(full).Contains(friend.Set.Key)
                || queries.References(part.Set.Key, "compile").Any(entry => entry.Set == friend.Set.Key && PathNames.Same(Full(entry.Entry.Path) ?? "", full))
                || friend.Set.Key.Name == "main" && Path.GetDirectoryName(full) is { } libs && Path.GetFileName(libs) == "libs" && Path.GetDirectoryName(libs) is { } build
                    && friend.Set.Outputs.Any(output => Full(output) is { } own && PathNames.Within(own, build)) && IsJarOf(friend.Module.Name, Path.GetFileName(full)));
        }

        /// <summary>Whether a file's name is that of the jar Gradle makes of a module: <c>app.jar</c>, or with a version, <c>app-1.2.jar</c>.</summary>
        private static bool IsJarOf(string module, string file) => file.StartsWith(module, PathNames.Comparison)
            && (file[module.Length..] is var rest) && (rest == ".jar" || rest.EndsWith(".jar", StringComparison.Ordinal) && rest is ['-', >= '0' and <= '9', ..]);

        /// <summary>The arguments the format has no place of its own for, as one line: apart at the spaces, a word that has one in quotes.</summary>
        private static string? Arguments(JvmKotlinSettings kotlin, Func<string?, string, string?> kept, Action<string> said)
        {
            List<List<string>> groups = [];
            if (kotlin.Progressive == true) groups.Add(["-progressive"]);
            if (kotlin.AllWarningsAsErrors == true) groups.Add(["-Werror"]);
            if (kept(kotlin.ModuleName, "module name") is { } module) groups.Add(["-module-name", module]);
            if (kept(kotlin.JdkRelease, "JDK release") is { } release) groups.Add(["-Xjdk-release=" + release]);
            if (kept(kotlin.JvmDefault, "JVM default mode") is { } bodies) groups.Add([(bodies.StartsWith("all", StringComparison.Ordinal) ? "-Xjvm-default=" : "-jvm-default=") + bodies]);
            // A word that is no option's goes with the option before it: it may be the value of one that is not known.
            int own = groups.Count;
            foreach (KotlinArgument one in KotlinArgument.Of(kotlin.OtherArguments))
            {
                if (one.Name is null && groups.Count > own) groups[^1].AddRange(one.Written);
                else groups.Add([.. one.Written]);
            }
            List<string> words = [];
            int secret = 0, unwritable = 0;
            foreach (List<string> group in groups)
            {
                if (Secrets.HoldsKotlincs(group)) secret++;
                else if (group.Any(word => word.Contains('"'))) unwritable++;
                else words.AddRange(group);
            }
            if (secret > 0) said($"{secret} of its arguments may hold a secret and {(secret == 1 ? "is" : "are")} withheld");
            if (unwritable > 0) said($"{unwritable} of its arguments {(unwritable == 1 ? "has" : "have")} a quotation mark, which cannot be told");
            return words.Count == 0 ? null : string.Join(' ', words.Select(word => word.Length == 0 || word.Any(char.IsWhiteSpace) ? $"\"{word}\"" : word));
        }

        private static string RootType(JvmSourceKind kind, bool isTest) => kind switch
        {
            JvmSourceKind.MainResources => "java-resource",
            JvmSourceKind.TestResources => "java-test-resource",
            _ => isTest ? "java-test" : "java-source",
        };
    }
}
