using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>
/// A project's JDK, kept as IntelliJ keeps a project SDK: the project's own <c>.wayfarer/project.json</c> asks for one by
/// requirement (schema 2: <c>{"jdk": {"name", "feature", "vendor"}}</c>), so a clone or another machine resolves it from
/// its own <see cref="JdkRegistry"/>, and import, Build, Test and Run take the JDK it resolves to. A per-machine choice
/// (<see cref="ProjectJdkChoices"/>) wins over the shared requirement and never goes into the file. A schema 1 file,
/// which held an absolute path, still reads: a home that exists is registered and counts as a requirement for it. A project
/// whose file asks for none may ask in the one its team keeps for a JDK manager (<see cref="ManagerFiles"/>), as a terminal
/// in the folder would have it: Spring Boot's <c>.sdkmanrc</c> asks for 25, and its build fails on 26. A project that asks
/// for nothing, or whose requirement no JDK meets, takes <c>JAVA_HOME</c> instead.
/// </summary>
public static partial class ProjectJdk
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string FileOf(string projectRoot) => Path.Combine(projectRoot, ".wayfarer", "project.json");

    /// <summary>What the project asks for, with <see cref="JdkRequirement.Project"/> as its source; null for nothing.
    /// A schema 1 path that still holds a JDK is registered in <paramref name="registry"/> (the current table when
    /// null), and the file is left as it is.</summary>
    public static JdkRequirement? Requirement(string projectRoot, JdkRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return OwnRequirement(projectRoot, registry) ?? ManagerRequirement(projectRoot);
    }

    private static JdkRequirement? OwnRequirement(string projectRoot, JdkRegistry registry)
    {
        if (Read(projectRoot) is not { } document || document["jdk"] is not { } jdk)
        {
            return null;
        }
        try
        {
            if (jdk.GetValueKind() == JsonValueKind.String)
            {
                return SchemaOne(projectRoot, jdk, registry) is { } found
                    ? new JdkRequirement(found.Name, found.Feature, JdkRegistry.Distribution(found.Vendor), JdkRequirement.Project)
                    : null;
            }
            if (jdk is not JsonObject requirement)
            {
                return null;
            }
            string? name = Text(requirement["name"]);
            int? feature = requirement["feature"] is { } f && f.GetValueKind() == JsonValueKind.Number && f.GetValue<double>() is >= 1 and < 1000 and var n ? (int)n : null;
            string? vendor = Text(requirement["vendor"]);
            return name is null && feature is null && vendor is null ? null : new JdkRequirement(name, feature, vendor, JdkRequirement.Project);
        }
        catch (Exception unreadable) when (unreadable is InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The files JDK managers keep a project's version in, in the order they are asked: SDKMAN!'s, asdf's and mise's,
    /// jenv's.</summary>
    public static IReadOnlyList<string> ManagerFiles { get; } = [".sdkmanrc", ".tool-versions", ".java-version"];

    /// <summary>What the first of <see cref="ManagerFiles"/> that names a Java release asks for: that release, and the vendor
    /// where it names one. The update it names is not held to: any of the release builds the project.</summary>
    private static JdkRequirement? ManagerRequirement(string projectRoot)
    {
        foreach (string name in ManagerFiles)
        {
            string file = Path.Combine(projectRoot, name);
            string[] lines;
            try
            {
                if (!File.Exists(file)) continue;
                lines = File.ReadAllLines(file);
            }
            catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (string text in lines)
            {
                string line = text.Split('#')[0].Trim();
                string? version = name switch
                {
                    ".sdkmanrc" => SdkmanJava().Match(line) is { Success: true } java ? java.Groups[1].Value : null,
                    // Several may stand on the line, the first preferred.
                    ".tool-versions" => AsdfJava().Match(line) is { Success: true } java ? java.Groups[1].Value : null,
                    _ => line.Length > 0 ? line : null,
                };
                if (version is not null && Release(version) is { } asked) return asked;
            }
        }
        return null;
    }

    /// <summary>The release and vendor of a version as a JDK manager writes it: <c>25.0.5.1+5-librca</c>,
    /// <c>temurin-21.0.5+11.0.LTS</c>, <c>temurin64-21.0.5</c>, <c>1.8</c>; null for one that names no release
    /// (<c>system</c>).</summary>
    private static JdkRequirement? Release(string version)
    {
        // A GraalVM of before 2023 has a version of its own, and says which Java it is after it.
        int? feature = GraalJava().Match(version) is { Success: true } of
            ? int.Parse(of.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
            : JdkRequirement.FeatureOfName(version);
        if (feature is null) return null;
        string? vendor = VendorWords().Matches(version).Select(word => word.Value.ToLowerInvariant() switch
        {
            "tem" => "temurin",
            "amzn" => "corretto",
            "librca" or "nik" => "liberica",
            "graal" or "graalce" => "graalvm",
            "sem" => "semeru",
            "sapmchn" => "sapmachine",
            "albba" => "dragonwell",
            "open" => "openjdk",
            // No vendor's word: what it says of the build, or of the JVM in it.
            "java" or "jre" or "jdk" => "jdk",
            string word1 => JdkRegistry.Distribution(word1),
        }).FirstOrDefault(named => named != "jdk");
        return new JdkRequirement(null, feature, vendor, JdkRequirement.Project);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^java\s*=\s*(\S+)")]
    private static partial System.Text.RegularExpressions.Regex SdkmanJava();

    [System.Text.RegularExpressions.GeneratedRegex(@"^java\s+(\S+)")]
    private static partial System.Text.RegularExpressions.Regex AsdfJava();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:\+java|\.r)(\d{1,3})\b")]
    private static partial System.Text.RegularExpressions.Regex GraalJava();

    [System.Text.RegularExpressions.GeneratedRegex("[A-Za-z]+")]
    private static partial System.Text.RegularExpressions.Regex VendorWords();

    /// <summary>The JDK the project runs on: the one chosen for it on this machine, else the one its requirement
    /// resolves to (<see cref="JdkResolution.Choose"/>); null when it asks for none or none meets it.</summary>
    public static Jdk? Resolve(string projectRoot, JdkRegistry registry, ProjectJdkChoices? choices = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        if (choices?.Chosen(projectRoot) is { } chosen && registry.Named(chosen) is { } picked)
        {
            return picked;
        }
        if (Read(projectRoot)?["jdk"] is { } jdk && jdk.GetValueKind() == JsonValueKind.String && SchemaOne(projectRoot, jdk, registry) is { } home)
        {
            return home;
        }
        return Requirement(projectRoot, registry) is { } requirement ? JdkResolution.Choose(requirement, registry.All()) : null;
    }

    /// <summary>The home of the JDK the project resolves to; null otherwise.</summary>
    public static string? Recorded(string projectRoot, JdkRegistry registry, ProjectJdkChoices? choices = null) => Resolve(projectRoot, registry, choices)?.Home;

    /// <summary>The Maven profiles the project asks for beyond Maven's own activation (<c>mavenProfiles</c>; a leading
    /// <c>-</c> turns one off), none when it names none.</summary>
    public static IReadOnlyList<string> MavenProfiles(string projectRoot) =>
        Read(projectRoot)?["mavenProfiles"] is JsonArray profiles ? [.. profiles.Select(Text).OfType<string>()] : [];

    /// <summary>Writes the profiles the project asks for, keeping every other key the file holds; none takes the key out.</summary>
    public static void WriteMavenProfiles(string projectRoot, IReadOnlyList<string> profiles)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        JsonObject document = Read(projectRoot) ?? new JsonObject { ["schema"] = 2 };
        if (profiles.Count == 0) document.Remove("mavenProfiles");
        else document["mavenProfiles"] = new JsonArray([.. profiles.Select(profile => (JsonNode)profile)]);
        string file = FileOf(projectRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        AtomicFile.Write(file, Encoding.UTF8.GetBytes(document.ToJsonString(JsonOptions)));
    }

    /// <summary>The longest name of an Android variant that is read.</summary>
    internal const int LongestVariant = 200;

    /// <summary>The longest settings file that is read, in bytes. It comes with the project, and is a few lines.</summary>
    internal const int LongestSettings = 1024 * 1024;

    /// <summary>Whether a word may be the name of a variant: letters, digits and <c>_</c>, a letter first.</summary>
    internal static bool IsVariantName(string word) => word.Length is > 0 and <= LongestVariant && char.IsAsciiLetter(word[0]) && word.All(each => char.IsAsciiLetterOrDigit(each) || each == '_');

    /// <summary>What an Android module is imported by that no file of the build says: the variant the project asks for, and of the environment where the SDK
    /// is and which variant the Kotlin server is to take. A digest, as it is kept beside the model and none of it is to be read there.</summary>
    public static string AndroidSettings(string projectRoot) => AndroidSettings(AndroidVariant(projectRoot));

    internal static string AndroidSettings((string? Name, string? Problem) variant) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0',
        new[] { variant.Name, variant.Problem }.Concat(new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT", "LSP_ANDROID_VARIANT", "ORG_GRADLE_PROJECT_lsp.android.variant" }.Select(Environment.GetEnvironmentVariable))))));

    /// <summary>The variant of its Android modules the project asks for (<c>androidVariant</c>), as <c>paidRelease</c>; null when it names none,
    /// and the import then takes the one of the Kotlin server's rule (<see cref="JvmAndroid.SelectedBy"/>). The file comes with the project:
    /// what in it is no name is a problem that every Android module has, and no variant is read in its place.</summary>
    public static (string? Name, string? Problem) AndroidVariant(string projectRoot)
    {
        const string Of = "androidVariant in .wayfarer/project.json";
        if (Read(projectRoot) is not { } document)
        {
            return (null, File.Exists(FileOf(projectRoot)) ? ".wayfarer/project.json does not read, so the Android variant it asks for is not known" : null);
        }
        try
        {
            if (document["androidVariant"] is not { } variant) return (null, null);
            if (variant.GetValueKind() != JsonValueKind.String) return (null, $"{Of} is not the name of a variant, but {variant.GetValueKind() switch
            {
                JsonValueKind.Array => "a list", JsonValueKind.Object => "an object", JsonValueKind.Number => "a number", _ => "true or false",
            }}");
            string name = variant.GetValue<string>().Trim();
            return name.Length == 0 ? (null, $"{Of} is empty")
                : name.Length > LongestVariant ? (null, $"{Of} is longer than the {LongestVariant} characters a name may have")
                : !IsVariantName(name) ? (null, $"{Of} has a character that no variant's name has") : (name, null);
        }
        catch (Exception wrong) when (wrong is ArgumentException or InvalidOperationException)
        {
            // A key that is there twice shows only as one is asked for.
            return (null, ".wayfarer/project.json does not read, so the Android variant it asks for is not known");
        }
    }

    /// <summary>The JDK Maven, Gradle and the program run on: the resolved one, else <c>JAVA_HOME</c>.</summary>
    public static string? HomeOf(string projectRoot, JdkRegistry registry, ProjectJdkChoices? choices = null) =>
        Recorded(projectRoot, registry, choices) ??
        (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } environment ? environment : null);

    /// <summary>Writes <paramref name="requirement"/> as the project's JDK in schema 2, keeping every other key the file
    /// holds (<c>mavenProfiles</c> and whatever else shares it). A file that does not read is replaced.</summary>
    public static void Write(string projectRoot, JdkRequirement requirement)
    {
        ArgumentNullException.ThrowIfNull(requirement);
        JsonObject document = Read(projectRoot) ?? [];
        JsonObject written = new() { ["schema"] = 2, ["jdk"] = Node(requirement) };
        foreach ((string key, JsonNode? value) in document.ToList())
        {
            if (key is not ("schema" or "jdk"))
            {
                document.Remove(key);
                written[key] = value;
            }
        }
        string file = FileOf(projectRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        AtomicFile.Write(file, Encoding.UTF8.GetBytes(written.ToJsonString(JsonOptions)));
    }

    /// <summary>The text of a new project file asking for <paramref name="requirement"/>.</summary>
    public static string Serialize(JdkRequirement requirement) =>
        new JsonObject { ["schema"] = 2, ["jdk"] = Node(requirement) }.ToJsonString(JsonOptions);

    /// <summary>The JDK a module's build tool runs on, for a build, a test or a run alike: the one the import ran it on. The
    /// program it starts runs on the module's own toolchain, which the build gives it.</summary>
    public static string? WrapperHome(JvmModule module)
    {
        ArgumentNullException.ThrowIfNull(module);
        return module.ImportToolchain.Home ?? module.RuntimeToolchain.Home;
    }

    /// <summary>Has a wrapper started by <paramref name="start"/> run on <paramref name="home"/>; none leaves the environment's.</summary>
    public static void Apply(ProcessStartInfo start, string? home)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (!string.IsNullOrWhiteSpace(home))
        {
            start.Environment["JAVA_HOME"] = home;
        }
    }

    private static JsonObject Node(JdkRequirement requirement) => new()
    {
        ["name"] = requirement.Name,
        ["feature"] = requirement.Feature,
        ["vendor"] = requirement.Vendor,
    };

    /// <summary>The JDK a schema 1 file's path names, for this project only: as the table names it when the table holds
    /// it, else under the name Wayfarer would suggest. Reading never adds it to the person's table, since the file comes
    /// with the project. A path on another machine (UNC) or inside the project itself is not taken.</summary>
    private static Jdk? SchemaOne(string projectRoot, JsonNode node, JdkRegistry registry)
    {
        try
        {
            if (node.GetValue<string>() is not { Length: > 0 } home || !Path.IsPathFullyQualified(home))
            {
                return null;
            }
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(home));
            if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.StartsWith("//", StringComparison.Ordinal) ||
                PathNames.Within(full, Path.GetFullPath(projectRoot)) || !Directory.Exists(full))
            {
                return null;
            }
            if (registry.All().FirstOrDefault(jdk => PathNames.Same(jdk.Home, full)) is { } known)
            {
                return known;
            }
            return JdkRelease.At(full) is { Version: { } version } jvm
                ? new Jdk(JdkRegistry.SuggestName(jvm.Vendor, jvm.Feature), jvm.Home, version, jvm.Feature, jvm.Vendor, JdkOrigin.Detected)
                : null;
        }
        catch (Exception unusable) when (unusable is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? Text(JsonNode? node) =>
        node is not null && node.GetValueKind() == JsonValueKind.String && node.GetValue<string>() is { Length: > 0 } text ? text : null;

    private static JsonObject? Read(string projectRoot)
    {
        string file = FileOf(projectRoot);
        if (!File.Exists(file))
        {
            return null;
        }
        try
        {
            using FileStream stream = File.OpenRead(file);
            if (stream.Length > LongestSettings) return null;
            using StreamReader reader = new(stream);
            return JsonNode.Parse(reader.ReadToEnd()) as JsonObject;
        }
        catch (Exception failure) when (failure is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// The JDK the person chose for a project on this machine, by its name in the <see cref="JdkRegistry"/>, kept per folder
/// in Wayfarer's state as trust is (<c>project-jdks.json</c>) and never in the shared <c>.wayfarer/project.json</c>.
/// It wins over the project's requirement when that resolves to the wrong JDK here, or to none.
/// </summary>
public sealed class ProjectJdkChoices
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly Lock gate = new();
    private List<Choice> choices;

    /// <param name="file">Where the choices are saved; null keeps them in memory only.</param>
    /// <param name="keeps">Whether a choice made is saved there; false reads the file and keeps what is chosen in memory.</param>
    public ProjectJdkChoices(string? file, bool keeps = true)
    {
        File = keeps ? file : null;
        choices = Load(file);
    }

    public string? File { get; }

    /// <summary>The name of the JDK chosen for the project at <paramref name="projectRoot"/>; null for none.</summary>
    public string? Chosen(string projectRoot)
    {
        string folder = Path.GetFullPath(projectRoot);
        lock (gate)
        {
            return choices.FirstOrDefault(choice => PathNames.Same(choice.Folder, folder))?.Jdk;
        }
    }

    /// <summary>Chooses the JDK named <paramref name="jdk"/> for the project, or forgets the choice for null, and saves.</summary>
    public void Choose(string projectRoot, string? jdk)
    {
        string folder = Path.GetFullPath(projectRoot);
        lock (gate)
        {
            List<Choice> others = [.. choices.Where(choice => !PathNames.Same(choice.Folder, folder))];
            choices = jdk is { Length: > 0 } ? [.. others, new Choice(folder, jdk)] : others;
            if (File is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(File))!);
                AtomicFile.Write(File, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Table(1, choices), JsonOptions)));
            }
        }
    }

    /// <summary>The project folders whose choice is the JDK named <paramref name="jdk"/>.</summary>
    public IReadOnlyList<string> Users(string jdk)
    {
        lock (gate)
        {
            return [.. choices.Where(choice => string.Equals(choice.Jdk, jdk, StringComparison.OrdinalIgnoreCase)).Select(choice => choice.Folder)];
        }
    }

    /// <summary>Points every choice of <paramref name="jdk"/> at <paramref name="newName"/>, as a JDK's rename does.</summary>
    public void Rename(string jdk, string newName) =>
        Replace(choice => string.Equals(choice.Jdk, jdk, StringComparison.OrdinalIgnoreCase) ? choice with { Jdk = newName } : choice);

    /// <summary>Drops every choice of <paramref name="jdk"/>, as a JDK's removal does: those projects fall back to their
    /// requirement.</summary>
    public void Forget(string jdk) =>
        Replace(choice => string.Equals(choice.Jdk, jdk, StringComparison.OrdinalIgnoreCase) ? null : choice);

    private void Replace(Func<Choice, Choice?> change)
    {
        lock (gate)
        {
            List<Choice> next = [.. choices.Select(change).OfType<Choice>()];
            if (next.SequenceEqual(choices))
            {
                return;
            }
            choices = next;
            if (File is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(File))!);
                AtomicFile.Write(File, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Table(1, choices), JsonOptions)));
            }
        }
    }

    private static List<Choice> Load(string? file)
    {
        if (file is null || !System.IO.File.Exists(file))
        {
            return [];
        }
        try
        {
            Table? table = JsonSerializer.Deserialize<Table>(System.IO.File.ReadAllText(file), JsonOptions);
            return [.. (table?.Choices ?? []).Where(choice => choice is { Folder.Length: > 0, Jdk.Length: > 0 } && Path.IsPathFullyQualified(choice.Folder))];
        }
        catch (Exception unreadable) when (unreadable is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private sealed record Choice(string Folder, string Jdk);

    private sealed record Table(int Schema, IReadOnlyList<Choice>? Choices);
}
