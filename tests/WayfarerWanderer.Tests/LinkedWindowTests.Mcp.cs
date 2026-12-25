using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What an agent is told of linked builds and has run of them, over the window's own socket.</summary>
public sealed partial class LinkedWindowTests
{
    private const string AMain = "example.Main";

    private async Task<McpClient> AgentAsync()
    {
        Window.AgentsUnattended = true;
        return await McpWindowTests.ConnectAsync(Window);
    }

    private static Dictionary<string, object?> With(params (string Name, object? Value)[] arguments) => arguments.ToDictionary(one => one.Name, one => one.Value);

    private static async Task<JsonElement> ToldAsync(McpClient agent, string tool, params (string, object?)[] arguments) => McpWindowTests.Json(await McpWindowTests.CallAsync(agent, tool, With(arguments), TimeSpan.FromMinutes(1)));

    private static async Task<string> RefusedAsync(McpClient agent, string tool, params (string, object?)[] arguments) => McpWindowTests.Text(await McpWindowTests.Refused(agent, tool, With(arguments), TimeSpan.FromMinutes(1)));

    private static string[] Texts(JsonElement list, string? of = null) => [.. list.EnumerateArray().Select(one => (of is null ? one : one.GetProperty(of)).GetString()!)];

    /// <summary>In a folder with no build of its own: a module is taken by the label workspace gives it, alone where one build has it, and refused with the labels to give where two have.</summary>
    [AvaloniaFact]
    public Task AnAgentsWorkIsOfTheBuildItNames() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        await using McpClient agent = await AgentAsync();
        JsonElement workspace = await ToldAsync(agent, McpTools.Workspace);
        Assert.Equal(["core (desktop)", "core (server)"], Texts(workspace.GetProperty("modules"), "name").Where(name => name.StartsWith("core", StringComparison.Ordinal)));
        Assert.Equal(["core (desktop): example.Main (chosen)", "core (desktop): example.Onlydesktop", "core (server): example.Main", "core (server): example.Onlyserver"], Texts(workspace.GetProperty("runConfigurations")));
        Assert.Equal([("desktop", "Gradle", "current"), ("server", "Gradle", "current")],
            workspace.GetProperty("builds").EnumerateArray().Select(build => (build.GetProperty("name").GetString(), build.GetProperty("buildSystem").GetString(), build.GetProperty("state").GetString())));

        // Each by its label, in its own folder: Ran asserts where the wrapper ran.
        foreach (string folder in new[] { "server", "desktop" })
        {
            string other = folder == "server" ? "desktop" : "server", core = $"core ({folder})";
            int before = Ran(folder).Length, others = Ran(other).Length;
            string? Last() { string[] ran = Ran(folder); Assert.Equal((++before, others), (ran.Length, Ran(other).Length)); return ran[^1]; }

            JsonElement ran = await ToldAsync(agent, McpTools.Run, ("configuration", $"{core}: {AMain}"));
            Assert.Equal($"{core}: {AMain} exited with code 0", ran.GetProperty("status").GetString());
            Assert.Contains(":core:wayfarerRun", Last(), StringComparison.Ordinal);
            await ToldAsync(agent, McpTools.Run, ("configuration", "example.Only" + folder));
            Assert.Contains(":core:wayfarerRun", Last(), StringComparison.Ordinal);
            await ToldAsync(agent, McpTools.Run, ("configuration", $"core: example.Only{folder}"));
            Assert.Contains(":core:wayfarerRun", Last(), StringComparison.Ordinal);
            await ToldAsync(agent, McpTools.Build, ("module", core));
            Assert.StartsWith(":core:classes", Last(), StringComparison.Ordinal);
            await ToldAsync(agent, McpTools.Build, ("module", core), ("task", "check"));
            Assert.StartsWith(":core:check", Last(), StringComparison.Ordinal);
            await ToldAsync(agent, McpTools.TestsRun, ("module", core));
            Assert.StartsWith(":core:test", Last(), StringComparison.Ordinal);
            await ToldAsync(agent, McpTools.TestsRun, ("module", core), ("filter", "MainTest"));
            Assert.Contains("--tests example.MainTest", Last(), StringComparison.Ordinal);
            // The adapter and the JDK are not there: what was built for them is, and the answer says what became of it. Real ones are in TestRunAndDebugTests and McpLaunchTests.
            foreach (string tool in new[] { McpTools.DebugStart, McpTools.Profile })
            {
                CallToolResult answer = await McpWindowTests.Until(agent.CallToolAsync(tool, With(("configuration", $"{core}: {AMain}")), cancellationToken: Cancel).AsTask(), TimeSpan.FromMinutes(1));
                Assert.True(answer.IsError);
                Assert.Equal(tool == McpTools.Profile ? $"No recording of {core}: {AMain} was written: the program did not start or exited before writing one" : "Module 'core' has no runtime classpath in snapshot 1.", McpWindowTests.Text(answer));
                await Wait.UntilAsync(() => Ran(folder).Length == before + 1 && !Session.IsRunning && !Session.IsProfiling && !Session.IsProfilerStarting, tool + " to have built and ended");
                Assert.Contains(":core:", Last(), StringComparison.Ordinal);
            }
        }

        (int Desktop, int Server) all = (Ran("desktop").Length, Ran("server").Length);
        foreach ((string tool, (string, object?)[] asked) in new (string, (string, object?)[])[]
        {
            (McpTools.Run, [("configuration", $"core: {AMain}")]), (McpTools.Run, [("configuration", "Main")]), (McpTools.DebugStart, [("configuration", AMain)]), (McpTools.Profile, [("configuration", AMain)]),
            (McpTools.Build, [("module", "core")]), (McpTools.Build, [("task", ":core:check")]), (McpTools.TestsRun, [("module", "core")]), (McpTools.TestsRun, [("filter", "MainTest")]),
            (McpTools.FindInFiles, [("text", "class"), ("scope", "module"), ("module", "core")]), (McpTools.LibraryAdd, [("coordinates", "org.example:lib:1.0"), ("module", "core")]),
        })
        {
            string refused = await RefusedAsync(agent, tool, asked);
            Assert.True(refused.Contains("core (desktop)", StringComparison.Ordinal) && refused.Contains("core (server)", StringComparison.Ordinal), $"{tool}: {refused}");
        }
        Assert.Contains("'none'", await RefusedAsync(agent, McpTools.Build, ("module", "none")), StringComparison.Ordinal);
        Assert.Contains("desktop", await RefusedAsync(agent, McpTools.Build), StringComparison.Ordinal);
        Assert.Equal(all, (Ran("desktop").Length, Ran("server").Length));

        JsonElement found = await ToldAsync(agent, McpTools.FindInFiles, ("text", "class Main "), ("scope", "module"), ("module", "core (server)"));
        Assert.Contains("server", found.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("desktop", found.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(["core (desktop)", "core (server)"], Texts((await ToldAsync(agent, McpTools.ProjectStructure)).GetProperty("modules"), "name").Where(name => name.StartsWith("core", StringComparison.Ordinal)));

        // Two saved runs of one name are told apart by their builds, and each runs in its own.
        GradleRunConfiguration check = new(Guid.NewGuid(), "check all", "check", []) { Owner = Owner("desktop") };
        Session.GradleRuns.Save(check);
        Session.GradleRuns.Save(check with { Id = Guid.NewGuid(), Owner = Owner("server") });
        Session.GradleRuns.Select(null);
        Assert.Equal(["check all (desktop) (Gradle: check)", "check all (server) (Gradle: check)"], Texts((await ToldAsync(agent, McpTools.Workspace)).GetProperty("runConfigurations")).Where(name => name.StartsWith("check", StringComparison.Ordinal)));
        Assert.Contains("check all (server)", await RefusedAsync(agent, McpTools.Run, ("configuration", "check all")), StringComparison.Ordinal);
        await ToldAsync(agent, McpTools.Run, ("configuration", "check all (server)"));
        Assert.Equal((all.Desktop, ++all.Server), (Ran("desktop").Length, Ran("server").Length));

        // Once its link is gone its label names nothing, and the other's plain name is enough.
        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[1], Cancel));
        await RefusedAsync(agent, McpTools.Build, ("module", "core (server)"));
        await ToldAsync(agent, McpTools.Build, ("module", "core"));
        Assert.Equal((all.Desktop + 1, all.Server), (Ran("desktop").Length, Ran("server").Length));
    });

    /// <summary>Tests of one name are listed with the module to give tests_run, and what each run came to is told of its own build's test.</summary>
    [AvaloniaFact]
    public Task ATestIsListedAsItCanBeRun() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "server");
        await using McpClient agent = await AgentAsync();
        string own = Path.GetFileName(root);
        JsonElement[] listed = [.. (await ToldAsync(agent, McpTools.TestsList)).EnumerateArray()];
        Assert.Equal([$"core ({own}):test", "core (server):test"], listed.Select(test => test.GetProperty("module").GetString()));
        await ToldAsync(agent, McpTools.TestsRun, ("module", "core (server):test"), ("filter", "MainTest"));
        Assert.Equal((0, 1), (Ran(".").Length, Ran("server").Length));
        // Work that names no module is the opened folder's own.
        await ToldAsync(agent, McpTools.TestsRun);
        await ToldAsync(agent, McpTools.Build);
        await ToldAsync(agent, McpTools.Run, ("configuration", $"core ({own}): {AMain}"));
        Assert.Equal((3, 1), (Ran(".").Length, Ran("server").Length));

        Window.TestsTool.Show(new TestRunResult(Guid.NewGuid(), root, TestSelector.ForModule(JvmBuildSystem.Gradle, ""), 1, [new("example.MainTest", "works()", TestOutcome.Failed, "no", null, null, "core") { SourceSet = "test", Owner = Owner("server") }], false));
        listed = [.. (await ToldAsync(agent, McpTools.TestsList)).EnumerateArray()];
        Assert.Equal([($"core ({own}):test", "notRun"), ("core (server):test", "failed")], listed.Select(test => (test.GetProperty("module").GetString(), test.GetProperty("state").GetString())));
    });

    /// <summary>A dependency goes into the build file of the build that is named, which alone is read again; into none once the link is gone, or its folder is another.</summary>
    [AvaloniaFact]
    public Task ALibraryIsAddedToTheBuildThatIsNamed() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "desktop", "server");
        const string Plain = "plugins { id 'java' }\n\ndependencies {\n}\n";
        string File(string folder) => In(folder, "core", "build.gradle");
        foreach (string folder in new[] { ".", "desktop", "server" }) System.IO.File.WriteAllText(File(folder), Plain);
        await using McpClient agent = await AgentAsync();
        int Read(string folder) => models.Reads[PathNames.Canonical(In(folder))];
        (int Own, int Desktop, int Server) before = (Read("."), Read("desktop"), Read("server"));
        JsonElement added = await ToldAsync(agent, McpTools.LibraryAdd, ("coordinates", "org.example:lib:1.0"), ("module", "core (server)"));
        Assert.Equal(["core (server)"], Texts(added.GetProperty("modules")));
        Assert.Contains("org.example:lib:1.0", System.IO.File.ReadAllText(File("server")), StringComparison.Ordinal);
        Assert.Equal((Plain, Plain), (System.IO.File.ReadAllText(File(".")), System.IO.File.ReadAllText(File("desktop"))));
        Assert.Equal((before.Own, before.Desktop, before.Server + 1), (Read("."), Read("desktop"), Read("server")));

        // A model that is not of the build files as they are is not edited by.
        models.Failing = In("desktop");
        await Session.Linked.ReloadAsync(Session.Linked.Links[0], Cancel);
        Assert.Contains("desktop", await RefusedAsync(agent, McpTools.LibraryAdd, ("coordinates", "org.example:lib:1.0"), ("module", "core (desktop)")), StringComparison.Ordinal);
        JsonElement told = (await ToldAsync(agent, McpTools.Workspace)).GetProperty("builds").EnumerateArray().Single(build => build.GetProperty("name").GetString() == "desktop");
        Assert.Equal("stale", told.GetProperty("state").GetString());
        Assert.Contains("The settings are wrong", told.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[0], Cancel));
        await RefusedAsync(agent, McpTools.LibraryAdd, ("coordinates", "org.example:lib:1.0"), ("module", "core (desktop)"));
        Assert.Equal(Plain, System.IO.File.ReadAllText(File("desktop")));
    });

    /// <summary>A file of a link is edited as one of the opened folder is, in no module as well; once the link's folder leads elsewhere nothing of it is edited or run.</summary>
    [AvaloniaFact]
    public Task AFileOfALinkIsEditedOnlyWhereItLies() => ClosedAfterAsync(async () =>
    {
        string outside = PathNames.Canonical(TestFolders.Create("linked-window-outside-"));
        try
        {
            await OpenAsync(false, "desktop", "server");
            foreach (string folder in new[] { "desktop", "server" }) File.WriteAllText(In(folder, "notes.txt"), "one\n");
            await using McpClient agent = await AgentAsync();
            await McpWindowTests.CallAsync(agent, McpTools.Edit, With(("path", "server/notes.txt"), ("oldText", "one"), ("newText", "two")));
            Assert.Equal(("one\n", "two\n"), (File.ReadAllText(In("desktop", "notes.txt")), File.ReadAllText(In("server", "notes.txt"))));

            string moved = Path.Combine(outside, "server");
            Directory.Move(In("server"), moved);
            if (OperatingSystem.IsWindows())
            {
                using System.Diagnostics.Process made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", In("server"), moved]) { CreateNoWindow = true })!;
                await made.WaitForExitAsync(Cancel);
            }
            else Directory.CreateSymbolicLink(In("server"), moved);
            Assert.True(File.Exists(In("server", "notes.txt")));
            await RefusedAsync(agent, McpTools.Edit, ("path", "server/core/build.txt"), ("oldText", "two"), ("newText", "three"));
            await RefusedAsync(agent, McpTools.Edit, ("path", "server/notes.txt"), ("oldText", "two"), ("newText", "three"));
            JsonElement built = await ToldAsync(agent, McpTools.Build, ("module", "core (server)"));
            Assert.False(built.GetProperty("succeeded").GetBoolean());
            Assert.Contains("The folder of the linked build server leads elsewhere now", built.GetProperty("output").GetString(), StringComparison.Ordinal);
            Assert.Equal("two\n", File.ReadAllText(Path.Combine(moved, "notes.txt")));
            Assert.False(File.Exists(Path.Combine(moved, "ran.txt")));
            await ToldAsync(agent, McpTools.Build, ("module", "core (desktop)"));
            Assert.Single(Ran("desktop"));
        }
        finally
        {
            await CloseAsync();
            if (Directory.Exists(In("server"))) Directory.Delete(In("server"));
            TestFolders.Delete(outside);
        }
    });

    /// <summary>In a folder without a build of its own nothing is asked for an agent until a build that is linked has a model; the words are the base's.</summary>
    [AvaloniaFact]
    public Task AFolderWithNoBuildIsRefusedAsItWas() => ClosedAfterAsync(async () =>
    {
        models.Failing = In("server");
        Build("server");
        await ShowAsync();
        Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal?.Reason);
        await using McpClient agent = await AgentAsync();
        Assert.Equal("The folder has no build of its own, only builds linked in it, so no language server reads it", (await RefusedAsync(agent, McpTools.Build, ("module", "core"))).TrimEnd('.'));
        models.Failing = null;
        await Session.Linked.ReloadAsync(Session.Linked.Links[0], Cancel);
        await ReadAsync("server");
        await ToldAsync(agent, McpTools.Build, ("module", "core"));
        Assert.Single(Ran("server"));
    });
}
