using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace WayfarerWanderer.Jvm;

/// <summary>How one language server is configured: the options its <c>initialize</c> request carries
/// (<see cref="Init"/>) and the value of each <c>workspace/configuration</c> item it asks for
/// (<see cref="Section"/>). One class serves both servers, so the Java settings envelope is assembled once and the
/// Kotlin server is never sent the Java settings it cannot read: it is given only its own
/// <c>jetbrains.kotlin</c> section. The formatter profile's cache folder is a constructor argument, so tests write
/// it where they may.</summary>
public sealed class JvmLanguageConfiguration
{
    /// <summary>The section the Kotlin server reads its settings from.</summary>
    public const string KotlinSection = "jetbrains.kotlin";

    private const string FormatterResource = "Formatter/intellij-java.xml";
    private const string FormatterProfile = "Wayfarer IntelliJ IDEA";

    /// <summary>JDT LS's inlay hints, part of every settings document sent it, so each says all it is to have
    /// (JDT LS 1.63 keeps what it had of a setting a document leaves out): parameter names before literal arguments, its own default,
    /// and the types of <c>var</c> names and lambda parameters, which it leaves off unless asked. Both kinds are always
    /// asked for; the editor draws those Settings show. Its signature help is turned on with them, off by default: a
    /// parameter name hint's hover card is the signature of the call at its argument.</summary>
    private static readonly object InlayHints = new
    {
        parameterNames = new { enabled = "literals" },
        variableTypes = new { enabled = true },
        parameterTypes = new { enabled = true },
    };

    private static readonly object SignatureHelp = new { enabled = true };

    /// <summary>The Kotlin server's inlay hints, built once: parameter names, and the types of names that do not write
    /// them. The hints that say neither a parameter nor a type stay off.</summary>
    private static readonly Lazy<Dictionary<string, object>> Kotlin = new(BuildKotlin);

    private readonly WorkspaceSnapshot? snapshot;
    private readonly string language;
    private readonly JdkEnvironment? environment;
    private readonly JavaFormatterSelection choice;
    private readonly string formatterCache;
    private readonly Lock formatterGate = new();
    private (object? Stamp, string? Url, string? Profile, string? FellBack)? resolvedFormatter;

    /// <param name="formatterChoice">The Java formatter choice this configuration is for, passed explicitly by
    /// whoever owns it (the window's Settings, for its client): IntelliJ IDEA's style where none is given, as a
    /// configuration nobody owns one for (a JDK table's settings) is given.</param>
    public JvmLanguageConfiguration(WorkspaceSnapshot? snapshot, string language, string? formatterCache = null, JdkEnvironment? environment = null,
        JavaFormatterSelection? formatterChoice = null)
    {
        this.snapshot = snapshot;
        this.language = language;
        this.environment = environment;
        choice = formatterChoice ?? new(JavaFormatterChoice.IntelliJ, null, null);
        this.formatterCache = formatterCache ?? DefaultFormatterCache;
    }

    /// <summary>What the formatter file choice reads, cheaply enough to ask before every reformat: its path, whether
    /// it exists, and its write time and length where it does (a relative path against the project, as the server
    /// resolves it); null for a choice with no file, whose answer cannot change.</summary>
    private object? FormatterStamp()
    {
        if (choice.Choice != JavaFormatterChoice.File || string.IsNullOrWhiteSpace(choice.File))
        {
            return null;
        }
        string full = JavaFormatterFiles.FullPath(choice.File!.Trim(), snapshot?.Root);
        try
        {
            FileInfo info = new(full);
            return info.Exists ? (full, info.LastWriteTimeUtc.Ticks, info.Length) : (full, -1L, -1L);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return (full, -2L, -2L);
        }
    }

    /// <summary>The formatter answers for the choice, re-read only where its file changed since they were resolved
    /// (gone, returned or rewritten): its URL answers the server's formatter requests, <c>FellBack</c> why a file
    /// choice stands in IntelliJ IDEA's style instead.</summary>
    internal (string? Url, string? Profile, string? FellBack) FormatterNow()
    {
        object? stamp = FormatterStamp();
        lock (formatterGate)
        {
            if (resolvedFormatter is { } known && Equals(known.Stamp, stamp))
            {
                return (known.Url, known.Profile, known.FellBack);
            }
            (string? Url, string? Profile, string? FellBack) answer = ResolveFormatter(choice, formatterCache);
            resolvedFormatter = (stamp, answer.Url, answer.Profile, answer.FellBack);
            return answer;
        }
    }

    /// <summary>Why the formatter choice this configuration was given fell back to IntelliJ IDEA's style (its
    /// file gone or unreadable, its profile unsettled); null where it did not fall back.</summary>
    internal string? FormatterFellBack => FormatterNow().FellBack;

    /// <summary>The formatter answers for a choice: IntelliJ's profile as Wayfarer writes it under the cache;
    /// Eclipse's built-in one as no file and no profile at all, which is how the server reads its own default;
    /// a picked file as its own address and its profile, falling back to IntelliJ's where the file cannot be
    /// read, saying why in the third.</summary>
    private (string? Url, string? Profile, string? FellBack) ResolveFormatter(JavaFormatterSelection choice, string cache)
    {
        switch (choice.Choice)
        {
            case JavaFormatterChoice.Eclipse:
                return (null, null, null);
            case JavaFormatterChoice.File:
                if (JavaFormatterFiles.TryResolveProfile(choice.File, choice.Profile, snapshot?.Root, out string? profile, out string why))
                {
                    return (new Uri(JavaFormatterFiles.FullPath(choice.File!.Trim(), snapshot?.Root)).AbsoluteUri, profile, null);
                }
                string? fallback = WriteFormatter(cache);
                return (fallback, fallback is null ? null : FormatterProfile, why);
            default:
                string? written = WriteFormatter(cache);
                return (written, written is null ? null : FormatterProfile, null);
        }
    }

    /// <summary>The folder the formatter profile is written under when none is given.</summary>
    private static string DefaultFormatterCache =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wayfarer", "formatter");

    /// <summary>Whether the project has build files a settings change is pushed to (a Maven or Gradle project, not an
    /// IntelliJ one, whose project settings are pushed instead).</summary>
    internal bool ImportsBuildFiles => snapshot is { BuildSystem: JvmBuildSystem.Maven or JvmBuildSystem.Gradle };

    /// <summary>The initialization options: Wayfarer's Kotlin class bundle, and, for Java, the settings document the
    /// server reads at startup. The Kotlin server reads its settings only through <see cref="Section"/>.</summary>
    public object Init(string[] bundles) => language == "kotlin"
        ? new { bundles }
        // Wayfarer's extension makes the projects. Left to itself the server imports what it finds, and should the extension
        // not load that is a repository's own .project: it would be rewritten, and compiled into the folder it names.
        : JvmLanguageClient.OwnImport ? new { bundles, settings = Document(), extendedClientCapabilities = new { skipProjectConfiguration = true } }
        : new { bundles, settings = Document() };

    /// <summary>The settings document as <c>workspace/didChangeConfiguration</c> carries it.
    /// <paramref name="jdks"/> is the JDK table to read (the environment's by default), which tests name.</summary>
    internal object Document(IReadOnlyList<Jdk>? jdks = null) => new { java = Java(jdks) };

    /// <summary>The value of a <c>workspace/configuration</c> item, or null where the server asks for what it is not
    /// given. The Kotlin server is answered only for its own section; the Java server for the project's and JDT LS's.
    /// <paramref name="jdks"/> is the JDK table to read (the registry's by default), which tests name.</summary>
    public object? Section(string? section, IReadOnlyList<Jdk>? jdks = null) =>
        language == "kotlin"
            ? section == KotlinSection ? Kotlin.Value : null
            : Jdt(section, jdks);

    private object? Jdt(string? section, IReadOnlyList<Jdk>? jdks) => section switch
    {
        "java.import.gradle.enabled" or "java.import.maven.enabled" when JvmLanguageClient.OwnImport => false,
        _ when JvmLanguageClient.OwnImport && section is { } asked
            && (asked.StartsWith("java.import.", StringComparison.Ordinal) || asked.StartsWith("java.project.", StringComparison.Ordinal)
                || asked == "java.configuration.runtimes") => null,
        "java.import.gradle.enabled" => ImportsWith(JvmBuildSystem.Gradle),
        "java.import.maven.enabled" => ImportsWith(JvmBuildSystem.Maven),
        "java.import.gradle.java.home" => GradleJavaHome(),
        "java.import.gradle.arguments" => GradleArguments(jdks ?? (environment ?? JdkEnvironment.Current).All()),
        "java.configuration.runtimes" => snapshot?.BuildSystem switch
        {
            JvmBuildSystem.Idea => IdeaRuntimes(),
            not null => BuildRuntimes(jdks ?? (environment ?? JdkEnvironment.Current).All()),
            _ => null,
        },
        "java.project.sourcePaths" => snapshot is { BuildSystem: JvmBuildSystem.Idea } ? SourcePaths() : null,
        "java.project.outputPath" => snapshot is { BuildSystem: JvmBuildSystem.Idea } ? OwnOutput : null,
        "java.project.referencedLibraries" => snapshot is { BuildSystem: JvmBuildSystem.Idea } ? ReferencedLibraries() : null,
        "java.inlayHints.parameterNames.enabled" => "literals",
        "java.inlayHints.variableTypes.enabled" or "java.inlayHints.parameterTypes.enabled" or "java.signatureHelp.enabled" => true,
        "java.format.enabled" => true,
        "java.format.settings.url" => FormatterNow().Url,
        "java.format.settings.profile" => FormatterNow().Profile,
        _ => null,
    };

    /// <summary>The <c>java</c> settings: the project's own subtree (an IntelliJ module's roots and libraries, or the
    /// Maven or Gradle import and JDK table), then the envelope every Java settings document shares.</summary>
    private object Java(IReadOnlyList<Jdk>? jdks)
    {
        Dictionary<string, object?> java = [];
        if (JvmLanguageClient.OwnImport)
            java["import"] = new { gradle = new { enabled = false }, maven = new { enabled = false } };
        else switch (snapshot)
        {
            case { BuildSystem: JvmBuildSystem.Idea }:
                java["project"] = new
                {
                    sourcePaths = SourcePaths(),
                    outputPath = OwnOutput,
                    referencedLibraries = ReferencedLibraries(),
                };
                java["configuration"] = new { runtimes = IdeaRuntimes() };
                break;
            case { }:
                IReadOnlyList<Jdk> table = jdks ?? (environment ?? JdkEnvironment.Current).All();
                java["import"] = new
                {
                    gradle = new { enabled = ImportsWith(JvmBuildSystem.Gradle), java = new { home = GradleJavaHome() }, arguments = GradleArguments(table) },
                    maven = new { enabled = ImportsWith(JvmBuildSystem.Maven) },
                };
                java["configuration"] = new { runtimes = BuildRuntimes(table) };
                break;
        }
        java["inlayHints"] = InlayHints;
        java["signatureHelp"] = SignatureHelp;
        (string? url, string? profile, _) = FormatterNow();
        // Named even where there is none: JDT LS lays a document over the settings it has and changes only those named, so
        // one leaving these out keeps the profile sent before.
        java["format"] = new { enabled = true, settings = new { url, profile } };
        return java;
    }

    /// <summary>Whether the Java server imports <paramref name="system"/>'s projects. It looks for both tools' build files
    /// in every folder, so a Gradle sample inside a Maven project (or the reverse) would be imported too: a build Wayfarer
    /// shows no module of, whose failure would be the project's.</summary>
    private bool ImportsWith(JvmBuildSystem system) =>
        snapshot is not { BuildSystem: JvmBuildSystem.Maven or JvmBuildSystem.Gradle } || snapshot.BuildSystem == system;

    /// <summary>Buildship's Gradle arguments: the table's JDKs as installation paths, quoted where a path has a space;
    /// null for a Maven workspace or an empty table.</summary>
    private string? GradleArguments(IReadOnlyList<Jdk> jdks) =>
        snapshot is { BuildSystem: JvmBuildSystem.Gradle } && BuildJdks.GradleArgument(snapshot.Root, jdks) is { } argument
            ? argument.Contains(' ', StringComparison.Ordinal) ? $"\"{argument}\"" : argument
            : null;

    /// <summary>The JDK the import ran Gradle on, so Buildship evaluates the build on the same one.</summary>
    private string? GradleJavaHome() =>
        snapshot is { BuildSystem: JvmBuildSystem.Gradle } ? ImportToolchain().Home : null;

    /// <summary>One runtime per Java version the modules compile or run with, the import JDK the default. A version a
    /// module asks for that has no home in the snapshot takes the table's JDK for it, so a JDK just chosen compiles in
    /// the editor before the reimport ends; a version no JDK meets gets no runtime.</summary>
    private object[] BuildRuntimes(IReadOnlyList<Jdk> jdks)
    {
        JvmToolchain import = ImportToolchain();
        Dictionary<int, string> homes = [];
        foreach (JvmToolchain toolchain in snapshot!.Modules
            .SelectMany(module => new[] { module.CompileToolchain, module.RuntimeToolchain })
            .Prepend(import))
        {
            if (toolchain is { LanguageVersion: int level, Home: { Length: > 0 } home } && Directory.Exists(home)
                && Release(home) is int release && release == level)
            {
                homes.TryAdd(level, home);
            }
        }
        foreach (JvmToolchain toolchain in snapshot.Modules.SelectMany(module => new[] { module.CompileToolchain, module.RuntimeToolchain }))
        {
            int? wanted = toolchain.Requirement?.Feature ?? (toolchain.Missing ? toolchain.LanguageVersion : null);
            if (wanted is int feature && !homes.ContainsKey(feature)
                && JdkResolution.Choose(new JdkRequirement(null, feature, toolchain.Requirement?.Vendor), jdks) is { } chosen)
            {
                homes[feature] = chosen.Home;
            }
        }
        return [.. homes.Select(pair => new
        {
            name = ExecutionEnvironment(pair.Key),
            path = pair.Value,
            @default = import.LanguageVersion == pair.Key,
        })];
    }

    private JvmToolchain ImportToolchain() =>
        snapshot!.Modules.FirstOrDefault()?.ImportToolchain ?? new JvmToolchain(null, null, null);

    private string[] SourcePaths() =>
        [.. snapshot!.Modules.SelectMany(module => module.SourceRoots)
            .Select(root => Relative(snapshot.Root, root.Path))
            .Distinct(StringComparer.Ordinal)];

    /// <summary>The output folder an IntelliJ project gives the Java server: blank, which is one in the server's own
    /// workspace. Never the module's: the server compiles each save in its own time, and there it would write its classes
    /// over those the build has just compiled, losing what the form compiler put in them (every bound field is then null).</summary>
    private const string OwnOutput = "";

    /// <summary>Every module's libraries; another module's classes are left out, since its sources are among the
    /// source paths.</summary>
    private string[] Libraries() =>
        [.. snapshot!.Modules.SelectMany(module => module.SourceSets.Count > 0
                ? module.SourceSets.SelectMany(set => set.CompileClasspath).Where(entry => entry.ModuleRef is null).Select(entry => entry.Path)
                : module.Classpath.Compile)
            .Distinct(StringComparer.Ordinal)];

    /// <summary>Referenced libraries in JDT LS format: attaches matching <c>-sources.jar</c> files alongside each
    /// library jar (such as Maven libraries downloaded via Project Structure) so Go to Declaration resolves source.</summary>
    private object ReferencedLibraries()
    {
        string[] libs = Libraries();
        Dictionary<string, string> sources = new(StringComparer.Ordinal);
        foreach (string jar in libs)
        {
            if (jar.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            {
                string candidate = jar[..^4] + "-sources.jar";
                if (File.Exists(candidate))
                {
                    sources[jar] = candidate;
                }
            }
        }
        return sources.Count == 0 ? libs : new { include = libs, sources };
    }

    private object[] IdeaRuntimes()
    {
        Dictionary<int, string> homes = [];
        int? defaultLevel = null;
        foreach (JvmModule module in snapshot!.Modules)
        {
            JvmToolchain toolchain = module.CompileToolchain;
            if (string.IsNullOrWhiteSpace(toolchain.Home) || toolchain.LanguageVersion is not int level)
            {
                continue;
            }
            defaultLevel ??= level;
            homes.TryAdd(level, toolchain.Home);
        }
        if (homes.Count == 0)
        {
            JvmToolchain? fallback = snapshot.Modules.Select(m => m.CompileToolchain).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Home));
            if (fallback?.Home is { Length: > 0 } home)
            {
                return [new { name = "JavaSE-21", path = home, @default = true }];
            }
            return [];
        }
        return [.. homes.Select(pair => new
        {
            name = ExecutionEnvironment(pair.Key),
            path = pair.Value,
            @default = pair.Key == defaultLevel,
        })];
    }

    private static string Relative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');

    /// <summary>The feature version a JDK's <c>release</c> file names; a module compiled at release 17 on JDK 24 has
    /// home 24 and level 17, and naming JDK 24 "JavaSE-17" would mislead JDT LS. Read through the one
    /// <see cref="JdkRelease"/> probe.</summary>
    internal static int? Release(string home) => JdkRelease.FeatureAt(home);

    internal static string ExecutionEnvironment(int level) =>
        level <= 8
            ? "JavaSE-1." + level.ToString(CultureInfo.InvariantCulture)
            : "JavaSE-" + level.ToString(CultureInfo.InvariantCulture);

    /// <summary>The formatter profile as Wayfarer carries it.</summary>
    internal static string FormatterText()
    {
        using Stream stream = typeof(JvmLanguageConfiguration).Assembly.GetManifestResourceStream(FormatterResource)
            ?? throw new InvalidOperationException($"The {FormatterResource} resource is missing.");
        using StreamReader reader = new(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Writes the profile under a folder named for its content, so a changed profile is a new file and a
    /// running server's is never written over; the file's URL, or null.</summary>
    private static string? WriteFormatter(string cache)
    {
        try
        {
            string text = FormatterText();
            string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
            string path = Path.Combine(cache, key, "intellij-java.xml");
            if (!File.Exists(path) || File.ReadAllText(path) != text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string staged = path + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(staged, text, new UTF8Encoding(false));
                File.Move(staged, path, overwrite: true);
            }
            return new Uri(path).AbsoluteUri;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The Kotlin section as VS Code hands it over, its dotted names nested, and with each dotted name as
    /// well, so the server finds an option however it looks one up.</summary>
    private static Dictionary<string, object> BuildKotlin()
    {
        (string Name, bool On)[] options =
        [
            ("hints.parameters", true),
            ("hints.parameters.compiled", true),
            ("hints.parameters.excluded", false),
            ("hints.settings.types.property", true),
            ("hints.settings.types.variable", true),
            ("hints.type.function.return", true),
            ("hints.type.function.parameter", true),
            ("hints.lambda.receivers.parameters", true),
            ("hints.settings.lambda.return", false),
            ("hints.settings.value.ranges", false),
            ("hints.value.kotlin.time", false),
            ("hints.call.chains", false),
        ];
        Dictionary<string, object> section = [];
        foreach ((string name, bool on) in options)
        {
            section[name] = on;
            Dictionary<string, object> level = section;
            string[] parts = name.Split('.');
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (!level.TryGetValue(parts[i], out object? next) || next is not Dictionary<string, object> inner)
                {
                    // A name that is itself an option (hints.parameters) is not also a level (VS Code keeps the option).
                    if (next is not null)
                    {
                        level = null!;
                        break;
                    }
                    level[parts[i]] = inner = [];
                }
                level = inner;
            }
            level?.TryAdd(parts[^1], on);
        }
        return section;
    }
}
