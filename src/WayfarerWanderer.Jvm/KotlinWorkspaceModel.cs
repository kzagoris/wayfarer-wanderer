using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

// What the Kotlin server is given of a Gradle or Maven project in place of importing the build again (KotlinModelRoute).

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
/// <c>moduleSource</c> for its own code. The scope is <c>compile</c>, <c>provided</c> (compiled with alone), <c>runtime</c> (run with alone), or
/// <c>test</c> for what a multiplatform module's tests use.</summary>
internal sealed record KotlinDependency(string Type, string? Name = null, string? Scope = null, string? Kind = null)
{
    public static KotlinDependency Own { get; } = new("moduleSource");
}

internal sealed record KotlinContentRoot(string Path, IReadOnlyList<KotlinSourceRoot> SourceRoots);

/// <summary>A source folder: <c>java-source</c> or <c>java-test</c>, of Kotlin too, and <c>java-resource</c> or <c>java-test-resource</c>. Each begins with
/// <c>kotlin</c> in a set that is not for the JVM alone.</summary>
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

/// <summary>How a module's Kotlin is compiled. What has one value here is what the server's own import gives whatever it is compiled for, and what is not
/// said is as it gives a module of the JVM alone.</summary>
internal sealed record KotlinModuleSettings(string Module, IReadOnlyList<string> SourceRoots, bool IsTestModule,
    IReadOnlyList<string> AdditionalVisibleModuleNames, [property: JsonIgnore] KotlinCompilerArguments Compiler)
{
    public string Name => "Kotlin";

    public string ExternalProjectId => Module;

    /// <summary>The compiler's settings that the format has a place for, as it holds them: JSON in a string, after the letter that says so.</summary>
    public string CompilerArguments => Letter + JsonSerializer.Serialize(Compiler, KotlinWorkspace.Json);

    /// <summary>Whose arguments they are: J for the JVM's compiler, S for JavaScript's, W for Wasm's and M for what targets share.</summary>
    [JsonIgnore]
    public string Letter { get; init; } = "J";

    /// <summary>What it is compiled for, in the server's words (<c>JS []/JVM [17]</c>), of a set of <see cref="JvmPlatforms"/>; null for any other.</summary>
    [JsonIgnore]
    public string? Platforms { get; init; }

    /// <summary>The other arguments, one after the other.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? AdditionalArguments { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? TargetPlatform => Platforms is not null ? Platforms : Compiler.JvmTarget is { } target ? $"JVM [{target}]" : null;

    public IReadOnlyList<string> ConfigFileItems => [];
    public bool UseProjectSettings => false;
    public IReadOnlyList<string> ImplementedModuleNames => [];

    /// <summary>The modules of the sets it refines, by itself or by one it refines.</summary>
    public IReadOnlyList<string> DependsOnModuleNames { get; init; } = [];

    /// <summary>The same, for a set that has a compilation of its own.</summary>
    public IReadOnlyList<string> SourceSetNames { get; init; } = [];

    public bool IsHmppEnabled => true;
    public IReadOnlyList<string> PureKotlinSourceFolders => [];

    /// <summary><c>default</c>, or of a multiplatform module's set <c>compilation_and_source_set_holder</c>, and <c>source_set_holder</c> where it is shared.</summary>
    public string Kind { get; init; } = "default";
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
    IReadOnlyList<string> PluginClasspaths, IReadOnlyList<string> OptIn)
{
    /// <summary>True for a set of a multiplatform module, null for any other.</summary>
    public bool? MultiPlatform { get; init; }

    /// <summary>The module's name as the compiler has it, of a set of a multiplatform module; that of any other is an argument.</summary>
    public string? ModuleName { get; init; }

    /// <summary>False for a set of a multiplatform module, whose two versions above are the build's: the compiler's own word for that is true. Null for any other.</summary>
    public bool? AutoAdvanceLanguageVersion => MultiPlatform is null ? null : false;

    public bool? AutoAdvanceApiVersion => AutoAdvanceLanguageVersion;
}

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
    /// <summary>Set where the server is not told of some Kotlin for it: what a person is told of, as the code of it has no answers. Null for the small ones, and where the server has the code all the same.</summary>
    public KotlinLeftOut? LeavesOut { get; init; }

    /// <summary>The other modules that it is so of; null for none.</summary>
    public IReadOnlyList<JvmModuleKey>? Others { get; init; }

    /// <summary>What a person knows the module's build by, where another build has a module that reads alike; null where none has.</summary>
    public string? Owner { get; init; }

    /// <summary>What a person knows a linked build by that is left out whole, whichever of its modules is named; null for what is of a module.</summary>
    public string? Build { get; init; }

    public override string ToString() => Build is { } whole ? $"the build in {whole}: {Why}"
        : $"{Secrets.WithoutAny(Module.Path)}{(Owner is null ? "" : $" ({Owner})")}{(Of is null ? "" : " " + Of)}: {Why}";
}

/// <summary>Why the Kotlin server has not all of a module's Kotlin.</summary>
internal enum KotlinLeftOut
{
    /// <summary>It is for Kotlin/Native alone.</summary>
    NativeAlone,

    /// <summary>No variant of an Android module is selected.</summary>
    NoVariant,

    /// <summary>What it is compiled for is not known.</summary>
    NoKnownTarget,

    /// <summary>What it is compiled for could not be read, and the server has none of the module.</summary>
    NotRead,

    /// <summary>It is in a linked build that IntelliJ builds itself.</summary>
    BuiltByIdea,
}

/// <summary>What of the project's Kotlin the server does not have, in words for a person.</summary>
internal static class KotlinLeftOutWords
{
    private const int MostModules = 3, MostName = 80;

    /// <summary>The first modules, each with the first reason of its own, and how many more there are; null where nothing is left out.</summary>
    public static string? Of(IReadOnlyList<KotlinGap> gaps)
    {
        (JvmModuleKey Module, KotlinGap Gap)[] modules = [.. gaps.Where(gap => gap.LeavesOut is not null).SelectMany(gap => (gap.Others ?? []).Prepend(gap.Module).Select(module => (module, gap))).DistinctBy(one => one.module)];
        if (modules.Length == 0) return null;
        IEnumerable<string> named = modules.Take(MostModules).Select(one => $"{(one.Gap.Build is { } build ? "the build in " + Name(build) : Name(one.Module.Path) + (one.Gap.Owner is { } owner ? $" ({Name(owner)})" : ""))} ({Why(one.Gap)})");
        string more = modules.Length > MostModules ? $", and {modules.Length - MostModules} more" : "";
        return $"The Kotlin language server does not have all of the Kotlin of {string.Join(", ", named)}{more}.";
    }

    private static string Why(KotlinGap gap) => gap.LeavesOut switch
    {
        KotlinLeftOut.NativeAlone => $"{Name(gap.Of ?? "its code")} is for Kotlin/Native alone",
        KotlinLeftOut.NoVariant => "no Android variant is selected",
        KotlinLeftOut.BuiltByIdea => "IntelliJ builds it itself",
        KotlinLeftOut.NoKnownTarget => $"what {Name(gap.Of ?? "it")} is compiled for is not known",
        _ => "what it is compiled for could not be read",
    };

    private static string Name(string name) => TextCuts.To(Secrets.WithoutAny(name), MostName);
}

/// <summary>What a snapshot is to the Kotlin server.</summary>
/// <param name="Workspace">The workspace; null where the build compiles no Kotlin, and the server has nothing to be told.</param>
/// <param name="Gaps">What it lacks or has otherwise than the build.</param>
/// <param name="Awaited">The source folders of the build that are not on disk, and the files of classes that a task has yet to write, each with the
/// tasks that make it where any is known. They are left out of the workspace: the server does not find a folder made after it was told of it, and does once
/// it is told of it again. When one is there the workspace is to be made again.</param>
internal sealed record KotlinProjection(KotlinWorkspace? Workspace, IReadOnlyList<KotlinGap> Gaps, IReadOnlyList<JvmGenerator> Awaited);

/// <summary>One owner's part of a projection: its answers, with what was observed for them, and what it is called.</summary>
internal sealed record KotlinOwner(WorkspaceQueries Queries, OwnerName Name);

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
/// (it has a Maven module's main code and tests in one, which leaves the tests' own settings and friends no place). Of a multiplatform module and an Android
/// one the sets are those of <see cref="JvmModule.Platforms"/>.
/// <para>The one list of dependencies is the compile classpath in its order, and after it what is only run with, in the order of the runtime
/// classpath. Where the build runs with the entries of both in another order that is not told, and is no gap: the server compiles and runs
/// nothing, and looks names up through what is compiled with alone.</para></summary>
internal static partial class KotlinWorkspaceModels
{
    /// <summary>The workspace of <paramref name="queries"/>, with what they observed. It asks the disk: never on the window's thread.</summary>
    public static KotlinProjection Of(WorkspaceQueries queries, KotlinDisk? disk = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(queries);
        return Of([new(queries, OwnerName.Alone)], queries.Snapshot.Root, disk, cancel);
    }

    /// <summary>One workspace of several builds, each answered for by its own queries: an owner's modules are made as they are without the others, and called by
    /// <see cref="OwnerName.Project"/>. A library or JDK is one for two of them where it is the same in all that is said of it. Only where one declares the very file another
    /// names is that entry its module. A linked build that IntelliJ builds is left out, which is said where it has Kotlin. It asks the disk: never on the window's thread.</summary>
    /// <param name="owners">The builds.</param>
    /// <param name="opened">The opened folder, which the server is told of as its workspace.</param>
    /// <param name="disk">What is asked of the disk; the real one where null.</param>
    /// <param name="cancel">Gives it up.</param>
    public static KotlinProjection Of(IReadOnlyList<KotlinOwner> owners, string opened, KotlinDisk? disk = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(owners);
        Whole whole = new(disk ?? KotlinDisk.Real, Full(opened));
        List<KotlinGap> left = [];
        // The opened folder's own comes first, whose names are none but its own to choose.
        foreach (KotlinOwner owner in owners.OrderBy(owner => owner.Name.Folder is not null))
        {
            if (owner.Name.Folder is null || owner.Queries.Snapshot.BuildSystem != JvmBuildSystem.Idea) whole.Makers.Add(new(WithPlatforms(owner.Queries, cancel), owner.Name, whole));
            else if (owner.Queries.Snapshot.Modules.FirstOrDefault(HasKotlin) is { } first)
                left.Add(new(first.Key, null, "IntelliJ builds it itself, and Wayfarer does not have all that this tells the Kotlin compiler, so the server has none of it")
                    { LeavesOut = KotlinLeftOut.BuiltByIdea, Build = Secrets.WithoutAny(owner.Name.Called) });
        }
        KotlinProjection made = whole.Make(cancel);
        return left.Count == 0 ? made : made with { Gaps = [.. made.Gaps, .. left] };
    }

    /// <summary>Whether a module has Kotlin, whatever is known of how it is compiled.</summary>
    internal static bool HasKotlin(JvmModule module) => module.Platforms is not null || module.Compilations.Any(compilation => compilation.Language == "kotlin")
        || module.SourceSets.SelectMany(set => set.Roots).Concat(module.SourceRoots).Any(root => root.Kind is JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin);

    /// <summary>A path made full, with no separator at its end; null for one that names no place.</summary>
    private static string? Full(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception unusable) when (unusable is ArgumentException or NotSupportedException or IOException) { return null; }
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

    /// <summary>What becomes of everything the import has of a multiplatform or an Android module beside those settings, by the record and its property.</summary>
    internal static IReadOnlyDictionary<string, (KotlinTold How, string Why)> PlatformTellings { get; } = new Dictionary<string, (KotlinTold, string)>
    {
        ["JvmPlatforms.Targets"] = (KotlinTold.Told, "the platforms of each set"),
        ["JvmPlatforms.SourceSets"] = (KotlinTold.Told, "a module for each"),
        ["JvmPlatforms.Compilations"] = (KotlinTold.Told, "the settings of a set's own, and the sets that a module using it uses"),
        ["JvmPlatforms.Problems"] = (KotlinTold.Gap, "each that no other gap has the reason of"),
        ["JvmPlatforms.IsRetained"] = (KotlinTold.Gap, "that it is as an earlier import had it"),
        ["JvmPlatforms.Android"] = (KotlinTold.Told, "the library of Android's own classes, and the scope of the others"),
        ["JvmKotlinTarget.Name"] = (KotlinTold.NeedsNone, "a set is known by its own name, and its target by the platform"),
        ["JvmKotlinTarget.Platform"] = (KotlinTold.Gap, "the server is not told of what is for Kotlin/Native alone, nor of a platform it has no word for"),
        ["JvmKotlinTarget.Wasm"] = (KotlinTold.Told, "the platform"),
        ["JvmKotlinSet.DependsOn"] = (KotlinTold.Told, "dependsOnModuleNames, sourceSetNames and dependencies"),
        ["JvmKotlinSet.Friends"] = (KotlinTold.Told, "the modules whose internals are visible, and dependencies"),
        ["JvmKotlinSet.Uses"] = (KotlinTold.Told, "dependencies"),
        ["JvmKotlinSet.Owners"] = (KotlinTold.Gap, "a set that several compilations have as their own is read by its own settings, and each that compiles it otherwise is said"),
        ["JvmKotlinSet.Compile"] = (KotlinTold.Told, "the kind, and whose settings"),
        ["JvmKotlinSet.Unread"] = (KotlinTold.Gap, "what of the set is lacking, and why"),
        ["JvmKotlinSet.Settings"] = (KotlinTold.Told, "the compiler's"),
        ["JvmKotlinSet.Unknown"] = (KotlinTold.Gap, "why settings are not known"),
        ["JvmKotlinSet.Made"] = (KotlinTold.Told, "a library once it is there, and awaited until then"),
        ["JvmUsedSet.Target"] = (KotlinTold.Told, "the module of that set"),
        ["JvmUsedSet.Unresolved"] = (KotlinTold.Gap, "why a set that is used is not known"),
        ["JvmAndroid.Variants"] = (KotlinTold.NeedsNone, "one variant alone is told, and none of the others"),
        ["JvmAndroid.PluginVersion"] = (KotlinTold.NeedsNone, "it sets nothing that the build does not say itself"),
        ["JvmAndroid.Selected"] = (KotlinTold.Told, "the sets are its"),
        ["JvmAndroid.Asked"] = (KotlinTold.NeedsNone, "for a person"),
        ["JvmAndroid.IsAbsent"] = (KotlinTold.NeedsNone, "it is whether a workspace with nothing in it may take the place of another"),
        ["JvmAndroid.Unread"] = (KotlinTold.Gap, "it is among the problems too"),
        ["JvmAndroid.SelectedBy"] = (KotlinTold.NeedsNone, "for a person"),
        ["JvmAndroid.Unselected"] = (KotlinTold.Gap, "why nothing of the module is told"),
        ["JvmAndroid.Sdk"] = (KotlinTold.NeedsNone, "the boot classpath has its files"),
        ["JvmAndroid.BootClasspath"] = (KotlinTold.Told, "a library beside the JDK"),
        ["JvmAndroid.Unknown"] = (KotlinTold.Gap, "why Android's own classes are missing"),
    };

    /// <summary>The answers of a snapshot whose multiplatform and Android modules have the sets and compilations of their <see cref="JvmModule.Platforms"/>, each set
    /// with the one compilation of its Java; those of <paramref name="queries"/> as they are where there is no such module.</summary>
    private static WorkspaceQueries WithPlatforms(WorkspaceQueries queries, CancellationToken cancel)
    {
        WorkspaceSnapshot snapshot = queries.Snapshot;
        if (snapshot.Modules.All(module => module.Platforms is null)) return queries;
        WorkspaceSnapshot whole = snapshot with { Modules = [.. snapshot.Modules.Select(module => module.Platforms is { } platforms ? With(module, platforms) : module)] };
        return new WorkspaceQueries(whole, cancel).Observing(queries.Observed with { Snapshot = whole }, cancel);

        static JvmModule With(JvmModule module, JvmPlatforms platforms) => module with
        {
            SourceSets = [.. platforms.SourceSets.Select(set => set with { Compile = Compiling(platforms, set, "java").FirstOrDefault()?.Key }),
                .. module.SourceSets.Where(set => platforms.SourceSet(set.Key) is null)],
            Compilations = [.. platforms.Compilations, .. module.Compilations.Where(own => !platforms.Compilations.Any(one => one.Key == own.Key))],
        };
    }

    /// <summary>What compiles a set of <see cref="JvmPlatforms"/> in a language, in an order that is not the import's: that of the target and variant whose own set it is first.</summary>
    private static JvmCompilation[] Compiling(JvmPlatforms platforms, JvmSourceSet set, string language) =>
        [.. platforms.Compilations.Where(one => one.Language == language && one.Sets.Contains(set.Key))
            .OrderBy(one => (one.Key.Target, one.Key.Variant) != (set.Kotlin?.Compile?.Target, set.Kotlin?.Compile?.Variant))
            .ThenBy(one => one.Key.Name, StringComparer.Ordinal).ThenBy(one => one.Key.Target, StringComparer.Ordinal)];

    /// <summary>A source set on its way to a module.</summary>
    private sealed record Part(Maker By, JvmModule Module, JvmSourceSet Set, string Name)
    {
        /// <summary>The compilation the server reads it by; null for a set that several share, and for one with none.</summary>
        public JvmCompilation? Kotlin { get; set; }

        /// <summary>How its Kotlin is read; null for one with no Kotlin.</summary>
        public JvmKotlinSettings? Settings { get; set; }

        /// <summary>What it is compiled for, of a set of <see cref="JvmPlatforms"/>.</summary>
        public Compiled? For { get; init; }

        /// <summary>The set's own name, or of a plain module's the compilation's: what is said of its Kotlin is said of that.</summary>
        public string Of => For is null && Kotlin is not null ? Kotlin.Key.Name : Set.Id;

        public bool IsAndroid => For is not null && Module.Platforms?.Android is not null;

        public List<(string Path, JvmSourceKind Kind)> Roots { get; } = [];
    }

    /// <summary>What a set is compiled for: the server's words for its platforms, null for a JVM of no known Java, and the letter of the compiler whose settings it has.</summary>
    private sealed record Compiled(string? Platforms, string Letter)
    {
        public bool IsJvm => Platforms is null || Platforms.Split('/').All(one => one.StartsWith("JVM", StringComparison.Ordinal));
    }

    /// <summary>A JDK that a compile asks for: its folder and its Java, as far as either is known.</summary>
    private readonly record struct Asked(string? Home, int? Feature)
    {
        public static Asked Of(JvmToolchain toolchain) => new(toolchain.Home, toolchain.LanguageVersion ?? toolchain.Requirement?.Feature);
    }

    /// <summary>What the makers of all owners have together, and what is made of them.</summary>
    /// <param name="disk">What is asked of the disk.</param>
    /// <param name="opened">The opened folder.</param>
    private sealed class Whole(KotlinDisk disk, string? opened)
    {
        private readonly Dictionary<string, List<(string Plain, KotlinLibrary Library)>> libraries = new(PathNames.Comparer);
        private readonly HashSet<string> libraryNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<KotlinLibrary> made = [];
        private readonly List<KotlinSdk> sdks = [];
        private readonly Dictionary<string, Part?> known = new(PathNames.Comparer);
        private HashSet<string>? alike;

        public KotlinDisk Disk => disk;
        public string? Opened => opened;

        /// <summary>One an owner, the opened folder's own first.</summary>
        public List<Maker> Makers { get; } = [];

        public SortedDictionary<string, JvmGenerator> Awaited { get; } = new(StringComparer.Ordinal);

        public KotlinProjection Make(CancellationToken cancel)
        {
            foreach (Maker maker in Makers) maker.Look();
            // Where any owner has Kotlin the Java of all is told too, as that of all modules of one build is.
            if (!Makers.Any(maker => maker.HasAny)) return new(null, Gaps(), []);
            foreach (Maker maker in Makers) maker.Begin();
            Own();
            KotlinWorkspace workspace = new([], [], [], [], []);
            foreach (Maker maker in Makers) workspace = maker.AddTo(workspace, cancel);
            return new(workspace with { Libraries = made, Sdks = sdks }, Gaps(), [.. Awaited.Values]);
        }

        private List<KotlinGap> Gaps() => [.. Makers.SelectMany(maker => maker.Gaps)];

        /// <summary>Whether more than one owner has a module of a path.</summary>
        public bool IsAlike(string path) => Makers.Count > 1 && (alike ??= new(Makers.SelectMany(maker => maker.Paths.Distinct(StringComparer.OrdinalIgnoreCase)).GroupBy(one => one, StringComparer.OrdinalIgnoreCase)
            .Where(same => same.Count() > 1).Select(same => same.Key), StringComparer.OrdinalIgnoreCase)).Contains(path);

        /// <summary>A folder in several sets is one module's, as the server opens a file in one: a production main set's, then another production set's. Of two owners' alike it is
        /// the opened folder's, so that no link takes a folder from it.</summary>
        private void Own()
        {
            Dictionary<string, Part> owners = new(PathNames.Comparer);
            foreach (Part part in Makers.SelectMany(maker => maker.Parts).OrderBy(part => WorkspaceQueries.Rank(part.Set)).ThenBy(part => part.By.IsLink).ThenBy(part => part.Name, StringComparer.Ordinal))
                part.Roots.RemoveAll(root =>
                {
                    if (owners.TryAdd(root.Path, part)) return false;
                    part.By.SaySharedWith(part, root.Path, owners[root.Path]);
                    return true;
                });
        }

        /// <summary>The library of some files that one owner calls <paramref name="plain"/>: the one another owner has of the very files by the very name, else one of its own.</summary>
        public KotlinLibrary Library(string files, string plain, bool isLink, IReadOnlyList<KotlinLibraryRoot> roots)
        {
            if (!libraries.TryGetValue(files, out List<(string Plain, KotlinLibrary Library)>? same)) libraries[files] = same = [];
            foreach ((string its, KotlinLibrary had) in same) if (its == plain) return had;
            KotlinLibrary library = new(Free(plain, files, isLink, libraryNames.Add), roots);
            same.Add((plain, library));
            made.Add(library);
            return library;
        }

        public KotlinSdk Sdk(string home, string version, bool isLink)
        {
            KotlinSdk sdk = new(version, "JDK_" + version, PathNames.Slashed(home));
            if (sdks.Find(one => one.Version == sdk.Version && one.HomePath.Equals(sdk.HomePath, PathNames.Comparison)) is { } had) return had;
            sdks.Add(sdk = sdk with { Name = Free(version, home, isLink, name => sdks.TrueForAll(one => one.Name != name)) });
            return sdk;
        }

        /// <summary>A name that no other has. Of two that are called alike in the opened folder's build one has a number. In a link each is called by what it is of too, alike or not, so that
        /// it keeps its name as another link comes or goes; one that is called by its path alone is so already.</summary>
        private static string Free(string plain, string of, bool isLink, Func<string, bool> take)
        {
            if ((!isLink || plain == PathNames.Slashed(of)) && take(plain)) return plain;
            string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(of)));
            for (int at = 2; ; at++)
            {
                string name = !isLink ? $"{plain} ({at})" : at < 10 ? $"{plain}~{hash[..((at - 1) * 8)]}" : $"{plain}~{hash} ({at})";
                if (take(name)) return name;
            }
        }

        /// <summary>The parts of another owner that a file is made of, by its path alone: of the one set whose output or artifact an owner declares it to be, that one first and
        /// what it refines. None for a file that no other declares, or more than one set does, and for a set with no source on disk: such a file is itself.</summary>
        public Part[] OfAnother(Maker asking, string path)
        {
            if (Makers.Count == 1 || Full(path) is not { } file) return [];
            if (!known.TryGetValue(file, out Part? part)) known[file] = part = Find(file) ?? Find(disk.Canonical(file));
            return part is not { Roots.Count: > 0 } || ReferenceEquals(part.By, asking) ? [] : [part, .. part.For is null ? [] : part.By.Refined(part)];
        }

        private Part? Find(string file) => Makers.SelectMany(maker => maker.Declaring(file)).Take(2).ToArray() is [var only] ? only : null;
    }

    /// <summary>One owner on the way to its modules. A set's key is looked for in its own owner alone.</summary>
    private sealed class Maker(WorkspaceQueries queries, OwnerName name, Whole whole)
    {
        private readonly KotlinDisk disk = whole.Disk;
        private readonly List<KotlinGap> gaps = [];
        private readonly Dictionary<JvmSourceSetKey, Part> parts = [];
        private readonly Dictionary<string, KotlinLibrary> libraries = new(PathNames.Comparer);
        private readonly Dictionary<string, KotlinSdk> sdks = new(PathNames.Comparer);
        private readonly string? root = Full(queries.Snapshot.Root);
        private Dictionary<string, HashSet<JvmSourceSetKey>>? artifacts;

        public bool IsLink => name.Folder is not null;

        public IReadOnlyList<KotlinGap> Gaps => gaps;

        public IEnumerable<Part> Parts => parts.Values;

        public IEnumerable<string> Paths => queries.Snapshot.Modules.Select(module => module.Key.Path);

        // A project of Java alone has nothing for the Kotlin server, and one whose Kotlin module failed says so.
        // One that has Kotlin and none that can be told has a workspace that is empty, so that the server answers by no other.
        public bool HasAny { get; } = queries.Snapshot.Modules.Any(module => module.Platforms is not null || module.Compilations.Any(compilation => compilation.Language == "kotlin"));

        /// <summary>The parts whose output or artifact the owner's model declares a file to be: a jar by what another of its sets has it as.</summary>
        public IEnumerable<Part> Declaring(string file)
        {
            if (artifacts is null)
            {
                artifacts = new(PathNames.Comparer);
                foreach (JvmReference reference in parts.Keys.SelectMany(set => queries.References(set, "compile").Concat(queries.References(set, "runtime"))))
                {
                    if (reference.Kind == JvmReferenceKind.Archive || !JdtWorkspaceModels.IsArchive(reference.Entry.Path) || SetsOf(reference) is not [var made, ..] || Full(reference.Entry.Path) is not { } jar
                        || !parts.TryGetValue(made, out Part? maker) || !JdtWorkspaceModels.IsMadeBy(maker.Module, maker.Set, jar)) continue;
                    if (!artifacts.TryGetValue(jar, out HashSet<JvmSourceSetKey>? of)) artifacts[jar] = of = [];
                    of.Add(made);
                }
            }
            return queries.OwnersOf(file).Concat(artifacts.GetValueOrDefault(file) ?? []).Distinct().Select(key => parts.GetValueOrDefault(key)).OfType<Part>();
        }

        /// <summary>Says what is lacking of each module, whether or not there is Kotlin.</summary>
        public void Look()
        {
            WorkspaceSnapshot snapshot = queries.Snapshot;
            foreach (JvmModule module in snapshot.Modules)
            {
                if (module.Failed) Say(module, null, "it could not be imported, so the server has none of it");
                else if (snapshot.Retained.Contains(module.Key)) Say(module, null, "it is as an earlier import had it, as its build file is wrong now");
                else if (module.Problem is not null) Say(module, null, "it could be imported in part only, and what is missing is not known");
                if (module.Platforms is { IsRetained: true } && !snapshot.Retained.Contains(module.Key)) Say(module, null, "what its Kotlin is compiled for is as an earlier import had it, as not all could be read now");
                if (module.Platforms?.Android is { Selected: null } android) Unselected(module, android);
                else if (module.Platforms?.Android is { BootClasspath: null or { Count: 0 } } lacking) Say(module, null, $"Android's own classes are not known, so the server has none of them: {lacking.Unknown ?? NoReason}");
                if (module.AbsentLibraries.Count > 0) Say(module, null, $"{module.AbsentLibraries.Count} of the files of its libraries are not there");
            }
        }

        /// <summary>Makes the parts, each with the folders of its own.</summary>
        public void Begin()
        {
            Named(queries.Snapshot);
            foreach (JvmModule module in queries.Snapshot.Modules) Compilers(module);
            foreach (Part part in parts.Values) Roots(part);
        }

        /// <summary>The workspace with this owner's modules after those there are.</summary>
        public KotlinWorkspace AddTo(KotlinWorkspace workspace, CancellationToken cancel)
        {
            WorkspaceSnapshot snapshot = queries.Snapshot;
            List<KotlinModule> modules = [.. workspace.Modules];
            List<KotlinModuleSettings> kotlin = [.. workspace.KotlinSettings];
            List<KotlinJavaSettings> java = [.. workspace.JavaSettings];
            foreach (Part part in parts.Values)
            {
                cancel.ThrowIfCancellationRequested();
                (KotlinSdk? sdk, string? level) = Sdk(part);
                KotlinDependency[] jdk = sdk is null ? [] : [new("sdk", sdk.Name, Kind: KotlinSdk.Kind)];
                List<KotlinDependency> uses = Dependencies(part);
                // As the server's own import of each has it: Gradle's classpath comes before a module's own code, Maven's after it.
                modules.Add(new(part.Name, snapshot.BuildSystem == JvmBuildSystem.Gradle ? [.. uses, KotlinDependency.Own, .. jdk] : [.. jdk, KotlinDependency.Own, .. uses],
                    [.. part.Roots.Select(root => new KotlinContentRoot(PathNames.Slashed(root.Path), [new(PathNames.Slashed(root.Path), RootType(root.Kind, part.Set.IsTest, part.For?.IsJvm ?? true), root.Kind == JvmSourceKind.Generated)]))]));
                if (Settings(part) is { } settings) kotlin.Add(settings);
                if (level is not null) java.Add(new(part.Name, [.. Places(part.Module, part.Set.Id, Outputs(part), "folders its classes go to").Select(PathNames.Slashed)], level));
            }
            foreach (JvmModule module in snapshot.Modules) Problems(module);
            return workspace with { Modules = modules, KotlinSettings = kotlin, JavaSettings = java };
        }

        private const string NoReason = "the import does not say why";

        /// <summary>Says why an Android module has no variant, and which modules are compiled with it. What was asked for of the build whole, and is nowhere, is said once.</summary>
        private void Unselected(JvmModule module, JvmAndroid android)
        {
            JvmModule[] same = android.Asked is null ? [module] : [.. queries.Snapshot.Modules.Where(one => one.Platforms?.Android is { Selected: null, Asked: not null } other && other.Unselected == android.Unselected)];
            if (same[0].Key != module.Key) return;
            string[] users = android.Asked is not null ? [] : [.. queries.Snapshot.Modules.Where(user => user.Key != module.Key
                && user.SourceSets.Any(set => set.CompileClasspath.Any(entry => (entry.Module ?? entry.Target?.Module) == module.Key))).Select(user => user.Key.Path).Distinct().Order(StringComparer.Ordinal)];
            Say(module, null, "no variant of it is selected" + (same.Length == 1 ? ", so the server has none of it" : $", nor of {string.Join(", ", same.Skip(1).Select(one => one.Key.Path))}, so the server has none of them")
                + (users.Length == 0 ? "" : $", though {string.Join(", ", users)} {(users.Length == 1 ? "is" : "are")} compiled with it") + $": {android.Unselected ?? NoReason}", KotlinLeftOut.NoVariant, same[1..]);
        }

        /// <summary>Says what the import could not read of a module's platforms, but for what a gap of its own has said already.</summary>
        private void Problems(JvmModule module)
        {
            if (module.Platforms is not { Problems.Count: > 0 } platforms) return;
            // The server has the module, though what it is told of it may be less than there is.
            bool isThere = parts.Values.Any(part => part.Module.Key == module.Key);
            HashSet<string?> said = [platforms.Android?.Unselected, $"the boot classpath of Android is not known: {platforms.Android?.Unknown}"];
            foreach (Part part in parts.Values.Where(part => part.For is not null && part.Module.Key == module.Key))
            {
                said.UnionWith(part.Set.Kotlin!.Unread.Select(one => $"the source set {part.Set.Name}: its {one.Key}: {one.Value}"));
                said.UnionWith(part.Set.Unresolved.Select(one => one.Coordinates is { } name ? $"{name}: {one.Why}" : one.Why));
                said.UnionWith([part.Set.Kotlin.Unknown, part.Kotlin?.Unknown]);
            }
            foreach (string problem in platforms.Problems.Where(said.Add)) Say(module, null, "not all of what its Kotlin is compiled for could be read: " + problem, isThere ? null : KotlinLeftOut.NotRead);
        }

        /// <summary>Everything that is said of the build, whoever wrote the words: what may be a secret in it is not.</summary>
        private void Say(JvmModule module, string? of, string why, KotlinLeftOut? leavesOut = null, JvmModule[]? others = null) =>
            gaps.Add(new(module.Key, of is null ? null : Secrets.WithoutAny(of), Secrets.WithoutAny(why))
            {
                LeavesOut = leavesOut, Others = others is { Length: > 0 } ? [.. others.Select(one => one.Key)] : null,
                Owner = (others ?? []).Prepend(module).Any(one => whole.IsAlike(one.Key.Path)) ? Secrets.WithoutAny(name.Called) : null,
            });

        /// <summary>Says that a folder of a set is another's, by its owner's name too where both sets read alike or a third may.</summary>
        public void SaySharedWith(Part part, string folder, Part owner) => Say(part.Module, part.Set.Id,
            $"its folder {folder} is in {owner.Set.Id}{(!ReferenceEquals(owner.By, this) && whole.IsAlike(owner.Module.Key.Path) ? $" ({owner.By.Called})" : "")} too, and the server has its files there alone");

        private string Called => name.Called;

        private void Withheld(JvmModule module, string of, int count, string what)
        {
            if (count > 0) Say(module, of, $"{count} of {what} may hold a secret and {(count == 1 ? "is" : "are")} withheld");
        }

        /// <summary>Whether a path may hold a secret below the build's own folder, or else below the opened one, which the server is told of as its workspace.</summary>
        private bool Hides(string full)
        {
            string? Below(string? folder) => folder is not null && PathNames.Within(full, folder) ? full[folder.Length..] : null;
            return Secrets.IsSecret("", Below(root) ?? Below(whole.Opened) ?? full);
        }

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
            {
                Compiled? to = null;
                if (set.Kotlin is not null && (to = For(module, set)) is null) continue;
                parts.Add(key, new(this, module, set, name.Project(hashes.ContainsKey(key) ? Told(key, plain, length) : plain)) { For = to });
            }

            static string Hash(JvmSourceSetKey key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
                key.Module.Build.Owner.System, key.Module.Build.Owner.Root, key.Module.Build.Owner.EntryFile, key.Module.Build.Root, key.Module.Path, key.Name))));
        }

        /// <summary>What a set is compiled for: null where that has no word the server knows, or none it was seen to answer by, and then the set is left out, as the
        /// server would take one it is told nothing of for the JVM's.</summary>
        private Compiled? For(JvmModule module, JvmSourceSet set)
        {
            JvmPlatforms platforms = module.Platforms!;
            JvmCompilationKey? own = set.Kotlin!.Compile;
            SortedSet<string> words = new(StringComparer.Ordinal);
            IReadOnlyList<JvmKotlinTarget> targets = platforms.TargetsOf(set.Key);
            if (targets.Count == 0) Say(module, set.Id, "no compilation that is known has it, so what it is for is not known, and the server has none of it", KotlinLeftOut.NoKnownTarget);
            foreach (JvmKotlinTarget target in targets)
            {
                string? word = (target.Platform, target.Wasm) switch
                {
                    ("jvm" or "androidJvm", _) => Java(target) is { } java ? $"JVM [{java}]" : null,
                    ("js", _) => "JS []",
                    ("wasm", "js") => "Wasm [JS]",
                    ("wasm", "wasi") => "Wasm [WASI]",
                    ("native", _) => Native,
                    _ => null,
                };
                if (word is not null) words.Add(word);
                else Say(module, set.Id, target.Platform is "jvm" or "androidJvm" ? $"the Java that its target {target.Name} is compiled for is not known"
                    : $"it is for the target {target.Name}, and the server has no word for {(target.Platform == "wasm" ? "a Wasm of no known kind" : $"the platform {target.Platform}")}");
            }
            if (targets.Count == 0) return null;
            bool isJvm = targets.All(target => target.Platform is "jvm" or "androidJvm");
            if (!isJvm && words.All(word => word == Native))
            {
                Say(module, set.Id, words.Count == 0 ? "nothing it is for can be told, so the server has none of it" : "it is for Kotlin/Native alone, which the server is not told of, so it has none of it", words.Count == 0 ? KotlinLeftOut.NoKnownTarget : KotlinLeftOut.NativeAlone);
                return null;
            }
            // Whose arguments the settings are: the compiler's of its own compilation, or for a set that several share the one that writes metadata.
            string letter = own is null ? "M" : (platforms.Targets.FirstOrDefault(target => target.Name == own.Target) ?? targets[0]).Platform switch { "js" => "S", "wasm" => "W", _ => "J" };
            return new(words.Count == 0 ? null : string.Join('/', words), letter);

            // That of its own compilation, or where a target compiles a shared one more than once the oldest: what is written for it is there for the others.
            string? Java(JvmKotlinTarget target)
            {
                JvmCompilation[] of = [.. Compiling(platforms, set, "kotlin").Where(one => one.Target == target.Name)];
                return of.Where(one => one.Key == own || of.All(other => other.Key != own)).Select(one => Word(one.Kotlin?.JvmTarget)).OfType<string>().Where(java => !Secrets.IsSecret("", java))
                    .OrderBy(java => int.TryParse(java.StartsWith("1.", StringComparison.Ordinal) ? java[2..] : java, NumberStyles.None, CultureInfo.InvariantCulture, out int feature) ? feature : int.MaxValue)
                    .ThenBy(java => java, StringComparer.Ordinal).FirstOrDefault();
            }
        }

        private const string Native = "Native [general]";

        /// <summary>Gives a set of <see cref="JvmPlatforms"/> how it is read: by the settings of its own compilation, or those the build has of a set that several share.
        /// What is not known is said, and the set is told all the same with what it is for.</summary>
        private void Compiler(Part part, JvmKotlinSet of)
        {
            void Lacks(string? unknown, bool all) => Say(part.Module, part.Set.Id, all ? $"nothing of how it is compiled is known, and the server has its own defaults: {unknown ?? NoReason}"
                : $"not all of how it is compiled is known, and what is not is the server's own default: {unknown}");
            if (of.Compile is { } key)
            {
                part.Kotlin = part.Module.Compilations.FirstOrDefault(one => one.Key == key);
                if (part.Kotlin?.Kotlin is null) Lacks(part.Kotlin is null ? $"its compilation {key.Name} is not in the model" : part.Kotlin.Unknown, all: true);
                else if (part.Kotlin.Unknown is { } unknown) Lacks(unknown, all: false);
                if (part.Kotlin?.Unplaced is not null) Say(part.Module, part.Set.Id, "some of what it compiles is in no source set");
            }
            else if (of.Settings is null) Lacks(of.Unknown, all: true);
            else if (of.Unknown is { } unknown) Lacks(unknown, all: false);
            part.Settings = part.Kotlin?.Kotlin ?? of.Settings ?? new();
            foreach ((string what, string why) in of.Unread.OrderBy(one => one.Key, StringComparer.Ordinal))
                Say(part.Module, part.Set.Id, $"{Unread(what)} {(what is "sources" or "generators" ? "are" : "is")} not known, or not all: {why}");
            Contexts(part, of);

            static string Unread(string what) => what switch
            {
                "dependsOn" => "which source sets it refines", "friends" => "whose internal declarations it sees", "uses" => "which source sets it is compiled with", "made" => "which of its files a task makes",
                "sources" => "its source folders", "outputs" => "where its classes go", "generators" => "what generates its sources", _ => what,
            };
        }

        /// <summary>Says each compilation that reads a set of <see cref="JvmPlatforms"/> otherwise than the server will, which has one way to read it. That a set is shared by targets is
        /// told, and no gap: each compiles it once, and the build itself reads it by the settings the server is given.</summary>
        private void Contexts(Part part, JvmKotlinSet of)
        {
            JvmPlatforms platforms = part.Module.Platforms!;
            JvmCompilation[] all = Compiling(platforms, part.Set, "kotlin"), java = Compiling(platforms, part.Set, "java");
            if (part.Kotlin is { } own)
                foreach (JvmCompilation other in all.Where(one => one.Key != own.Key))
                    Say(part.Module, other.Key.Name, $"it compiles {part.Set.Id} too{(other.Target == own.Target ? "" : $" for the target {other.Target}")}{Another(own.Kotlin, other.Kotlin)}, which the server reads as {own.Key.Name} compiles it");
            else if (of.Owners.Count > 1)
                foreach (JvmCompilation one in all.Where(one => of.Owners.Contains(one.Key)))
                    Say(part.Module, one.Key.Name, $"{part.Set.Id} is its own source set for the target {one.Target} and that of {string.Join(", ", of.Owners.Where(other => other != one.Key).Select(other => other.Name))} too{Another(of.Settings, one.Kotlin)}, "
                        + "and the server reads it by the source set's settings alone");
            else if (of.Owners.Count == 0)
            {
                foreach (JvmCompilation one in all.Where(one => of.Settings is { } shared && one.Kotlin is { } its && Language(shared) != Language(its)))
                    Say(part.Module, one.Key.Name, $"it compiles {part.Set.Id} with another language or API version than the source set has, by which the server reads it");
                foreach (JvmCompilation[] same in all.GroupBy(one => one.Target).Select(each => each.ToArray()))
                    foreach (JvmCompilation other in same.Skip(1).Where(other => Another(same[0].Kotlin, other.Kotlin).Length > 0))
                        Say(part.Module, other.Key.Name, $"it compiles {part.Set.Id} for the target {other.Target}{Another(same[0].Kotlin, other.Kotlin)} than {same[0].Key.Name}, and the server has it once for each target");
            }
            foreach (JvmCompilation other in java.Skip(1).Where(other => Javas(other) != Javas(java[0])))
                Say(part.Module, other.Key.Name, $"it compiles the Java of {part.Set.Id} too, for another Java or with another JDK, and the server reads it as {java[0].Key.Name} compiles it");

            static (int? Level, bool? Preview, Asked Jdk) Javas(JvmCompilation one) => (one.Options?.Level, one.Options?.Preview, one.Jdk is { } jdk ? Asked.Of(jdk) : default);
            static (string? Language, string? Api) Language(JvmKotlinSettings one) => (Word(one.LanguageVersion) ?? LanguageOf(one.PluginVersion)) is var language ? (language, Word(one.ApiVersion) ?? language) : default;

            // What one has otherwise than the other, by name alone: a value may be a secret.
            static string Another(JvmKotlinSettings? one, JvmKotlinSettings? other)
            {
                if (one is null || other is null) return " with settings that are not known";
                List<string> words = [];
                void Compare(bool isSame, string what) { if (!isSame) words.Add(what); }
                static bool Same<T>(IReadOnlyList<T>? one, IReadOnlyList<T>? other) => (one ?? []).SequenceEqual(other ?? []);
                Compare(Language(one) == Language(other), "language or API version");
                Compare(one.JvmTarget == other.JvmTarget, "JVM target");
                Compare((one.JdkRelease, one.JdkHome, one.NoJdk ?? false) == (other.JdkRelease, other.JdkHome, other.NoJdk ?? false), "JDK");
                Compare((one.JvmDefault, one.Progressive ?? false, one.AllWarningsAsErrors ?? false) == (other.JvmDefault, other.Progressive ?? false, other.AllWarningsAsErrors ?? false), "mode");
                Compare(new HashSet<string>(one.OptIn ?? []).SetEquals(other.OptIn ?? []), "opt-in");
                Compare(Same(one.PluginClasspath, other.PluginClasspath) && Same(one.PluginOptions, other.PluginOptions), "compiler plugin or option of one");
                Compare(Same(one.OtherArguments, other.OtherArguments), "argument");
                return words.Count == 0 ? "" : " with another " + string.Join(", ", words);
            }
        }

        /// <summary>Says what a compilation of a module's platforms compiles beside its own set and what that refines, which is all that the server has together.</summary>
        private void Together(JvmModule module, JvmPlatforms platforms)
        {
            foreach (JvmCompilation one in platforms.Compilations.Where(one => one.Language == "kotlin"))
            {
                JvmSourceSet[] own = [.. platforms.SourceSets.Where(set => set.Kotlin!.Owners.Contains(one.Key))];
                if (own.Length == 0) Say(module, one.Key.Name, "which of its source sets is its own is not known, so the server has each as one that is shared");
                else if (one.Sets.Where(set => !own.Any(mine => mine.Key == set || platforms.RefinedBy(mine.Key).Contains(set))).Select(set => set.Name).ToArray() is { Length: > 0 } more)
                    Say(module, one.Key.Name, $"it compiles {string.Join(", ", more)} with {own[0].Name}, which does not refine {(more.Length == 1 ? "it" : "them")}, and the server has each by itself");
            }
        }

        /// <summary>The parts of the sets that a set of <see cref="JvmPlatforms"/> refines, by itself or by another; one that is not told is said.</summary>
        public List<Part> Refined(Part part, Action<string>? said = null)
        {
            List<Part> refined = [];
            foreach (JvmSourceSetKey key in part.Module.Platforms!.RefinedBy(part.Set.Key))
            {
                if (parts.TryGetValue(key, out Part? one)) refined.Add(one);
                else said?.Invoke($"it refines the source set {key.Name}, which the server is not told of");
            }
            return refined;
        }

        /// <summary>The parts of sets that a set of <see cref="JvmPlatforms"/> is known to use, each once; one that is not is said.</summary>
        private List<Part> Used(Part part, IReadOnlyList<JvmUsedSet> sets, string what, Action<string>? said = null)
        {
            List<Part> used = [];
            foreach (JvmUsedSet one in sets)
            {
                if (one.Target is { } key && parts.TryGetValue(key, out Part? found))
                {
                    if (!ReferenceEquals(found, part) && !used.Contains(found)) used.Add(found);
                }
                else said?.Invoke($"a source set {what} is not known: {(one.Target is { } gone ? $"the server is not told of {gone.Name} of {gone.Module.Path}" : one.Unresolved ?? NoReason)}");
            }
            return used;
        }

        /// <summary>Judges each Kotlin compilation of a module by itself, then gives each set the one its module is read as: one that is known whole before
        /// one that is not, then one of that set alone. What is of none is said, and so is a set that is left with none.</summary>
        private void Compilers(JvmModule module)
        {
            List<JvmCompilation> told = [];
            foreach (JvmSourceSet set in module.SourceSets)
                if (set.Kotlin is { } kotlin && parts.TryGetValue(set.Key, out Part? part)) Compiler(part, kotlin);
            if (module.Platforms is { } platforms) Together(module, platforms);
            JvmCompilation[] all = [.. module.Compilations.Where(compilation => compilation.Language == "kotlin" && module.Platforms?.Compilations.Any(one => one.Key == compilation.Key) != true)];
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
                if (!parts.TryGetValue(set.Key, out Part? part) || part.For is not null || !all.Any(compilation => compilation.Sets.Contains(set.Key))) continue;
                JvmCompilation[] own = [.. told.Where(compilation => compilation.Sets.Contains(set.Key)).OrderBy(compilation => compilation.Unknown is not null).ThenBy(compilation => compilation.Sets.Count)];
                part.Kotlin = own.FirstOrDefault();
                part.Settings = part.Kotlin?.Kotlin;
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
                else Await(part, full);
            }
            // What a generator writes is said to be generated, though the set has the folder as its own.
            HashSet<string> written = new(Places(part.Module, part.Of, (part.Settings?.Generated ?? []).Concat(queries.Observed.Generated.GetValueOrDefault(part.Set.Key) ?? []),
                "folders its generators write to"), PathNames.Comparer);
            foreach (JvmSourceRoot own in part.Set.Roots)
                foreach (string full in Places(part.Module, part.Set.Id, [own.Path], "folders of its sources")) Add(full, written.Contains(full) ? JvmSourceKind.Generated : own.Kind);
            foreach (string path in written) Add(path, JvmSourceKind.Generated);
            if (GeneratedRoots.Processed(part.Module, part.Set.Compiler) is { } processed)
                foreach (string full in Places(part.Module, part.Set.Id, [processed], "folders its annotation processors write to")) Add(full, JvmSourceKind.Generated);
            if (part.Set.Compiler is { } java && java.Includes.Count + java.Excludes.Count > 0)
                Say(part.Module, part.Set.Compile?.Name ?? part.Set.Id, "it leaves out some of its files by patterns, and the server is told of whole folders");
        }

        /// <summary>Awaits what is not there yet, with the tasks of the build that are known to make it.</summary>
        private void Await(Part part, string full)
        {
            IEnumerable<string> makers = part.Set.Generators.Concat(part.Set.Kotlin?.Made ?? []).Where(made => Full(made.Path) is { } path && PathNames.Same(path, full)).SelectMany(made => made.Producers);
            whole.Awaited[full] = new(full, [.. (whole.Awaited.GetValueOrDefault(full)?.Producers ?? []).Concat(makers.Select(Secrets.WithoutAny)).Distinct(StringComparer.Ordinal)]);
        }

        private List<KotlinDependency> Dependencies(Part part)
        {
            List<KotlinDependency> made = [];
            HashSet<string> taken = new(StringComparer.Ordinal) { "module " + part.Name };
            IReadOnlyList<JvmReference> compile = queries.References(part.Set.Key, "compile"), runtime = queries.References(part.Set.Key, "runtime");
            // A module is run with where any of its set's classes are; a file where that very file is, whichever set it was made of.
            HashSet<JvmSourceSetKey> runSets = [.. runtime.SelectMany(SetsOf)];
            HashSet<string> runOthers = [.. runtime.SelectMany(Others).Select(other => other.Name)];
            HashSet<string> runFiles = new(runtime.Select(entry => Full(entry.Entry.Path)).OfType<string>(), PathNames.Comparer);
            Classes(part, "compile");
            // Only what they are compiled with is known of these, and it has the scope that the server's own import gives it.
            string? only = part.For is null ? null : part.IsAndroid ? "provided" : part.Set.IsTest ? "test" : "compile";
            if (part.For is not null)
            {
                Android(only!);
                void Said(string why) => Say(part.Module, part.Set.Id, why);
                foreach (Part used in Refined(part, Said).Concat(Used(part, part.Set.Kotlin!.Friends, "whose internal declarations it sees", Said)).Concat(Used(part, part.Set.Kotlin.Uses, "it is compiled with", Said)))
                    if (taken.Add("module " + used.Name)) made.Add(new("module", used.Name, only));
            }
            foreach (JvmReference entry in compile)
                Take(entry, only ?? (SetsOf(entry).Any(runSets.Contains) || Others(entry).Any(other => runOthers.Contains(other.Name)) ? "compile" : "provided"), only ?? (Full(entry.Entry.Path) is { } file && runFiles.Contains(file) ? "compile" : "provided"));
            foreach (JvmReference entry in runtime) Take(entry, "runtime", "runtime");
            foreach (JvmUnresolvedEntry unknown in part.Set.Unresolved)
                Say(part.Module, part.Set.Id, $"a dependency to {unknown.Scope} it with{(unknown.Coordinates is { } name ? $" ({name})" : "")} is not known: {unknown.Why}");
            return made;

            void Take(JvmReference reference, string moduleScope, string fileScope)
            {
                JvmClasspathEntry entry = reference.Entry;
                Part[] others = Others(reference);
                if (others.Length == 0 && reference.Kind == JvmReferenceKind.Archive) { Library(entry.Path, entry.Coordinates, fileScope); return; }
                Part[] sets = others.Length > 0 ? others : [.. SetsOf(reference).Select(set => parts.GetValueOrDefault(set)).OfType<Part>()];
                if (sets.Length == 0)
                {
                    if (taken.Add("unresolved " + entry.Path)) Say(part.Module, part.Set.Id, $"{NameOf(entry.Path)} on its classpath is not known for what it is: {entry.MadeByUnknown ?? reference.Unresolved ?? "no source set has it"}");
                    return;
                }
                if (entry.MadeByUnknown is { } unknown && taken.Add("unknown " + entry.Path)) Say(part.Module, part.Set.Id, $"which compilation made {NameOf(entry.Path)} on its classpath is not known: {unknown}");
                foreach (Part used in sets)
                {
                    if (ReferenceEquals(used, part)) continue;
                    if (taken.Add("module " + used.Name)) made.Add(new("module", used.Name, moduleScope));
                    Classes(used, moduleScope);
                    // A shaded jar has more than the project's own classes, which come first to be read as sources. One that a compilation is known to
                    // have made has them alone.
                    if (reference.Packaged && entry.MadeBy is null && entry.MadeByUnknown is null && used.Module.Key.Build == part.Module.Key.Build) Library(entry.Path, null, fileScope);
                }
            }

            // Android's own classes, all its files as one library, before all else and beside the JDK.
            void Android(string scope)
            {
                if (part.Module.Platforms?.Android?.BootClasspath is not { } boot) return;
                List<string> files = Places(part.Module, part.Set.Id, boot, "files of Android's own classes");
                if (files.Count == 0 || LibraryAt(files[0], "android:android-sdk", [.. files.Skip(1)]) is not { } library) return;
                made.Add(new("library", library.Name, scope));
                foreach (string file in files) if (taken.Add("file " + file) && !disk.HasFile(file)) Say(part.Module, part.Set.Id, $"{Path.GetFileName(file)} of Android's own classes is not there");
            }

            // What the set's Groovy or Scala was compiled to, which the server cannot read as sources.
            void Classes(Part of, string scope)
            {
                if (of.Set.Languages.Count > 0 && of.By.Observed.Classes.GetValueOrDefault(of.Set.Key) is { } folder) Library(folder, null, scope);
            }

            void Library(string path, string? coordinates, string scope)
            {
                if (!taken.Add("file " + path)) return;
                foreach (string full in Places(part.Module, part.Set.Id, [path], "files on its classpath"))
                {
                    if (!disk.HasFile(full) && part.Set.Kotlin?.Made.Any(one => PathNames.Same(Full(one.Path) ?? "", full)) == true)
                    {
                        Await(part, full);
                        return;
                    }
                    if (LibraryAt(full, coordinates) is not { } library || !taken.Add("library " + library.Name)) return;
                    made.Add(new("library", library.Name, scope));
                    if (!disk.HasFile(full) && !disk.HasFolder(full)) Say(part.Module, part.Set.Id, $"{Path.GetFileName(full)} on its classpath is not there");
                }
            }
        }

        /// <summary>The sets a classpath's entry is made of: of what a compilation of another module's platforms made all those it has, its own set first.</summary>
        private IReadOnlyList<JvmSourceSetKey> SetsOf(JvmReference reference) =>
            reference.Entry.MadeBy is { } made && queries.Context(made) is { Compilation.Sets: { Count: > 0 } sets } ? sets : reference.Set is { } key ? [key] : [];

        /// <summary>The parts of another owner that an entry is, where this owner's build does not say itself what it is.</summary>
        private Part[] Others(JvmReference reference) => reference.Set is null && reference.Candidates.Count == 0 && reference.Entry.MadeBy is null ? whole.OfAnother(this, reference.Entry.Path) : [];

        private JvmObserved Observed => queries.Observed;

        private static string NameOf(string path) => path.Split('/', '\\')[^1];

        private KotlinLibrary? LibraryAt(string full, string? coordinates, params ReadOnlySpan<string> more)
        {
            string key = string.Join('\n', [full, .. more]);
            if (libraries.TryGetValue(key, out KotlinLibrary? had)) return had;
            // Coordinates that may hold a secret are only a name, and the file is one too.
            string plain = Word(coordinates) is { } said && !Secrets.IsSecret("", said) ? said : PathNames.Slashed(full);
            KotlinLibraryRoot[] sources = disk.SourcesOf(full) is { } jar ? [new(PathNames.Slashed(jar), "SOURCES")] : [];
            List<KotlinLibraryRoot> roots = [new(PathNames.Slashed(full))];
            foreach (string other in more) roots.Add(new(PathNames.Slashed(other)));
            return libraries[key] = whole.Library(key, plain, IsLink, [.. roots, .. sources]);
        }

        /// <summary>The JDK whose classes the set is compiled against, and IntelliJ's word for the level its Java is read at; null for either that is not
        /// known. The JDK is the one its Kotlin compile asks for, else its Java's; another in its place is said, with both.</summary>
        private (KotlinSdk? Sdk, string? Level) Sdk(Part part)
        {
            JvmKotlinSettings? kotlin = part.Settings;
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
            return sdks[home] = whole.Sdk(home, feature?.ToString(CultureInfo.InvariantCulture) ?? "unknown", IsLink);
        }

        /// <summary>Where a set's classes go; of a set of <see cref="JvmPlatforms"/> those of its Java too, which its own outputs may lack.</summary>
        private static IEnumerable<string> Outputs(Part part) => part.For is null ? part.Set.Outputs
            : part.Module.Compilations.Where(one => one.Language == "java" && one.Sets.Contains(part.Set.Key)).SelectMany(one => one.Outputs).Concat(part.Set.Outputs).Distinct(PathNames.Comparer);

        private KotlinModuleSettings? Settings(Part part)
        {
            if (part.Settings is not { } kotlin) return null;
            string of = part.Of;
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
            if (part.For is null && Word(kotlin.JvmTarget) is null) Said("the Java it is compiled for is not known");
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
            string[] outputs = [.. Outputs(part)];
            foreach (string classes in kotlin.JavaOutputs ?? [])
                if (Full(classes) is not { } full || !queries.OwnersOf(full).Any(parts.ContainsKey) && !outputs.Any(output => Full(output) is { } own && PathNames.Within(full, own)))
                    Said($"it is compiled with the classes in {(NameOf(classes) is { Length: > 0 } name ? name : "a folder with no name")}, which are no source set's");
            // One folder may be the set's of Java and of Kotlin both.
            HashSet<string> folders = new(part.Set.Roots.Where(root => root.Kind is JvmSourceKind.MainKotlin or JvmSourceKind.TestKotlin).Select(root => root.Path).Concat(kotlin.Generated ?? [])
                .Select(Full).OfType<string>(), PathNames.Comparer);
            string? api = Kept(kotlin.ApiVersion, "API version") ?? language;
            if (part.For is not { } to || part.IsAndroid)
                return new(part.Name, [.. part.Roots.Where(root => folders.Contains(root.Path)).Select(root => PathNames.Slashed(root.Path))],
                    part.Set.IsTest && !part.IsAndroid, part.IsAndroid ? Names(Used(part, part.Set.Kotlin!.Friends, "")) : Friends(part, kotlin, Said), new(api, language, target, options, plugins, optIns))
                {
                    Platforms = part.For?.Platforms, AdditionalArguments = Arguments(kotlin, Kept, Said, isNamed: true),
                };
            // All of a set's folders, as the server's own import of a multiplatform module has them.
            string[] refined = Names(Refined(part));
            return new(part.Name, [.. part.Roots.Select(root => PathNames.Slashed(root.Path))], part.Set.IsTest, Names(Used(part, part.Set.Kotlin!.Friends, "")),
                new(api, language, to.Letter == "J" ? target : null, options, plugins, optIns) { MultiPlatform = true, ModuleName = Kept(kotlin.ModuleName, "module name") })
            {
                Letter = to.Letter, Platforms = to.Platforms, DependsOnModuleNames = refined,
                SourceSetNames = part.Set.Kotlin.Compile is null ? [] : refined, Kind = part.Set.Kotlin.Compile is null ? "source_set_holder" : "compilation_and_source_set_holder",
                AdditionalArguments = Arguments(kotlin, Kept, Said, isNamed: false),
            };

            static string[] Names(List<Part> of) => [.. of.Select(one => one.Name)];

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
        /// <param name="isNamed">Whether the module's name is one of them, or is told beside them.</param>
        private static string? Arguments(JvmKotlinSettings kotlin, Func<string?, string, string?> kept, Action<string> said, bool isNamed)
        {
            List<List<string>> groups = [];
            if (kotlin.Progressive == true) groups.Add(["-progressive"]);
            if (kotlin.AllWarningsAsErrors == true) groups.Add(["-Werror"]);
            if (isNamed && kept(kotlin.ModuleName, "module name") is { } module) groups.Add(["-module-name", module]);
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

        private static string RootType(JvmSourceKind kind, bool isTest, bool isJvm) => (isJvm ? "java-" : "kotlin-") + kind switch
        {
            JvmSourceKind.MainResources => "resource",
            JvmSourceKind.TestResources => "test-resource",
            _ => isTest ? "test" : "source",
        };
    }
}
