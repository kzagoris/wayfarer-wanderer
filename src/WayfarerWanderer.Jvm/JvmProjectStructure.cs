using System.Text.RegularExpressions;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>What kind of problem stands in a project's way, and so what can fix it.</summary>
public enum ProjectProblemKind
{
    /// <summary>A module or the project asks for a JDK no JDK on this machine meets.</summary>
    MissingJdk,

    /// <summary>A library an IntelliJ module lists has no file on disk.</summary>
    MissingLibrary,

    /// <summary>A path variable a library's or module's URL names is not set.</summary>
    PathVariable,

    /// <summary>Something the import could not evaluate.</summary>
    Import,
}

/// <summary>One problem of a project's structure, typed: what is wrong, in which module, and what a fix needs (the JDK
/// asked for, the path variable, the library).</summary>
public sealed record ProjectProblem(
    ProjectProblemKind Kind,
    string Message,
    string? Module = null,
    string? PathVariable = null,
    JdkRequirement? Requirement = null,
    string? Library = null);

/// <summary>A dependency Project Structure lists of a module's main set.</summary>
/// <param name="Name">The library's coordinates, or what the build calls the source set it is, else its file's name.</param>
/// <param name="IsModule">Whether it is of the project's own: a source set it is known to be, or one that cannot be told.</param>
/// <param name="Runtime">Whether it is there only as the program runs.</param>
/// <param name="Unresolved">Why it is not known which source set it is, or has no file; null where it is known, and for a library.</param>
public sealed record ProjectDependency(string Name, bool IsModule, bool Runtime, string? Unresolved = null);

/// <summary>A dependency addition planned for a project: the IntelliJ library and module entries to write, or the Maven
/// or Gradle build file whose text is edited.</summary>
public sealed record DependencyAddition(
    BuildDependencyEdits.Coordinates Coordinates,
    JvmBuildSystem BuildSystem,
    string Scope,
    IReadOnlyList<JvmModule> Modules,
    string File,
    bool KotlinDsl,
    bool Transitive,
    bool Sources,
    bool Javadoc);

/// <summary>
/// A project's structure, deep: what an IntelliJ project's own files or a Maven or Gradle build hold (the project JDK,
/// language level and output, a module's order entries and source folders, the project's libraries), the typed problems
/// that stand in its way, the project-JDK writes, and the plans that add a dependency to each build system. The Avalonia
/// dialog and the headless MCP tools both read and change the project through this; neither parses the files itself.
/// </summary>
public static class JvmProjectStructure
{
    private static readonly Regex UnsetVariable = new(@"path variable ([A-Za-z0-9_.-]+) is not set", RegexOptions.CultureInvariant);

    /// <summary>Whether the project is an IntelliJ IDEA one: its snapshot says so, or (not imported yet) it has a
    /// <c>.idea</c> folder.</summary>
    public static bool IsIdea(string root, WorkspaceSnapshot? snapshot) =>
        snapshot?.BuildSystem == JvmBuildSystem.Idea || (snapshot is null && Directory.Exists(Path.Combine(root, ".idea")));

    /// <summary>The files and folders an edit of an IntelliJ project writes in: its settings, its libraries and its modules' files. None for a project of another build system.</summary>
    public static IReadOnlyList<string> IdeaFiles(WorkspaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        string settings = Path.Combine(snapshot.Root, ".idea");
        return snapshot.BuildSystem != JvmBuildSystem.Idea ? [] : [settings, Path.Combine(settings, "misc.xml"), Path.Combine(settings, "libraries"), .. snapshot.Modules.Select(ImlOf)];
    }

    /// <summary>The module file an IntelliJ module is kept in.</summary>
    public static string ImlOf(JvmModule module) => Path.Combine(module.Root, module.Name + ".iml");

    /// <summary>A library root as the Libraries page names it: the jar's or folder's own name, as IntelliJ lists them,
    /// not its whole URL (<c>jar://$PROJECT_DIR$/lib/sqlite-jdbc.jar!/</c> is <c>sqlite-jdbc.jar</c>).</summary>
    public static string RootName(string url)
    {
        string path = url.EndsWith("!/", StringComparison.Ordinal) ? url[..^2] : url;
        return Path.GetFileName(path.TrimEnd('/')) is { Length: > 0 } name ? name : url;
    }

    /// <summary>The name a JDK chosen by name is kept under: a found one is kept first, as choosing it in a box keeps it.</summary>
    public static string KeptName(string name, JdkEnvironment? environment = null)
    {
        JdkEnvironment jdks = environment ?? JdkEnvironment.Current;
        return jdks.Named(name) is { Origin: JdkOrigin.Detected } found ? jdks.Registry.Add(found.Home).Name : name;
    }

    /// <summary>A module's order entries as its <c>.iml</c> lists them.</summary>
    public static IReadOnlyList<IdeaOrderEntry> OrderEntries(string iml) => IdeaProjectWriter.OrderEntries(iml);

    /// <summary>The project's JDK by name: an IntelliJ project's <c>project-jdk-name</c>; for another, this machine's
    /// choice, else the requirement's name, else the name of the JDK it resolved to.</summary>
    public static string? ProjectJdkName(string root, WorkspaceSnapshot? snapshot, JdkEnvironment? environment = null)
    {
        if (IsIdea(root, snapshot))
        {
            return IdeaProjectWriter.Settings(root).JdkName;
        }
        JdkEnvironment jdks = environment ?? JdkEnvironment.Current;
        return jdks.Choices.Chosen(root) ?? jdks.ProjectRequirement(root)?.Name ?? jdks.ResolveProject(root)?.Name;
    }

    /// <summary>The language level: an IntelliJ project's own setting, else the one that all its modules compile for; null where they differ
    /// (<see cref="MixedLevels(WorkspaceSnapshot?)"/>) or none is known.</summary>
    public static int? LanguageLevel(string root, WorkspaceSnapshot? snapshot) =>
        (IsIdea(root, snapshot) ? IdeaProjectWriter.Settings(root).LanguageLevel : null) ?? LanguageLevel(snapshot);

    /// <summary>The language level of the project: the one that every compilation of Java in every module is known to have; null where they differ, where
    /// one is not known, and where there is none.</summary>
    public static int? LanguageLevel(WorkspaceSnapshot? snapshot) =>
        Leveled(snapshot).SelectMany(module => Levels(module)).Select(one => one.Level).Distinct().Take(2).ToArray() is [int one] ? one : null;

    /// <summary>The modules that compile Java, whose levels a project's are; every one where none says what it compiles, as a model made by hand may not.</summary>
    private static IReadOnlyList<JvmModule> Leveled(WorkspaceSnapshot? snapshot)
    {
        JvmModule[] all = [.. (snapshot?.Modules ?? []).Where(module => !module.Failed)], compiled = [.. all.Where(module => module.Compilations.Any(one => one.Language == "java"))];
        return compiled.Length > 0 || all.Any(module => module.Compilations.Count > 0) ? compiled : [.. all.Where(module => module.CompileToolchain.LanguageVersion is not null)];
    }

    /// <summary>The level a module's main Java is compiled for; null where that is not known. Of a module that compiles no Java, the one its build names.</summary>
    public static int? LanguageLevel(JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        JvmCompilationKey? main = JvmTarget.SetOf(module, "main")?.Compile;
        return module.Compilations.FirstOrDefault(one => one.Key == main) is { } own ? LevelOf(module, own)
            : module.Compilations.Any(one => one.Language == "java") ? null : module.CompileToolchain.LanguageVersion;
    }

    /// <summary>The level a compilation is known to have: the one it is given, else, where the model has its settings and none of them is a level, its JDK's.</summary>
    private static int? LevelOf(JvmModule module, JvmCompilation compilation) => compilation.Options?.Level
        ?? (AsItsJdk(compilation) ? (compilation.Jdk ?? module.CompileToolchain).LanguageVersion ?? module.CompileToolchain.LanguageVersion : null);

    /// <summary>Whether the model says that a compilation was given no level, so that its JDK's is its own.</summary>
    private static bool AsItsJdk(JvmCompilation compilation) => compilation is { Options.Level: null, Unknown: null } && compilation.Options is not null;

    /// <summary>The most modules or compilations whose levels are named, and the most characters of the words for them.</summary>
    private const int MostLevels = 4, LongestWords = 300;

    /// <summary>The levels of a module whose compilations of Java are not all known to be of one, main's first, the first few of them:
    /// <c>Mixed: main 17, test 21</c>, or <c>17; unknown in test</c> where those that are known agree. Null where all are of one, and for a module that
    /// compiles no Java.</summary>
    public static string? MixedLevels(JvmModule module)
    {
        (string Name, int? Level)[] levels = Levels(module);
        return levels.Length > 0 && levels.All(one => one.Level is null) && module.Compilations.Where(one => one.Language == "java").All(AsItsJdk) ? "As the JDK says"
            : Words(levels.Select(one => one.Level), levels.Select(one => $"{Named(one.Name)} {Number(one.Level)}"), levels.Where(one => one.Level is null).Select(one => one.Name));
    }

    /// <summary>The levels of a project whose modules, or the compilations of one, are not all known to be of one, the first few of them:
    /// <c>Mixed: app 17, core (main 17, test 21) and 2 more</c>, or <c>17; unknown in app and core (test)</c>. Null where all are of one, and where nothing
    /// compiles Java.</summary>
    public static string? MixedLevels(WorkspaceSnapshot? snapshot)
    {
        List<(string Name, (string Name, int? Level)[] Levels)> modules = [.. Leveled(snapshot).Select(module =>
            (snapshot!.Modules.Count(other => other.Name == module.Name) > 1 ? module.Id : module.Name, Levels(module)))];
        static string Of((string Name, int? Level)[] levels) => levels.Select(one => one.Level).Distinct().Count() == 1 ? Number(levels[0].Level)
            : $"({JvmFileOwners.Several([.. levels.Select(one => $"{Named(one.Name)} {Number(one.Level)}")], MostLevels)})";
        static string Unknown((string Name, int? Level)[] levels) => levels.All(one => one.Level is null) ? string.Empty
            : $" ({JvmFileOwners.Several([.. levels.Where(one => one.Level is null).Select(one => Named(one.Name))], MostLevels)})";
        return Words(modules.SelectMany(module => module.Levels.Select(one => one.Level)), modules.Select(module => $"{Named(module.Name)} {Of(module.Levels)}"),
            modules.Where(module => module.Levels.Any(one => one.Level is null)).Select(module => Named(module.Name) + Unknown(module.Levels)));
    }

    /// <summary>The words for levels that are not all known to be one: each, or the one that is known and what has none known; null where they are one.</summary>
    private static string? Words(IEnumerable<int?> levels, IEnumerable<string> each, IEnumerable<string> unknown)
    {
        int?[] distinct = [.. levels.Distinct()];
        int[] known = [.. distinct.OfType<int>()];
        return distinct.Length < 2 ? distinct is [null] ? "Unknown" : null
            : JvmFileOwners.Short(known.Length > 1 ? $"Mixed: {JvmFileOwners.Several([.. each], MostLevels)}" : $"{Number(known[0])}; unknown in {JvmFileOwners.Several([.. unknown], MostLevels)}", LongestWords);
    }

    private static string Named(string name) => JvmFileOwners.Short(name, 40);

    private static string Number(int? level) => level?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";

    /// <summary>The compilations of a module's Java with the level each is known to have, main's first, then those that are no test's: by the name of the
    /// set it is the own compile of, else by its own. A module that says nothing of what it compiles is one of the level its build names.</summary>
    private static (string Name, int? Level)[] Levels(JvmModule module)
    {
        JvmCompilationKey? main = JvmTarget.SetOf(module, "main")?.Compile;
        return module.Compilations.Count == 0 && module.CompileToolchain.LanguageVersion is { } named ? [("main", named)]
            : [.. module.Compilations.Where(one => one.Language == "java").OrderBy(one => one.Key == main ? 0 : one.IsTest ? 2 : 1).ThenBy(one => one.Key.Name, StringComparer.Ordinal)
                .Select(one => (module.SourceSets.FirstOrDefault(set => set.Compile == one.Key)?.Name ?? one.Key.Name, LevelOf(module, one)))];
    }

    /// <summary>The level of a module in words, for one to read: main's, each compilation's where they differ or one is not known, and unknown where nothing says it.</summary>
    public static string LevelWords(JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return MixedLevels(module) ?? (LanguageLevel(module) is { } level ? Number(level) : "Unknown");
    }

    /// <summary>Where the level of a module's main Java is known from, in words; null where the model does not know it.</summary>
    public static string? LevelOrigin(JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return JvmTarget.SetOf(module, "main")?.Compiler is not { Level: not null } compiler ? null : compiler.OriginOf(JvmOption.Level).Origin switch
        {
            JvmOptionOrigin.Declared => "Declared in the build file.",
            JvmOptionOrigin.Effective => "As the build tool evaluates it.",
            JvmOptionOrigin.Inferred => "Inferred: the build names none.",
            _ => null,
        };
    }

    /// <summary>What a module's main set is compiled with, then what only its program runs with, in the build's order: whether an entry is of the
    /// project's own is asked of the model, not of how it is called.</summary>
    public static IReadOnlyList<ProjectDependency> Dependencies(JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        if (JvmTarget.SetOf(module, "main") is not { } main) return [];
        static ProjectDependency Of(JvmClasspathEntry entry, bool runtime) =>
            new(entry.Coordinates ?? entry.ModuleRef ?? Path.GetFileName(entry.Path), entry.Target is not null || entry.Unresolved is not null, runtime, entry.Target is null ? Why(entry.Unresolved) : null);
        static string? Why(string? unresolved) => unresolved is null ? null : JvmFileOwners.Short(unresolved, 200);
        HashSet<string> compiled = new(main.CompileClasspath.Select(entry => entry.Path), PathNames.Comparer);
        return
        [
            .. main.CompileClasspath.Select(entry => Of(entry, false)),
            .. main.Unresolved.Where(entry => entry.Scope == "compile").Select(entry => new ProjectDependency(entry.Coordinates ?? "unknown", true, false, Why(entry.Why))),
            .. main.RuntimeClasspath.Where(entry => !compiled.Contains(entry.Path) && entry.Target != main.Key).Select(entry => Of(entry, true)),
            .. main.Unresolved.Where(entry => entry.Scope != "compile" && !main.Unresolved.Any(one => one.Scope == "compile" && one.Coordinates == entry.Coordinates && one.Why == entry.Why))
                .Select(entry => new ProjectDependency(entry.Coordinates ?? "unknown", true, true, Why(entry.Why))),
        ];
    }

    /// <summary>The folder an IntelliJ project compiles into, as its settings or snapshot hold it; null for another build.</summary>
    public static string? OutputRoot(string root, WorkspaceSnapshot? snapshot) =>
        IsIdea(root, snapshot) ? IdeaProjectWriter.Settings(root).Output ?? snapshot?.OutputRoot ?? Path.Combine(root, "out") : null;

    /// <summary>Chooses the project's JDK: written into an IntelliJ project's misc.xml (with the language level when
    /// given), else kept as this machine's choice for the project.</summary>
    public static void ChooseProjectJdk(string root, bool isIdea, string name, int? languageLevel = null, JdkEnvironment? environment = null)
    {
        JdkEnvironment jdks = environment ?? JdkEnvironment.Current;
        name = KeptName(name, jdks);
        if (isIdea)
        {
            IdeaProjectWriter.SetProjectJdk(root, name, languageLevel);
            return;
        }
        if (languageLevel is not null)
        {
            throw new ArgumentException("A language level is only written for an IntelliJ project; edit pom.xml or build.gradle for Maven/Gradle", nameof(languageLevel));
        }
        jdks.Choices.Choose(root, name);
    }

    /// <summary>Writes an IntelliJ project's language level beside its JDK.</summary>
    public static void SetLanguageLevel(string root, string jdkName, int level) => IdeaProjectWriter.SetProjectJdk(root, jdkName, level);

    /// <summary>What stands in a module's way: its data an earlier import's (<see cref="WorkspaceSnapshot.Retained"/>), its JDK missing, its libraries
    /// absent, what its import said (a path variable it could not resolve kept as such).</summary>
    public static IReadOnlyList<ProjectProblem> ModuleProblems(JvmModule module, WorkspaceSnapshot? snapshot = null)
    {
        List<ProjectProblem> found = [.. OlderProblem(module, snapshot)];
        if (module.CompileToolchain.Missing)
        {
            found.Add(new ProjectProblem(ProjectProblemKind.MissingJdk, $"Its JDK is missing: {module.CompileToolchain.Requirement!.Describe()}",
                module.Name, Requirement: module.CompileToolchain.Requirement));
        }
        found.AddRange(LibraryProblems(module));
        found.AddRange(ImportProblems(module));
        return found;
    }

    /// <summary>What stands in the project's way: missing JDKs, absent libraries and module problems, typed.</summary>
    public static IReadOnlyList<ProjectProblem> Problems(WorkspaceSnapshot? snapshot, JdkEnvironment? environment = null)
    {
        JdkEnvironment jdks = environment ?? JdkEnvironment.Current;
        List<ProjectProblem> found = [];
        foreach (MissingJdk missing in jdks.Missing(snapshot))
        {
            string message = jdks.SayMissing([missing]).Replace(" No installed JDK matches.", " (none installed)", StringComparison.Ordinal);
            found.Add(new ProjectProblem(ProjectProblemKind.MissingJdk, message, missing.Module, Requirement: missing.Requirement));
        }
        foreach (JvmModule module in snapshot?.Modules ?? [])
        {
            found.AddRange(OlderProblem(module, snapshot));
            found.AddRange(LibraryProblems(module));
            found.AddRange(ImportProblems(module));
        }
        return found;
    }

    /// <summary>A problem in words, naming its module where it is one module's.</summary>
    public static string Describe(ProjectProblem problem) =>
        problem.Module is { Length: > 0 } module ? $"Module '{module}': {problem.Message}" : problem.Message;

    private static IEnumerable<ProjectProblem> OlderProblem(JvmModule module, WorkspaceSnapshot? snapshot) =>
        snapshot?.Retained.Contains(module.Key) == true ? [new ProjectProblem(ProjectProblemKind.Import, "What is shown of it is of an earlier import, as it could not be read now", module.Name)] : [];

    private static IEnumerable<ProjectProblem> LibraryProblems(JvmModule module) =>
        module.AbsentLibraries.Select(library => new ProjectProblem(ProjectProblemKind.MissingLibrary, $"Library {library} is missing", module.Name, Library: library));

    private static IEnumerable<ProjectProblem> ImportProblems(JvmModule module)
    {
        if (module.Problem is not { Length: > 0 } said)
        {
            yield break;
        }
        foreach (string part in said.Split("; "))
        {
            Match unset = UnsetVariable.Match(part);
            yield return unset.Success
                ? new ProjectProblem(ProjectProblemKind.PathVariable, part, module.Name, PathVariable: unset.Groups[1].Value)
                : new ProjectProblem(ProjectProblemKind.Import, part, module.Name);
        }
    }

    /// <summary>The modules a change targets: every one when <paramref name="module"/> is absent and
    /// <paramref name="allWhenNull"/>, else the one it names (the only one, or the root module, when it names none).</summary>
    public static IReadOnlyList<JvmModule> TargetModules(WorkspaceSnapshot snapshot, string? module, bool allWhenNull)
    {
        if (snapshot.Modules.Count == 0)
        {
            throw new InvalidOperationException("The project has no modules");
        }
        if (string.IsNullOrWhiteSpace(module))
        {
            if (allWhenNull)
            {
                return [.. snapshot.Modules];
            }
            if (snapshot.Modules.Count == 1)
            {
                return [snapshot.Modules[0]];
            }
            JvmModule? rootModule = snapshot.Modules.FirstOrDefault(m => PathNames.Same(m.Root, snapshot.Root));
            return rootModule is not null
                ? [rootModule]
                : throw new ArgumentException($"The project has {snapshot.Modules.Count} modules ({string.Join(", ", snapshot.Modules.Select(m => m.Name))}): specify module", nameof(module));
        }
        IReadOnlyList<JvmModule> called = snapshot.Called(module);
        return called.Count == 1 ? called
            : called.Count > 1 ? throw new ArgumentException($"Which module '{module}' is cannot be told.{snapshot.Meant(module)}", nameof(module))
            : throw new ArgumentException($"No module named '{module}'; modules are: {string.Join(", ", snapshot.Modules.Select(m => m.Name))}", nameof(module));
    }

    /// <summary>An IntelliJ scope by name (<c>COMPILE</c> where none is given), refused when it is not one.</summary>
    public static string NormalizeScope(string? scope)
    {
        string value = string.IsNullOrWhiteSpace(scope) ? "COMPILE" : scope.Trim().ToUpperInvariant();
        return IdeaProjectWriter.Scopes.Contains(value)
            ? value
            : throw new ArgumentException($"scope '{scope}' is none of {string.Join(", ", IdeaProjectWriter.Scopes)}", nameof(scope));
    }

    /// <summary>Plans adding <paramref name="coordinates"/> to the project: the IntelliJ library and modules it goes to,
    /// or the Maven or Gradle build file whose text is edited, with the scope each build writes. It reads no file of the
    /// project's <c>.idea</c>: the caller checks where those lead before anything is read or written there.</summary>
    public static DependencyAddition PlanDependencyAddition(WorkspaceSnapshot snapshot, string coordinates, string? module,
        string? scope, bool transitive, bool sources, bool javadoc)
    {
        BuildDependencyEdits.Coordinates coords = BuildDependencyEdits.ParseCoordinates(coordinates);
        if (snapshot.BuildSystem == JvmBuildSystem.Idea)
        {
            return new DependencyAddition(coords, JvmBuildSystem.Idea, NormalizeScope(scope), TargetModules(snapshot, module, allWhenNull: true),
                string.Empty, false, transitive, sources, javadoc);
        }
        if (snapshot.BuildSystem == JvmBuildSystem.Maven)
        {
            JvmModule target = TargetModules(snapshot, module, allWhenNull: false)[0];
            return new DependencyAddition(coords, JvmBuildSystem.Maven, BuildDependencyEdits.MavenScope(scope) ?? "compile", [target],
                Path.Combine(target.Root, "pom.xml"), false, transitive, sources, javadoc);
        }
        if (snapshot.BuildSystem == JvmBuildSystem.Gradle)
        {
            JvmModule target = TargetModules(snapshot, module, allWhenNull: false)[0];
            bool kotlinDsl = File.Exists(Path.Combine(target.Root, "build.gradle.kts"));
            string file = Path.Combine(target.Root, kotlinDsl ? "build.gradle.kts" : "build.gradle");
            return new DependencyAddition(coords, JvmBuildSystem.Gradle, BuildDependencyEdits.GradleConfiguration(scope), [target], file,
                kotlinDsl, transitive, sources, javadoc);
        }
        throw new InvalidOperationException($"Unsupported build system '{snapshot.BuildSystem}'");
    }

    /// <summary>A Maven or Gradle build file's text with the planned dependency added.</summary>
    public static string ApplyToBuildFile(DependencyAddition addition, string before) => addition.BuildSystem switch
    {
        JvmBuildSystem.Maven => BuildDependencyEdits.AddToPom(before, addition.Coordinates, addition.Scope, addition.Transitive),
        JvmBuildSystem.Gradle => BuildDependencyEdits.AddToGradle(before, addition.KotlinDsl, addition.Coordinates, addition.Scope, addition.Transitive),
        _ => throw new InvalidOperationException($"{addition.BuildSystem} has no build file to edit"),
    };

    /// <summary>Writes an IntelliJ addition: the project library, as the addition asks for it (transitive, sources,
    /// javadoc), and a dependency entry for it in each of <paramref name="imls"/>, the planned modules' <c>.iml</c> files as
    /// the caller resolved and checked them. A library already holding the coordinates is reused when it takes what the
    /// addition asks for; one that differs is refused before any module changes, so nothing is silently dropped.</summary>
    /// <param name="root">The project's folder.</param>
    /// <param name="addition">What is added.</param>
    /// <param name="imls">The planned modules' files.</param>
    /// <param name="libraries">The project's libraries, of the files the caller read and may change; every one where null.</param>
    public static IdeaProjectLibrary ApplyToIdea(string root, DependencyAddition addition, IReadOnlyList<string> imls, IReadOnlyList<IdeaProjectLibrary>? libraries = null)
    {
        if (imls.Count != addition.Modules.Count)
        {
            throw new ArgumentException($"{Plural.Of(addition.Modules.Count, "module")} planned, {imls.Count} .iml files given", nameof(imls));
        }
        IdeaProjectLibrary library = FindOrAddMavenLibrary(root, addition.Coordinates.Full, addition.Transitive, addition.Sources, addition.Javadoc, libraries);
        foreach (string iml in imls)
        {
            IdeaProjectWriter.AddDependency(iml, library.Name, addition.Scope);
        }
        return library;
    }

    private static IdeaProjectLibrary FindOrAddMavenLibrary(string root, string coordinates, bool transitive, bool sources, bool javadoc,
        IReadOnlyList<IdeaProjectLibrary>? libraries = null) =>
        (libraries ?? IdeaProjectWriter.Libraries(root)).FirstOrDefault(existing => existing.MavenId == coordinates) is { } existing
            ? Reusable(existing, coordinates, transitive, sources, javadoc)
            : IdeaProjectWriter.AddMavenLibrary(root, coordinates, transitive, sources, javadoc, libraries);

    /// <summary>An existing library for coordinates, refused where its transitivity differs from the one asked for or it
    /// lacks the sources or javadoc asked for.</summary>
    private static IdeaProjectLibrary Reusable(IdeaProjectLibrary existing, string coordinates, bool wantTransitive, bool wantSources, bool wantJavadoc)
    {
        (bool transitive, bool sources, bool javadoc) = IdeaProjectWriter.MavenLibraryOptions(existing);
        List<string> differences = [];
        if (transitive != wantTransitive)
        {
            differences.Add(transitive ? "takes its transitive dependencies" : "leaves out its transitive dependencies");
        }
        if (wantSources && !sources)
        {
            differences.Add("has no sources");
        }
        if (wantJavadoc && !javadoc)
        {
            differences.Add("has no javadoc");
        }
        return differences.Count == 0
            ? existing
            : throw new InvalidOperationException($"The project's library {existing.Name} already holds {coordinates} but {string.Join(" and ", differences)}: " +
                "change it in Project Structure, or add the library with the options it has");
    }

    /// <summary>Adds a Maven library to the project (reusing one that holds the coordinates and matches its options) and to
    /// a module's dependencies.</summary>
    public static IdeaProjectLibrary AddMavenLibrary(string root, string iml, string coordinates, string? scope, bool transitive,
        bool sources = false, bool javadoc = false)
    {
        BuildDependencyEdits.Coordinates coords = BuildDependencyEdits.ParseCoordinates(coordinates);
        string scopeName = NormalizeScope(scope);
        IdeaProjectLibrary library = FindOrAddMavenLibrary(root, coords.Full, transitive, sources, javadoc);
        IdeaProjectWriter.AddDependency(iml, library.Name, scopeName);
        return library;
    }

    /// <summary>Adds a library of jars and folders to the project and to a module's dependencies.</summary>
    public static IdeaProjectLibrary AddJarsLibrary(string root, string iml, string name, IReadOnlyList<string> paths, string? scope)
    {
        string scopeName = NormalizeScope(scope);
        IdeaProjectLibrary library = IdeaProjectWriter.AddJarsLibrary(root, name, paths);
        IdeaProjectWriter.AddDependency(iml, library.Name, scopeName);
        return library;
    }
}
