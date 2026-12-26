using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Nothing of one build is shown, run or edited for another: a file of no known build gets none, and what an agent was told comes back to what it was told of.</summary>
public sealed partial class LinkedWindowTests
{
    private const string Sentinel = "hunter2sentinel";

    private static WorkspaceSnapshot Each(WorkspaceSnapshot made, Func<JvmModule, JvmModule> module) => made with { Modules = [.. made.Modules.Select(module)] };

    /// <summary>A folder beside the builds that the main sets of all of them have.</summary>
    private WorkspaceSnapshot Sharing(WorkspaceSnapshot made) => Each(made, module => module with
    {
        SourceSets = [.. module.SourceSets.Select(set => set.IsTest ? set : set with { Roots = [.. set.Roots, new(In("shared"), JvmSourceKind.MainJava)] })],
    });

    /// <summary>A file whose build has no main class, or that is in no build, runs nothing of another build.</summary>
    [AvaloniaFact]
    public Task AFileRunsNothingOfAnotherBuild() => ClosedAfterAsync(async () =>
    {
        models.As = (folder, made) => PathNames.Same(folder, In("server")) ? Each(made, module => module with { MainClasses = [] }) : made;
        await OpenAsync(true, "server");
        await using McpClient agent = await AgentAsync();
        Window.OpenSource(Main("server"));
        Assert.Contains("server has no main class", await RefusedAsync(agent, McpTools.Run), StringComparison.Ordinal);
        string stray = Put("x", "server", "notes.md");
        Window.OpenSource(stray);
        Assert.Contains("notes.md is in no module", await RefusedAsync(agent, McpTools.Run), StringComparison.Ordinal);
        Assert.Null(Window.OwnersOf(stray));
        Assert.Equal((0, 0), (Ran(".").Length, Ran("server").Length));
        // One that lies in no link is the opened folder's, as it is without links.
        string own = Put("x", "notes.md");
        Assert.NotNull(Window.OwnersOf(own));
        Window.OpenSource(own);
        await ToldAsync(agent, McpTools.Run);
        Assert.Equal((1, 0), (Ran(".").Length, Ran("server").Length));
    });

    /// <summary>In a folder with no build of its own nothing says which build a loose file, or no file, is of.</summary>
    [AvaloniaFact]
    public Task ALooseFileIsOfNoneOfSeveralBuilds() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        Assert.Contains("desktop, server", Window.ActiveTests()?.WhyNot, StringComparison.Ordinal);
        await using McpClient agent = await AgentAsync();
        Window.OpenSource(Put("x", "notes.md"));
        Assert.Contains("desktop, server", await RefusedAsync(agent, McpTools.Run), StringComparison.Ordinal);
        Assert.Equal((0, 0), (Ran("desktop").Length, Ran("server").Length));
        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[0], Cancel));
        await ToldAsync(agent, McpTools.Run);
        Assert.Equal((0, 1), (Ran("desktop").Length, Ran("server").Length));
    });

    /// <summary>A file that two builds have shows the results of neither, and no program is attached to for it.</summary>
    [AvaloniaFact]
    public Task AFileOfTwoBuildsShowsNoResultAndAttachesToNothing() => ClosedAfterAsync(async () =>
    {
        models.As = (_, made) => Sharing(made);
        await OpenAsync(true, "server");
        string shared = Put("package example;\n\nclass Both {\n}\n", "shared", "example", "Both.java");
        Session.PublishCombinedTestResult(new(Guid.NewGuid(), root, TestSelector.ForModule(JvmBuildSystem.Gradle, ""), 1, [new("example.MainTest", "works", TestOutcome.Passed, null, Module: "core", MethodName: "works")], false));
        RunMark mark = new(4, RunMarkKind.TestMethod, "example.MainTest", "works", "core", In("core", "src", "test", "java", "example", "MainTest.java"));
        Assert.Equal(TestOutcome.Passed, Window.OutcomeOfRunMark(mark));
        Assert.Null(Window.OutcomeOfRunMark(mark with { Path = shared }));
        Assert.Null(Window.OutcomeOfRunMark(mark with { Path = In("server", "core", "src", "test", "java", "example", "MainTest.java") }));

        Window.OpenSource(shared);
        await using McpClient agent = await AgentAsync();
        Assert.Contains("Which build Both.java is of cannot be told", await RefusedAsync(agent, McpTools.DebugAttach, ("port", 1), ("waitSeconds", 1)), StringComparison.Ordinal);
    });

    /// <summary>Every name of workspace, as it was given, comes back to what it was given for; one that two things are told by is refused.</summary>
    [AvaloniaFact]
    public Task WhatAnAgentIsToldComesBackToIt() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "server");
        GradleRunConfiguration check = new(Guid.NewGuid(), "check", "check", ["-Ppassphrase=" + Sentinel, "-Pplain=" + Sentinel, "--info"]) { Owner = Owner("server") };
        Session.GradleRuns.Save(check);
        Session.GradleRuns.Select(check.Id);
        await using McpClient agent = await AgentAsync();
        JsonElement workspace = await ToldAsync(agent, McpTools.Workspace);
        Assert.DoesNotContain(Sentinel, workspace.GetRawText(), StringComparison.Ordinal);
        string[] runs = Texts(workspace.GetProperty("runConfigurations"));
        Assert.Contains(runs, run => run.StartsWith("check (Gradle: check ", StringComparison.Ordinal) && run.Contains("--info", StringComparison.Ordinal) && run.EndsWith(" (chosen)", StringComparison.Ordinal));
        Assert.Equal(5, runs.Length);
        foreach (string run in runs)
        {
            (int Own, int Server) before = (Ran(".").Length, Ran("server").Length);
            await ToldAsync(agent, McpTools.Run, ("configuration", run));
            bool isServers = run.Contains("(server)", StringComparison.Ordinal) || run.Contains("Onlyserver", StringComparison.Ordinal) || run.StartsWith("check", StringComparison.Ordinal);
            Assert.Equal((run, isServers ? before.Own : before.Own + 1, isServers ? before.Server + 1 : before.Server), (run, Ran(".").Length, Ran("server").Length));
        }
        Assert.Contains(Sentinel, string.Join('\n', Ran("server")), StringComparison.Ordinal);

        // A saved run called as a main class is told.
        string main = runs.First(run => run.StartsWith("core (server): example.Main", StringComparison.Ordinal));
        Session.GradleRuns.Save(check with { Id = Guid.NewGuid(), Name = main, Owner = null });
        (int, int) ran = (Ran(".").Length, Ran("server").Length);
        await RefusedAsync(agent, McpTools.Run, ("configuration", main));
        Assert.Equal(ran, (Ran(".").Length, Ran("server").Length));
    });

    /// <summary>A module of the opened folder that is called as another build's module, or its source set, is labelled: no dependency goes into the wrong one.</summary>
    [AvaloniaTheory]
    [InlineData("core (server)")]
    [InlineData("core:test")]
    public Task AModuleCalledAsALabelTakesNoOthersEdit(string called) => ClosedAfterAsync(async () =>
    {
        models.As = (folder, made) => PathNames.Same(folder, root) ? Each(made, module => module.Name == "core" ? module with { Id = called, Name = called } : module) : made;
        await OpenAsync(true, "server");
        foreach (string folder in new[] { ".", "server" }) File.WriteAllText(Gradle(folder), PlainGradle);
        await using McpClient agent = await AgentAsync();
        Assert.Contains("cannot be told", await RefusedAsync(agent, McpTools.LibraryAdd, ("coordinates", "org.example:lib:1.0"), ("module", called)), StringComparison.Ordinal);
        Assert.Equal((PlainGradle, PlainGradle), (File.ReadAllText(Gradle(".")), File.ReadAllText(Gradle("server"))));
        foreach (SelectedBuild build in Session.Linked.Builds)
        {
            foreach (JvmModule module in build.Snapshot.Modules)
            {
                string said = EditorWindow.Said(build, module);
                JvmModule? back = null;
                try { back = EditorWindow.AgentModule(Session, said).Module; }
                catch (ArgumentException) { Assert.Equal(called, said); }
                Assert.True(back is null || back.Key == module.Key, said);
            }
        }
        await ToldAsync(agent, McpTools.LibraryAdd, ("coordinates", "org.example:lib:1.0"), ("module", $"{called} ({Path.GetFileName(root)})"));
        Assert.Contains("org.example:lib:1.0", File.ReadAllText(Gradle(".")), StringComparison.Ordinal);
        Assert.Equal(PlainGradle, File.ReadAllText(Gradle("server")));
    });

    /// <summary>Beside links the opened folder's own build is looked at too before its file is written: read again, or its last import failed.</summary>
    [AvaloniaTheory]
    [InlineData("reload", "read again meanwhile")]
    [InlineData("stale", "last import")]
    public Task TheOwnBuildIsLookedAtAgainToo(string happens, string words) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "server");
        File.WriteAllText(Gradle("."), PlainGradle);
        await using McpClient agent = await AgentAsync();
        Window.BuildFileEditing = async () =>
        {
            if (happens == "stale") models.Failing = root;
            else models.Edit(root);
            await Window.TryImportAgainAsync();
        };
        Assert.Contains(words, await RefusedAsync(agent, McpTools.LibraryAdd, ("coordinates", "org.example:lib:1.0"), ("module", $"core ({Path.GetFileName(root)})")), StringComparison.Ordinal);
        Assert.Equal(PlainGradle, File.ReadAllText(Gradle(".")));
    });

    /// <summary>A Kotlin class is looked for in the build of the file that asks, then in those its classpath says it uses, and never in another that has one of the name.</summary>
    [AvaloniaFact]
    public Task AKotlinClassIsOfTheBuildThatAsks() => ClosedAfterAsync(async () =>
    {
        bool uses = false;
        models.As = (folder, made) => Each(made, module => module with
        {
            SourceSets = [.. module.SourceSets.Select(set => set.IsTest ? set : set with
            {
                Roots = [.. set.Roots, new(Path.Combine(module.Root, "kt"), JvmSourceKind.MainKotlin)],
                Outputs = [Path.Combine(module.Root, "out")],
                CompileClasspath = uses && PathNames.Same(folder, In("desktop")) ? [new(In("server", "core", "out"), null, null)] : set.CompileClasspath,
            })],
        });
        await OpenAsync(true, "desktop", "server");
        string own = Put("package demo\n\nclass Same\n", "core", "kt", "demo", "Same.kt"), servers = Put("package demo\n\nclass Same\n", "server", "core", "kt", "demo", "Same.kt");
        async Task<string?> FromAsync(string from) => (await Window.KotlinFoundAsync(from, ("demo", "Same"), null, null, Cancel))?.Path;
        Assert.Equal(own, await FromAsync(Main(".")));
        Assert.Equal(servers, await FromAsync(Main("server")));
        Assert.Null(await FromAsync(Main("desktop")));
        // Of a file in no build, as a library's class, it is one only where one build has it.
        string outside = Path.Combine(state, "Library.java");
        await Assert.ThrowsAsync<InvalidOperationException>(() => FromAsync(outside));
        uses = true;
        await Session.Linked.ReloadAsync(Owner("desktop"), Cancel);
        Assert.Equal(servers, await FromAsync(Main("desktop")));
        File.Delete(own);
        Assert.Equal(servers, await FromAsync(outside));
    });

    /// <summary>An agent that names a build waits for that build's import and for no other's; the wait has an end.</summary>
    [AvaloniaFact]
    public Task AnAgentWaitsForTheBuildItNamesAlone() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "desktop", "server");
        await using McpClient agent = await AgentAsync();
        foreach (string held in new[] { ".", "desktop" })
        {
            TaskCompletionSource until = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int before = ReadsOf(held), ran = Ran("server").Length;
            models.Hold = folder => PathNames.Same(folder, In(held)) ? until.Task : Task.CompletedTask;
            Task reading = held == "." ? Window.TryImportAgainAsync() : Session.Linked.ReloadAsync(Owner(held), Cancel);
            await Wait.UntilAsync(() => ReadsOf(held) > before, held + " to be read");
            Window.AgentServerLimit = TimeSpan.FromSeconds(10);
            try
            {
                foreach ((string tool, (string, object?)[] asked) in new (string, (string, object?)[])[]
                {
                    (McpTools.Build, [("module", "core (server)")]), (McpTools.Run, [("configuration", $"core (server): {AMain}")]), (McpTools.TestsRun, [("module", "core (server):test")]),
                })
                {
                    await ToldAsync(agent, tool, asked);
                    Assert.Equal(++ran, Ran("server").Length);
                }
                Assert.False(reading.IsCompleted);
            }
            finally
            {
                until.TrySetResult();
                models.Hold = null;
            }
            await reading;
        }
    });

    /// <summary>One named while it is imported for the first time is waited for, and not for longer than an agent's call lasts.</summary>
    [AvaloniaFact]
    public Task AnAgentsBuildThatIsStillImportedIsWaitedFor() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "desktop");
        Build("server");
        File.WriteAllText(Gradle("server"), PlainGradle);
        TaskCompletionSource until = new(TaskCreationOptions.RunContinuationsAsynchronously);
        models.Hold = folder => PathNames.Same(folder, In("server")) ? until.Task : Task.CompletedTask;
        Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal?.Reason);
        await using McpClient agent = await AgentAsync();
        try
        {
            Window.AgentServerLimit = TimeSpan.FromMilliseconds(200);
            Assert.Contains("linked build server", await RefusedAsync(agent, McpTools.Build, ("module", "core (server)")), StringComparison.Ordinal);
            Window.AgentServerLimit = TimeSpan.FromSeconds(30);
            Task<JsonElement>[] asked = [ToldAsync(agent, McpTools.FindInFiles, ("text", "class Main "), ("scope", "module"), ("module", "core (server)")), ToldAsync(agent, McpTools.LibraryAdd, ("coordinates", "org.example:lib:1.0"), ("module", "core (server)"))];
            await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "whether a call is refused is seen by its answer", Cancel);
            Assert.DoesNotContain(asked, call => call.IsCompleted);
            until.TrySetResult();
            await Task.WhenAll(asked);
        }
        finally
        {
            until.TrySetResult();
        }
        Assert.Contains("org.example:lib:1.0", File.ReadAllText(Gradle("server")), StringComparison.Ordinal);
    });
}
