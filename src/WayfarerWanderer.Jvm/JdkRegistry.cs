using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>How a JDK came to be in the <see cref="JdkRegistry"/>.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<JdkOrigin>))]
public enum JdkOrigin
{
    /// <summary>Found where JDKs are usually installed, and not kept.</summary>
    Detected,

    /// <summary>Chosen from disk by the person, or kept once a project used it.</summary>
    Added,

    /// <summary>Downloaded by Wayfarer.</summary>
    Downloaded,

    /// <summary>Named in an IntelliJ IDEA JDK table (<c>jdk.table.xml</c>), under IntelliJ's name for it.</summary>
    IntelliJ,
}

/// <summary>A JDK under the name projects and settings refer to it by, read from its home's <c>release</c> file.</summary>
public sealed record Jdk(string Name, string Home, string Version, int Feature, string? Vendor, JdkOrigin Origin)
{
    /// <summary>The JDK's sources archive (<c>lib/src.zip</c>, or <c>src.zip</c> at the root for Java 8), for
    /// navigation into JDK classes; null where the JDK has none, as some Linux packages do.</summary>
    public string? Sources { get; init; }
}

/// <summary>A kept JDK whose home no longer holds a JDK (an unplugged drive, a moved folder): listed so it can be
/// located again or removed, never dropped by itself.</summary>
public sealed record MissingKeptJdk(string Name, string Home, JdkOrigin Origin);

/// <summary>
/// Wayfarer's JDK table, kept per person as IntelliJ keeps <c>jdk.table.xml</c>: the JDKs the person added or Wayfarer
/// downloaded (saved in <see cref="File"/>), the JDKs IntelliJ's own tables name, and every JDK found where installers
/// and version managers put them. Each has a name unique in the table. The table is only the list: <see cref="JdkEnvironment"/>
/// makes every decision from it (the tooling JVM, a launch's or project's JDK, the missing-JDK banner), and the project
/// host is sent it rather than searching the disk itself.
/// </summary>
public sealed class JdkRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly Func<IEnumerable<string>> candidates;
    private readonly string? intelliJConfig;
    private readonly Lock gate = new();
    private List<Kept> kept;
    private string? tooling;
    private DateTime loaded;

    /// <param name="file">Where the kept JDKs are saved; null keeps them in memory only.</param>
    /// <param name="candidates">JDK homes to detect; the usual install folders when null.</param>
    /// <param name="intelliJConfig">The folder of JetBrains products' configuration folders; the person's when null.</param>
    /// <param name="keeps">Whether what is added is saved to <paramref name="file"/>; false reads the table there and keeps
    /// what is added in memory.</param>
    public JdkRegistry(string? file, Func<IEnumerable<string>>? candidates = null, string? intelliJConfig = null, bool keeps = true)
    {
        File = keeps ? file : null;
        this.candidates = candidates ?? JdkScanner.Candidates;
        this.intelliJConfig = intelliJConfig;
        (kept, tooling) = Load(file);
        loaded = Stamp(File);
    }

    /// <summary>The file the table is saved to; null for one kept in memory.</summary>
    public string? File { get; }

    /// <summary>The name of the JDK Wayfarer's own JVM tools run on (the project host, the debug adapter), as the person
    /// chose it; null to take <c>JAVA_HOME</c>, <c>PATH</c> or the newest new enough JDK. Kept in the table's file, so a
    /// rename follows it.</summary>
    public string? ToolingName
    {
        get
        {
            lock (gate)
            {
                Refresh();
                return tooling;
            }
        }
        set
        {
            lock (gate)
            {
                Reload();
                tooling = value is { Length: > 0 } ? value : null;
                Save();
            }
        }
    }

    /// <summary>Every JDK on this machine, kept ones first, then IntelliJ's, then detected ones; each home once, each
    /// name once. A kept JDK whose home no longer holds one is left out (and stays kept, should it come back).</summary>
    public IReadOnlyList<Jdk> All()
    {
        List<Kept> saved;
        lock (gate)
        {
            Refresh();
            saved = [.. kept];
        }
        List<Jdk> all = [];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        void Offer(string home, string? name, JdkOrigin origin)
        {
            // A version manager's alias ("21" linking to "21.0.5") is the JDK it links to, listed once.
            string real = Resolved(home);
            if (JdkRelease.At(real) is not { } jvm || all.Any(known => PathNames.Same(known.Home, jvm.Home)))
            {
                return;
            }
            string unique = name is { Length: > 0 } ? Unique(name, jvm, names) : Unique(SuggestName(jvm.Vendor, jvm.Feature), jvm, names);
            names.Add(unique);
            all.Add(new Jdk(unique, jvm.Home, jvm.Version!, jvm.Feature, jvm.Vendor, origin) { Sources = SourcesOf(jvm.Home) });
        }
        foreach (Kept jdk in saved)
        {
            Offer(jdk.Home, jdk.Name, jdk.Origin);
        }
        foreach ((string name, string home) in IntelliJTable(intelliJConfig ?? JdkScanner.IntelliJConfig()))
        {
            Offer(home, name, JdkOrigin.IntelliJ);
        }
        foreach (string home in candidates())
        {
            Offer(home, null, JdkOrigin.Detected);
        }
        return all;
    }

    /// <summary>The JDK of that name, whatever case it is written in; null for none.</summary>
    public Jdk? Named(string name) =>
        All().FirstOrDefault(jdk => string.Equals(jdk.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The names given to JDKs and the homes they name, in the table's order, with IntelliJ's where asked for: what
    /// <see cref="All"/> goes by beside what it finds on disk, which is not looked at.</summary>
    public IReadOnlyList<(string Name, string Home)> NamedHomes(bool intelliJ)
    {
        lock (gate)
        {
            Refresh();
            return [.. kept.Select(jdk => (jdk.Name, jdk.Home)), .. intelliJ ? IntelliJTable(intelliJConfig ?? JdkScanner.IntelliJConfig()) : []];
        }
    }

    /// <summary>Keeps the JDK at <paramref name="home"/> under <paramref name="name"/> (one suggested from its vendor and
    /// version when null) and saves the table. A home already kept is returned as it is.</summary>
    /// <exception cref="ArgumentException">The folder holds no JDK, or the name is taken by another JDK.</exception>
    public Jdk Add(string home, string? name = null, JdkOrigin origin = JdkOrigin.Added)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        ToolingJvm jvm = JdkRelease.At(Resolved(home)) ?? throw new ArgumentException($"{home} is not a JDK: it has no bin/java and release file.", nameof(home));
        lock (gate)
        {
            if (kept.FirstOrDefault(jdk => PathNames.Same(jdk.Home, jvm.Home)) is { } already)
            {
                return All().First(jdk => PathNames.Same(jdk.Home, already.Home));
            }
        }
        List<Jdk> others = [.. All().Where(jdk => !PathNames.Same(jdk.Home, jvm.Home))];
        string chosen;
        if (name is { Length: > 0 })
        {
            if (others.Any(jdk => jdk.Origin != JdkOrigin.Detected && string.Equals(jdk.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"Another JDK is already named {name}.", nameof(name));
            }
            chosen = name;
        }
        else
        {
            HashSet<string> taken = new(others.Where(jdk => jdk.Origin != JdkOrigin.Detected).Select(jdk => jdk.Name), StringComparer.OrdinalIgnoreCase);
            chosen = Unique(SuggestName(jvm.Vendor, jvm.Feature), jvm, taken);
        }
        lock (gate)
        {
            Reload();
            kept = [.. kept.Where(jdk => !PathNames.Same(jdk.Home, jvm.Home)), new Kept(chosen, jvm.Home, origin)];
            Save();
        }
        return All().First(jdk => PathNames.Same(jdk.Home, jvm.Home));
    }

    /// <summary>The kept JDKs whose homes hold no JDK now, in the table's order.</summary>
    public IReadOnlyList<MissingKeptJdk> MissingKept()
    {
        lock (gate)
        {
            Refresh();
            return [.. kept.Where(jdk => JdkRelease.At(Resolved(jdk.Home)) is null).Select(jdk => new MissingKeptJdk(jdk.Name, jdk.Home, jdk.Origin))];
        }
    }

    /// <summary>Points the kept JDK <paramref name="name"/> at a new home (Locate… for a missing one), keeping its name.</summary>
    /// <exception cref="ArgumentException">No kept JDK has that name, or the folder holds no JDK.</exception>
    public Jdk Locate(string name, string home)
    {
        ToolingJvm jvm = JdkRelease.At(Resolved(home)) ?? throw new ArgumentException($"{home} is not a JDK: it has no bin/java and release file.", nameof(home));
        lock (gate)
        {
            Reload();
            Kept found = kept.FirstOrDefault(jdk => string.Equals(jdk.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"No kept JDK is named {name}.", nameof(name));
            // Another kept entry for the new home gives way to the located one.
            kept = [.. kept.Where(jdk => ReferenceEquals(jdk, found) || !PathNames.Same(jdk.Home, jvm.Home)).Select(jdk => ReferenceEquals(jdk, found) ? jdk with { Home = jvm.Home } : jdk)];
            Save();
        }
        return All().First(jdk => PathNames.Same(jdk.Home, jvm.Home));
    }

    /// <summary>Renames a JDK, keeping it if it was only detected, and updates what points at the old name on this
    /// machine: the project choices and the tooling JDK. A project's own files (<c>project.json</c>, <c>.iml</c>) keep
    /// the name they hold, which then resolves by feature and vendor.</summary>
    /// <exception cref="ArgumentException">No JDK has that name, it is IntelliJ's (renamed in IntelliJ), or the new name
    /// is taken.</exception>
    public Jdk Rename(string name, string newName, ProjectJdkChoices? choices = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);
        Jdk jdk = Named(name) ?? throw new ArgumentException($"No JDK is named {name}.", nameof(name));
        if (jdk.Origin == JdkOrigin.IntelliJ)
        {
            throw new ArgumentException($"{name} is named in IntelliJ's JDK table. Rename it in IntelliJ.", nameof(name));
        }
        if (string.Equals(jdk.Name, newName, StringComparison.Ordinal))
        {
            return jdk;
        }
        if (All().Any(other => !PathNames.Same(other.Home, jdk.Home) && other.Origin != JdkOrigin.Detected && string.Equals(other.Name, newName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException($"Another JDK is already named {newName}.", nameof(newName));
        }
        lock (gate)
        {
            Reload();
            JdkOrigin origin = jdk.Origin == JdkOrigin.Detected ? JdkOrigin.Added : jdk.Origin;
            kept = [.. kept.Where(k => !PathNames.Same(k.Home, jdk.Home)), new Kept(newName, jdk.Home, origin)];
            if (string.Equals(tooling, jdk.Name, StringComparison.OrdinalIgnoreCase))
            {
                tooling = newName;
            }
            Save();
        }
        choices?.Rename(jdk.Name, newName);
        return All().First(k => PathNames.Same(k.Home, jdk.Home));
    }

    /// <summary>What on this machine points at a JDK's name: the project folders whose choice it is, and Wayfarer's own
    /// tools when it is the tooling JDK. Shown before a JDK is removed.</summary>
    public IReadOnlyList<string> Users(string name, ProjectJdkChoices? choices = null)
    {
        List<string> users = [.. choices?.Users(name) ?? []];
        if (string.Equals(ToolingName, name, StringComparison.OrdinalIgnoreCase))
        {
            users.Add("Wayfarer's project host");
        }
        return users;
    }

    /// <summary>Forgets a kept JDK and drops what pointed at it on this machine (a project choice falls back to the
    /// project's requirement; the tooling JDK to the usual search); false when no kept JDK has that name.</summary>
    public bool Remove(string name, ProjectJdkChoices? choices)
    {
        bool removed = Remove(name);
        if (removed)
        {
            choices?.Forget(name);
            lock (gate)
            {
                if (string.Equals(tooling, name, StringComparison.OrdinalIgnoreCase))
                {
                    tooling = null;
                    Save();
                }
            }
        }
        return removed;
    }

    /// <summary>The folder a downloaded JDK may be deleted with: the folder under <paramref name="jdksFolder"/> holding
    /// its home, when Wayfarer downloaded it there; null for any other JDK, whose files are never deleted.</summary>
    public static string? DeletableFolder(Jdk jdk, string? jdksFolder = null)
    {
        string root = Path.GetFullPath(jdksFolder ?? JdkDownloader.DefaultFolder);
        if (jdk.Origin != JdkOrigin.Downloaded || !PathNames.Within(jdk.Home, root) || PathNames.Same(jdk.Home, root))
        {
            return null;
        }
        string relative = Path.GetRelativePath(root, jdk.Home);
        return Path.Combine(root, relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0]);
    }

    /// <summary>A JDK's sources archive, or null.</summary>
    public static string? SourcesOf(string home)
    {
        foreach (string candidate in new[] { Path.Combine(home, "lib", "src.zip"), Path.Combine(home, "src.zip") })
        {
            if (System.IO.File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>Forgets a kept JDK, leaving its files alone; false when no kept JDK has that name.</summary>
    public bool Remove(string name)
    {
        lock (gate)
        {
            Reload();
            int before = kept.Count;
            kept = [.. kept.Where(jdk => !string.Equals(jdk.Name, name, StringComparison.OrdinalIgnoreCase))];
            if (kept.Count == before)
            {
                return false;
            }
            Save();
            return true;
        }
    }

    /// <summary>The name IntelliJ would suggest for a JDK: its distribution and feature release, such as
    /// <c>temurin-21</c> or <c>corretto-17</c>.</summary>
    public static string SuggestName(string? vendor, int feature) => $"{Distribution(vendor)}-{feature}";

    /// <summary>The short name of a distribution, from the <c>IMPLEMENTOR</c> its <c>release</c> file names; a short
    /// name (as a project's requirement writes it) is itself.</summary>
    public static string Distribution(string? vendor)
    {
        string v = vendor?.Trim().ToLowerInvariant() ?? string.Empty;
        if (Distributions.Contains(v))
        {
            return v;
        }
        return v switch
        {
            _ when v.Contains("adoptium", StringComparison.Ordinal) || v.Contains("temurin", StringComparison.Ordinal) => "temurin",
            _ when v.Contains("adoptopenjdk", StringComparison.Ordinal) => "adopt",
            _ when v.Contains("amazon", StringComparison.Ordinal) => "corretto",
            _ when v.Contains("azul", StringComparison.Ordinal) => "zulu",
            _ when v.Contains("bellsoft", StringComparison.Ordinal) => "liberica",
            _ when v.Contains("microsoft", StringComparison.Ordinal) => "ms",
            _ when v.Contains("jetbrains", StringComparison.Ordinal) => "jbr",
            _ when v.Contains("graalvm", StringComparison.Ordinal) => "graalvm",
            _ when v.Contains("international business machines", StringComparison.Ordinal) || v.StartsWith("ibm", StringComparison.Ordinal) => "semeru",
            _ when v.Contains("sap", StringComparison.Ordinal) => "sapmachine",
            _ when v.Contains("alibaba", StringComparison.Ordinal) => "dragonwell",
            _ when v.Contains("tencent", StringComparison.Ordinal) => "kona",
            _ when v.Contains("oracle", StringComparison.Ordinal) => "openjdk",
            _ => "jdk",
        };
    }

    private static readonly HashSet<string> Distributions =
        ["temurin", "adopt", "corretto", "zulu", "liberica", "ms", "jbr", "graalvm", "semeru", "sapmachine", "dragonwell", "kona", "openjdk", "jdk"];

    /// <summary>The Java SDKs JetBrains products' <c>jdk.table.xml</c> files name, newest product first, each name
    /// once, with <c>$USER_HOME$</c> expanded. Non-Java SDKs (Python, Android, …) are left out.</summary>
    public static IReadOnlyList<(string Name, string Home)> IntelliJTable(string? configRoot)
    {
        List<(string Name, string Home)> found = [];
        if (configRoot is null || !Directory.Exists(configRoot))
        {
            return found;
        }
        IEnumerable<string> tables;
        try
        {
            tables = [.. Directory.GetDirectories(configRoot)
                .OrderByDescending(ProductVersionKey, StringComparer.Ordinal)
                .ThenByDescending(Path.GetFileName, StringComparer.Ordinal)
                .Select(product => Path.Combine(product, "options", "jdk.table.xml"))
                .Where(System.IO.File.Exists)];
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return found;
        }
        foreach (string table in tables)
        {
            foreach ((string name, string home) in ReadTable(table))
            {
                if (!found.Any(known => string.Equals(known.Name, name, StringComparison.Ordinal)))
                {
                    found.Add((name, home));
                }
            }
        }
        return found;
    }

    /// <summary>Extracts the trailing version from a JetBrains config folder name (e.g. <c>IntelliJIdea2025.3</c> →
    /// <c>2025.3</c>) so newer IDE versions sort ahead of older ones regardless of product name.</summary>
    internal static string ProductVersionKey(string directory)
    {
        string name = Path.GetFileName(directory);
        int i = name.Length;
        while (i > 0 && (char.IsAsciiDigit(name[i - 1]) || name[i - 1] == '.'))
        {
            i--;
        }
        return i < name.Length ? name[i..] : string.Empty;
    }

    private static IEnumerable<(string Name, string Home)> ReadTable(string table)
    {
        XmlDocument document = new() { XmlResolver = null };
        try
        {
            using XmlReader reader = XmlReader.Create(table, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document.Load(reader);
        }
        catch (Exception unreadable) when (unreadable is XmlException or IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (XmlElement jdk in document.GetElementsByTagName("jdk").OfType<XmlElement>())
        {
            string? type = Value(jdk, "type");
            string? name = Value(jdk, "name");
            string? home = Value(jdk, "homePath");
            if ((type is null || type == "JavaSDK") && name is { Length: > 0 } && home is { Length: > 0 })
            {
                string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                yield return (name, Path.GetFullPath(home.Replace("$USER_HOME$", user, StringComparison.Ordinal)));
            }
        }
    }

    private static string? Value(XmlElement parent, string child) =>
        parent.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.Name == child)?.GetAttribute("value") is { Length: > 0 } value ? value : null;

    /// <summary>A home as the table holds it: a link (a version manager's <c>current</c>, a junction) followed to its
    /// final target; the home as given when it is no link or cannot be read.</summary>
    public static string Resolved(string home)
    {
        try
        {
            return new DirectoryInfo(home).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? home;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return home;
        }
    }

    /// <summary><paramref name="wanted"/> where it is free, else with the full version, else numbered.</summary>
    private static string Unique(string wanted, ToolingJvm jvm, HashSet<string> taken)
    {
        if (!taken.Contains(wanted))
        {
            return wanted;
        }
        string versioned = $"{Distribution(jvm.Vendor)}-{jvm.Version}";
        if (!taken.Contains(versioned))
        {
            return versioned;
        }
        for (int n = 2; ; n++)
        {
            if (!taken.Contains($"{versioned} ({n})"))
            {
                return $"{versioned} ({n})";
            }
        }
    }

    private static (List<Kept> Kept, string? Tooling) Load(string? file)
    {
        if (file is null || !System.IO.File.Exists(file))
        {
            return ([], null);
        }
        try
        {
            Table? table = JsonSerializer.Deserialize<Table>(System.IO.File.ReadAllText(file), JsonOptions);
            return ([.. (table?.Jdks ?? []).Where(jdk => jdk is { Name.Length: > 0, Home.Length: > 0 })], table?.Tooling is { Length: > 0 } name ? name : null);
        }
        catch (Exception unreadable) when (unreadable is JsonException or IOException or UnauthorizedAccessException)
        {
            return ([], null);
        }
    }

    private void Save()
    {
        if (File is null)
        {
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(File))!);
        AtomicFile.Write(File, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Table(1, kept, tooling), JsonOptions)));
        loaded = Stamp(File);
    }

    /// <summary>The table as another window last wrote it, read again just before a change is made to it, so two
    /// windows' changes both stand (read, change, write). Under the gate.</summary>
    private void Reload()
    {
        if (File is not null && System.IO.File.Exists(File))
        {
            (kept, tooling) = Load(File);
            loaded = Stamp(File);
        }
    }

    /// <summary>Reads the table again when another window changed it since. Under the gate.</summary>
    private void Refresh()
    {
        if (File is not null && Stamp(File) != loaded)
        {
            Reload();
        }
    }

    private static DateTime Stamp(string? file)
    {
        try
        {
            return file is not null && System.IO.File.Exists(file) ? System.IO.File.GetLastWriteTimeUtc(file) : default;
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return default;
        }
    }

    private sealed record Kept(string Name, string Home, JdkOrigin Origin);

    private sealed record Table(int Schema, IReadOnlyList<Kept>? Jdks, string? Tooling = null);
}

/// <summary>Where JDKs are looked for on disk: the configured tooling JVM, <c>JAVA_HOME</c>, the <c>java</c> on
/// <c>PATH</c>, then the folders installers and version managers use.</summary>
public static class JdkScanner
{
    /// <summary>Every candidate home, preferred ones first; not yet checked to hold a JDK.</summary>
    public static IEnumerable<string> Candidates() => Preferred().Concat(Installed());

    /// <summary>The homes the person points at: <c>JAVA_HOME</c>, then <c>PATH</c>. A tooling JDK chosen by name is in
    /// the table already, and an older setting's path is registered by the resolver that reads it.</summary>
    public static IEnumerable<string> Preferred()
    {
        ShellReady.Await();
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } javaHome)
        {
            yield return javaHome;
        }
        if (OnPath() is { } onPath)
        {
            yield return onPath;
        }
    }

    /// <summary>JDK homes in the folders installers and version managers use.</summary>
    public static IEnumerable<string> Installed()
    {
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        List<string> parents =
        [
            Path.Combine(user, ".jdks"),
            Path.Combine(user, ".sdkman", "candidates", "java"),
            Path.Combine(user, ".asdf", "installs", "java"),
            Path.Combine(user, ".local", "share", "mise", "installs", "java"),
            Path.Combine(user, ".gradle", "jdks"),
        ];
        if (OperatingSystem.IsWindows())
        {
            foreach (string programs in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) }.Where(p => p.Length > 0))
            {
                parents.AddRange(new[] { "Java", "Eclipse Adoptium", "Amazon Corretto", "Microsoft", "Zulu", "BellSoft", "Semeru" }.Select(vendor => Path.Combine(programs, vendor)));
            }
            string scoop = Environment.GetEnvironmentVariable("SCOOP") is { Length: > 0 } root ? root : Path.Combine(user, "scoop");
            parents.AddRange(Children(Path.Combine(scoop, "apps")));
            parents.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mise", "installs", "java"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            foreach (string bundle in Children("/Library/Java/JavaVirtualMachines").Concat(Children(Path.Combine(user, "Library", "Java", "JavaVirtualMachines"))))
            {
                yield return Path.Combine(bundle, "Contents", "Home");
            }
        }
        else
        {
            parents.Add("/usr/lib/jvm");
            parents.Add("/usr/java");
            parents.Add("/opt/java");
        }
        foreach (string parent in parents)
        {
            foreach (string child in Children(parent))
            {
                yield return child;
            }
        }
    }

    /// <summary>The folder JetBrains products keep their configuration folders in.</summary>
    public static string IntelliJConfig()
    {
        ShellReady.Await();
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "JetBrains");
        }
        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(user, "Library", "Application Support", "JetBrains");
        }
        string config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(user, ".config");
        return Path.Combine(config, "JetBrains");
    }

    /// <summary>The home of the first <c>java</c> on <c>PATH</c> that has one, through any links and version managers' shims;
    /// null for none.</summary>
    public static string? OnPath()
    {
        ShellReady.Await();
        string name = OperatingSystem.IsWindows() ? "java.exe" : "java";
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(folder.Trim('"'), name);
            if (!File.Exists(candidate))
            {
                continue;
            }
            if (HomeOf(candidate) is { } home)
            {
                return home;
            }
        }
        return null;
    }

    /// <summary>The homes launchers said when asked, by the launcher as it was: asking starts a JVM.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Launcher, DateTime Written), string?> Said = new();

    /// <summary>The launchers that did not answer in time, how long each was given and when that ended. That is no answer: a busy machine may only have been slow.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Launcher, DateTime Written), (TimeSpan Given, long Ended)> Silent = new();

    /// <summary>How long a launcher has to start its JVM and answer.</summary>
    private static readonly TimeSpan AskLimit = TimeSpan.FromSeconds(10);

    /// <summary>How long one that did not answer is left alone, so that one that never does holds up no more than a look now and then.</summary>
    private static readonly TimeSpan AskAgainAfter = TimeSpan.FromMinutes(1);

    /// <summary>The home of the JDK a <c>java</c> starts. One in no JDK's folder is a launcher of another program's (mise's,
    /// asdf's and scoop's shims, Oracle's javapath), and only the Java it starts knows its home.</summary>
    /// <param name="launcher">The <c>java</c>.</param>
    /// <param name="limit">How long it has to answer; <see cref="AskLimit"/> unless said.</param>
    internal static string? HomeOf(string launcher, TimeSpan? limit = null)
    {
        // The folders on the way are links too, not only the file: Arch's /usr/bin/java leads to
        // /usr/lib/jvm/default-runtime/bin/java, whose default-runtime is itself a link to the JDK's own folder.
        string resolved = PathNames.Canonical(launcher);
        return Path.GetDirectoryName(Path.GetDirectoryName(resolved)) is { } home && JdkRelease.At(home) is not null
            ? home
            // The shim's answer depends on the shell's environment, and takes a JVM's start: none is asked for, nor kept,
            // before it stands.
            : !ShellReady.Landed.IsCompleted ? null
            : Ask((launcher, File.GetLastWriteTimeUtc(launcher)), limit ?? AskLimit);
    }

    private static string? Ask((string Launcher, DateTime Written) asked, TimeSpan limit)
    {
        if (Said.TryGetValue(asked, out string? said)) return said;
        if (Silent.TryGetValue(asked, out (TimeSpan Given, long Ended) before) && before.Given >= limit && Stopwatch.GetElapsedTime(before.Ended) < AskAgainAfter) return null;
        (bool isAnswered, string? home) = Ask(asked.Launcher, limit);
        if (isAnswered) Said[asked] = home;
        else Silent[asked] = (limit, Stopwatch.GetTimestamp());
        return home;
    }

    /// <summary>Whether a launcher answered in time, and the home it said, if any.</summary>
    private static (bool IsAnswered, string? Home) Ask(string launcher, TimeSpan limit)
    {
        try
        {
            ProcessStartInfo start = ChildProcesses.Command(launcher, ["-XshowSettings:properties", "-version"],
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            start.RedirectStandardOutput = start.RedirectStandardError = true;
            using Process java = Process.Start(start)!;
            Task<string> output = java.StandardOutput.ReadToEndAsync(), errors = java.StandardError.ReadToEndAsync();
            if (!java.WaitForExit(limit))
            {
                ChildProcesses.Kill(java);
                return (false, null);
            }
            string? home = (errors.GetAwaiter().GetResult() + "\n" + output.GetAwaiter().GetResult()).Split('\n')
                .Select(line => line.Trim()).FirstOrDefault(line => line.StartsWith("java.home = ", StringComparison.Ordinal))?["java.home = ".Length..];
            if (home is null) return (true, null);
            // A JDK 8 runs on the JRE inside it.
            if (Path.GetFileName(Path.TrimEndingDirectorySeparator(home)) == "jre" && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(home)) is { } outer
                && JdkRelease.At(outer) is not null) return (true, outer);
            return (true, JdkRelease.At(home) is not null ? home : null);
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return (true, null);
        }
    }

    internal static IEnumerable<string> Children(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetDirectories(folder) : [];
        }
        catch (Exception unreadable) when (unreadable is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
