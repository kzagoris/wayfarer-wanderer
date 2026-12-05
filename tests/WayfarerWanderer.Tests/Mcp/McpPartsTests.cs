using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.Tests;

/// <summary>The MCP server's parts that need no window: <c>--headless</c> read and refused beside any other flag, what an
/// agent reads and changes, the variables a start for an agent is told by and takes out, the first start's question left
/// to the person's next start, and the command that starts the installed Wayfarer.</summary>
public class McpPartsTests
{
    [Fact]
    public void HeadlessTakesAFolderAlone()
    {
        string folder = Directory.CreateTempSubdirectory("wayfarer-mcp-headless-").FullName;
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
        // A JDK's or library's class as Go to Declaration writes it: read, never changed.
        string jdk = Path.Combine(EditorWindow.JdtSources, "java.base", "String.java");
        Assert.True(AgentReach.Reads(jdk, folder));
        Assert.False(AgentReach.Changes(jdk, folder));
        Assert.False(AgentReach.Reads("/etc/passwd", folder));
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
            McpProxy.CheckVariables();
            Environment.SetEnvironmentVariable(McpNames.StartedForVariable, was);
        }
    }

    [AvaloniaFact]
    public void AStartForAnAgentLeavesTheFirstStartToTheNext()
    {
        string root = Directory.CreateTempSubdirectory("wayfarer-mcp-first-").FullName;
        try
        {
            StateStore state = StateStore.Open(root);
            try
            {
                Assert.False(state.UsedBefore);
                Assert.False(state.FirstStartLeft);
                state.LeaveFirstStart(true);
                Assert.True(state.FirstStartLeft);
                state.LeaveFirstStart(false);
                Assert.False(state.FirstStartLeft);
                state.LeaveFirstStart(false);
            }
            finally
            {
                state.Release();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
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
        Assert.Equal(("example", "Outer"), EditorWindow.KotlinClassOf("jdt://contents/library.jar/example/Outer$Inner.class"));
        Assert.Null(EditorWindow.KotlinClassOf("file:///tmp/Main.java"));
    }

    [Fact]
    public void TheInstalledAppStartsOnTheFolderWithTheVariables()
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "macOS starts the bundle through LaunchServices.");
        string folder = Path.GetTempPath();
        System.Diagnostics.ProcessStartInfo start = InstalledApp.Command(folder, new Dictionary<string, string> { [McpNames.StartedForVariable] = "agent" });
        // An AppImage's copy starts the image, not the program mounted inside it, which goes as the image ends.
        Assert.Equal(ThisCopy.AppImage ?? Environment.ProcessPath, start.FileName);
        Assert.Equal([folder], start.ArgumentList);
        Assert.Equal(folder, start.WorkingDirectory);
        Assert.Equal("agent", start.Environment[McpNames.StartedForVariable]);
    }
}
