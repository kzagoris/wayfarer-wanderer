using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>
/// Wayfarer's extension compiles against the installed JDT LS and uses its internal
/// <c>IDelegateCommandHandler</c>. A Java extension update can break either step, so this runs in the
/// default suite whenever JDT LS is installed and fails loudly instead of leaving Java without its projects.
/// </summary>
[Collection(JvmTrustCollection.Name)]
public sealed class JdtlsKotlinBundleTests
{
    public static bool JdtInstalled
    {
        get
        {
            try { return Directory.Exists(Path.Combine(JvmLanguageServers.JdtHome(), "plugins")); }
            catch (InvalidOperationException) { return false; }
        }
    }

    [Fact(SkipUnless = nameof(JdtInstalled), Skip = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).")]
    public async Task ExtensionBuildsAndRegistersItsCommandInTheInstalledJavaServer()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer jdtls bundle ");
        try
        {
            WorkspaceTrust.Trust(root);
            JvmToolchain none = new(null, null, null);
            WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Maven, Path.Combine(root, "pom.xml"), none, []);
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            Assert.True(java.BundleProblem is null, java.BundleProblem);

            // An unregistered command is an error reply, and so an import problem; the loaded handler answers the model.
            Assert.Empty(java.JavaImportProblems);
            Assert.Equal(1, java.ModelApplied!.Revision);
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>JDT LS compiles a Maven module into its own workspace, so a class it finds an error in (Main.java calls
    /// Kotlin it cannot see here) never lands on the one Maven compiled into target/classes.</summary>
    [Fact(SkipUnless = nameof(JdtInstalled), Skip = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).")]
    public async Task TheJavaServerCompilesAMavenModuleBesideMavensClassesNotOverThem()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer jdtls output ");
        try
        {
            JvmFixtures.Copy("maven", root);
            string mavens = Path.Combine(root, "app", "target", "classes", "example", "Main.class");
            Directory.CreateDirectory(Path.GetDirectoryName(mavens)!);
            await File.WriteAllTextAsync(mavens, "Maven's", cancel);
            WorkspaceTrust.Trust(root);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            Assert.True(java.BundleProblem is null, java.BundleProblem);

            string workspace = Path.GetDirectoryName(Path.GetDirectoryName(java.ServerLogPath!))!;
            await Wait.UntilAsync(() => Directory.EnumerateFiles(workspace, "Main.class", SearchOption.AllDirectories).Any(),
                "JDT LS to compile into its own folder", limit: TimeSpan.FromMinutes(2), cancel: cancel);
            Assert.Equal([mavens], Directory.GetFiles(root, "*.class", SearchOption.AllDirectories));
            Assert.Equal("Maven's", await File.ReadAllTextAsync(mavens, cancel));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>JDT LS compiles an IntelliJ module into its own workspace, so its classes never land on those the build
    /// compiled into the module's output, which the form compiler has instrumented.</summary>
    [Fact(SkipUnless = nameof(JdtInstalled), Skip = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).")]
    public async Task TheJavaServerCompilesAnIntelliJModuleBesideTheBuildsClassesNotOverThem()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer jdtls idea output ");
        try
        {
            JvmFixtures.Copy("idea/course", root);
            string output = Path.Combine(root, "out", "production", "Course");
            string built = Path.Combine(output, "Main.class");
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(built, "The build's", cancel);
            WorkspaceTrust.Trust(root);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            // The server takes a folder without a build tool as a project once one of its files is open.
            string main = Path.Combine(root, "src", "Main.java");
            await java.NotifyAsync("textDocument/didOpen", new
            {
                textDocument = new { uri = new Uri(main).AbsoluteUri, languageId = "java", version = 1, text = await File.ReadAllTextAsync(main, cancel) },
            }, cancel);

            string workspace = Path.GetDirectoryName(Path.GetDirectoryName(java.ServerLogPath!))!;
            bool Compiled(string folder) => Directory.EnumerateFiles(folder, "Helper.class", SearchOption.AllDirectories).Any();
            await Wait.UntilAsync(() => Compiled(workspace) || Compiled(output), "JDT LS to compile the module", limit: TimeSpan.FromMinutes(2), cancel: cancel);
            Assert.Equal([built], Directory.GetFiles(output));
            Assert.Equal("The build's", await File.ReadAllTextAsync(built, cancel));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>The Java server resolves what Lombok generates, and leaves Spotless to Maven: its own pom asks m2e to run
    /// it, and here it would fail on a file it cannot parse.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to run the Maven wrapper and the Java server.")]
    public async Task LombokResolvesAndSpotlessIsLeftToMaven()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer jdtls lombok ");
        try
        {
            JvmFixtures.Copy("maven", root);
            string pom = Path.Combine(root, "app", "pom.xml");
            string text = await File.ReadAllTextAsync(pom, cancel);
            await File.WriteAllTextAsync(pom, text
                .Replace("</dependencies>", "<dependency><groupId>org.projectlombok</groupId><artifactId>lombok</artifactId><version>1.18.38</version><scope>provided</scope></dependency></dependencies>"
                    + "<build><plugins><plugin><groupId>com.diffplug.spotless</groupId><artifactId>spotless-maven-plugin</artifactId><version>3.8.0</version>"
                    + "<executions><execution><goals><goal>check</goal></goals></execution></executions>"
                    + "<configuration><java><googleJavaFormat><version>1.17.0</version></googleJavaFormat></java></configuration></plugin></plugins></build>",
                    StringComparison.Ordinal), cancel);
            string person = Path.Combine(root, "app/src/main/java/example/Person.java");
            await File.WriteAllTextAsync(person,
                "package example;\n\nimport lombok.Getter;\nimport lombok.extern.java.Log;\n\n@Log\n@Getter\nclass Person {\n"
                + "    private String name;\n    static void greet(Person p) { log.info(p.getName()); int wrong = p.getName(); }\n}\n", cancel);
            WorkspaceTrust.Trust(root);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            Assert.True(java.BundleProblem is null, java.BundleProblem);
            await java.WaitUntilReadyAsync(cancel);

            // The deliberate type error shows the file was compiled; it is the only one, so getName() and log were known.
            await Wait.UntilAsync(() => KotlinClassBridgeTests.Errors(java, person).Length > 0, "the Java server to compile Person.java", limit: TimeSpan.FromMinutes(3), cancel: cancel);
            string error = Assert.Single(KotlinClassBridgeTests.Errors(java, person));
            Assert.Contains("cannot convert from String to int", error, StringComparison.Ordinal);
            Assert.DoesNotContain(KotlinClassBridgeTests.Errors(java, pom), message => message.Contains("spotless", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>As Guava's build does: a module for Java 8 that compiles its sources again for Java 9 with module-info.java,
    /// another that uses sun.misc.Unsafe and unpacks the first one's sources, which only a package makes, and a Gradle
    /// build of its own in a folder, which fails. As Dubbo's does: a Maven plugin, whose descriptor is made from compiled
    /// classes, for --release 8 and with the JDK's own HTTP server. The Java server finds no error in them that javac would not.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install JDT LS to run the Maven wrapper and the Java server.")]
    public async Task AMultiReleaseModuleCompilesAsMavenCompilesIt()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer jdtls multi release ");
        try
        {
            JvmFixtures.Copy("maven", root);
            async Task<string> Write(string path, string text)
            {
                string full = Path.GetFullPath(Path.Combine(root, path));
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllTextAsync(full, text, cancel);
                return full;
            }
            static string Pom(string body) => "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>" + body + "</project>";
            const string Parent = "<parent><groupId>example</groupId><artifactId>twice</artifactId><version>1</version></parent>";
            await Write("pom.xml", Pom("<groupId>example</groupId><artifactId>twice</artifactId><version>1</version><packaging>pom</packaging>"
                + "<modules><module>base</module><module>user</module><module>plugin</module></modules>"
                + "<properties><maven.compiler.source>1.8</maven.compiler.source><maven.compiler.target>1.8</maven.compiler.target></properties>"));
            await Write("base/pom.xml", Pom(Parent + "<artifactId>base</artifactId><build><plugins><plugin><artifactId>maven-compiler-plugin</artifactId>"
                + "<version>3.14.0</version><executions><execution><id>default-compile</id><configuration><excludes><exclude>module-info.java</exclude></excludes></configuration></execution>"
                + "<execution><id>compile-java9</id><phase>compile</phase><goals><goal>compile</goal></goals><configuration><release>9</release>"
                + "<compileSourceRoots><compileSourceRoot>${project.basedir}/src/main/java</compileSourceRoot></compileSourceRoots>"
                + "<multiReleaseOutput>true</multiReleaseOutput></configuration></execution></executions></plugin></plugins></build>"));
            await Write("base/src/main/java/module-info.java", "module example.base {\n  exports example.base;\n}\n");
            string twice = await Write("base/src/main/java/example/base/Base.java",
                "package example.base;\n\npublic class Base {\n    public static String name() { return \"base\"; }\n"
                + "    int wrong = name();\n}\n");
            string userPom = await Write("user/pom.xml", Pom(Parent + "<artifactId>user</artifactId>"
                + "<dependencies><dependency><groupId>example</groupId><artifactId>base</artifactId><version>1</version></dependency></dependencies>"
                + "<build><plugins><plugin><artifactId>maven-dependency-plugin</artifactId><version>3.8.1</version><executions><execution><id>unpack-base</id>"
                + "<phase>generate-resources</phase><goals><goal>unpack-dependencies</goal></goals><configuration><includeArtifactIds>base</includeArtifactIds>"
                + "<classifier>sources</classifier><type>java-source</type><outputDirectory>${project.build.directory}/base-sources</outputDirectory>"
                + "</configuration></execution></executions></plugin></plugins></build>"));
            string user = await Write("user/src/main/java/example/user/User.java",
                "package example.user;\n\nclass User {\n    static sun.misc.Unsafe memory;\n    String name = example.base.Base.name();\n    int wrong = name;\n}\n");
            string pluginPom = await Write("plugin/pom.xml", Pom(Parent + "<artifactId>twice-maven-plugin</artifactId><packaging>maven-plugin</packaging>"
                + "<properties><maven.compiler.release>8</maven.compiler.release></properties>"
                + "<build><plugins><plugin><artifactId>maven-plugin-plugin</artifactId><version>3.15.2</version></plugin></plugins></build>"));
            string plugin = await Write("plugin/src/main/java/example/plugin/Served.java",
                "package example.plugin;\n\nclass Served {\n    com.sun.net.httpserver.HttpServer server;\n    int wrong = \"text\";\n}\n");
            await Write("samples/gradle/settings.gradle", "throw new GradleException('not this project')\n");
            string sample = await Write("samples/gradle/build.gradle", "plugins { id 'java' }\n");

            WorkspaceTrust.Trust(root);
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            await using JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot);
            Assert.True(java.BundleProblem is null, java.BundleProblem);
            await java.WaitUntilReadyAsync(cancel);

            // Each file's deliberate type error shows it was compiled, and is its only one.
            string All() => string.Join("\n", java.Diagnostics.SelectMany(file => file.Value.Select(d => $"{file.Key}: {d.Severity} {d.Message}")));
            await Wait.UntilAsync(() => KotlinClassBridgeTests.Errors(java, twice).Length > 0 && KotlinClassBridgeTests.Errors(java, user).Length > 0
                    && KotlinClassBridgeTests.Errors(java, plugin).Length > 0,
                "the Java server to compile the modules", All, TimeSpan.FromMinutes(3), cancel: cancel);
            Assert.Contains("cannot convert from String to int", Assert.Single(KotlinClassBridgeTests.Errors(java, twice)), StringComparison.Ordinal);
            Assert.Contains("cannot convert from String to int", Assert.Single(KotlinClassBridgeTests.Errors(java, user)), StringComparison.Ordinal);
            Assert.Contains("cannot convert from String to int", Assert.Single(KotlinClassBridgeTests.Errors(java, plugin)), StringComparison.Ordinal);
            Assert.Empty(KotlinClassBridgeTests.Errors(java, userPom));
            Assert.Empty(KotlinClassBridgeTests.Errors(java, pluginPom));
            Assert.Empty(KotlinClassBridgeTests.Errors(java, sample));
            Assert.Equal(3, java.Diagnostics.Values.Sum(file => file.Count(d => d.Severity == JvmDiagnosticSeverity.Error)));
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>As Dubbo's own plugin does for its .proto files: a build writes sources in a folder the pom does not name,
    /// and compiles them. Java sees them after that build, and in the next import; generated files the build did not
    /// compile stay out.</summary>
    [Fact(SkipUnless = nameof(JdtInstalled), Skip = "JDT LS is not installed (VS Code redhat.java or WAYFARER_JDTLS_HOME).")]
    public async Task TheJavaServerTakesTheSourcesABuildGeneratedAndCompiled()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer jdtls generated ");
        try
        {
            async Task<string> Write(string path, string text)
            {
                string full = Path.GetFullPath(Path.Combine(root, path));
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllTextAsync(full, text, cancel);
                return full;
            }
            string pom = await Write("pom.xml", "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion><groupId>example</groupId>"
                + "<artifactId>generated</artifactId><version>1</version><properties><maven.compiler.release>17</maven.compiler.release></properties></project>");
            string main = await Write("src/main/java/example/Main.java",
                "package example;\n\nclass Main {\n    example.made.Made made;\n    int wrong = \"text\";\n}\n");
            WorkspaceTrust.Trust(root);
            JvmToolchain none = new(null, null, null);
            WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Maven, pom, none,
                [new(".", "generated", root, [], new JvmClasspath([], [], []), none, none, none, [], [])
                {
                    Key = TestKeys.Module("."),
                    SourceSets = [new(".:main", "main", false, [new(Path.Combine(root, "src", "main", "java"), JvmSourceKind.MainJava)],
                        [Path.Combine(root, "target", "classes")], [], []) { Key = TestKeys.Set(".:main"), Compiler = new() { Release = 17 } }],
                }]);
            string[] Errors(JvmLanguageClient java) => KotlinClassBridgeTests.Errors(java, main);
            string Said(JvmLanguageClient java) => string.Join("\n", java.Diagnostics.SelectMany(file => file.Value.Select(d => $"{file.Key}: {d.Message}")));

            await using (JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot))
            {
                Assert.True(java.BundleProblem is null, java.BundleProblem);
                await java.WaitUntilReadyAsync(cancel);
                await Wait.UntilAsync(() => Errors(java).Length == 2, "Made to be missing", () => Said(java), TimeSpan.FromMinutes(2), cancel: cancel);

                // Generated and not compiled, by a test run or a terminal: found by the files that changed.
                string made = await Write("target/generated-sources/made/java/example/made/Made.java", "package example.made;\n\npublic class Made { int unused; }\n");
                await java.FilesChangedAsync([made], _ => false, cancel);
                await Wait.UntilAsync(() => Errors(java).Length == 1, "Made to be found", () => Said(java), TimeSpan.FromMinutes(1), cancel: cancel);

                // What Maven did not compile with the rest is no source.
                string sample = await Write("target/generated-sources/sample/src/example/sample/Sample.java", "package example.sample;\n\nclass Sample { Missing missing; }\n");
                File.SetLastWriteTimeUtc(sample, DateTime.UtcNow.AddSeconds(-5));
                await Write("target/classes/example/made/Made.class", "Maven's");
                await java.TakeGeneratedSourcesAsync(cancel);
            }
            await using (JvmLanguageClient java = await JvmLanguageClient.StartAsync(root, "java", cancel, snapshot))
            {
                await java.WaitUntilReadyAsync(cancel);
                await Wait.UntilAsync(() => Errors(java).Length > 0, "the Java server to compile Main.java", () => Said(java), TimeSpan.FromMinutes(2), cancel: cancel);
                Assert.Contains("cannot convert from String to int", Assert.Single(Errors(java)), StringComparison.Ordinal);
                Assert.Equal(1, java.Diagnostics.Values.Sum(file => file.Count(d => d.Severity == JvmDiagnosticSeverity.Error)));
            }
            Assert.Equal("Maven's", await File.ReadAllTextAsync(Path.Combine(root, "target", "classes", "example", "made", "Made.class"), cancel));
        }
        finally
        {
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public void TheNewestLombokIsTakenAndOnlyWhereTheProjectUsesIt()
    {
        string folder = TestFolders.Create("wayfarer-lombok-");
        try
        {
            string own = Path.Combine(folder, "lombok-1.18.38.jar"), binding = Path.Combine(folder, "lombok-mapstruct-binding-0.2.0.jar");
            File.WriteAllText(own, string.Empty);
            File.WriteAllText(binding, string.Empty);
            string newer = Path.Combine(folder, "lombok-1.18.39-4050.jar"), older = Path.Combine(folder, "lombok-1.18.9.jar");
            JvmToolchain none = new(null, null, null);
            WorkspaceSnapshot With(params string[] compile) => new(1, folder, JvmBuildSystem.Maven, "pom.xml", none,
                [new("app", "app", folder, [], new JvmClasspath(compile, [], []), none, none, none, [], []) { Key = TestKeys.Module("app") }]);

            Assert.Null(JdtlsLombok.Jar(null, [newer]));
            Assert.Null(JdtlsLombok.Jar(With(binding), [newer]));
            Assert.Equal(own, JdtlsLombok.Jar(With(binding, own), []));
            Assert.Equal(own, JdtlsLombok.Jar(With(own), [older]));
            Assert.Equal(newer, JdtlsLombok.Jar(With(own), [newer]));
        }
        finally
        {
            TestFolders.Delete(folder);
        }
    }

    /// <summary>A server workspace kept from another importer's projects is dropped, once.</summary>
    [Fact]
    public void AWorkspaceFromBeforeIsDroppedOnce()
    {
        string state = TestFolders.Create("wayfarer-jdtls-state-");
        try
        {
            string workspace = Path.Combine(state, "workspace");
            Directory.CreateDirectory(workspace);
            JvmLanguageClient.DropWorkspaceFromBefore(state);
            Assert.False(Directory.Exists(workspace));
            Directory.CreateDirectory(workspace);
            JvmLanguageClient.DropWorkspaceFromBefore(state);
            Assert.True(Directory.Exists(workspace));
            // What a Wayfarer from before has left.
            File.WriteAllText(Path.Combine(state, "workspace.stamp"), string.Empty);
            File.WriteAllText(Path.Combine(state, "own-output.stamp"), "4");
            JvmLanguageClient.DropWorkspaceFromBefore(state);
            Assert.False(Directory.Exists(workspace));
            Assert.False(File.Exists(Path.Combine(state, "own-output.stamp")));
        }
        finally
        {
            TestFolders.Delete(state);
        }
    }
}
