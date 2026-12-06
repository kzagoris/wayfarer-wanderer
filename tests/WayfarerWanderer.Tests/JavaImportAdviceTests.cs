using System.Text.Json;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Telling why the Java editor cannot see a build's libraries: the rules over JDT LS's log and classpath, the table
/// of the Java each JDT LS imports, which JDT LS Automatic starts, and the advice and prompt made from them.</summary>
public sealed class JavaImportAdviceTests
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "untitled2");

    /// <summary>JDT LS 1.57's forwarded log entry for a Java 27 Gradle build, its time in Greek as on the machine it came from.</summary>
    private const string TooOldEntry =
        "6 Δεκ 2026, 10:56:14\u202fπ.μ. Project configurator 'org.eclipse.buildship.configurators.base' failed to configure project 'untitled2'\n"
        + "java.lang.IllegalArgumentException: Cannot convert string value 'VERSION_27' to an enum value of type 'org.gradle.api.JavaVersion' "
        + "(valid case insensitive values: VERSION_1_1, VERSION_1_8, VERSION_1_10, VERSION_11, VERSION_25, VERSION_26, VERSION_HIGHER)\r\n"
        + "\tat org.gradle.tooling.internal.adapter.ProtocolToModelAdapter.toEnum(ProtocolToModelAdapter.java:290)";

    [Fact]
    public void BuildshipFailingOnAJavaVersionNamesTheServerTooOld()
    {
        JdtImportHealth health = new(Snapshot(27));
        Assert.True(health.Observe("window/logMessage", Note(TooOldEntry)));
        JavaImportProblem problem = Assert.Single(health.Problems);
        Assert.Equal(new ServerTooOldForJava(27, 26), problem.Cause);
        Assert.Equal("The Java language server can't read untitled2's Java 27 build. It reads Java up to 26.", problem.Summary);
        Assert.DoesNotContain("Δεκ", problem.Summary);
        Assert.NotNull(health.ProblemFor(Path.Combine(root, "src", "main", "java", "Application.java")));
    }

    [Fact]
    public void AnyOtherBuildshipConfiguratorFailureSaysItsException()
    {
        JdtImportHealth health = new(Snapshot(21));
        Assert.True(health.Observe("window/logMessage", Note(
            "Dec 6, 2026, 10:56:14 AM Project configurator 'org.eclipse.buildship.configurators.base' failed to configure project 'untitled2'\n"
            + "java.lang.NullPointerException: Cannot invoke \"String.length()\" because \"name\" is null\n\tat a.b.C.d(C.java:1)")));
        JavaImportProblem problem = Assert.Single(health.Problems);
        Assert.Null(problem.Cause);
        Assert.Equal("Buildship couldn't configure untitled2. Cannot invoke \"String.length()\" because \"name\" is null", problem.Summary);
    }

    [Fact]
    public void AClasspathWithoutMostLibrariesIsAProblemALogCauseStandsOver()
    {
        WorkspaceSnapshot snapshot = Snapshot(27);
        JvmModule module = snapshot.Modules[0];

        JdtImportHealth healthy = new(snapshot);
        Assert.False(healthy.ObserveClasspath(module, 30, 40));
        Assert.False(healthy.ObserveClasspath(module, 0, 0));
        Assert.Empty(healthy.Problems);

        JdtImportHealth silent = new(snapshot);
        Assert.True(silent.ObserveClasspath(module, 0, 47));
        JavaImportProblem missing = Assert.Single(silent.Problems);
        Assert.Equal(new LibrariesMissing(0, 47), missing.Cause);
        Assert.Contains("none of untitled2's 47 libraries", missing.Summary);

        JdtImportHealth logged = new(snapshot);
        logged.Observe("window/logMessage", Note(TooOldEntry));
        Assert.True(logged.Covers(module.Root));
        Assert.False(logged.ObserveClasspath(module, 0, 47));
        Assert.IsType<ServerTooOldForJava>(Assert.Single(logged.Problems).Cause);
    }

    [Theory]
    [InlineData("1.57.0", 26, true, false)]
    [InlineData("1.61.0", 26, true, false)]
    [InlineData("1.62.0", 27, false, true)]
    [InlineData("1.63.0", 27, false, true)]
    [InlineData("2.0.0", 27, false, true)]
    public void TheTableKnowsWhichJavaEachJdtlsImports(string version, int newest, bool tooOldFor27, bool imports27)
    {
        Version jdtls = Version.Parse(version);
        Assert.Equal(newest, JdtlsJavaSupport.NewestJava(jdtls));
        Assert.Equal(tooOldFor27, JdtlsJavaSupport.KnownTooOld(jdtls, 27));
        Assert.Equal(imports27, JdtlsJavaSupport.KnownToImport(jdtls, 27));
        // Past the table's newest row nothing is known too old: a newer Java may well import.
        Assert.False(JdtlsJavaSupport.KnownTooOld(jdtls, 25));
    }

    [Fact]
    public void ReleasesBeforeTheTableAreUnknown()
    {
        Assert.Null(JdtlsJavaSupport.NewestJava(new Version(1, 40, 0)));
        Assert.False(JdtlsJavaSupport.KnownTooOld(new Version(1, 40, 0), 27));
    }

    [Fact]
    public void AnInstallReadsItsVersionsFromItsPluginJarsAndExtensionFolder()
    {
        string folder = Directory.CreateTempSubdirectory("wayfarer jdtls ").FullName;
        try
        {
            string home = FakeJdtls(Path.Combine(folder, "redhat.java-1.53.0-win32-x64", "server"), "1.57.0.202602250925");
            JdtlsInstall install = JdtlsInstall.Read(home, JdtlsSource.VsCode);
            Assert.Equal(new Version(1, 57, 0), install.Version);
            Assert.Equal("1.53.0", install.ExtensionVersion);
            Assert.Equal(new Version(8, 9, 0), install.ToolingApi);
            Assert.Equal("JDT LS 1.57.0 from VS Code's redhat.java 1.53.0", install.Description);
            Assert.Equal(26, install.KnownNewestJava);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void AutomaticStartsTheNewerCopyAndAChoiceOnlyItsOwn()
    {
        if (Environment.GetEnvironmentVariable(JdtlsInstalls.Variable) is { Length: > 0 }) return;
        string folder = Directory.CreateTempSubdirectory("wayfarer jdtls ").FullName;
        try
        {
            string own = Path.Combine(folder, "own");
            FakeJdtls(Path.Combine(own, "1.63.0"), "1.63.0.202610191322");
            string code = FakeJdtls(Path.Combine(folder, "redhat.java-1.53.0-win32-x64", "server"), "1.57.0.202602250925");
            JdtlsPreference automatic = new(JavaLanguageServerChoice.Automatic, null);

            Assert.Equal(JdtlsSource.Wayfarer, JdtlsInstalls.Find(automatic, own, () => code)!.Source);
            Assert.Equal(JdtlsSource.VsCode, JdtlsInstalls.Find(automatic, Path.Combine(folder, "none"), () => code)!.Source);
            Assert.Equal(JdtlsSource.VsCode, JdtlsInstalls.Find(new(JavaLanguageServerChoice.VsCode, null), own, () => code)!.Source);
            Assert.Null(JdtlsInstalls.Find(new(JavaLanguageServerChoice.Wayfarer, null), Path.Combine(folder, "none"), () => code));
            Assert.Equal(code, JdtlsInstalls.Find(new(JavaLanguageServerChoice.Folder, code), own, () => null)!.Home);
            Assert.Null(JdtlsInstalls.Find(new(JavaLanguageServerChoice.Folder, folder), own, () => code));

            string newer = FakeJdtls(Path.Combine(folder, "redhat.java-9.0.0", "server"), "1.70.0.1");
            Assert.Equal(JdtlsSource.VsCode, JdtlsInstalls.Find(automatic, own, () => newer)!.Source);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void AServerTheTableKnowsTooOldIsToldBeforeItFails()
    {
        JdtlsInstall old = new(@"C:\code\server", JdtlsSource.VsCode, new(1, 57, 0), "1.53.0", new(8, 9, 0));
        JavaImportAdvice advice = Assert.IsType<JavaImportAdvice>(JavaImportAdvice.For(Snapshot(27), [], old));
        Assert.Null(advice.Problem);
        Assert.True(advice.OfferWayfarerServer);
        Assert.Equal("JDT LS 1.57.0 from VS Code's redhat.java 1.53.0 can't import Java 27 builds", advice.Title);
        Assert.Contains($"Wayfarer's JDT LS {JavaImportAdvice.WayfarerServer} can import it.", advice.Explanation);

        Assert.Null(JavaImportAdvice.For(Snapshot(21), [], old));
        Assert.Null(JavaImportAdvice.For(Snapshot(27), [], old with { Version = JavaImportAdvice.WayfarerServer, Source = JdtlsSource.Wayfarer }));
    }

    [Fact]
    public void AFailureGetsTheEditorsWordsAndTheFixWhereWayfarersCopyHelps()
    {
        JdtlsInstall old = new(@"C:\code\server", JdtlsSource.VsCode, new(1, 57, 0), "1.53.0", new(8, 9, 0));
        JavaImportProblem tooOld = new(root, "The Java language server can't read untitled2's Java 27 build.", TooOldEntry, true, new ServerTooOldForJava(27, 26));
        JavaImportAdvice advice = JavaImportAdvice.For(Snapshot(27), [tooOld], old)!;
        Assert.Equal("The editor can't see untitled2's libraries", advice.Title);
        Assert.StartsWith("The Java language server couldn't import this Java 27 build: JDT LS 1.57.0 from VS Code's redhat.java 1.53.0 reads Java up to 26.",
            advice.Explanation);
        Assert.True(advice.OfferWayfarerServer);

        JavaImportProblem unknown = new(root, "The Java language server sees none of untitled2's 47 libraries.", "", false, new LibrariesMissing(0, 47));
        JdtlsInstall current = old with { Version = new(1, 63, 0), Source = JdtlsSource.Wayfarer };
        JavaImportAdvice other = JavaImportAdvice.For(Snapshot(21), [unknown], current)!;
        Assert.False(other.OfferWayfarerServer);
        Assert.Contains("the cause is in the Java language server", other.Explanation);
        Assert.NotEqual(advice.Key, other.Key);
    }

    [Fact]
    public void AFailureLeftByAReplacedServerOffersARetryNotTheSwitch()
    {
        JavaImportProblem tooOld = new(root, "The Java language server can't read untitled2's Java 27 build.", TooOldEntry, true, new ServerTooOldForJava(27, 26));
        JdtlsInstall current = new(@"C:\own\1.63.0", JdtlsSource.Wayfarer, new(1, 63, 0), null, new(9, 4, 0));
        JavaImportAdvice advice = JavaImportAdvice.For(Snapshot(27), [tooOld], current)!;
        Assert.False(advice.OfferWayfarerServer);
        Assert.True(advice.RetryHelps);
        Assert.Equal("The Java language server couldn't import this Java 27 build: it read Java up to 26. "
            + "Wayfarer's JDT LS 1.63.0 imports Java 27: Retry Java Import to use it.", advice.Explanation);
    }

    [Fact]
    public void AnInstallNeedsTheHighestJavaAnyPluginRequires()
    {
        string folder = Directory.CreateTempSubdirectory("wayfarer jdtls ").FullName;
        try
        {
            string plugins = Path.Combine(folder, "plugins");
            Directory.CreateDirectory(plugins);
            void Plugin(string name, string manifest)
            {
                using var zip = System.IO.Compression.ZipFile.Open(Path.Combine(plugins, name), System.IO.Compression.ZipArchiveMode.Create);
                using StreamWriter writer = new(zip.CreateEntry("META-INF/MANIFEST.MF").Open());
                writer.Write(manifest);
            }
            Plugin("org.eclipse.jdt.ls.core_1.63.0.jar", "Manifest-Version: 1.0\r\nRequire-Capability: osgi.ee;filter:=\"(&(osgi.ee=JavaSE)(version=21))\"\r\n");
            // Wrapped at 72 bytes, as manifests are.
            Plugin("org.eclipse.jdt.launching_3.25.0.jar", "Manifest-Version: 1.0\r\nRequire-Capability: osgi.ee;filter:=\"(&(osgi.ee=JavaSE)(versi\r\n on=25))\"\r\n");
            Plugin("old.bundle_1.0.0.jar", "Manifest-Version: 1.0\r\nBundle-RequiredExecutionEnvironment: JavaSE-17\r\n");
            File.WriteAllText(Path.Combine(plugins, "broken_1.0.0.jar"), "not a zip");
            Assert.Equal(25, JdtlsInstall.Read(folder, JdtlsSource.Folder).RequiredJava);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void ThePromptCarriesTheFactsAndPointsAtTheTool()
    {
        JdtlsInstall old = new(@"C:\code\server", JdtlsSource.VsCode, new(1, 57, 0), "1.53.0", new(8, 9, 0));
        JavaImportProblem tooOld = new(root, "The Java language server can't read untitled2's Java 27 build.", TooOldEntry, true, new ServerTooOldForJava(27, 26));
        string prompt = JavaImportAdvice.For(Snapshot(27), [tooOld], old)!.AgentPrompt(root, @"C:\state\workspace\.metadata\.log");
        Assert.Contains("java_import_status", prompt);
        Assert.Contains("Don't change build files until I agree.", prompt);
        Assert.Contains("bundled Gradle Tooling API 8.9.0", prompt);
        Assert.Contains("VERSION_27", prompt);
        Assert.Contains(@"C:\state\workspace\.metadata\.log", prompt);
    }

    [Fact]
    public void TheServerLogGivesThisSessionsErrors()
    {
        string log = Path.GetTempFileName();
        try
        {
            File.WriteAllText(log, string.Join('\n',
                "!SESSION 2026-12-05 07:19:00.000 ----", "!ENTRY org.eclipse.jdt.ls.core 4 0 2026-12-05", "!MESSAGE Old error", "",
                "!SESSION 2026-12-06 10:21:35.000 ----", "eclipse.buildId=unknown",
                "!ENTRY org.eclipse.jdt.ls.core 1 0 2026-12-06", "!MESSAGE Importing Gradle project(s)", "",
                "!ENTRY org.eclipse.buildship.core 4 0 2026-12-06",
                "!MESSAGE Project configurator 'org.eclipse.buildship.configurators.base' failed to configure project 'untitled2'",
                "!STACK 0", "java.lang.IllegalArgumentException: Cannot convert string value 'VERSION_27'", "\tat a.b.C.d(C.java:1)", ""));
            string error = Assert.Single(JavaServerLog.Errors(log, 5));
            Assert.StartsWith("org.eclipse.buildship.core: Project configurator", error);
            Assert.Contains("VERSION_27", error);
            Assert.Empty(JavaServerLog.Errors(log, 0));
        }
        finally { File.Delete(log); }
    }

    private static string FakeJdtls(string home, string coreVersion)
    {
        string plugins = Path.Combine(home, "plugins");
        Directory.CreateDirectory(plugins);
        File.WriteAllText(Path.Combine(plugins, "org.eclipse.equinox.launcher_1.7.100.v20251111-0406.jar"), "");
        File.WriteAllText(Path.Combine(plugins, $"org.eclipse.jdt.ls.core_{coreVersion}.jar"), "");
        File.WriteAllText(Path.Combine(plugins, "org.gradle.toolingapi_8.9.0.v20250827-0209-s.jar"), "");
        return home;
    }

    private static JsonElement Note(string message) => JsonSerializer.SerializeToElement(new { type = 1, message });

    private WorkspaceSnapshot Snapshot(int java)
    {
        JvmToolchain jdk = new(null, java, null);
        JvmModule module = new("untitled2", "untitled2", root,
            [new(Path.Combine(root, "src", "main", "java"), JvmSourceKind.MainJava)], new([], [], []), jdk, jdk, jdk, [], []);
        return new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle.kts"), jdk, [module]);
    }
}
