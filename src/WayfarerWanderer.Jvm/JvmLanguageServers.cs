using System.Diagnostics;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>Thrown when a language's server is not installed on this machine.</summary>
public sealed class LanguageServerMissingException(string language, string message) : InvalidOperationException(message)
{
    public string Language { get; } = language;
}

/// <summary>JetBrains' preview launcher refused to start because its build expired.</summary>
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
            string? configured = Environment.GetEnvironmentVariable(JdtlsInstalls.Variable);
            if (!string.IsNullOrEmpty(configured))
            {
                string full = Path.GetFullPath(configured);
                if (JdtlsInstalls.IsInstall(full)) return full;
            }
            return JdtlsInstalls.Newest(JdtlsInstalls.Folder)
                ?? VsCodeExtension("redhat.java", JdtlsInstalls.IsInstall);
        }
        return null;
    }

    /// <summary>Whether a valid language server is installed for <paramref name="language"/>.</summary>
    public static bool IsInstalled(string language) => TryFindHome(language) is not null;

    /// <summary>The JDT LS directory that holds <c>plugins/</c>.</summary>
    public static string JdtHome()
    {
        if (TryFindHome("java") is { } home) return home;
        string? configured = Environment.GetEnvironmentVariable(JdtlsInstalls.Variable);
        string message = !string.IsNullOrEmpty(configured)
            ? $"{JdtlsInstalls.Variable} points to '{configured}', which does not contain Eclipse JDT LS. Update or unset it, or unpack Eclipse JDT LS into {Path.Combine(JdtlsInstalls.Folder, "<version>")}."
            : $"Unpack Eclipse JDT LS into {Path.Combine(JdtlsInstalls.Folder, "<version>")}, or set {JdtlsInstalls.Variable} to its directory.";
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

    public static ProcessStartInfo Command(string language, string root, string state)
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
            try { runtime = ToolingJvms.Find().Java; }
            catch (ToolingJvmMissingException) { }
        }
        runtime ??= Environment.GetEnvironmentVariable("JAVA_HOME") is string jdk ? Path.Combine(jdk, "bin", java) : java;
        string config = Path.Combine(jdt, OperatingSystem.IsWindows() ? "config_win" : OperatingSystem.IsMacOS() ? "config_mac" : "config_linux");
        string jar = Directory.GetFiles(Path.Combine(jdt, "plugins"), "org.eclipse.equinox.launcher_*.jar").Single();
        return ChildProcesses.Command(runtime,
            ["-Xms64m", "-Xmx1G",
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
