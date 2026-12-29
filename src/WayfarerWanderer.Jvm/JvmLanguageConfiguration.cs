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
    private readonly string? folder;
    private readonly string language;
    private readonly JavaFormatterSelection choice;
    private readonly string formatterCache;
    private readonly Lock formatterGate = new();
    private (object? Stamp, string? Url, string? Profile, string? FellBack)? resolvedFormatter;

    /// <param name="folder">What a relative path is of where there is no snapshot.</param>
    /// <param name="formatterChoice">The Java formatter choice this configuration is for, passed explicitly by
    /// whoever owns it (the window's Settings, for its client): IntelliJ IDEA's style where none is given, as a
    /// configuration nobody owns one for (a JDK table's settings) is given.</param>
    public JvmLanguageConfiguration(WorkspaceSnapshot? snapshot, string language, string? formatterCache = null,
        JavaFormatterSelection? formatterChoice = null, string? folder = null)
    {
        this.snapshot = snapshot;
        this.folder = snapshot?.Root ?? folder;
        this.language = language;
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
        string full = JavaFormatterFiles.FullPath(choice.File!.Trim(), folder);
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
                if (JavaFormatterFiles.TryResolveProfile(choice.File, choice.Profile, folder, out string? profile, out string why))
                {
                    return (new Uri(JavaFormatterFiles.FullPath(choice.File!.Trim(), folder)).AbsoluteUri, profile, null);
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

    /// <summary>The initialization options: Wayfarer's extension, and, for Java, the settings document the
    /// server reads at startup. The Kotlin server reads its settings only through <see cref="Section"/>.</summary>
    /// <param name="bundles">Wayfarer's extensions of the server.</param>
    /// <param name="modelFolder">The folder of Wayfarer's model that the Kotlin server is to read in place of the build (<see cref="KotlinModelRoute"/>). Of a project that is
    /// given one there are no options without it: with none named the server would evaluate the build again.</param>
    /// <param name="indexFolder">Where the Kotlin server is to keep its index (<see cref="KotlinServerIndexes"/>); null in a reload, which keeps the one it has.</param>
    public object Init(string[] bundles, string? modelFolder = null, string? indexFolder = null) => language == "kotlin" ? KotlinOptions(bundles, modelFolder, indexFolder)
        // Wayfarer's extension makes the projects. Left to itself the server imports what it finds, and should the extension
        // not load that is a repository's own .project: it would be rewritten, and compiled into the folder it names.
        // Without classFileContentsSupport it answers a library's class with no place at all: Go to Declaration did nothing.
        : new { bundles, settings = Document(), extendedClientCapabilities = new { skipProjectConfiguration = true, classFileContentsSupport = true } };

    private Dictionary<string, object> KotlinOptions(string[] bundles, string? modelFolder, string? indexFolder)
    {
        if (modelFolder is null && snapshot is not null && KotlinModelRoute.Of(snapshot, snapshot.Root).IsGiven)
            throw new InvalidOperationException("The Kotlin language server is not to import a Gradle or Maven project itself.");
        Dictionary<string, object> options = new() { ["bundles"] = bundles };
        if (modelFolder is not null) options["projects"] = new[] { new { type = "json", path = new Uri(modelFolder).AbsoluteUri } };
        if (indexFolder is not null) options["indexDir"] = indexFolder;
        return options;
    }

    /// <summary>The settings document as <c>workspace/didChangeConfiguration</c> carries it.</summary>
    internal object Document() => new { java = Java() };

    /// <summary>The value of a <c>workspace/configuration</c> item, or null where the server asks for what it is not
    /// given. The Kotlin server is answered only for its own section. The Java server's projects, their JDKs among them, are
    /// no setting: <see cref="JdtWorkspaceModel"/> has them.</summary>
    public object? Section(string? section) =>
        language == "kotlin"
            ? section == KotlinSection ? Kotlin.Value : null
            : Jdt(section);

    private object? Jdt(string? section) => section switch
    {
        "java.import.gradle.enabled" or "java.import.maven.enabled" => false,
        "java.inlayHints.parameterNames.enabled" => "literals",
        "java.inlayHints.variableTypes.enabled" or "java.inlayHints.parameterTypes.enabled" or "java.signatureHelp.enabled" => true,
        "java.references.includeDecompiledSources" => false,
        "java.format.enabled" => true,
        "java.format.settings.url" => FormatterNow().Url,
        "java.format.settings.profile" => FormatterNow().Profile,
        _ => null,
    };

    /// <summary>The <c>java</c> settings: neither build tool is imported, and what every Java settings document has.</summary>
    private object Java()
    {
        Dictionary<string, object?> java = [];
        java["import"] = new { gradle = new { enabled = false }, maven = new { enabled = false } };
        java["inlayHints"] = InlayHints;
        java["signatureHelp"] = SignatureHelp;
        // Usages are the project's own (ReferencesAsync): the server need not decompile a library's classes to place theirs.
        java["references"] = new { includeDecompiledSources = false };
        (string? url, string? profile, _) = FormatterNow();
        // Named even where there is none: JDT LS lays a document over the settings it has and changes only those named, so
        // one leaving these out keeps the profile sent before.
        java["format"] = new { enabled = true, settings = new { url, profile } };
        return java;
    }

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
    /// well, so the server finds an option however it looks one up. Until 271.4960 four of them were under <c>hints.settings</c>; a server since then passes those names over.</summary>
    private static Dictionary<string, object> BuildKotlin()
    {
        (string Name, bool On)[] options =
        [
            ("hints.parameters", true),
            ("hints.parameters.compiled", true),
            ("hints.parameters.excluded", false),
            ("hints.types.property", true),
            ("hints.types.variable", true),
            ("hints.type.function.return", true),
            ("hints.type.function.parameter", true),
            ("hints.lambda.receivers.parameters", true),
            ("hints.lambda.return", false),
            ("hints.value.ranges", false),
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
