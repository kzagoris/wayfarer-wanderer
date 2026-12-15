using System.Diagnostics;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>Thrown when a language's server is not installed on this machine.</summary>
public sealed class LanguageServerMissingException(string language, string message) : InvalidOperationException(message)
{
    public string Language { get; } = language;
}

/// <summary>JetBrains' preview launcher refused to start because its build expired.</summary>
/// <summary>A language server was stopped for the memory it held as it started (<see cref="HelperWatchdog"/>).</summary>
public sealed class LanguageServerHeldTooMuchException(HelperOverMemory over, Exception inner) : IOException(over.Message + ", and was stopped.", inner)
{
    public HelperOverMemory Over { get; } = over;
}

public sealed class KotlinLanguageServerExpiredException(string home, Exception inner)
    : IOException("The JetBrains Kotlin language server build has expired. Update it to start Kotlin code intelligence.", inner)
{
    public string Home { get; } = home;
}

/// <summary>Uses user-installed or user-downloaded servers. No language-server binary or license is redistributed.</summary>
public static class JvmLanguageServers
{
    private static string? VsCodeExtension(string prefix, Func<string, bool> isValid)
    {
        string extensions = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vscode", "extensions");
        if (!Directory.Exists(extensions)) return null;
        foreach (string extension in Directory.GetDirectories(extensions, prefix + "-*").OrderDescending(StringComparer.Ordinal))
        {
            string server = Path.Combine(extension, "server");
            if (isValid(server)) return server;
        }
        return null;
    }

    /// <summary>Finds a valid installed server directory for <paramref name="language"/> (<c>"java"</c> or
    /// <c>"kotlin"</c>), or null when none is installed. Invalid overrides or incomplete VS Code extensions are
    /// skipped rather than returned.</summary>
    public static string? TryFindHome(string language)
    {
        if (language == "kotlin")
        {
            return KotlinServerInstalls.OverrideHome()
                ?? KotlinServerInstalls.Newest(KotlinServerInstalls.Folder)
                ?? VsCodeExtension("jetbrains.kotlin-server", KotlinServerInstalls.IsInstall);
        }
        if (language == "java")
        {
            return JdtlsInstalls.Find()?.Home;
        }
        return null;
    }

    /// <summary>VS Code's <c>redhat.java</c> server folder, the newest extension first, or null.</summary>
    internal static string? VsCodeJdtls() => VsCodeExtension("redhat.java", JdtlsInstalls.IsInstall);

    /// <summary>Whether a valid language server is installed for <paramref name="language"/>.</summary>
    public static bool IsInstalled(string language) => TryFindHome(language) is not null;

    /// <summary>The JDT LS directory that holds <c>plugins/</c>.</summary>
    public static string JdtHome()
    {
        if (TryFindHome("java") is { } home) return home;
        string? configured = Environment.GetEnvironmentVariable(JdtlsInstalls.Variable);
        string message = !string.IsNullOrEmpty(configured)
            ? $"{JdtlsInstalls.Variable} points to '{configured}', which does not contain Eclipse JDT LS. Update or unset it, or unpack Eclipse JDT LS into {Path.Combine(JdtlsInstalls.Folder, "<version>")}."
            : JdtlsInstalls.Preference.Choice switch
            {
                JavaLanguageServerChoice.VsCode => "Settings ask for VS Code's redhat.java extension, which is not installed. Choose Automatic in Settings | Java Language Server, or install the extension.",
                JavaLanguageServerChoice.Folder => $"Settings ask for the Java language server in '{JdtlsInstalls.Preference.Folder}', which does not contain Eclipse JDT LS. Choose another in Settings | Java Language Server.",
                _ => $"Unpack Eclipse JDT LS into {Path.Combine(JdtlsInstalls.Folder, "<version>")}, or set {JdtlsInstalls.Variable} to its directory.",
            };
        throw new LanguageServerMissingException("java", message);
    }

    /// <summary>The Kotlin language server directory that holds <c>bin/intellij-server</c>.</summary>
    public static string KotlinHome()
    {
        if (TryFindHome("kotlin") is { } home) return home;
        string? configured = Environment.GetEnvironmentVariable(KotlinServerInstalls.Variable);
        string message = !string.IsNullOrEmpty(configured)
            ? $"{KotlinServerInstalls.Variable} points to '{configured}', which does not contain JetBrains kotlin-lsp. Update or unset it, or unpack kotlin-lsp into {Path.Combine(KotlinServerInstalls.Folder, "<version>")}."
            : $"Unpack the language server into {Path.Combine(KotlinServerInstalls.Folder, "<version>")}, or set {KotlinServerInstalls.Variable} to its directory.";
        throw new LanguageServerMissingException("kotlin", message);
    }

    /// <summary>Identifies the installed JDT LS version so a cached OSGi configuration is refreshed after an upgrade.</summary>
    internal static string JdtInstallationFingerprint()
    {
        string jdt = JdtHome();
        string jar = Directory.GetFiles(Path.Combine(jdt, "plugins"), "org.eclipse.equinox.launcher_*.jar").Single();
        return $"{Path.GetFullPath(jdt)}|{Path.GetFileName(jar)}";
    }

    public static ProcessStartInfo Command(string language, string root, string state, JdkEnvironment? environment = null,
        WorkspaceSnapshot? snapshot = null)
    {
        if (language == "kotlin")
        {
            return ChildProcesses.Command(KotlinServerInstalls.Launcher(KotlinHome()), ["--stdio", "--system-path", state], root);
        }

        string jdt = JdtHome();
        string java = OperatingSystem.IsWindows() ? "java.exe" : "java";
        string bundled = Path.Combine(Path.GetDirectoryName(jdt)!, "jre");
        string? runtime = Directory.Exists(bundled)
            ? Directory.EnumerateFiles(bundled, java, SearchOption.AllDirectories).FirstOrDefault()
            : null;
        if (runtime is null)
        {
            // A JDT LS without its own JRE runs on a JDK Wayfarer knows that meets every one of its plugins: JDT LS 1.63 on
            // Java 24 starts, then cannot resolve its bundles and ends.
            int required = JdtlsInstall.Read(jdt, JdtlsSource.Folder).RequiredJava;
            try { runtime = (environment ?? JdkEnvironment.Current).FindTooling(required).Java; }
            catch (ToolingJvmMissingException)
            {
                throw new IOException($"Eclipse JDT LS in {jdt} needs Java {required} or newer to run, and Wayfarer found no such JDK. "
                    + "Add one in File › Project Structure › JDKs, or choose another server in Settings | Java Language Server.");
            }
        }
        runtime ??= Environment.GetEnvironmentVariable("JAVA_HOME") is string jdk ? Path.Combine(jdk, "bin", java) : java;
        string config = Path.Combine(jdt, OperatingSystem.IsWindows() ? "config_win" : OperatingSystem.IsMacOS() ? "config_mac" : "config_linux");
        string jar = Directory.GetFiles(Path.Combine(jdt, "plugins"), "org.eclipse.equinox.launcher_*.jar").Single();
        string? lombok = JdtlsLombok.Jar(snapshot, JdtlsLombok.Bundled());
        return ChildProcesses.Command(runtime,
            [.. HelperFolders.JvmOptions(), .. lombok is null ? Array.Empty<string>() : ["-javaagent:" + lombok], "-Xms64m", "-Xmx1G",
             "-XX:+UseG1GC", "-XX:+UseStringDeduplication",
             "-XX:GCTimeRatio=4", "-XX:AdaptiveSizePolicyWeight=90",
             "-XX:MinHeapFreeRatio=10", "-XX:MaxHeapFreeRatio=25",
             "-Dsun.zip.disableMemoryMapping=true",
             "-Djdk.xml.maxGeneralEntitySizeLimit=0", "-Djdk.xml.totalEntitySizeLimit=0",
             "-Declipse.application=org.eclipse.jdt.ls.core.id1", "-Dosgi.bundles.defaultStartLevel=4",
             "-Declipse.product=org.eclipse.jdt.ls.core.product", "-Dosgi.sharedConfiguration.area=" + config,
             "-Dosgi.sharedConfiguration.area.readOnly=true", "-Dosgi.configuration.cascaded=true",
             // Eclipse metadata (.project, .classpath, .settings) stays in the server's data folder, not the user's tree.
             "-Djava.import.generatesMetadataFilesAtProjectRoot=false",
             "--add-modules=ALL-SYSTEM", "--add-opens=java.base/java.util=ALL-UNNAMED", "--add-opens=java.base/java.lang=ALL-UNNAMED",
             "-jar", jar, "-configuration", Path.Combine(state, "configuration"), "-data", Path.Combine(state, "workspace")], root);
    }
}

/// <summary>Eclipse JDT LS installs unpacked into Wayfarer's own folder, one per version:
/// <c>~/.local/share/wayfarer/jdtls/&lt;version&gt;/</c> on Linux, the local application data folder elsewhere.
/// <see cref="Variable"/> overrides the folder; VS Code's <c>redhat.java</c> extension is the fallback.</summary>
public static class JdtlsInstalls
{
    public const string Variable = "WAYFARER_JDTLS_HOME";

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wayfarer", "jdtls");

    public static bool IsInstall(string home)
    {
        string plugins = Path.Combine(home, "plugins");
        return Directory.Exists(plugins) && Directory.EnumerateFiles(plugins, "org.eclipse.equinox.launcher_*.jar").Any();
    }

    /// <summary>The highest version under <paramref name="folder"/> that holds a JDT LS launcher, or null.</summary>
    public static string? Newest(string folder) =>
        Directory.Exists(folder)
            ? Directory.GetDirectories(folder)
                .Select(home => (home, version: Version.TryParse(Path.GetFileName(home), out var v) ? v : null))
                .Where(entry => entry.version is not null && IsInstall(entry.home))
                .OrderByDescending(entry => entry.version)
                .Select(entry => entry.home)
                .FirstOrDefault()
            : null;

    /// <summary>Which JDT LS the person chose in Settings; the variable, where set to an install, still wins.</summary>
    public static JdtlsPreference Preference { get; set; } = new(JavaLanguageServerChoice.Automatic, null);

    /// <summary>The JDT LS to start: <see cref="Variable"/>'s, else the one <see cref="Preference"/> names. Automatic takes
    /// the newer of Wayfarer's own copy and VS Code's, Wayfarer's on a tie; a choice whose install is missing finds none.</summary>
    public static JdtlsInstall? Find() => Find(Preference, Folder, JvmLanguageServers.VsCodeJdtls);

    internal static JdtlsInstall? Find(JdtlsPreference preference, string wayfarerFolder, Func<string?> vsCode)
    {
        if (Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } configured)
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
            if (IsInstall(full)) return JdtlsInstall.Read(full, JdtlsSource.Variable);
        }
        JdtlsInstall? Own() => Newest(wayfarerFolder) is { } home ? JdtlsInstall.Read(home, JdtlsSource.Wayfarer) : null;
        JdtlsInstall? Code() => vsCode() is { } home ? JdtlsInstall.Read(home, JdtlsSource.VsCode) : null;
        switch (preference.Choice)
        {
            case JavaLanguageServerChoice.Wayfarer:
                return Own();
            case JavaLanguageServerChoice.VsCode:
                return Code();
            case JavaLanguageServerChoice.Folder:
                if (preference.Folder is not { Length: > 0 } folder) return null;
                string chosen = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
                return IsInstall(chosen) ? JdtlsInstall.Read(chosen, JdtlsSource.Folder) : null;
            default:
                JdtlsInstall? own = Own(), code = Code();
                if (own is null || code is null) return own ?? code;
                return code.Version is { } newer && own.Version is { } version && newer > version ? code : own;
        }
    }

    /// <summary>Wayfarer's own copy (the newest under <see cref="Folder"/>) and VS Code's, each where installed, for Settings.</summary>
    public static (JdtlsInstall? Wayfarer, JdtlsInstall? VsCode) Candidates() =>
        (Newest(Folder) is { } own ? JdtlsInstall.Read(own, JdtlsSource.Wayfarer) : null,
         JvmLanguageServers.VsCodeJdtls() is { } code ? JdtlsInstall.Read(code, JdtlsSource.VsCode) : null);
}

/// <summary>Which JDT LS Settings asks for.</summary>
public enum JavaLanguageServerChoice
{
    /// <summary>The newer of Wayfarer's own copy and VS Code's.</summary>
    Automatic,

    /// <summary>The copy Wayfarer downloads into its own folder.</summary>
    Wayfarer,

    /// <summary>VS Code's <c>redhat.java</c> extension's copy.</summary>
    VsCode,

    /// <summary>An unpacked JDT LS in a folder the person names.</summary>
    Folder,
}

public sealed record JdtlsPreference(JavaLanguageServerChoice Choice, string? Folder);

/// <summary>Where the JDT LS in use came from.</summary>
public enum JdtlsSource
{
    Variable,
    Wayfarer,
    VsCode,
    Folder,
}

/// <summary>A JDT LS install: its folder, where it came from, and the versions its plugin jars name: JDT LS itself, the VS
/// Code extension holding it, and the Gradle Tooling API Buildship reads builds with.</summary>
public sealed record JdtlsInstall(string Home, JdtlsSource Source, Version? Version, string? ExtensionVersion, Version? ToolingApi)
{
    public static JdtlsInstall Read(string home, JdtlsSource source)
    {
        string plugins = Path.Combine(home, "plugins");
        Version? PluginVersion(string prefix)
        {
            if (!Directory.Exists(plugins)) return null;
            return Directory.EnumerateFiles(plugins, prefix + "_*.jar")
                .Select(jar => JarVersion(Path.GetFileNameWithoutExtension(jar)[(prefix.Length + 1)..]))
                .Where(version => version is not null).Max();
        }
        string? extension = null;
        if (source == JdtlsSource.VsCode && Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(home))) is { } folder
            && folder.StartsWith("redhat.java-", StringComparison.Ordinal))
            extension = JarVersion(folder["redhat.java-".Length..])?.ToString();
        return new(home, source, PluginVersion("org.eclipse.jdt.ls.core"), extension, PluginVersion("org.gradle.toolingapi"));
    }

    /// <summary>The leading <c>major.minor.patch</c> of a plugin's or extension's version: <c>1.57.0.202602250925</c> as 1.57.0.</summary>
    internal static Version? JarVersion(string text)
    {
        string[] parts = text.Split('.', '-', '_');
        int[] numbers = [.. parts.TakeWhile(part => part.Length > 0 && part.All(char.IsAsciiDigit) && part.Length < 9).Take(3).Select(int.Parse)];
        return numbers.Length switch
        {
            >= 3 => new Version(numbers[0], numbers[1], numbers[2]),
            2 => new Version(numbers[0], numbers[1], 0),
            _ => null,
        };
    }

    /// <summary>The install as a person reads it: "JDT LS 1.57.0 from VS Code's redhat.java 1.53.0".</summary>
    public string Description
    {
        get
        {
            string server = Version is { } version ? $"JDT LS {version}" : "JDT LS";
            return Source switch
            {
                JdtlsSource.VsCode => ExtensionVersion is { } extension ? $"{server} from VS Code's redhat.java {extension}" : $"{server} from VS Code's redhat.java",
                JdtlsSource.Wayfarer => $"Wayfarer's {server}",
                JdtlsSource.Variable => $"{server} from {JdtlsInstalls.Variable}",
                _ => $"{server} from {Home}",
            };
        }
    }

    /// <summary>The newest Java version this install is known to import, from <see cref="JdtlsJavaSupport"/>; null when unknown.</summary>
    public int? KnownNewestJava => Version is { } version ? JdtlsJavaSupport.NewestJava(version) : null;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> RequiredJavas = new(PathNames.Comparer);

    /// <summary>The Java the install needs to run: the highest <c>osgi.ee</c> JavaSE version any of its plugins' manifests
    /// require (JDT LS 1.63's org.eclipse.jdt.launching needs 25 while its own core says 21), read once per install.</summary>
    public int RequiredJava => RequiredJavas.GetOrAdd(Home, JdtlsRuntime.RequiredJava);
}

/// <summary>What a JDT LS install needs to run, from its plugin jars' manifests.</summary>
internal static partial class JdtlsRuntime
{
    internal static int RequiredJava(string home)
    {
        string plugins = Path.Combine(home, "plugins");
        int required = JdkEnvironment.Minimum;
        if (!Directory.Exists(plugins)) return required;
        foreach (string jar in Directory.EnumerateFiles(plugins, "*.jar"))
        {
            try
            {
                using ZipEntries archive = ZipEntries.Open(jar);
                if (archive.Entry("META-INF/MANIFEST.MF") is not { } entry) continue;
                using StreamReader reader = new(entry.Open(ZipEntries.MostManifest));
                // Manifest lines wrap at 72 bytes, a continuation starting with a space.
                string manifest = reader.ReadToEnd().Replace("\r\n ", "").Replace("\n ", "");
                foreach (System.Text.RegularExpressions.Match match in JavaSe().Matches(manifest))
                    if (int.TryParse(match.Groups["java"].Value, out int java) && java > required && java < 100) required = java;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // An unreadable jar says nothing of the Java the install needs.
            }
        }
        return required;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"osgi\.ee=JavaSE\)\(version=(?<java>[0-9]+)|\bJavaSE-(?<java>[0-9]+)\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex JavaSe();
}

/// <summary>Which Java versions a JDT LS release imports. Buildship reads a Gradle build's Java level through the Gradle
/// Tooling API bundled in JDT LS, which fails on a level newer than its <c>JavaVersion</c> enum knows
/// (eclipse-jdtls/eclipse.jdt.ls#3889, #3926): JDT LS 1.57 knows up to 26, 1.62 added 27. A release past the newest row
/// imports at least that row's Java and is not known to fail on a newer one.</summary>
public static class JdtlsJavaSupport
{
    /// <summary>From each release on, the newest Java it imports, oldest first.</summary>
    internal static readonly (Version From, int NewestJava)[] Rows =
    [
        (new(1, 57, 0), 26),
        (new(1, 62, 0), 27),
    ];

    /// <summary>The newest Java <paramref name="jdtls"/> imports; null for a release before the table.</summary>
    public static int? NewestJava(Version jdtls) =>
        Rows.LastOrDefault(row => jdtls >= row.From) is { From: not null } row ? row.NewestJava : null;

    /// <summary>Whether the table says <paramref name="jdtls"/> cannot import Java <paramref name="feature"/>: only a release
    /// before the table's newest row can be known too old.</summary>
    public static bool KnownTooOld(Version jdtls, int feature) =>
        jdtls < Rows[^1].From && NewestJava(jdtls) is int newest && feature > newest;

    /// <summary>Whether the table says <paramref name="jdtls"/> imports Java <paramref name="feature"/>.</summary>
    public static bool KnownToImport(Version jdtls, int feature) => NewestJava(jdtls) is int newest && feature <= newest;
}

/// <summary>Kotlin servers the user unpacked into Wayfarer's own folder, one per version:
/// <c>~/.local/share/wayfarer/kotlin-lsp/&lt;version&gt;/</c> on Linux, the local application data folder elsewhere.
/// The variable overrides the folder; a VS Code extension is the last resort.</summary>
public static class KotlinServerInstalls
{
    public const string Variable = "WAYFARER_KOTLIN_LSP_HOME";

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wayfarer", "kotlin-lsp");

    public static string Launcher(string home) =>
        Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "intellij-server.exe" : "intellij-server");

    public static bool IsInstall(string home) => File.Exists(Launcher(home));

    /// <summary>The explicitly configured installation, if it has a launcher.</summary>
    public static string? OverrideHome()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } configured) return null;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
        return IsInstall(full) ? full : null;
    }

    /// <summary>The highest version under <paramref name="folder"/> that has a launcher, or null.</summary>
    public static string? Newest(string folder) =>
        Directory.Exists(folder)
            ? Directory.GetDirectories(folder)
                .Select(home => (home, version: Version.TryParse(Path.GetFileName(home), out var v) ? v : null))
                .Where(entry => entry.version is not null && IsInstall(entry.home))
                .OrderByDescending(entry => entry.version)
                .Select(entry => entry.home)
                .FirstOrDefault()
            : null;
}
