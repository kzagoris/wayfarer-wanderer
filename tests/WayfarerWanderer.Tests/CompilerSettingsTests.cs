using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>How the build compiles each source set, as the Java server is told it: read of the compile that makes the set's
/// classes, not of another execution of the same plugin.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class CompilerSettingsTests
{
    private static JvmCompilerSettings Read(params string[] arguments) =>
        JvmCompilerSettings.From(new HostCompiler(Source: "1.8", Target: "1.8", Arguments: arguments));

    [Fact]
    public void ArgumentsSayMoreThanTheSettingsBesideThem()
    {
        JvmCompilerSettings read = Read("--release", "17", "--enable-preview", "-parameters", "-encoding", "ISO-8859-1",
            "--add-exports", "java.base/sun.nio.ch=ALL-UNNAMED", "--add-exports=java.desktop/sun.awt=app", "--add-reads=app=ALL-UNNAMED",
            "--add-modules", "java.sql,jdk.httpserver", "-Akey=a=b", "-Aflag", "-processor", "a.One,a.Two", "-Xlint:all");
        Assert.Equal(17, read.Release);
        Assert.Null(read.Source);
        Assert.Equal(17, read.Level);
        Assert.True(read.Preview);
        Assert.True(read.Parameters);
        Assert.Equal("ISO-8859-1", read.Encoding);
        Assert.Equal(["java.base/sun.nio.ch=ALL-UNNAMED", "java.desktop/sun.awt=app"], read.AddExports);
        Assert.Equal(["app=ALL-UNNAMED"], read.AddReads);
        Assert.Equal(["java.sql", "jdk.httpserver"], read.AddModules);
        Assert.Equal(["a.One", "a.Two"], read.Processors);
        Assert.Equal("a=b", read.ProcessorOptions["key"]);
        Assert.Equal("", read.ProcessorOptions["flag"]);
        Assert.Equal(JvmProcessing.On, read.Processing);
    }

    [Fact]
    public void AnArgumentsValueIsNotReadAsAnOption()
    {
        // A path that is called like an option, and one argument with a space in it.
        JvmCompilerSettings read = Read("-d", "-parameters", "--patch-module", "--enable-preview", "-Amessage=hello -parameters", "-processor", "a.One", "-processor", "a.Two");
        Assert.False(read.Parameters);
        Assert.False(read.Preview);
        Assert.Equal("hello -parameters", read.ProcessorOptions["message"]);
        Assert.Equal(["a.Two"], read.Processors);
        Assert.Equal(8, read.Level);
    }

    [Fact]
    public void ProcessingIsTheBuildsWord()
    {
        static JvmProcessing Of(HostCompiler said) => JvmCompilerSettings.From(said).Processing;
        Assert.Equal(JvmProcessing.Default, Of(new()));
        Assert.Equal(JvmProcessing.Off, Of(new(Proc: "none", ProcessorPath: ["a.jar"])));
        Assert.Equal(JvmProcessing.On, Of(new(Proc: "full")));
        Assert.Equal(JvmProcessing.On, Of(new(ProcessorPath: ["a.jar"])));
        Assert.Equal(JvmProcessing.Off, Of(new(ProcessorPath: [])));
        // Only the processors, and no classes, which is not running them as well.
        Assert.Equal(JvmProcessing.Only, Of(new(Proc: "only")));
        Assert.Equal(JvmProcessing.Only, Of(new(Proc: "full", Arguments: ["-proc:only"])));
        Assert.Equal(JvmProcessing.Off, Of(new(Proc: "only", Arguments: ["-proc:none"])));
    }

    /// <summary>An empty value after <c>=</c> is that option's, and the argument after it is one of its own. Before phase 3 the next
    /// argument was taken for the value: <c>-parameters</c> was the module path and parameter names were not kept.</summary>
    [Fact]
    public void AnEmptyValueAfterTheEqualsSignIsTheOptionsOwn()
    {
        JvmCompilerSettings read = Read("--module-path=", "-parameters");
        Assert.Empty(read.ModulePath!);
        Assert.True(read.Parameters);
        Assert.Empty(read.OtherArguments);
    }

    [Fact]
    public void WhatNoSettingSaysIsKeptInOrder()
    {
        string[] arguments = ["-Xplugin:Gen level=3", "-parameters", "-XDfoo", "-d", "out", "--release", "seventeen", "--module-path=", "-Akey=value", "-proc:none", "-encoding"];
        JvmCompilerSettings read = Read(arguments);
        Assert.Equal(arguments, read.Arguments);
        Assert.Equal(["-Xplugin:Gen level=3", "-XDfoo", "-d", "out", "--release", "seventeen", "-encoding"], read.OtherArguments);
        // An empty value is one, and not the argument after it.
        Assert.Equal("value", read.ProcessorOptions["key"]);
        Assert.Empty(read.ModulePath!);
        Assert.Equal((8, null), (read.Source, read.Release));
        // No list, and one with nothing in it.
        Assert.Null(JvmCompilerSettings.From(new()).Arguments);
        Assert.Empty(Read().Arguments!);
        Assert.Empty(Read().OtherArguments);
    }

    [Fact]
    public void EachSettingSaysWhereItIsFromAndWhatItWinsOver()
    {
        static JvmOptionSource Of(HostCompiler said, JvmOption option) => JvmCompilerSettings.From(said).OriginOf(option);
        JvmOptionSource unknown = new(JvmOptionOrigin.Unknown), declared = new(JvmOptionOrigin.Declared), inferred = new(JvmOptionOrigin.Inferred);
        HostCompiler said = new(Source: "21", Target: "21", Encoding: "UTF-8", Arguments: ["--release", "17", "-encoding", "ISO-8859-1", "-parameters", "-s", "made"], Parameters: false,
            ProcessorPath: ["a.jar"], Generated: "made-before", Origin: "declared", Origins: new Dictionary<string, string> { ["generated"] = "inferred" });
        Assert.Equal(declared with { Overrides = "source 21, target 21" }, Of(said, JvmOption.Release));
        Assert.Equal(Of(said, JvmOption.Release), Of(said, JvmOption.Level));
        Assert.Equal(unknown, Of(said, JvmOption.Source));
        Assert.Equal(declared with { Overrides = "encoding UTF-8" }, Of(said, JvmOption.Encoding));
        Assert.Equal(declared with { Overrides = "parameters false" }, Of(said, JvmOption.Parameters));
        Assert.Equal(unknown, Of(said, JvmOption.Preview));
        Assert.Equal(inferred, Of(said, JvmOption.GeneratedSources));
        Assert.Equal(declared with { Overrides = "generated made-before" }, Of(said, JvmOption.SourceOutput));
        Assert.Equal((declared, declared), (Of(said, JvmOption.Processing), Of(said, JvmOption.ProcessorPath)));
        // What says the same as an argument is not won over, and a release said beside a source is.
        Assert.Equal(declared, Of(said with { Arguments = ["--release", "21"] }, JvmOption.Release));
        Assert.Equal(declared with { Overrides = "source 21, target 21" }, Of(said with { Arguments = null, Release = "8" }, JvmOption.Release));
        // A default worked out, an argument the build names all the same.
        HostCompiler level = new(Source: "1.8", Arguments: ["-target", "11"], Origin: "declared", Origins: new Dictionary<string, string> { ["source"] = "inferred" });
        Assert.Equal((inferred, declared), (Of(level, JvmOption.Source), Of(level, JvmOption.Target)));

        // Turned off, and nothing said.
        Assert.Equal(declared with { Overrides = "the processor path" }, Of(said with { Arguments = ["-proc:none"] }, JvmOption.Processing));
        Assert.Equal(declared with { Overrides = "proc full" }, Of(new(Proc: "full", Arguments: ["-proc:none"], Origin: "declared"), JvmOption.Processing));
        Assert.Equal(declared, Of(new(Proc: "none", Origin: "declared"), JvmOption.Processing));
        Assert.Equal(declared, Of(new(ProcessorPath: [], Origin: "declared"), JvmOption.Processing));
        Assert.Equal(declared, Of(new(Arguments: ["-processor", "a.One"], Origin: "declared"), JvmOption.Processing));
        Assert.Equal(unknown, Of(new(Origin: "declared"), JvmOption.Processing));
        Assert.Equal((null, 0), (JvmCompilerSettings.From(new()).ProcessorPath, JvmCompilerSettings.From(new(ProcessorPath: [])).ProcessorPath!.Count));
        // A list that lacks some of what the build gives: what it has is read all the same.
        HostCompiler part = new(Arguments: ["-parameters"], Origin: "effective", Origins: new Dictionary<string, string> { ["arguments"] = "unknown" });
        Assert.Equal((unknown, new(JvmOptionOrigin.Effective)), (Of(part, JvmOption.Arguments), Of(part, JvmOption.Parameters)));
    }

    /// <summary>Guava compiles one folder twice, the second time with its module-info.java; a multi-release jar compiles another
    /// folder for a newer Java; Dubbo turns processors off by a raw argument and runs one in an execution of its own.</summary>
    [Fact]
    public async Task MavensOwnCompileIsReadNotAnotherExecution()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = TestFolders.Create("wayfarer compiles ");
        JvmFixtures.Copy("maven-layouts", root);
        Directory.Delete(Path.Combine(root, "core"), true);
        Directory.Delete(Path.Combine(root, "app"), true);
        async Task Write(string path, string text)
        {
            string full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, text, cancel);
        }
        const string Head = "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>";
        const string Compiler = "<build><plugins><plugin><artifactId>maven-compiler-plugin</artifactId>";
        static string Module(string name, string rest) =>
            $"{Head}<parent><groupId>example</groupId><artifactId>parent</artifactId><version>1</version></parent><artifactId>{name}</artifactId>{rest}</project>";
        await Write("pom.xml", Head + "<groupId>example</groupId><artifactId>parent</artifactId><version>1</version><packaging>pom</packaging>"
            + "<modules><module>twice</module><module>newer</module><module>raw</module><module>managed</module><module>bare</module><module>target</module><module>moved</module></modules>"
            + "<properties><project.build.sourceEncoding>UTF-8</project.build.sourceEncoding></properties>"
            + "<dependencyManagement><dependencies><dependency><groupId>org.projectlombok</groupId><artifactId>lombok</artifactId><version>1.18.38</version></dependency></dependencies></dependencyManagement>"
            + "<build><pluginManagement><plugins><plugin><artifactId>maven-compiler-plugin</artifactId><version>3.14.0</version></plugin></plugins></pluginManagement></build></project>");
        await Write("twice/pom.xml", Module("twice", Compiler + "<configuration><source>1.8</source><target>1.8</target></configuration><executions>"
            + "<execution><id>default-compile</id><configuration><excludes><exclude>**/module-info.java</exclude></excludes></configuration></execution>"
            + "<execution><id>java9</id><goals><goal>compile</goal></goals><configuration><release>9</release><multiReleaseOutput>true</multiReleaseOutput></configuration></execution>"
            + "</executions></plugin></plugins></build>"));
        await Write("newer/pom.xml", Module("newer", "<properties><maven.compiler.release>8</maven.compiler.release><maven.compiler.testRelease>17</maven.compiler.testRelease></properties>"
            + Compiler + "<executions><execution><id>java11</id><goals><goal>compile</goal></goals><configuration><release>11</release>"
            + "<compileSourceRoots><compileSourceRoot>${project.basedir}/src/main/java11</compileSourceRoot></compileSourceRoots>"
            + "<jdkToolchain><version>[11,12)</version><vendor>temurin</vendor></jdkToolchain></configuration></execution></executions></plugin></plugins></build>"));
        await Write("newer/src/main/java11/example/Newer.java", "package example; class Newer { }");
        await Write("raw/pom.xml", Module("raw", Compiler + "<configuration><release>17</release><compilerArgs><compilerArg>-proc:none</compilerArg><compilerArg>-parameters</compilerArg></compilerArgs>"
            + "<excludes><exclude>**/Left.java</exclude></excludes></configuration><executions><execution><id>gen</id><goals><goal>compile</goal></goals><phase>process-resources</phase>"
            + "<configuration combine.self=\"override\"><proc>only</proc></configuration></execution></executions></plugin></plugins></build>"));
        await Write("managed/pom.xml", Module("managed", Compiler + "<configuration><annotationProcessorPaths><path><groupId>org.projectlombok</groupId><artifactId>lombok</artifactId></path></annotationProcessorPaths></configuration></plugin></plugins></build>"));
        await Write("bare/pom.xml", Module("bare", ""));
        await Write("target/pom.xml", Module("target", "<properties><maven.compiler.target>17</maven.compiler.target></properties>"));
        await Write("moved/pom.xml", Module("moved", Compiler + "<executions><execution><id>default-compile</id><configuration><compileSourceRoots>"
            + "<compileSourceRoot>elsewhere</compileSourceRoot></compileSourceRoots></configuration></execution></executions></plugin></plugins></build>"));
        await Write(".mvn/maven.config", "-Dmaven.compiler.parameters=true\n");
        WorkspaceTrust.Trust(root);
        try
        {
            WorkspaceSnapshot snapshot = await new ProjectHostImporter().ImportAsync(root, 1, cancel);
            Assert.All(snapshot.Modules, module => Assert.Null(module.Problem));
            JvmCompilerSettings Of(string module, string set = "main") => snapshot.Module(module)!.SourceSet(set)!.Compiler!;

            Assert.Equal((8, null), (Of("twice").Source, Of("twice").Release));
            Assert.Equal(["**/module-info.java"], Of("twice").Excludes);
            Assert.Equal(["main", "test"], snapshot.Module("twice")!.SourceSets.Select(set => set.Name));

            Assert.Equal((8, 17, 11), (Of("newer").Release, Of("newer", "test").Release, Of("newer", "java11").Release));
            JvmSourceSet newer = snapshot.Module("newer")!.SourceSet("java11")!;
            Assert.Equal(Path.Combine(root, "newer", "src", "main", "java11"), Assert.Single(newer.Roots).Path, PathNames.Comparer);
            Assert.Equal("newer:main", newer.CompileClasspath[0].ModuleRef);
            Assert.Equal(new JdkRequirement(null, 11, "temurin", JdkRequirement.MavenRelease), newer.Jdk!.Requirement);
            Assert.Null(snapshot.Module("newer")!.SourceSet("main")!.Jdk);

            Assert.Equal(JvmProcessing.Off, Of("raw").Processing);
            Assert.True(Of("raw").Parameters);
            Assert.Equal(["**/Left.java"], Of("raw").Excludes);

            Assert.Equal("lombok-1.18.38.jar", Path.GetFileName(Assert.Single(Of("managed").ProcessorPath!)));
            Assert.Equal(JvmProcessing.On, Of("managed").Processing);
            Assert.EndsWith(Path.Combine("managed", "target", "generated-sources", "annotations"), Of("managed").GeneratedSources, StringComparison.OrdinalIgnoreCase);

            // What 3.14 takes for a compile that names no level.
            Assert.Equal(8, Of("bare").Source);
            Assert.Equal("UTF-8", Of("bare").Encoding);
            // Said on every command line by .mvn/maven.config.
            Assert.True(Of("bare").Parameters);
            Assert.Equal((8, 17), (Of("target").Source, Of("target").Target));
            Assert.Contains(snapshot.Module("moved")!.SourceSet("main")!.Roots, at => PathNames.Same(at.Path, Path.Combine(root, "moved", "elsewhere")));
            Assert.DoesNotContain(snapshot.Module("moved")!.SourceSet("main")!.Roots, at => at.Path.EndsWith("java", StringComparison.Ordinal));
            Assert.Equal(Path.Combine(root, "newer", "target", "classes"), Assert.Single(newer.Outputs), PathNames.Comparer);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
        }
    }

    /// <summary>Elasticsearch compiles each folder of its multi-release jars with that release's JDK, and gives its modules a
    /// module path of its own: both are the set's, and one that asks for a JDK no one has leaves the others theirs.</summary>
    [Fact]
    public async Task GradlesJdkAndModulePathAreEachSourceSetsOwn()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        Jdk[] jdks = [.. JdkEnvironment.Current.All().Where(jdk => jdk.Feature >= 17).DistinctBy(jdk => jdk.Feature).OrderBy(jdk => jdk.Feature)];
        Assert.SkipUnless(jdks.Length > 1, "One JDK alone is here.");
        Jdk other = jdks.First(jdk => jdk.Feature != JdkEnvironment.Current.FindTooling().Feature);
        string root = WorkspaceImportTests.Copy("gradle-layouts");
        File.Delete(Path.Combine(root, "gradle", "gradle-daemon-jvm.properties"));
        await File.WriteAllTextAsync(Path.Combine(root, "settings.gradle.kts"), "include(\"app\")\n", cancel);
        await File.WriteAllTextAsync(Path.Combine(root, "app", "build.gradle.kts"), $$"""
            plugins { java }
            val named by sourceSets.creating
            val absent by sourceSets.creating
            fun compiler(version: Int) = javaToolchains.compilerFor { languageVersion = JavaLanguageVersion.of(version) }
            tasks.named<JavaCompile>("compileNamedJava") {
                javaCompiler = compiler({{other.Feature}})
                modularity.inferModulePath = false
                options.compilerArgs.addAll(listOf("--module-path=" + file("libs/a.jar") + File.pathSeparator + file("libs/b.jar")))
            }
            tasks.named<JavaCompile>("compileAbsentJava") { javaCompiler = compiler(99) }
            """, cancel);
        WorkspaceTrust.Trust(root);
        try
        {
            JvmModule app = (await new ProjectHostImporter().ImportAsync(root, 1, cancel)).Module("app")!;
            // Its classpath cannot be resolved without the JDK either, which is said; the others stand.
            Assert.All(app.Problem!.Split("; "), problem => Assert.Contains("absent", problem, StringComparison.Ordinal));
            JvmSourceSet named = app.SourceSet("named")!;
            Assert.Equal(other.Feature, named.Jdk!.LanguageVersion);
            Assert.Equal(other.Feature, JdkRelease.FeatureAt(named.Jdk.Home!));
            Assert.Equal(["a.jar", "b.jar"], named.Compiler!.ModulePath!.Select(Path.GetFileName));
            Assert.Null(app.SourceSet("main")!.Compiler!.ModulePath);
            Assert.Equal(PathNames.Canonical(app.ImportToolchain.Home!), PathNames.Canonical(app.SourceSet("main")!.Jdk!.Home!), PathNames.Comparer);
            JvmToolchain absent = app.SourceSet("absent")!.Jdk!;
            Assert.True(absent.Missing);
            Assert.Equal(new JdkRequirement(null, 99, null, JdkRequirement.GradleToolchain), absent.Requirement);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }

    [Fact]
    public async Task GradlesCompileTaskIsReadForEachSourceSet()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("gradle-layouts");
        File.Delete(Path.Combine(root, "gradle", "gradle-daemon-jvm.properties"));
        string build = Path.Combine(root, "app", "build.gradle.kts");
        // A module of its own: the fixture's ask for JDKs this machine may not have.
        await File.WriteAllTextAsync(Path.Combine(root, "settings.gradle.kts"),
            "dependencyResolutionManagement { repositories { mavenCentral() } }\ninclude(\"app\")\n", cancel);
        await File.WriteAllTextAsync(build, """
            plugins { java }
            dependencies { annotationProcessor("org.projectlombok:lombok:1.18.38") }
            tasks.compileJava {
                options.release = 17
                options.encoding = "UTF-8"
                options.compilerArgs.addAll(listOf("-parameters", "--add-exports", "java.base/sun.nio.ch=ALL-UNNAMED", "-Akey=value"))
                exclude("**/Left.java")
            }
            """, cancel);
        WorkspaceTrust.Trust(root);
        try
        {
            JvmModule app = (await new ProjectHostImporter().ImportAsync(root, 1, cancel)).Module("app")!;
            Assert.Null(app.Problem);
            JvmCompilerSettings main = app.SourceSet("main")!.Compiler!, test = app.SourceSet("test")!.Compiler!;
            Assert.Equal(17, main.Release);
            Assert.True(main.Parameters);
            Assert.Equal(["java.base/sun.nio.ch=ALL-UNNAMED"], main.AddExports);
            Assert.Equal("value", main.ProcessorOptions["key"]);
            Assert.Contains("**/Left.java", main.Excludes);
            Assert.Equal("lombok-1.18.38.jar", Path.GetFileName(Assert.Single(main.ProcessorPath!)));
            Assert.Equal(JvmProcessing.On, main.Processing);
            Assert.NotNull(test.Source);
            Assert.Null(test.Release);
            Assert.Equal(JvmProcessing.Off, test.Processing);
            Assert.Contains("generated", main.GeneratedSources, StringComparison.Ordinal);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root));
            TestFolders.Delete(root);
        }
    }
}
