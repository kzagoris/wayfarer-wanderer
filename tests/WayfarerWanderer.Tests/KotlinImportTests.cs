using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>How a real build compiles its Kotlin, as Gradle's tasks and Maven's executions have it, read in the import there is.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class KotlinImportTests
{
    private const string AllOpen = "org.jetbrains.kotlin.allopen", Kotlin = "2.4.21";

    private sealed record Imported(WorkspaceSnapshot Snapshot, CachedWorkspaceModel Kept, string Cache, IReadOnlyList<string> Said, IReadOnlyList<string> Evaluated);

    private static JvmCompilation Named(WorkspaceSnapshot snapshot, string module, string name) => Assert.Single(snapshot.Module(module)!.Compilations, one => one.Key.Name == name);

    private static JvmOptionOrigin? From(JvmCompilation compilation, JvmKotlinOption option) => compilation.Kotlin!.SourceOf(option)?.Origin;

    private static string Names(IEnumerable<string>? paths) => paths is null ? "-" : string.Join(" ", paths.Select(path => Path.GetFileName(path)));

    /// <summary>The sets whose internal declarations a compile sees, and the files that are no set's.</summary>
    private static string Friends(JvmCompilation compilation) => compilation.Kotlin!.Friends is not { } friends ? "-"
        : string.Join(" ", friends.Select(friend => friend.Sets.Count == 0 ? Path.GetFileName(friend.Path) : string.Join(",", friend.Sets.Select(set => set.Name))).Distinct());

    /// <summary>Gradle: Kotlin's settings and the Java's beside it, a set that is a friend of main because the build says so and one that is
    /// not, a compiler plugin, a generator, a setting only a task's run gives, and a plugin of the settings before
    /// <c>compilerOptions</c>. The build is evaluated once and no task runs.</summary>
    [Fact]
    public async Task GradlesKotlinIsReadOfItsTasks()
    {
        string root = WorkspaceImportTests.Copy("gradle");
        foreach (string folder in new[] { "app", "library", "service" }) Directory.Delete(Path.Combine(root, folder), true);
        Write(root, "settings.gradle.kts", """
            pluginManagement { repositories { gradlePluginPortal(); mavenCentral() } }
            dependencyResolutionManagement { repositories { mavenCentral() } }
            rootDir.resolve("evaluated.txt").appendText("once ")
            include("app", "later", "old", "plain", "broken", "annotated")
            """);
        Write(root, "app/build.gradle.kts", $$"""
            import org.jetbrains.kotlin.gradle.dsl.*
            import org.jetbrains.kotlin.gradle.plugin.*
            plugins {
                kotlin("jvm") version "{{Kotlin}}"
                kotlin("plugin.allopen") version "{{Kotlin}}"
            }
            allOpen { annotation("example.Open"); annotation("example.Free") }
            tasks.withType<JavaCompile>().configureEach { options.release = 17 }
            val integrationTest by sourceSets.creating
            val friendly by sourceSets.creating
            val probe by tasks.registering {
                outputs.dir(layout.buildDirectory.dir("generated/probe"))
                doLast { rootDir.resolve("ran.txt").writeText("ran") }
            }
            kotlin {
                compilerOptions {
                    languageVersion = KotlinVersion.KOTLIN_2_3
                    jvmTarget = JvmTarget.JVM_11
                    optIn.addAll("b.B", "a.A", "b.B")
                }
                target.compilations["friendly"].associateWith(target.compilations["main"])
                sourceSets["main"].kotlin.srcDir(probe)
                // Written by hand, though it is below the build's folder; and one a task writes that is not.
                sourceSets["main"].kotlin.srcDir(layout.buildDirectory.dir("own"))
                sourceSets["main"].kotlin.srcDir(files("written/here").builtBy(tasks.register("writes") { outputs.dir("written") }))
            }
            tasks.compileKotlin {
                compilerOptions { moduleName = "named"; freeCompilerArgs.addAll("-Xcontext-parameters", "-Xcontext-parameters", "-Xdb.password=hunter2") }
                pluginOptions.add(CompilerPluginConfig().apply { addPluginArgument("example.db", SubpluginOption("password", "hunter2")) })
            }
            tasks.named<org.jetbrains.kotlin.gradle.tasks.KotlinCompile>("compileIntegrationTestKotlin") {
                compilerOptions { jvmDefault = JvmDefaultMode.ENABLE; freeCompilerArgs.addAll("-jvm-target", "17", "-opt-in=c.C", "-progressive") }
            }
            tasks.named<org.jetbrains.kotlin.gradle.tasks.KotlinCompile>("compileFriendlyKotlin") { compilerOptions { freeCompilerArgs.addAll(List(2001) { "-Xfoo" }) } }
            """);
        Write(root, "later/build.gradle.kts", $$"""
            plugins { kotlin("jvm") version "{{Kotlin}}" }
            abstract class Writes : DefaultTask() {
                @get:OutputFile abstract val file: RegularFileProperty
                @TaskAction fun write() { file.get().asFile.writeText("written") }
            }
            val writes by tasks.registering(Writes::class) { file = layout.buildDirectory.file("name.txt") }
            // Each reads what a task is to write as it is asked: Gradle refuses the first by itself, and runs the others' code.
            fun asked(by: String) = rootDir.resolve("asked.txt").appendText("$by ")
            tasks.compileKotlin {
                compilerOptions {
                    moduleName.set(writes.flatMap { it.file }.map { asked("content"); it.asFile.readText() })
                    freeCompilerArgs.addAll(writes.map { asked("task"); listOf("-Xfoo") })
                    optIn.set(writes.map { asked("list"); listOf("a.A") })
                }
                friendPaths.from(writes.map { asked("file"); File("friend") })
            }
            dependencies { "kotlinCompilerPluginClasspath"(project(":plain")) }
            """);
        Write(root, "plain/build.gradle.kts", "plugins { java }\ntasks.compileJava { doLast { rootDir.resolve(\"ran.txt\").writeText(\"ran\") } }\n");
        // Of its Java, one class is not where the other that names it is: no getter of that can be looked for.
        Write(root, "buildSrc/build.gradle.kts", """
            plugins { `kotlin-dsl` }
            repositories { gradlePluginPortal() }
            tasks.compileKotlin { compilerOptions { freeCompilerArgs.set(listOf("-Xjvm-default=all")) } }
            tasks.compileTestKotlin { compilerOptions { freeCompilerArgs.add("-Xjvm-default=all") } }
            tasks.jar { exclude("broken/Gone.class") }
            """);
        Write(root, "buildSrc/src/main/java/broken/Gone.java", "package broken;\npublic class Gone { }\n");
        Write(root, "buildSrc/src/main/java/broken/Options.java", "package broken;\npublic class Options {\n  public static Object make() { return new Broken(); }\n  public static class Broken { public Gone getGone() { return null; } }\n}\n");
        Write(root, "annotated/build.gradle.kts", $"plugins {{ kotlin(\"jvm\") version \"{Kotlin}\"; kotlin(\"kapt\") version \"{Kotlin}\" }}\n");
        Write(root, "broken/build.gradle", """
            plugins { id 'java' }
            class NoPlugins { }
            abstract class BrokenCompile extends DefaultTask {
                @Internal Object compilerOptions = broken.Options.make()
                @Internal Object pluginOptions = new NoPlugins()
                @OutputDirectory abstract DirectoryProperty getDestinationDirectory()
            }
            def sources = objects.sourceDirectorySet('kotlin', 'kotlin')
            sourceSets.main.extensions.add(SourceDirectorySet, 'kotlin', sources)
            tasks.register('compileKotlin', BrokenCompile) { destinationDirectory = layout.buildDirectory.dir('classes/kotlin/main') }
            """);
        // As a plugin before 1.8 had it, whose own classes this Gradle cannot load any more.
        Write(root, "old/build.gradle", """
            plugins { id 'java' }
            class OldOption { String key; String value }
            class OldPlugins { Map<String, List<OldOption>> subpluginOptionsByPluginId = [x: [new OldOption(key: 'k', value: 'v'), new OldOption(key: 'k', value: '')]] }
            class OldOptions {
                String languageVersion
                String apiVersion = ''
                String jvmTarget = '1.8'
                Boolean noJdk = false
                List<String> freeCompilerArgs = []
                String getModuleName() { throw new IllegalStateException('password=hunter2') }
            }
            abstract class OldCompile extends DefaultTask {
                @Internal OldOptions kotlinOptions = new OldOptions()
                @Internal OldPlugins pluginOptions = new OldPlugins()
                @Internal FileCollection friendPaths = project.files()
                @Internal abstract ConfigurableFileCollection getPluginClasspath()
                @OutputDirectory abstract DirectoryProperty getDestinationDirectory()
            }
            def sources = objects.sourceDirectorySet('kotlin', 'kotlin')
            sources.srcDir('src/main/kotlin')
            sourceSets.main.extensions.add(SourceDirectorySet, 'kotlin', sources)
            tasks.register('compileKotlin', OldCompile) {
                destinationDirectory = layout.buildDirectory.dir('classes/kotlin/main')
                pluginClasspath.from(provider { throw new GradleException('token=hunter2') })
            }
            """);
        await ImportedAsync(root, imported =>
        {
            WorkspaceSnapshot snapshot = imported.Snapshot;
            JvmCompilation main = Named(snapshot, "app", "compileKotlin"), java = Named(snapshot, "app", "compileJava"), test = Named(snapshot, "app", "compileTestKotlin");
            JvmKotlinSettings kotlin = main.Kotlin!;
            Assert.Null(main.Unknown);
            Assert.Equal((Kotlin, "2.3", null, "11", "named"), (kotlin.PluginVersion, kotlin.LanguageVersion, kotlin.ApiVersion, kotlin.JvmTarget, kotlin.ModuleName));
            // Each its own, as the build has them: neither is the other's.
            Assert.Equal((17, 17), (java.Options!.Release, snapshot.Module("app")!.SourceSet("main")!.Compiler!.Release));
            Assert.Equal(["b.B", "a.A", "b.B"], kotlin.OptIn!);
            Assert.Equal(["-Xcontext-parameters", "-Xcontext-parameters", "-Xdb.password=hunter2"], kotlin.Arguments!);
            // In the order the task has them, as the compiler gets them: the plugin's come once the build has said its own.
            Assert.Equal([new("example.db", "password", "hunter2"), new(AllOpen, "annotation", "example.Open"), new(AllOpen, "annotation", "example.Free")],
                kotlin.PluginOptions!.Where(option => option.Plugin is AllOpen or "example.db"));
            Assert.Contains($"kotlin-allopen-compiler-plugin-embeddable-{Kotlin}.jar", Names(kotlin.PluginClasspath), StringComparison.Ordinal);
            Assert.Equal([Path.Combine(root, "app", "build", "generated", "probe"), Path.Combine(root, "app", "written", "here")], kotlin.Generated!, PathNames.Comparer);
            Assert.Equal((0, JvmOptionOrigin.Effective), (test.Kotlin!.Generated!.Count, From(test, JvmKotlinOption.Generated)));
            Assert.Equal(["kapt", "kaptKotlin"], Named(snapshot, "annotated", "compileKotlin").Kotlin!.Generated!.Select(folder => Path.GetFileName(Path.GetDirectoryName(folder))));
            Assert.Equal([Path.Combine(root, "app", "build", "classes", "java", "main")], kotlin.JavaOutputs!, PathNames.Comparer);
            Assert.Equal((true, true, false, false), (kotlin.NoStdlib, kotlin.NoReflect, kotlin.NoJdk, kotlin.Progressive));
            Assert.Equal((JvmOptionOrigin.Effective, JvmOptionOrigin.Inferred, null, JvmOptionOrigin.Unsupported),
                (From(main, JvmKotlinOption.JvmTarget), From(main, JvmKotlinOption.NoStdlib), From(main, JvmKotlinOption.ApiVersion), From(main, JvmKotlinOption.JdkHome)));

            // Main's internals are seen by those the build made its friends, and by no set for its name or for being tests.
            JvmCompilation integration = Named(snapshot, "app", "compileIntegrationTestKotlin"), friendly = Named(snapshot, "app", "compileFriendlyKotlin");
            Assert.Equal(("", "main app.jar", "main app.jar", ""), (Friends(main), Friends(test), Friends(friendly), Friends(integration)));
            Assert.Equal(("17", "enable", true), (integration.Kotlin!.JvmTarget, integration.Kotlin.JvmDefault, integration.Kotlin.Progressive));
            Assert.Equal(new JvmOptionSource(JvmOptionOrigin.Effective, "jvmTarget 11"), integration.Kotlin.SourceOf(JvmKotlinOption.JvmTarget));
            Assert.Equal(["b.B", "a.A", "b.B", "c.C"], integration.Kotlin.OptIn!);
            // Too many to be read is told, and the rest is there.
            Assert.Equal((null, JvmOptionOrigin.Unknown, "11"), (friendly.Kotlin!.Arguments, From(friendly, JvmKotlinOption.Arguments), friendly.Kotlin.JvmTarget));
            Assert.Contains("its arguments has more than 2000 entries", friendly.Unknown, StringComparison.Ordinal);

            JvmCompilation later = Named(snapshot, "later", "compileKotlin");
            JvmKotlinOption[] made = [JvmKotlinOption.ModuleName, JvmKotlinOption.OptIn, JvmKotlinOption.Arguments, JvmKotlinOption.Friends];
            Assert.All(made, option => Assert.Equal(JvmOptionOrigin.Unknown, From(later, option)));
            Assert.Equal("task :later:compileKotlin: " + string.Join("; ", made.Select(option => $"its {char.ToLowerInvariant(option.ToString()[0])}{option.ToString()[1..]} could not be read (a task of the build makes it)")), later.Unknown);
            Assert.False(File.Exists(Path.Combine(root, "asked.txt")), "A computation over what a task makes ran.");
            Assert.DoesNotContain(later.Kotlin!.PluginOptions!, option => option.Plugin == AllOpen);
            Assert.DoesNotContain("allopen", Names(later.Kotlin.PluginClasspath), StringComparison.Ordinal);
            // Another project's jar is on it by where it will be, and is not made for it.
            string jar = Assert.Single(later.Kotlin.PluginClasspath!, path => Path.GetFileName(path) == "plain.jar");
            Assert.False(File.Exists(jar));

            JvmCompilation old = Named(snapshot, "old", "compileKotlin");
            Assert.Equal((null, "", "1.8", false, 0), (old.Kotlin!.LanguageVersion, old.Kotlin.ApiVersion, old.Kotlin.JvmTarget, old.Kotlin.NoJdk, old.Kotlin.Arguments!.Count));
            Assert.Equal((null, JvmOptionOrigin.Effective, JvmOptionOrigin.Unsupported, JvmOptionOrigin.Unsupported, JvmOptionOrigin.Unknown, JvmOptionOrigin.Unknown),
                (From(old, JvmKotlinOption.LanguageVersion), From(old, JvmKotlinOption.ApiVersion), From(old, JvmKotlinOption.OptIn), From(old, JvmKotlinOption.JvmDefault),
                    From(old, JvmKotlinOption.ModuleName), From(old, JvmKotlinOption.PluginClasspath)));
            Assert.Equal([new("x", "k", "v"), new("x", "k", "")], old.Kotlin.PluginOptions!);
            Assert.Contains("its moduleName could not be read (IllegalStateException)", old.Unknown, StringComparison.Ordinal);
            Assert.Contains("its pluginVersion could not be read", old.Unknown, StringComparison.Ordinal);
            Assert.Equal("task :old:compileKotlin: the plugins of its Kotlin compiler could not be resolved", snapshot.Module("old")!.Problem);
            // What cannot be looked at leaves what is of it unread, and the import as it was; a plugin that has options has them.
            JvmCompilation broken = Named(snapshot, "broken", "compileKotlin");
            Assert.All(new[] { JvmKotlinOption.JvmTarget, JvmKotlinOption.NoStdlib, JvmKotlinOption.Arguments, JvmKotlinOption.PluginOptions }, option => Assert.Equal(JvmOptionOrigin.Unknown, From(broken, option)));
            Assert.Equal((JvmOptionOrigin.Unsupported, 1), (From(broken, JvmKotlinOption.Friends), broken.Outputs.Count));
            Assert.Contains("its noStdlib could not be read (NoClassDefFoundError)", broken.Unknown, StringComparison.Ordinal);
            Assert.Contains("its pluginOptions could not be read (it is of a form that is not known)", broken.Unknown, StringComparison.Ordinal);
            Assert.All(new[] { "app", "later", "plain", "annotated" }, module => Assert.Null(snapshot.Module(module)!.Problem));
            Assert.All(snapshot.Module("plain")!.Compilations, one => Assert.Equal(("java", null), (one.Language, one.Kotlin)));
            // Gradle's own Kotlin, for the scripts' plugins, is a plugin as any other.
            JvmCompilation scripts = Named(snapshot, "buildSrc", "compileKotlin");
            Assert.NotNull(scripts.Kotlin!.PluginVersion);
            // Its arguments are as they are; what the plugin makes of that one of them is its own.
            Assert.Contains("-Xjvm-default=all", scripts.Kotlin.Arguments!);
            Assert.Equal((null, JvmOptionOrigin.Unknown), (scripts.Kotlin.JvmDefault, From(scripts, JvmKotlinOption.JvmDefault)));
            Assert.Equal("task :buildSrc:compileKotlin: its jvmDefault could not be read (the kotlin-dsl plugin rewrites it)", scripts.Unknown);
            // Beside the newer argument, which the plugin for scripts gives of itself, that is the one left.
            JvmCompilation tests = Named(snapshot, "buildSrc", "compileTestKotlin");
            Assert.Equal((null, "enable", new JvmOptionSource(JvmOptionOrigin.Effective, "-Xjvm-default=all")), (tests.Unknown, tests.Kotlin!.JvmDefault, tests.Kotlin.SourceOf(JvmKotlinOption.JvmDefault)));
            Assert.Contains(scripts.Kotlin.PluginOptions!, option => option.Plugin == "org.jetbrains.kotlin.samWithReceiver");

            Assert.Equal("once ", File.ReadAllText(Path.Combine(root, "evaluated.txt")));
            Assert.False(File.Exists(Path.Combine(root, "ran.txt")), "A task ran.");
            NoSecret(imported);
        });
    }

    /// <summary>Maven: a profile's settings, a set compiled twice, the friends its plugin passes, compiler plugins, and what differs between
    /// two versions of the plugin or is worked out by one that is an extension.</summary>
    [Fact]
    public async Task MavensKotlinIsReadOfItsExecutions()
    {
        string root = TestFolders.Create("wayfarer kotlin ");
        JvmFixtures.Copy("maven-layouts", root);
        Directory.Delete(Path.Combine(root, "core"), true);
        Directory.Delete(Path.Combine(root, "app"), true);
        const string Head = "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion>";
        List<string> modules = [];
        const string Java = "<configuration><release>17</release></configuration>";
        void Module(string name, string plugin, string properties = "", string rest = "", string java = Java)
        {
            modules.Add(name);
            Write(root, $"{name}/pom.xml", $"{Head}<parent><groupId>example</groupId><artifactId>parent</artifactId><version>1</version></parent><artifactId>{name}</artifactId>"
                + $"<properties>{properties}</properties><build><plugins><plugin><artifactId>maven-compiler-plugin</artifactId><version>3.14.0</version>{java}</plugin>{plugin}</plugins></build>{rest}</project>");
        }
        static string Plugin(string version, string configuration, string executions, string rest = "") =>
            $"<plugin><groupId>org.jetbrains.kotlin</groupId><artifactId>kotlin-maven-plugin</artifactId><version>{version}</version>{rest}<configuration>{configuration}</configuration><executions>{executions}</executions></plugin>";
        static string Execution(string id, string goal, string configuration = "") => $"<execution><id>{id}</id><goals><goal>{goal}</goal></goals><configuration>{configuration}</configuration></execution>";
        string both = Execution("compile", "compile") + Execution("test-compile", "test-compile");
        Module("modern", Plugin(Kotlin, "<languageVersion>2.3</languageVersion><args><arg>-Xcontext-parameters</arg><arg>-Xdb.password=hunter2</arg></args><compilerPlugins><plugin>spring</plugin><plugin>all-open</plugin></compilerPlugins>"
                + "<pluginOptions><option>all-open:annotation=example.Open</option><option>all-open:annotation=example.Free</option></pluginOptions>",
            both + Execution("again", "compile", "<jvmTarget>21</jvmTarget><jdkHome>/jdks/21</jdkHome><args combine.self=\"override\"/>") + Execution("kapt", "kapt"),
            $"<dependencies><dependency><groupId>org.jetbrains.kotlin</groupId><artifactId>kotlin-maven-allopen</artifactId><version>{Kotlin}</version></dependency></dependencies>"),
            rest: "<profiles><profile><id>newer</id><properties><kotlin.compiler.jvmTarget>11</kotlin.compiler.jvmTarget></properties><build><plugins><plugin><groupId>org.jetbrains.kotlin</groupId><artifactId>kotlin-maven-plugin</artifactId>"
                + "<configuration><args combine.children=\"append\"><arg>-opt-in=a.A</arg></args></configuration></plugin></plugins></build></profile></profiles>");
        Module("older", Plugin("2.2.20", "<jdkRelease>11</jdkRelease><jdkToolchain><version>21</version></jdkToolchain><args/>", both + Execution("argued", "test-compile", "<args combine.self=\"override\"><arg>-Xfriend-paths=other.jar</arg></args>")));
        Module("argued", Plugin(Kotlin, "", Execution("compile", "compile", "<jdkRelease>11</jdkRelease><jdkToolchain><version>21</version></jdkToolchain>") + Execution("test-compile", "test-compile", "<args><arg>-Xfriend-paths=other.jar</arg></args>")),
            java: Java + "<executions><execution><id>newer</id><goals><goal>compile</goal></goals><configuration><release>21</release><multiReleaseOutput>true</multiReleaseOutput></configuration></execution></executions>");
        // The command line has this one on, whatever the project says.
        Module("smart", Plugin(Kotlin, "", "", "<extensions>true</extensions>"), "<kotlin.smart.defaults.enabled>false</kotlin.smart.defaults.enabled>");
        // It takes the project's own property for the Java's release, where the Java compiler takes the command line's.
        Module("own", Plugin(Kotlin, "", both, "<extensions>true</extensions>"), "<maven.compiler.release>11</maven.compiler.release>", java: "");
        Module("text", Plugin(Kotlin, "<args>-Xfoo, -opt-in=a.A,</args><compilerPlugins>jpa,sam-with-receiver,kotlinx-serialization,power-assert,no-arg</compilerPlugins>"
            + "<pluginOptions>sam-with-receiver:annotation=example.Sam,all-open:annotation=example.Open,no-arg:annotation=example.No,kotlinx-serialization:k=v,power-assert:function=f</pluginOptions>", both));
        using Repository repository = new();
        Module("unread", Plugin(Kotlin, "<jvmTarget>${nobody}</jvmTarget><moduleName>a-${nobody}</moduleName><args>${nobody}</args><compilerPlugins><plugin>hunter2</plugin></compilerPlugins>", both,
            "<dependencies><dependency><groupId>example</groupId><artifactId>not-there</artifactId><version>1</version></dependency></dependencies>"),
            rest: $"<pluginRepositories><pluginRepository><id>central</id><url>{repository.Url}</url><releases><updatePolicy>always</updatePolicy></releases></pluginRepository></pluginRepositories>");
        // Of no version that says anything: it is not an old one.
        Module("next", Plugin("next", "", Execution("compile", "compile", "<jdkRelease>11</jdkRelease>") + Execution("test-compile", "test-compile", "<args><arg>-Xfriend-paths=other.jar</arg></args>")));
        Module("plain", "");
        Write(root, "modern/src/main/kotlin/A.kt", "class A");
        Write(root, "smart/src/main/kotlin/A.kt", "class A");
        Write(root, "pom.xml", Head + "<groupId>example</groupId><artifactId>parent</artifactId><version>1</version><packaging>pom</packaging><modules>"
            + string.Concat(modules.Select(name => $"<module>{name}</module>")) + "</modules></project>");
        Write(root, ".mvn/maven.config", "-Pnewer\n-Dkotlin.compiler.apiVersion=2.2\n-Dkotlin.smart.defaults.enabled=true\n-Dmaven.compiler.release=21\n");
        await ImportedAsync(root, imported =>
        {
            WorkspaceSnapshot snapshot = imported.Snapshot;
            JvmCompilation main = Named(snapshot, "modern", "kotlin:compile@compile"), again = Named(snapshot, "modern", "kotlin:compile@again"), test = Named(snapshot, "modern", "kotlin:test-compile@test-compile");
            Assert.Null(snapshot.Module("modern")!.Problem);
            Assert.Null(main.Unknown);
            // The profile's target and argument, the command line's API version, and the Java's own release.
            Assert.Equal((Kotlin, "2.3", "2.2", "11", "modern"), (main.Kotlin!.PluginVersion, main.Kotlin.LanguageVersion, main.Kotlin.ApiVersion, main.Kotlin.JvmTarget, main.Kotlin.ModuleName));
            Assert.Equal(17, snapshot.Module("modern")!.SourceSet("main")!.Compiler!.Release);
            Assert.Equal(["-Xcontext-parameters", "-Xdb.password=hunter2", "-opt-in=a.A"], main.Kotlin.Arguments!);
            Assert.Equal(["a.A"], main.Kotlin.OptIn!);
            Assert.Equal((JvmOptionOrigin.Declared, JvmOptionOrigin.Inferred, JvmOptionOrigin.Inferred, JvmOptionOrigin.Unsupported, null),
                (From(main, JvmKotlinOption.JvmTarget), From(main, JvmKotlinOption.ModuleName), From(main, JvmKotlinOption.NoStdlib), From(main, JvmKotlinOption.Progressive), From(main, JvmKotlinOption.JavaParameters)));
            Assert.Equal([new(AllOpen, "preset", "spring"), new(AllOpen, "annotation", "example.Open"), new(AllOpen, "annotation", "example.Free")], main.Kotlin.PluginOptions!);
            Assert.StartsWith($"kotlin-maven-allopen-{Kotlin}.jar kotlin-allopen-compiler-plugin-embeddable-{Kotlin}.jar", Names(main.Kotlin.PluginClasspath), StringComparison.Ordinal);
            string generated = Path.Combine(root, "modern", "target", "generated-sources");
            Assert.Equal([Path.Combine(generated, "kapt", "compile"), Path.Combine(generated, "kaptKotlin", "compile")], main.Kotlin.Generated!, PathNames.Comparer);
            Assert.Equal((null, null), (test.Kotlin!.Generated, From(test, JvmKotlinOption.Generated)));
            // One folder compiled twice is two compilations, each with its own.
            Assert.Equal(main.Sets, again.Sets);
            Assert.Equal(("21", "/jdks/21", 0), (again.Kotlin!.JvmTarget, again.Kotlin.JdkHome, again.Kotlin.Arguments!.Count));
            Assert.Equal(("-", "-", "main"), (Friends(main), Friends(again), Friends(test)));
            Assert.Equal(JvmOptionOrigin.Inferred, From(test, JvmKotlinOption.Friends));

            JvmCompilation older = Named(snapshot, "older", "kotlin:compile@compile");
            Assert.Equal((null, JvmOptionOrigin.Unsupported, "1.8", JvmOptionOrigin.Inferred, 0),
                (older.Kotlin!.JdkRelease, From(older, JvmKotlinOption.JdkRelease), older.Kotlin.JvmTarget, From(older, JvmKotlinOption.JvmTarget), older.Kotlin.Arguments!.Count));
            JvmCompilation argued = Named(snapshot, "argued", "kotlin:compile@compile");
            Assert.Equal(("11", "11", JvmOptionOrigin.Inferred, null), (argued.Kotlin!.JdkRelease, argued.Kotlin.JvmTarget, From(argued, JvmKotlinOption.JvmTarget), argued.Kotlin.PluginClasspath));
            // The JDK it asks for, where the plugin has it: its version before did not, and the module's compiles.
            Assert.Equal((21, null), (argued.Jdk!.Requirement!.Feature, older.Jdk));
            Assert.Equal(("main other.jar", "other.jar"), (Friends(Named(snapshot, "older", "kotlin:test-compile@argued")), Friends(Named(snapshot, "argued", "kotlin:test-compile@test-compile"))));

            // An extension's own executions, and the target it takes of the Java's.
            JvmCompilation[] smart = [.. snapshot.Module("smart")!.Compilations.Where(one => one.Language == "kotlin")];
            Assert.Equal(["main", "test"], smart.Select(one => Assert.Single(one.Sets).Name));
            Assert.All(smart, one => Assert.Equal(("17", "17", JvmOptionOrigin.Inferred), (one.Kotlin!.JvmTarget, one.Kotlin.JdkRelease, From(one, JvmKotlinOption.JvmTarget))));

            JvmCompilation own = Named(snapshot, "own", "kotlin:compile@compile");
            // The project's own property, which is all the plugin looks at; the Java compiler has the command line's.
            Assert.Equal(("11", 21), (own.Kotlin!.JvmTarget, snapshot.Module("own")!.SourceSet("main")!.Compiler!.Release));

            // One text is what Maven makes of it, and each of Kotlin's own compiler plugins is what its extension says it is.
            JvmKotlinSettings text = Named(snapshot, "text", "kotlin:compile@compile").Kotlin!;
            Assert.Equal(["-Xfoo", " -opt-in=a.A", ""], text.Arguments!);
            const string NoArg = "org.jetbrains.kotlin.noarg", Sam = "org.jetbrains.kotlin.samWithReceiver", Serialization = "org.jetbrains.kotlinx.serialization", Assertions = "org.jetbrains.kotlin.powerassert";
            Assert.Equal([new(NoArg, "preset", "jpa"), new(AllOpen, "preset", "jpa"), new(Sam, "annotation", "example.Sam"), new(AllOpen, "annotation", "example.Open"), new(NoArg, "annotation", "example.No"),
                new(Serialization, "k", "v"), new(Assertions, "function", "f")], text.PluginOptions!);

            // The classes of each run of the Java compiler for the set, and those of the tests' own for a test.
            string classes = Path.Combine(root, "argued", "target", "classes");
            Assert.Equal([classes, Path.Combine(classes, "META-INF", "versions", "21")], argued.Kotlin.JavaOutputs!, PathNames.Comparer);
            Assert.Equal([Path.Combine(root, "argued", "target", "test-classes")], Named(snapshot, "argued", "kotlin:test-compile@test-compile").Kotlin!.JavaOutputs!, PathNames.Comparer);

            Assert.Equal("its jdkRelease is given, and whether this version of the plugin has it is not known; its jvmTarget is by its jdkRelease", Named(snapshot, "next", "kotlin:compile@compile").Unknown);
            JvmCompilation next = Named(snapshot, "next", "kotlin:test-compile@test-compile");
            Assert.Equal(("-", JvmOptionOrigin.Unknown), (Friends(next), From(next, JvmKotlinOption.JvmTarget)));
            Assert.Equal("its jvmTarget is the compiler's own, whose version is not known; its friends are not known, as whether an argument adds to them or takes their place in this version of its plugin is not", next.Unknown);

            JvmCompilation unread = Named(snapshot, "unread", "kotlin:compile@compile");
            Assert.All(new[] { JvmKotlinOption.JvmTarget, JvmKotlinOption.ModuleName, JvmKotlinOption.Arguments, JvmKotlinOption.PluginClasspath, JvmKotlinOption.PluginOptions }, option => Assert.Equal(JvmOptionOrigin.Unknown, From(unread, option)));
            Assert.Equal("its moduleName names a property that is not set; its jvmTarget names a property that is not set; its arguments names a property that is not set; its pluginClasspath could not be resolved; "
                + "its pluginOptions are not known, as only a compiler plugin that it names, and is none of Kotlin's own, says what it adds to them", unread.Unknown);
            Assert.Contains("the Kotlin compiler's plugins", snapshot.Module("unread")!.Problem, StringComparison.Ordinal);
            Assert.All(snapshot.Module("plain")!.Compilations, one => Assert.Equal(("java", null), (one.Language, one.Kotlin)));

            Assert.Equal(imported.Evaluated.Distinct().Count(), imported.Evaluated.Count);
            NoSecret(imported);
            // Each evaluation asks once for what is not there.
            Assert.Equal(1, repository.Asked);
        }, async importer =>
        {
            await importer.EvaluateAsync(root, 2, TestContext.Current.CancellationToken);
            Assert.Equal(2, repository.Asked);
        });
    }

    /// <summary>What the plugin's own descriptor would say is unread, for one reason where the plugin is not in the local repository and
    /// for another where it is and cannot be read, and neither is taken for an old plugin.</summary>
    [Fact]
    public async Task ADescriptorThatCannotBeReadIsNotOneThatIsNotThere()
    {
        string root = TestFolders.Create("wayfarer-kotlin-");
        JvmFixtures.Copy("maven-layouts", root);
        Directory.Delete(Path.Combine(root, "core"), true);
        Directory.Delete(Path.Combine(root, "app"), true);
        static string Module(string name, string version, string configuration) => $"<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion><groupId>example</groupId><artifactId>{name}</artifactId><version>1</version><build><plugins>"
            + $"<plugin><artifactId>maven-compiler-plugin</artifactId><version>3.14.0</version><configuration><release>17</release></configuration></plugin><plugin><groupId>org.jetbrains.kotlin</groupId><artifactId>kotlin-maven-plugin</artifactId><version>{version}</version>"
            + $"<extensions>false</extensions><executions><execution><id>compile</id><goals><goal>compile</goal></goals><configuration>{configuration}</configuration></execution></executions></plugin></plugins></build></project>";
        Write(root, "pom.xml", "<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion><groupId>example</groupId><artifactId>parent</artifactId><version>1</version><packaging>pom</packaging>"
            + "<modules><module>corrupt</module><module>absent</module></modules></project>");
        const string Release = "<jdkRelease>11</jdkRelease>";
        Write(root, "corrupt/pom.xml", Module("corrupt", Kotlin, Release));
        Write(root, "absent/pom.xml", Module("absent", "2.3.10", Release));
        // A repository of the build's own, so that no other's plugin is touched.
        Write(root, "settings.xml", $"<settings><localRepository>{Path.Combine(root, "repository")}</localRepository><offline>true</offline></settings>");
        Write(root, ".mvn/maven.config", "-s\nsettings.xml\n");
        Write(root, $"repository/org/jetbrains/kotlin/kotlin-maven-plugin/{Kotlin}/kotlin-maven-plugin-{Kotlin}.jar", "no jar");
        await ImportedAsync(root, imported =>
        {
            Assert.Equal("its jdkRelease is given, and the plugin's own descriptor, which says whether it has it, could not be read; its jvmTarget is by its jdkRelease", Named(imported.Snapshot, "corrupt", "kotlin:compile@compile").Unknown);
            Assert.Equal("its jdkRelease is given, and whether this version of the plugin has it is not known; its jvmTarget is by its jdkRelease", Named(imported.Snapshot, "absent", "kotlin:compile@compile").Unknown);
        });
    }

    /// <summary>A model that was kept without a secret is evaluated again as its folder is opened, and one that had none is not: the build
    /// itself tells of each evaluation.</summary>
    [Fact]
    public async Task AWorkspaceWhoseModelWithheldSomethingIsEvaluatedAsItIsOpened()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string root = WorkspaceImportTests.Copy("gradle"), state = TestFolders.Create("wayfarer-kotlin-state-"), cache = Path.Combine(state, WorkspaceModelCache.FileName);
        foreach (string folder in new[] { "app", "library", "service" }) Directory.Delete(Path.Combine(root, folder), true);
        void Build(string argument) => Write(root, "build.gradle.kts", $"plugins {{ kotlin(\"jvm\") version \"{Kotlin}\" }}\ntasks.compileKotlin {{ compilerOptions {{ freeCompilerArgs.add(\"{argument}\") }} }}\n");
        Write(root, "settings.gradle.kts", "pluginManagement { repositories { gradlePluginPortal(); mavenCentral() } }\ndependencyResolutionManagement { repositories { mavenCentral() } }\nrootDir.resolve(\"evaluated.txt\").appendText(\"once \")\n");
        WorkspaceTrust.Trust(root);
        try
        {
            async Task<(WorkspaceSnapshot Snapshot, string Evaluated)> OpenAsync()
            {
                WorkspaceSnapshot snapshot;
                using (WorkspaceImportSession session = new(new ProjectHostImporter(), cache))
                {
                    snapshot = (await session.OpenAsync(root, cancel))!;
                    Assert.False(snapshot.IsPartlyOld);
                    await session.WhenWrittenAsync();
                    Assert.True(File.Exists(cache), "the model is not kept");
                }
                return (snapshot, File.ReadAllText(Path.Combine(root, "evaluated.txt")));
            }
            Build("-Xdb.password=hunter2");
            Assert.Equal("once ", (await OpenAsync()).Evaluated);
            Assert.Equal("its arguments withheld from the saved model", Assert.Single(WorkspaceModelCache.Read(cache, root)!.Snapshot.Modules).Compilations.First(one => one.Key.Name == "compileKotlin").Unknown);
            (WorkspaceSnapshot again, string evaluated) = await OpenAsync();
            Assert.Equal("once once ", evaluated);
            Assert.Equal(["-Xdb.password=hunter2"], Assert.Single(again.Modules).Compilations.First(one => one.Key.Name == "compileKotlin").Kotlin!.Arguments!);
            Build("-Xcontext-parameters");
            Assert.Equal("once once once ", (await OpenAsync()).Evaluated);
            Assert.Equal("once once once ", (await OpenAsync()).Evaluated);
        }
        finally
        {
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    /// <summary>A repository that has nothing, and counts how often it is asked for the one artifact a test's build lacks.</summary>
    internal sealed class Repository : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly Task serving;
        private readonly string answer;
        private int asked;

        public Repository(string answer = "404 Not Found")
        {
            this.answer = answer;
            listener.Start();
            serving = ServeAsync();
        }

        public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";

        public int Asked => Volatile.Read(ref asked);

        private async Task ServeAsync()
        {
            try
            {
                while (true)
                {
                    using TcpClient client = await listener.AcceptTcpClientAsync();
                    using StreamReader said = new(client.GetStream());
                    string first = await said.ReadLineAsync() ?? "";
                    while (await said.ReadLineAsync() is { Length: > 0 }) { }
                    if (first.Contains("/not-there-1.pom ", StringComparison.Ordinal)) Interlocked.Increment(ref asked);
                    await client.GetStream().WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {answer}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
                }
            }
            catch (Exception ended) when (ended is SocketException or ObjectDisposedException or IOException)
            {
                // The test is over.
            }
        }

        public void Dispose()
        {
            listener.Stop();
            serving.Wait(TimeSpan.FromSeconds(10));
        }
    }

    /// <summary>A build with no Kotlin has none of this done for it: in the JVMs that evaluated one, no class of Wayfarer's that is about
    /// Kotlin is even loaded, and those that read the rest are. The host has two, the records of its answer, whose empty fields its writer knows by them.</summary>
    [Fact]
    public async Task ABuildWithoutKotlinLoadsNothingOfIt()
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        string gradle = WorkspaceImportTests.Copy("gradle"), maven = TestFolders.Create("wayfarer-no-kotlin-"), idea = WorkspaceImportTests.Copy("idea/multi");
        foreach (string folder in new[] { "app", "library", "service" }) Directory.Delete(Path.Combine(gradle, folder), true);
        // A daemon of its own, as one that another test's build left has read Kotlin before. It ends with the test.
        Write(gradle, "gradle.properties", $"org.gradle.jvmargs=-Xmx512m -Dwayfarer.test={Guid.NewGuid():N}\n");
        Write(gradle, "settings.gradle", "rootDir.toPath().resolve('pid.txt').toFile().text = ProcessHandle.current().pid()\n"
            + "rootDir.toPath().resolve('given.txt').toFile().text = gradle.startParameter.initScripts.size() + ' ' + (gradle.startParameter.projectProperties.keySet() + gradle.startParameter.systemPropertiesArgs.keySet()).findAll { !(it =~ '^(file|java|user)[.]') }.sort()\n");
        File.Delete(Path.Combine(gradle, "settings.gradle.kts"));
        Write(gradle, "build.gradle", "plugins { id 'java' }\n");
        JvmFixtures.Copy("maven-layouts", maven);
        // The project has settings for a Kotlin that no module of it has.
        Write(idea, ".idea/kotlinc.xml", "<project version=\"4\"><component name=\"KotlinJpsPluginSettings\"><option name=\"version\" value=\"2.4.21\" /></component></project>");
        await WorkspaceImportTests.EndAllHostsAsync();
        int daemon = 0;
        try
        {
            foreach ((string root, string there) in new[] { (idea, "wayfarer.host.IdeaEvaluator"), (maven, "wayfarer.maven.Targets") })
                await ImportedAsync(root, imported => Assert.All(imported.Snapshot.Modules, module => Assert.Null(module.Problem)), async _ =>
                    await LoadsAsync(Assert.Single(ProjectHosts.Current).ProcessId, there, "wayfarer.host.Protocol$KotlinCompiler", "wayfarer.host.Protocol$KotlinSet"));
            await ImportedAsync(gradle, imported =>
            {
                Assert.Null(Assert.Single(imported.Snapshot.Modules).Problem);
                daemon = int.Parse(File.ReadAllText(Path.Combine(imported.Snapshot.Root, "pid.txt")), System.Globalization.CultureInfo.InvariantCulture);
                // Its init script is all that an import gives Gradle: no property but the JVM's own words of its machine, of Android's or of any other.
                Assert.Equal("1 []", File.ReadAllText(Path.Combine(imported.Snapshot.Root, "given.txt")));
            }, async _ => await LoadsAsync(daemon, "wayfarer.gradle.WayfarerModelBuilder"));
        }
        finally
        {
            if (daemon != 0)
            {
                using Process own = Process.GetProcessById(daemon);
                own.Kill();
                await own.WaitForExitAsync(cancel);
            }
        }

        async Task LoadsAsync(int pid, string there, params string[] kotlins)
        {
            string home = JdkEnvironment.Current.All().First(jdk => jdk.Feature >= 21).Home;
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            limit.CancelAfter(TimeSpan.FromMinutes(1) * TestRun.TimeScale);
            using Process asked = Process.Start(new ProcessStartInfo(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "jcmd.exe" : "jcmd"), [$"{pid}", "VM.class_hierarchy"]) { RedirectStandardOutput = true })!;
            using CancellationTokenRegistration given = limit.Token.Register(() => asked.Kill());
            HashSet<string> loaded = [];
            while (await asked.StandardOutput.ReadLineAsync(limit.Token) is { } line)
                if (line.IndexOf("wayfarer.", StringComparison.Ordinal) is >= 0 and var at) loaded.Add(line[at..].Split('/', ' ')[0]);
            await asked.WaitForExitAsync(limit.Token);
            Assert.Equal(0, asked.ExitCode);
            Assert.Contains(there, loaded);
            Assert.Equal(kotlins, loaded.Where(name => name.Contains("Kotlin", StringComparison.Ordinal) || name.Contains("AndroidVariants", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        }
    }

    /// <summary>A secret is in the live model, and not in what is kept of it, what the import said, or a dump.</summary>
    private static void NoSecret(Imported imported)
    {
        Assert.Contains(imported.Snapshot.Modules.SelectMany(module => module.Compilations), one => one.Kotlin?.Arguments?.Contains("-Xdb.password=hunter2") == true);
        Assert.DoesNotContain("hunter2", imported.Cache, StringComparison.Ordinal);
        Assert.All(imported.Said, line => Assert.DoesNotContain("hunter2", line, StringComparison.Ordinal));
        Assert.All(EffectiveContexts.Of(imported.Snapshot), line => Assert.DoesNotContain("hunter2", line, StringComparison.Ordinal));
        // One that lacks it is evaluated again as it is opened.
        Assert.False(imported.Kept.Current);
    }

    private static void Write(string root, string path, string text)
    {
        string full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static async Task ImportedAsync(string root, Action<Imported> check, Func<ProjectHostImporter, Task>? after = null)
    {
        WorkspaceTrust.Trust(root);
        string state = TestFolders.Create("wayfarer-kotlin-state-");
        ConcurrentQueue<string> said = [], evaluated = [];
        void Log(int process, string line) => said.Enqueue(line);
        JvmProjectHost.ErrorLine += Log;
        // A build tool that waits for something for good fails its own test, and does not end the run ten minutes later.
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromMinutes(3) * TestRun.TimeScale);
        try
        {
            ProjectHostImporter importer = new();
            importer.Printed += output => said.Enqueue(output.Line);
            importer.Stepped += step => said.Enqueue(step.Text);
            importer.Progress += progress => evaluated.Enqueue(progress.LastModule ?? "");
            WorkspaceCandidate candidate;
            try
            {
                candidate = await importer.EvaluateAsync(root, 1, limit.Token);
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested && !TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"The import of {root} did not end. It said last: {string.Join(" | ", said.TakeLast(10))}");
            }
            string cache = Path.Combine(state, WorkspaceModelCache.FileName);
            WorkspaceModelCache.Write(cache, candidate.Payload!);
            check(new(candidate.Snapshot, WorkspaceModelCache.Read(cache, root, system => importer.SettingsOf(root, system))!, File.ReadAllText(cache), [.. said], [.. evaluated]));
            if (after is not null) await after(importer);
        }
        finally
        {
            JvmProjectHost.ErrorLine -= Log;
            await ProjectHosts.ReleaseAsync(root);
            WorkspaceTrust.TakeBack(WorkspaceTrust.FolderToTrust(root) ?? root);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }
}
