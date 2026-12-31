using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The MCP server's parts that need no window: <c>--headless</c> read and refused beside any other flag, what an
/// agent reads and changes, the variables a start for an agent is told by and takes out, the first start's question left
/// to the person's next start, and the command that starts the installed Wayfarer.</summary>
public class McpPartsTests
{
    [Fact]
    public void HeadlessTakesAFolderAlone()
    {
        string folder = TestFolders.Create("wayfarer-mcp-headless-");
        try
        {
            Assert.Equal(new LaunchArguments(null, false) { Headless = true }, LaunchArguments.Parse(["--headless"]));
            Assert.Equal(new LaunchArguments(PathNames.Canonical(folder), false) { Headless = true }, LaunchArguments.Parse(["--headless", folder]));
            Assert.Contains("takes only a folder", Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--headless", "--no-mcp"])).Message, StringComparison.Ordinal);
            Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--headless", "--new-window"]));
            Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--mcp-attach", "--headless"]));
            Assert.Throws<FormatException>(() => LaunchArguments.Parse(["--headless", "--headless"]));
            Assert.False(LaunchArguments.Parse([folder]).Headless);
        }
        finally
        {
            Directory.Delete(folder);
        }
    }

    [Fact]
    public void AnAgentChangesTheFolderAndReadsTheSourcesItWasShown()
    {
        string folder = Path.Combine(Path.GetTempPath(), "some project");
        Assert.True(AgentReach.Changes(Path.Combine(folder, "src", "Main.java"), folder));
        Assert.True(AgentReach.Changes(folder, folder));
        Assert.False(AgentReach.Changes(Path.Combine(Path.GetTempPath(), "some project 2", "Main.java"), folder));
        Assert.False(AgentReach.Changes(Path.Combine(folder, "Main.java"), null));
        // A JDK's or library's class as Go to Declaration writes it: read, never changed; in the state's own folder of them.
        string jdk = Path.Combine(EditorWindow.OwnJdtSources(), "0123456789ab", "String.java");
        Assert.True(AgentReach.Reads(jdk, folder));
        Assert.False(AgentReach.Changes(jdk, folder));
        Assert.False(AgentReach.Reads(Path.Combine(EditorWindow.OwnJdtSources(), "0123456789ab", "notes.txt"), folder));
        Assert.False(AgentReach.Reads("/etc/passwd", folder));
        // The Maven repository's files are no declaration's: its jars and poms are never an agent's to read.
        string repository = WayfarerWanderer.Jvm.MavenCentral.LocalRepository();
        Assert.False(AgentReach.Reads(Path.Combine(repository, "org", "example", "lib", "1.0", "lib-1.0.pom"), folder));
        Assert.False(AgentReach.Reads(Path.Combine(repository, "org", "example", "lib", "1.0", "Lib.java"), folder));
    }

    [Fact]
    public void TheJdtSourcesAreTheUsersOwnNeverAFolderPlantedInTheSharedTemporary()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows' temporary folder is the user's own.");
        string sources = EditorWindow.JdtSources;
        Assert.False(PathNames.IsUnder(sources, Path.Combine(Path.GetTempPath(), "wayfarer-jdt-sources")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(EditorWindow.OwnJdtSources()));
        }
    }

    [Fact]
    public void AStartForAnAgentIsToldSoOnceAndAnythingElseIsFatal()
    {
        string? was = Environment.GetEnvironmentVariable(McpNames.StartedForVariable);
        string? start = Environment.GetEnvironmentVariable(McpNames.StartVariable);
        try
        {
            Environment.SetEnvironmentVariable(McpNames.StartVariable, null);
            Environment.SetEnvironmentVariable(McpNames.StartedForVariable, "agent");
            McpProxy.CheckVariables();
            Assert.True(McpProxy.StartedForAgent);
            // Taken out, so nothing it starts inherits it.
            Assert.Null(Environment.GetEnvironmentVariable(McpNames.StartedForVariable));
            Environment.SetEnvironmentVariable(McpNames.StartedForVariable, "person");
            Assert.Throws<FormatException>(McpProxy.CheckVariables);
            // One for a worktree says which, by a full path to a folder that is there.
            Environment.SetEnvironmentVariable(McpNames.StartedForVariable, McpProxy.StartedForWorktree);
            Assert.Throws<FormatException>(McpProxy.CheckVariables);
            foreach (string none in new[] { "somewhere", Path.Combine(AppContext.BaseDirectory, "not-there") })
            {
                Environment.SetEnvironmentVariable(McpNames.WorktreeVariable, none);
                Assert.Throws<FormatException>(McpProxy.CheckVariables);
            }
            Environment.SetEnvironmentVariable(McpNames.StartedForVariable, McpProxy.StartedForWorktree);
            Environment.SetEnvironmentVariable(McpNames.WorktreeVariable, AppContext.BaseDirectory);
            McpProxy.CheckVariables();
            Assert.True(McpProxy.BesidePerson && !McpProxy.StartedForAgent);
            Assert.Equal(PathNames.Canonical(AppContext.BaseDirectory), McpProxy.Worktree);
            Assert.Null(Environment.GetEnvironmentVariable(McpNames.StartedForVariable));
            Assert.Null(Environment.GetEnvironmentVariable(McpNames.WorktreeVariable));
            Environment.SetEnvironmentVariable(McpNames.StartedForVariable, null);
            Environment.SetEnvironmentVariable(McpNames.StartVariable, "visible");
            Assert.Throws<FormatException>(McpProxy.CheckVariables);
            Environment.SetEnvironmentVariable(McpNames.StartVariable, "headless");
            McpProxy.CheckVariables();
            Assert.True(McpProxy.StartsHeadless);
        }
        finally
        {
            Environment.SetEnvironmentVariable(McpNames.StartVariable, start);
            Environment.SetEnvironmentVariable(McpNames.StartedForVariable, null);
            Environment.SetEnvironmentVariable(McpNames.WorktreeVariable, null);
            McpProxy.CheckVariables();
            Environment.SetEnvironmentVariable(McpNames.StartedForVariable, was);
        }
    }

    [AvaloniaFact]
    public void AStartForAnAgentLeavesTheFirstStartToTheNext()
    {
        string root = TestFolders.Create("wayfarer-mcp-first-");
        try
        {
            // Three starts of one state folder: the agent's asks nothing, the person's next asks, the one after does not.
            Assert.False(Started(root, forAgent: true));
            Assert.True(File.Exists(Path.Combine(root, StateStore.FirstStartLeftFile)));
            Assert.True(Started(root, forAgent: false));
            Assert.False(File.Exists(Path.Combine(root, StateStore.FirstStartLeftFile)));
            Assert.False(Started(root, forAgent: false));
            // A start for an agent of a state used before leaves nothing behind.
            Assert.False(Started(root, forAgent: true));
            Assert.False(File.Exists(Path.Combine(root, StateStore.FirstStartLeftFile)));
        }
        finally
        {
            TestFolders.Delete(root);
        }

        // A start of the state: whether it asks the first start's question, the state used once it ends (its settings kept).
        static bool Started(string root, bool forAgent)
        {
            StateStore state = StateStore.Open(root);
            try
            {
                return EditorWindow.AsksFirstStart(state, forAgent);
            }
            finally
            {
                File.WriteAllText(Path.Combine(root, StateStore.SettingsFile), "{}");
                state.Release();
            }
        }
    }

    /// <summary>The Kotlin class a Java name's hover card names, where JDT LS answers no definition of a class the Kotlin
    /// compiler made, which has no source; and the class a <c>jdt://</c> address names.</summary>
    [Theory]
    [InlineData("```java\nString example.GreetingKt.message(@NotNull String name)\n```", "example", "GreetingKt")]
    [InlineData("```java\njava.util.List<java.lang.String> com.acme.util.NamesKt.all(java.util.List<String> names)\n```", "com.acme.util", "NamesKt")]
    [InlineData("```java\nexample.Prefix\n```", "example", "Prefix")]
    [InlineData("```java\nint example.Prefix.COUNT\n```", "example", "Prefix")]
    [InlineData("```java\nString name\n```", null, null)]
    [InlineData("", null, null)]
    public void AJavaNamesKotlinClassIsReadFromItsCard(string card, string? package, string? named)
    {
        (string Package, string Class)? found = EditorWindow.QualifiedInCard(card);
        Assert.Equal(package, found?.Package);
        Assert.Equal(named, found?.Class);
    }

    [Fact]
    public void AJdtAddressNamesItsClass()
    {
        Assert.Equal(("example", "GreetingKt"), EditorWindow.KotlinClassOf("jdt://contents/classes/example/GreetingKt.class?=library/%3Cexample(GreetingKt.class"));
        Assert.Equal(("example", "Outer$Inner"), EditorWindow.KotlinClassOf("jdt://contents/library.jar/example/Outer$Inner.class"));
        Assert.Equal(("example", "GreetingKt"), EditorWindow.KotlinClassOf("jdt://contents/0/example/Greeting.kt?=app.main/C:%5C/classes%5C/0%3Cexample%28GreetingKt.class"));
        Assert.Null(EditorWindow.KotlinClassOf("file:///tmp/Main.java"));
    }

    [Fact]
    public void TheInstalledAppStartsOnTheFolderWithTheVariables()
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "macOS starts the bundle through LaunchServices.");
        string folder = Path.GetTempPath();
        System.Diagnostics.ProcessStartInfo start = InstalledApp.Command(folder, new Dictionary<string, string> { [McpNames.StartedForVariable] = "agent" });
        Assert.Equal(InstalledApp.Program, start.FileName);
        Assert.Equal([folder], start.ArgumentList);
        Assert.Equal(folder, start.WorkingDirectory);
        Assert.Equal("agent", start.Environment[McpNames.StartedForVariable]);
    }

    [Fact]
    public void AnAppImagesCopyStartsTheImageNotTheProgramMountedInIt()
    {
        // An AppImage's copy starts the image, not the program mounted inside it, which goes as the image ends.
        Assert.Equal("/home/someone/Wayfarer.AppImage", InstalledApp.ProgramOf("/home/someone/Wayfarer.AppImage", "/tmp/.mount_WayfaXyZ/usr/bin/WayfarerWanderer.App"));
        Assert.Equal("/opt/wayfarer/WayfarerWanderer.App", InstalledApp.ProgramOf(null, "/opt/wayfarer/WayfarerWanderer.App"));
        Assert.Null(InstalledApp.ProgramOf(null, null));
    }

    [Fact]
    public void OnMacOSANewInstanceTakesTheFolderAsItsArgument()
    {
        System.Diagnostics.ProcessStartInfo start = InstalledApp.BundleCommand("/Applications/Wayfarer Wanderer.app", "/Users/someone/project",
            new Dictionary<string, string> { [McpNames.StartedForVariable] = "agent" });
        Assert.Equal("/usr/bin/open", start.FileName);
        // -n: never the running Wayfarer, which reads no folder handed to it as an event; --args: the folder as argv.
        Assert.Equal(["-n", "--env", $"{McpNames.StartedForVariable}=agent", "-a", "/Applications/Wayfarer Wanderer.app", "--args", "/Users/someone/project"], start.ArgumentList);
    }

    [Fact]
    public void AnOverloadIsToldByItsParametersAndADoubtIsSaidNeverGuessed()
    {
        string text = """
            package example

            // fun greet(name: String): an old signature, kept in a comment
            /* fun greet(count: Int) */
            fun greet(name: String) = "Hello $name"

            fun greet(count: Int, loud: Boolean = false) = "Hi ".repeat(count)

            fun String.shout(times: Int) = uppercase().repeat(times)

            fun pick(a: List<String>) = a.first()
            fun pick(a: Map<String, Int>) = a.keys.first()

            val title: String = "Wayfarer"

            class Box(val size: Int) {
                fun open(): Int = size
                companion object {
                    fun make(): Box = Box(1)
                }
            }
            """;
        string[] lines = text.Split('\n');
        void At(string? member, IReadOnlyList<string>? parameters, string className, string line, string name)
        {
            KotlinDeclarations.Found found = KotlinDeclarations.In(text, className, member, parameters);
            Assert.True(found.At is not null, $"{member} was not found");
            Assert.Equal(line, lines[found.At.Value.Line].Trim());
            Assert.Equal(lines[found.At.Value.Line].IndexOf(name, lines[found.At.Value.Line].IndexOf("fun", StringComparison.Ordinal) is int fun and >= 0 ? fun : 0, StringComparison.Ordinal), found.At.Value.Column);
        }
        At("greet", ["String"], "GreetingKt", "fun greet(name: String) = \"Hello $name\"", "greet");
        At("greet", ["int", "boolean"], "GreetingKt", "fun greet(count: Int, loud: Boolean = false) = \"Hi \".repeat(count)", "greet");
        At("shout", ["String", "int"], "GreetingKt", "fun String.shout(times: Int) = uppercase().repeat(times)", "shout");
        At("pick", ["java.util.Map<String, Integer>"], "GreetingKt", "fun pick(a: Map<String, Int>) = a.keys.first()", "pick");
        At("getTitle", [], "GreetingKt", "val title: String = \"Wayfarer\"", "title");
        At("open", [], "Box", "fun open(): Int = size", "open");
        At("make", [], "Box", "fun make(): Box = Box(1)", "make");
        At(null, null, "Box", "class Box(val size: Int) {", "Box");

        // Two that fit equally: said, with their lines, and no place given.
        KotlinDeclarations.Found doubtful = KotlinDeclarations.In(text, "GreetingKt", "greet", null);
        Assert.Null(doubtful.At);
        Assert.Equal([5, 7], doubtful.Doubtful);
        // None of that name: none, never the file's first line.
        Assert.Equal(KotlinDeclarations.Found.None, KotlinDeclarations.In(text, "GreetingKt", "missing", ["String"]));
        Assert.Equal(KotlinDeclarations.Found.None, KotlinDeclarations.In(text, "GreetingKt", "open", []));
    }

    [Fact]
    public void ANestedClassIsFoundInEachClassAroundItAndNeverAsTheClassAroundIt()
    {
        string text = """
            package example

            class Outer {
                fun size(): Int = 0
                class Inner {
                    fun size(): Int = 1
                    inner class Deeper
                }
                companion object {
                    fun make(): Outer = Outer()
                }
            }

            interface Named {
                fun name(): String = "named"
            }
            """;
        string[] lines = text.Split('\n');
        string Line(KotlinDeclarations.Found found) => found.At is { } at ? lines[at.Line].Trim() + "@" + at.Column : "none";
        Assert.Equal("class Inner {@10", Line(KotlinDeclarations.In(text, "Outer$Inner", null, null)));
        Assert.Equal("fun size(): Int = 1@12", Line(KotlinDeclarations.In(text, "Outer$Inner", "size", [])));
        Assert.Equal("inner class Deeper@20", Line(KotlinDeclarations.In(text, "Outer$Inner$Deeper", null, null)));
        Assert.Equal("fun make(): Outer = Outer()@12", Line(KotlinDeclarations.In(text, "Outer$Companion", "make", [])));
        Assert.Equal("fun name(): String = \"named\"@8", Line(KotlinDeclarations.In(text, "Named$DefaultImpls", "name", ["Named"])));
        // What is not there is not found, rather than the class around it.
        Assert.Equal(KotlinDeclarations.Found.None, KotlinDeclarations.In(text, "Outer$Missing", null, null));
        Assert.Equal(KotlinDeclarations.Found.None, KotlinDeclarations.In(text, "Outer$1", "size", []));
        Assert.Equal(KotlinDeclarations.Found.None, KotlinDeclarations.In(text, "Inner", null, null));
    }

    [Fact]
    public void AnArrayOrVarargIsToldFromOneValue()
    {
        Assert.False(KotlinDeclarations.SameType("String[]", "String"));
        Assert.False(KotlinDeclarations.SameType("String...", "kotlin.String"));
        Assert.True(KotlinDeclarations.SameType("String[]", "Array<String>"));
        Assert.True(KotlinDeclarations.SameType("String...", "vararg String"));
        Assert.True(KotlinDeclarations.SameType("int...", "vararg Int"));
        Assert.True(KotlinDeclarations.SameType("int[]", "IntArray"));
        Assert.False(KotlinDeclarations.SameType("String", "vararg String"));
        Assert.False(KotlinDeclarations.SameType("int", "IntArray"));
        string text = """
            fun join(vararg parts: String) = parts.joinToString()
            fun join(part: String) = part
            """;
        Assert.Equal(0, KotlinDeclarations.In(text, "TextKt", "join", ["String[]"]).At?.Line);
        Assert.Equal(1, KotlinDeclarations.In(text, "TextKt", "join", ["String"]).At?.Line);
    }

    [Theory]
    [InlineData("```java\nString example.GreetingKt.message(@NotNull String name)\n```", "message", "String")]
    [InlineData("```java\nString example.GreetingKt.greet(int count, boolean loud)\n```", "greet", "int|boolean")]
    [InlineData("```java\nString example.GreetingKt.pick(java.util.Map<String, Integer> a)\n```", "pick", "java.util.Map<String, Integer>")]
    [InlineData("```java\nString example.GreetingKt.none()\n```", "none", "")]
    [InlineData("```java\nint example.Prefix.COUNT\n```", "COUNT", null)]
    public void ACardNamesItsMemberAndItsParametersTypes(string card, string member, string? parameters)
    {
        (string Member, IReadOnlyList<string>? Parameters)? named = KotlinDeclarations.MemberInCard(card);
        Assert.Equal(member, named?.Member);
        Assert.Equal(parameters, named?.Parameters is { } types ? string.Join('|', types) : null);
    }

    [Fact]
    public void TheRunConfigurationsAreTheToolbarsWithItsChoiceMarked()
    {
        string root = Path.Combine(Path.GetTempPath(), "runs");
        JvmToolchain toolchain = new(null, 21, null);
        JvmModule app = new("app", "app", Path.Combine(root, "app"), toolchain, toolchain, toolchain,
            ["run"], [new JvmMainClass("example.MainKt", Path.Combine(root, "app", "Main.kt")) { Configured = true }]) { Key = TestKeys.Module("app") };
        WorkspaceSnapshot snapshot = new(1, root, JvmBuildSystem.Gradle, Path.Combine(root, "settings.gradle.kts"), toolchain, [app]);
        JvmLaunchConfiguration current = new() { Module = "app", MainClass = "example.MainKt" };
        GradleRunConfiguration serve = new(Guid.NewGuid(), "Serve", "bootRun", ["--info"]);
        GradleRunConfiguration check = new(Guid.NewGuid(), "Check", "check", []);

        // A saved configuration chosen: it is what Run starts, not the main class.
        Assert.Equal(["Check (Gradle: check)", "Serve (Gradle: bootRun --info) (chosen)", "app: example.MainKt"],
            EditorWindow.RunConfigurationsOf(snapshot, new GradleRunConfigurations.Contents([serve, check], serve.Id), current));
        // Current File chosen: the main class Run picks.
        Assert.Equal(["Check (Gradle: check)", "Serve (Gradle: bootRun --info)", "app: example.MainKt (chosen)"],
            EditorWindow.RunConfigurationsOf(snapshot, new GradleRunConfigurations.Contents([serve, check], null), current));
        Assert.Empty(EditorWindow.RunConfigurationsOf(null, null, current));
    }
}
