using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>Builds the small JDT LS extension in <c>Jdtls/</c>, which makes the server's projects, against the user's
/// installed server, so no Eclipse binary is redistributed. The jar is cached per server build and source revision.</summary>
internal static class JdtlsKotlinBundle
{
    /// <summary>The Java the extension is compiled for, as its manifest says.</summary>
    private const int Release = 21;

    private static readonly SemaphoreSlim Gate = new(1);

    public static string Cache =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "wayfarer", "jdtls-bundles");

    /// <summary>Why the extension cannot be built, for a test of what then happens; null builds it.</summary>
    internal static string? Broken { get; set; }

    public static async Task<string> EnsureAsync(string jdtHome, CancellationToken cancel)
    {
        if (Broken is { } broken) throw new InvalidOperationException(broken);
        string source = Path.Combine(AppContext.BaseDirectory, "Jdtls");
        string plugins = Path.Combine(jdtHome, "plugins");
        string core = Directory.GetFiles(plugins, "org.eclipse.jdt.ls.core_*.jar").Single();
        string[] inputs = [.. Directory.GetFiles(source).Order(StringComparer.Ordinal)];
        StringBuilder identity = new(Path.GetFileName(core));
        foreach (string input in inputs) identity.Append('\0').Append(await File.ReadAllTextAsync(input, cancel).ConfigureAwait(false));
        string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToString())))[..16];
        string jar = Path.Combine(Cache, key, "wayfarer-kotlin.jar");
        if (File.Exists(jar)) return jar;

        await Gate.WaitAsync(cancel).ConfigureAwait(false);
        string work = Directory.CreateTempSubdirectory("wayfarer-jdtls-").FullName;
        try
        {
            if (File.Exists(jar)) return jar;
            string classes = Path.Combine(work, "classes");
            string javac = Javac(jdtHome);
            ProcessResult compiled = await new ChildProcessRunner().RunAsync(ChildProcesses.Command(javac,
                ["--release", Release.ToString(System.Globalization.CultureInfo.InvariantCulture), "-nowarn", "-d", classes, "-cp", Path.Combine(plugins, "*"),
                 .. inputs.Where(path => path.EndsWith(".java", StringComparison.Ordinal))], work), cancellationToken: cancel).ConfigureAwait(false);
            if (compiled.ExitCode != 0)
                throw new InvalidOperationException("Could not build Wayfarer's JDT LS extension: " +
                    string.Join(Environment.NewLine, compiled.Output.TakeLast(8).Select(line => line.Line)));

            string staged = Path.Combine(work, "wayfarer-kotlin.jar");
            using (ZipArchive archive = ZipFile.Open(staged, ZipArchiveMode.Create))
            {
                // The manifest leads the archive, as the OSGi framework expects.
                archive.CreateEntryFromFile(Path.Combine(source, "MANIFEST.MF"), "META-INF/MANIFEST.MF");
                foreach (string xml in inputs.Where(path => path.EndsWith(".xml", StringComparison.Ordinal)))
                    archive.CreateEntryFromFile(xml, Path.GetFileName(xml));
                foreach (string file in Directory.EnumerateFiles(classes, "*.class", SearchOption.AllDirectories))
                    archive.CreateEntryFromFile(file, Path.GetRelativePath(classes, file).Replace('\\', '/'));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(jar)!);
            File.Move(staged, jar, overwrite: true);
            return jar;
        }
        finally
        {
            Gate.Release();
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    /// <summary>The compiler of a JDK Wayfarer knows: one new enough to run the server, whose plugins are its classpath, else
    /// any that compiles the extension (the server may run on a JRE of its own, newer than every JDK here).</summary>
    private static string Javac(string jdtHome)
    {
        string name = OperatingSystem.IsWindows() ? "javac.exe" : "javac";
        JdkEnvironment jdks = JdkEnvironment.Current;
        int needed = Math.Max(Release, JdtlsInstall.Read(jdtHome, JdtlsSource.Folder).RequiredJava);
        foreach (int least in new[] { needed, Release })
        {
            try
            {
                string javac = Path.Combine(jdks.FindTooling(least).Home, "bin", name);
                if (File.Exists(javac)) return javac;
            }
            catch (ToolingJvmMissingException)
            {
                // A JRE may be all that is new enough: the next, or any in the table, may have a compiler.
            }
        }
        return jdks.ToolingJvms().Where(jvm => jvm.Feature >= Release).OrderByDescending(jvm => jvm.Feature)
            .Select(jvm => Path.Combine(jvm.Home, "bin", name)).FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException($"Building it needs a JDK {Release} or newer with javac. Add one in File › Project Structure › JDKs.");
    }
}
