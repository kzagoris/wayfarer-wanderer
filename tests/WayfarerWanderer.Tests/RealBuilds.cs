using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Builds with real wrappers to link in one folder: each has a module core with classes of the same names, which say where they run, and asks for a JDK of its own.</summary>
internal static class RealBuilds
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(3);

    /// <summary>The versions of the installed JDKs both tools run on, lowest first; skips where there are not two.</summary>
    public static int[] Jdks()
    {
        int[] jdks = [.. JdkEnvironment.Current.All().Select(jdk => jdk.Feature).Where(feature => feature is >= 21 and <= 25).Distinct().Order()];
        Assert.SkipWhen(jdks.Length < 2, "This needs two JDKs of 21 to 25.");
        return jdks;
    }

    private static void Write(string root, string file, string text)
    {
        string path = Path.Combine(root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>What a class says of where it runs: its folder, its JDK and its class path.</summary>
    public sealed record Seen(string Folder, int Java, string[] Classpath)
    {
        public static Seen Of(string line)
        {
            string[] parts = line.Split('|');
            return new(parts[1], int.Parse(parts[2].Split('.', '-', '+')[0], System.Globalization.CultureInfo.InvariantCulture), parts[3].Split(Path.PathSeparator));
        }

        // Canonical, as Gradle gives its worker the class path with each backslash doubled.
        public bool Has(string folder) => Classpath.Any(entry => entry.Length > 0 && PathNames.IsUnder(PathNames.Canonical(entry), folder));
    }

    /// <summary>That a class ran in the module core of a build, on this JDK, with classes of that build and none of the other's: its class path is what the model of the build's slice has for
    /// the set, entry by entry and in that order.</summary>
    public static void Is(Seen seen, LinkedImports linked, string root, string build, string other, int jdk, string set = "main")
    {
        WorkspaceSnapshot model = linked.View.Slices.Single(slice => PathNames.Same(slice.Root, Path.Combine(root, build))).Snapshot!;
        // A test's JVM has what its build tool adds: Gradle its worker before the class path, of which it leaves out folders that are not there, and Maven's Surefire a separator at its end.
        bool isTest = set == "test", isGradle = model.BuildSystem == JvmBuildSystem.Gradle;
        string[] classpath = isTest && isGradle ? seen.Classpath[1..] : isTest && seen.Classpath[^1].Length == 0 ? seen.Classpath[..^1] : seen.Classpath;
        if (isTest && isGradle) Assert.Equal("gradle-worker.jar", Path.GetFileName(seen.Classpath[0]));
        string[] declared = [.. model.Module("core")!.SourceSet(set)!.RuntimeClasspath.Select(entry => PathNames.Canonical(entry.Path)).Where(path => !(isTest && isGradle) || Path.Exists(path))], got = [.. classpath.Select(PathNames.Canonical)];
        // More than its classes, or there would be no order to see.
        Assert.True(declared.Length >= 3 && declared.SequenceEqual(got, PathNames.Comparer), $"{build} {set}\ndeclared: {string.Join("\n  ", declared)}\ngot: {string.Join("\n  ", got)}");
        Assert.True(PathNames.Same(PathNames.Canonical(seen.Folder), Path.Combine(root, build, "core")), seen.Folder);
        Assert.True((jdk, true, false) == (seen.Java, seen.Has(Path.Combine(root, build)), seen.Has(Path.Combine(root, other))), $"{build} on {jdk}, not {other}: {seen.Java} with {string.Join(Path.PathSeparator, seen.Classpath)}");
    }

    /// <summary>What a class said last, in the text a tool answered. The Run window's console breaks a long line where its window ends, so a program says where its own ends.</summary>
    public static Seen Said(string output, string of = "main")
    {
        string[] said = output.Split($"seen {of}|");
        Assert.True(said.Length >= 2, output);
        int end = said[^1].IndexOf("|end", StringComparison.Ordinal);
        return Seen.Of($"seen {of}|" + (end < 0 ? said[^1] : said[^1][..end]).ReplaceLineEndings(string.Empty));
    }

    /// <summary>A window on the folder, which agents may use, with these builds linked, or found linked again.</summary>
    public static async Task<EditorWindow> OpenAsync(string root, string state, bool link, params string[] builds)
    {
        EditorWindow window = EditorApplication.CreateWindow(null);
        (window.AgentsUnattended, window.WorkspaceCache, window.Width, window.Height) = (true, Path.Combine(state, WorkspaceModelCache.FileName), 1200, 800);
        window.Show();
        await window.OpenWorkspaceAsync(root, TestContext.Current.CancellationToken);
        foreach (string build in builds)
        {
            string folder = Path.Combine(root, build);
            if (link) Assert.Null((await window.Session!.Linked.LinkAsync(folder, null, TestContext.Current.CancellationToken)).Refusal?.Reason);
            await Wait.UntilAsync(() => window.Session!.Linked.Builds.Any(one => PathNames.Same(one.Snapshot.Root, folder)), build + " to be imported",
                () => string.Join('\n', window.Session!.Linked.View.Slices.Select(slice => slice.Health)), Long);
        }
        return window;
    }

    public static async Task CloseAsync(EditorWindow window)
    {
        if (window.Session is { } session) await session.CancelAsync();
        TaskCompletionSource closed = new();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(60) * TestRun.TimeScale, CancellationToken.None);
    }

    /// <summary>Runs a test on a trusted folder of its own, and leaves nothing of it.</summary>
    public static async Task InAsync(Func<string, string, Task> test)
    {
        string root = PathNames.Canonical(TestFolders.Create("real-builds-")), state = TestFolders.Create("real-builds-state-");
        await WorkspaceImportTests.EndAllHostsAsync();
        WorkspaceTrust.Trust(root);
        try
        {
            await test(root, state);
        }
        finally
        {
            await WorkspaceImportTests.EndAllHostsAsync();
            WorkspaceTrust.TakeBack(root);
            TestFolders.Delete(root);
            TestFolders.Delete(state);
        }
    }

    public static JvmOwnerKey Owner(LinkedImports linked, string root, string build) => linked.Links.Single(link => PathNames.Same(link.Build!.Root, Path.Combine(root, build))).Build!.Key;

    public static Task<string?> UnlinkAsync(LinkedImports linked, string root, string build) =>
        linked.UnlinkAsync(linked.Links.Single(link => PathNames.Same(link.Build!.Root, Path.Combine(root, build))), TestContext.Current.CancellationToken);

    /// <summary>The module core of a build, with a main and a test class that say where they run.</summary>
    private static void Core(string root, string build, string file, string text)
    {
        Write(root, $"{build}/core/{file}", text);
        Write(root, $"{build}/core/src/main/java/example/Main.java", """
            package example;

            public class Main {
                static String seen(String of) {
                    return "seen " + of + "|" + System.getProperty("user.dir") + "|" + System.getProperty("java.version") + "|" + System.getProperty("java.class.path");
                }

                public static void main(String[] args) throws Exception {
                    // The class's own place says which build it is of, wherever it was started.
                    String of = java.nio.file.Path.of(Main.class.getProtectionDomain().getCodeSource().getLocation().toURI()).toString();
                    java.nio.file.Files.writeString(java.nio.file.Path.of("mains.txt"), of + "\n", java.nio.file.StandardOpenOption.CREATE, java.nio.file.StandardOpenOption.APPEND);
                    System.out.println(seen("main") + "|end");
                }
            }

            """);
        Write(root, $"{build}/core/src/test/java/example/MainTest.java", """
            package example;

            class MainTest {
                @org.junit.jupiter.api.Test
                void says() throws Exception {
                    String says = Main.seen("test");
                    java.nio.file.Files.writeString(java.nio.file.Path.of("seen.txt"), says);
                }
            }

            """);
    }

    /// <summary>A build tool's wrapper in a folder. Each of its scripts writes to <c>ran.txt</c> beside it that it ran, and where, before it does its work.</summary>
    private static void Wrapper(string root, string fixture, string build, params string[] tools)
    {
        string source = WorkspaceImportTests.FixtureFolder(fixture);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string route = Path.GetRelativePath(source, file);
            if (!tools.Contains(route.Split(Path.DirectorySeparatorChar)[0], StringComparer.Ordinal)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, build, route))!);
            File.Copy(file, Path.Combine(root, build, route));
        }
        foreach (string script in tools[..2])
        {
            // After the first line: the one of mvnw.cmd opens a comment that hides the batch file from PowerShell.
            string path = Path.Combine(root, build, script), text = File.ReadAllText(path, System.Text.Encoding.Latin1);
            int line = text.IndexOf('\n') + 1;
            string ran = script.Contains('.', StringComparison.Ordinal) ? "@echo ran^|%CD%>>\"%~dp0ran.txt\"\r\n" : "echo \"ran|$PWD\" >> \"$(dirname \"$0\")/ran.txt\"\n";
            File.WriteAllText(path, text[..line] + ran + text[line..], System.Text.Encoding.Latin1);
        }
        TestFolders.MakeExecutable(Path.Combine(root, build, tools[0]));
    }

    /// <summary>How often a build's wrapper ran, each time in the build's own folder, as it says itself.</summary>
    public static int Ran(string root, string build)
    {
        string[] ran = Lines(Path.Combine(root, build, "ran.txt"));
        Assert.All(ran, line => Assert.True(line.StartsWith("ran|", StringComparison.Ordinal) && PathNames.Same(PathNames.Canonical(line[4..]), Path.Combine(root, build)), $"{build}: {line}"));
        return ran.Length;
    }

    /// <summary>How often the program example.Main of a build started, by what it wrote itself, wherever in the opened folder that was.</summary>
    public static int Mains(string root, string build) =>
        Directory.EnumerateFiles(root, "mains.txt", SearchOption.AllDirectories).SelectMany(Lines).Count(line => PathNames.IsUnder(line, Path.Combine(root, build)));

    private static string[] Lines(string file)
    {
        if (!File.Exists(file)) return [];
        using StreamReader text = new(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return [.. text.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r'))];
    }

    /// <summary>A program in the core of a build that works for some seconds in a method no other build has, to be profiled.</summary>
    public static void Busy(string root, string build) => Write(root, $"{build}/core/src/main/java/example/Busy.java", $$"""
        package example;

        public class Busy {
            static volatile double kept;

            static void {{build}}Work() {
                double sum = 0;
                for (int i = 1; i < 200_000; i++) sum += Math.sin(i) * Math.sqrt(i);
                kept = sum;
            }

            public static void main(String[] args) {
                System.out.println(Main.seen("busy") + "|end");
                long until = System.currentTimeMillis() + 2500;
                while (System.currentTimeMillis() < until) {{build}}Work();
            }
        }

        """);

    /// <summary>A Gradle build that asks for a JDK, and has a class path of its own.</summary>
    public static void Gradle(string root, string build, int jdk)
    {
        Wrapper(root, "gradle", build, "gradlew", "gradlew.bat", "gradle");
        Write(root, build + "/settings.gradle", $"rootProject.name = '{build}'\ninclude 'core'\n");
        Core(root, build, "build.gradle", $$"""
            plugins { id 'java' }
            repositories { mavenCentral() }
            java { toolchain { languageVersion = JavaLanguageVersion.of({{jdk}}) } }
            dependencies {
                implementation 'org.opentest4j:opentest4j:1.3.0'
                implementation 'org.apiguardian:apiguardian-api:1.1.2'
                testImplementation 'org.junit.jupiter:junit-jupiter:5.13.4'
                testRuntimeOnly 'org.junit.platform:junit-platform-launcher'
            }
            test { useJUnitPlatform() }
            tasks.register('say', JavaExec) { classpath = sourceSets.main.runtimeClasspath; mainClass = 'example.Main' }
            tasks.register('where') { def at = gradle.gradleHomeDir.name + '|' + rootDir; doLast { println 'seen task|' + at } }
            def generate = tasks.register('generate') {
                def out = layout.buildDirectory.dir('generated/sources/mine')
                outputs.dir(out)
                doLast { def f = new File(out.get().asFile, 'made/Made.java'); f.parentFile.mkdirs(); f.text = 'package made; public class Made { }' }
            }
            sourceSets.main.java.srcDir(generate)
            """);
    }

    /// <summary>desktop, built by Gradle, and server, built by Maven.</summary>
    public static void Make(string root, int desktop, int server)
    {
        Gradle(root, "desktop", desktop);
        Wrapper(root, "maven-layouts", "server", "mvnw", "mvnw.cmd", ".mvn");
        static string Pom(string name, string body) => $"<project xmlns=\"http://maven.apache.org/POM/4.0.0\"><modelVersion>4.0.0</modelVersion><groupId>example</groupId><artifactId>{name}</artifactId><version>1</version>{body}</project>";
        Write(root, "server/pom.xml", Pom("server", "<packaging>pom</packaging><modules><module>core</module></modules>"));
        Core(root, "server", "pom.xml", Pom("core", $"""
            <properties><maven.compiler.release>17</maven.compiler.release><project.build.sourceEncoding>UTF-8</project.build.sourceEncoding></properties>
            <dependencies>
              <dependency><groupId>org.apiguardian</groupId><artifactId>apiguardian-api</artifactId><version>1.1.2</version></dependency>
              <dependency><groupId>org.opentest4j</groupId><artifactId>opentest4j</artifactId><version>1.3.0</version></dependency>
              <dependency><groupId>org.junit.jupiter</groupId><artifactId>junit-jupiter</artifactId><version>5.13.4</version><scope>test</scope></dependency></dependencies>
            <build><plugins>
              <plugin><artifactId>maven-compiler-plugin</artifactId><version>3.14.0</version></plugin>
              <plugin><artifactId>maven-surefire-plugin</artifactId><version>3.5.3</version></plugin>
              <plugin><artifactId>maven-toolchains-plugin</artifactId><version>3.3.0</version><executions><execution><goals><goal>toolchain</goal></goals></execution></executions>
                <configuration><toolchains><jdk><version>{server}</version></jdk></toolchains></configuration></plugin>
              <plugin><artifactId>maven-antrun-plugin</artifactId><version>3.1.0</version><executions><execution><phase>generate-sources</phase><goals><goal>run</goal></goals>
                <configuration><target><mkdir dir="target/generated-sources/made"/><echo file="target/generated-sources/made/Made.java">package made; public class Made {"{ }"}</echo></target></configuration></execution></executions></plugin>
            </plugins></build>
            """));
    }
}
