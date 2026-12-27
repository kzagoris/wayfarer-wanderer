using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Telling why the Java editor does not read a project as its build does: which JDT LS Automatic starts, what an
/// install says of itself, and the advice and prompt made of what the server could not take.</summary>
public sealed class JavaImportAdviceTests
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "untitled2");

    [Fact]
    public void AnInstallReadsItsVersionsFromItsPluginJarsAndExtensionFolder()
    {
        string folder = TestFolders.Create("wayfarer jdtls ");
        try
        {
            string home = FakeJdtls(Path.Combine(folder, "redhat.java-1.53.0-win32-x64", "server"), "1.57.0.202602250925");
            JdtlsInstall install = JdtlsInstall.Read(home, JdtlsSource.VsCode);
            Assert.Equal(new Version(1, 57, 0), install.Version);
            Assert.Equal("1.53.0", install.ExtensionVersion);
            Assert.Equal("JDT LS 1.57.0 from VS Code's redhat.java 1.53.0", install.Description);
        }
        finally { TestFolders.Delete(folder); }
    }

    [Fact]
    public void AutomaticStartsTheNewerCopyAndAChoiceOnlyItsOwn()
    {
        if (Environment.GetEnvironmentVariable(JdtlsInstalls.Variable) is { Length: > 0 }) return;
        string folder = TestFolders.Create("wayfarer jdtls ");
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
        finally { TestFolders.Delete(folder); }
    }

    [Fact]
    public void AnOlderServerThatWasOnlyFoundIsOfferedWayfarers()
    {
        JdtlsInstall code = new(@"C:\code\server", JdtlsSource.VsCode, new(1, 49, 0), "1.45.0");
        JavaImportAdvice advice = JavaImportAdvice.Older(code, JavaLanguageServerChoice.Automatic)!;
        Assert.True(advice.OfferWayfarerServer && advice.OlderOnly);
        Assert.Contains("JDT LS 1.49.0 from VS Code's redhat.java 1.45.0", advice.Explanation, StringComparison.Ordinal);
        Assert.NotNull(JavaImportAdvice.Older(code with { Source = JdtlsSource.Wayfarer }, JavaLanguageServerChoice.Automatic));
        // One the person asked for, in Settings or by the variable, and one as new.
        Assert.Null(JavaImportAdvice.Older(code, JavaLanguageServerChoice.VsCode));
        Assert.Null(JavaImportAdvice.Older(code with { Source = JdtlsSource.Variable }, JavaLanguageServerChoice.Automatic));
        Assert.Null(JavaImportAdvice.Older(code with { Version = JavaImportAdvice.WayfarerServer }, JavaLanguageServerChoice.Automatic));
        Assert.Null(JavaImportAdvice.Older(null, JavaLanguageServerChoice.Automatic));
    }

    private JavaImportProblem TooOld(int java, int newest) =>
        new(root, $"untitled2 is compiled as Java {java}, and the Java language server knows Java up to {newest}.", "", new ServerTooOldForJava(java, newest));

    [Fact]
    public void AnOlderServerGetsWhatItKnowsAndTheFixWhereWayfarersCopyHelps()
    {
        JdtlsInstall old = new(@"C:\code\server", JdtlsSource.VsCode, new(1, 57, 0), "1.53.0");
        Assert.Null(JavaImportAdvice.For(Snapshot(27), [], old));
        JavaImportAdvice advice = JavaImportAdvice.For(Snapshot(27), [TooOld(27, 25)], old)!;
        Assert.Equal("The editor reads untitled2 as Java 25", advice.Title);
        Assert.Equal("The build asks for Java 27, and JDT LS 1.57.0 from VS Code's redhat.java 1.53.0 knows Java up to 25, so newer syntax is an error in the "
            + $"editor and not in the build. Wayfarer's JDT LS {JavaImportAdvice.WayfarerServer} knows Java 27.", advice.Explanation);
        Assert.True(advice.OfferWayfarerServer);

        JavaImportAdvice newer = JavaImportAdvice.For(Snapshot(99), [TooOld(99, 25)], old)!;
        Assert.False(newer.OfferWayfarerServer);
        Assert.EndsWith("Lower the build's Java version, or use a newer JDT LS.", newer.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void AServerThatTookNothingIsToldBeforeAModulesOwnProblem()
    {
        JdtlsInstall current = new(@"C:\own\jdtls", JdtlsSource.Wayfarer, JavaImportAdvice.WayfarerServer, null);
        JavaImportProblem all = new(null, "The Java language server could not load Wayfarer's extension, so it has no projects.", "why");
        JavaImportProblem one = new(root, "The Java language server could not build untitled2: a jar is torn.", "why");
        JavaImportAdvice advice = JavaImportAdvice.For(Snapshot(21), [TooOld(27, 25), one, all], current)!;
        Assert.Equal("The editor can't see untitled2's libraries", advice.Title);
        Assert.False(advice.OfferWayfarerServer);
        Assert.Contains("the cause is in the Java language server", advice.Explanation, StringComparison.Ordinal);
        JavaImportAdvice module = JavaImportAdvice.For(Snapshot(21), [one], current)!;
        Assert.Equal("The editor may misread some of untitled2", module.Title);
        Assert.NotEqual(advice.Key, module.Key);
    }

    [Fact]
    public void AFailureLeftByAReplacedServerOffersARetryNotTheSwitch()
    {
        JdtlsInstall current = new(@"C:\own\jdtls", JdtlsSource.Wayfarer, JavaImportAdvice.WayfarerServer, null);
        JavaImportAdvice advice = JavaImportAdvice.For(Snapshot(27), [TooOld(27, 25)], current)!;
        Assert.False(advice.OfferWayfarerServer);
        Assert.True(advice.RetryHelps);
        Assert.EndsWith($"Wayfarer's JDT LS {JavaImportAdvice.WayfarerServer} knows Java 27: Retry Java Import to use it.", advice.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void AnInstallNeedsTheHighestJavaAnyPluginRequires()
    {
        string folder = TestFolders.Create("wayfarer jdtls ");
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
        finally { TestFolders.Delete(folder); }
    }

    [Fact]
    public void ThePromptCarriesTheFactsAndPointsAtTheTool()
    {
        JdtlsInstall old = new(@"C:\code\server", JdtlsSource.VsCode, new(1, 57, 0), "1.53.0");
        string prompt = JavaImportAdvice.For(Snapshot(27), [TooOld(27, 25) with { Details = "ahead.main: what the server said" }], old)!.AgentPrompt(root, @"C:\state\workspace\.metadata\.log");
        Assert.Contains("java_import_status", prompt);
        Assert.Contains("Don't change build files until I agree.", prompt);
        Assert.Contains(@"JDT LS 1.57.0 from VS Code's redhat.java 1.53.0 at C:\code\server.", prompt);
        Assert.Contains("what the server said", prompt);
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
        return home;
    }

    private WorkspaceSnapshot Snapshot(int java)
    {
        JvmToolchain jdk = new(null, java, null);
        JvmModule module = new("untitled2", "untitled2", root, jdk, jdk, jdk, [], [])
        {
            Key = TestKeys.Module("untitled2"),
            SourceSets = [HandModels.MainSet("untitled2", [new(Path.Combine(root, "src", "main", "java"), JvmSourceKind.MainJava)])],
        };
        return new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle.kts"), jdk, [module]);
    }
}
