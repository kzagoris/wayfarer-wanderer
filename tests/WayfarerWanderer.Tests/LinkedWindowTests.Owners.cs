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

    /// <summary>A build whose module core has besides its main set that of an execution of Maven's compiler, called <c>main</c> too, with a main class of its own.</summary>
    private static WorkspaceSnapshot WithExecution(WorkspaceSnapshot made) => Each(made, module => Path.Combine(module.Root, "src", "extra", "java") is var sources && module.SourceSets.Count > 0 ? module with
    {
        SourceSets = [.. module.SourceSets, module.SourceSets[0] with { Id = "core:execution:main", Key = new(module.Key, "execution:main"), Roots = [new(sources, JvmSourceKind.MainJava)] }],
        MainClasses = [.. module.MainClasses, new("example.Extra", Path.Combine(sources, "example", "Extra.java")) { SourceSet = "main" }],
    } : module);

    /// <summary>A main in the folder of an execution called as the module's main set is: Run, Debug and Profile of its gutter save and take a configuration of the execution, and not the one of the class
    /// that the main set's was saved with.</summary>
    [AvaloniaTheory]
    [InlineData("Run")]
    [InlineData("Debug")]
    [InlineData("Profile")]
    public Task AMainOfAnExecutionCalledMainIsOfItInTheGutter(string how) => ClosedAfterAsync(async () =>
    {
        models.As = (_, made) => WithExecution(made);
        Put("<project/>\n", "pom.xml");
        // It compiles nothing, so no program is started.
        Put("@echo ran^|%CD%^|%*>> \"%~dp0ran.txt\"\r\n@exit /b 1\r\n", "mvnw.cmd");
        TestFolders.MakeExecutable(Put("#!/bin/sh\necho \"ran|$PWD|$*\" >> \"$(dirname \"$0\")/ran.txt\"\nexit 1\n", "mvnw"));
        string file = Put("package example;\n\npublic class Extra {\n    public static void main(String[] args) {\n    }\n}\n", "core", "src", "extra", "java", "example", "Extra.java");
        await OpenAsync(true);
        Assert.Equal(JvmBuildSystem.Maven, Session.Snapshot!.BuildSystem);
        await Session.Launches.SaveAsync(new() { Id = "of-main", Name = "Extra", Module = "core", MainClass = "example.Extra", SourceSet = "main", Arguments = ["main's"] });
        Window.OpenSource(file);
        FromGutter(how + " 'Extra.main()'");
        IReadOnlyList<JvmLaunchConfiguration> saved = [];
        Task looking = LookAsync();
        await Wait.UntilAsync(() => looking.IsCompleted, "the configuration to be saved");
        await looking;
        Assert.Equal(["execution:main", "main"], saved.Select(one => one.SourceSet).Order(StringComparer.Ordinal));
        JvmLaunchConfiguration its = saved.Single(one => one.Id != "of-main");
        Assert.Empty(its.Arguments);
        Assert.Equal("execution:main", JvmTarget.Resolve(Session.Snapshot!, its).Set!.Name);
        await Wait.UntilAsync(() => !Session.IsRunning, "the build to end");

        async Task LookAsync()
        {
            string folder = In(".wayfarer", "launches");
            await Wait.UntilAsync(() => Directory.EnumerateFiles(folder, "*.json").Count() == 2 || Ran(".").Length > 0, "a configuration beside the main set's, or a build");
            saved = await Session.Launches.ListAsync(Cancel);
        }
    });

    /// <summary>An agent names a main class with its module and the key of its source set, which may have a colon, with links as without them. What two modules' sets are told by is refused in the same words.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnAgentNamesASetByItsKey(bool isLinked) => ClosedAfterAsync(async () =>
    {
        bool alike = false;
        models.As = (folder, made) => WithExecution(made) is var with && !alike ? with : with with
        {
            // A module whose name and set read as core's set does.
            Modules = [.. with.Modules, with.Modules[0] with
            {
                Id = "core:execution", Name = "core:execution", Root = Path.Combine(folder, "other"), Key = new(with.Modules[0].Key.Build, "other"), Compilations = [],
                SourceSets = [with.Modules[0].SourceSets[0] with { Id = "core:execution:main", Key = new(new(with.Modules[0].Key.Build, "other"), "main"), Roots = [new(Path.Combine(folder, "other", "src"), JvmSourceKind.MainJava)] }],
            }],
        };
        await OpenAsync(true, isLinked ? ["server"] : []);
        Assert.Equal(isLinked, Session.Linked.HasLinks);
        async Task<(string, string, string?)> NamedAsync(string words)
        {
            JvmLaunchConfiguration launch = (await Window.ResolveAgentLaunchAsync(words, null, forDebug: false, Cancel)).Main!;
            return (launch.MainClass, launch.SourceSet, launch.Owner is { } owner ? Path.GetFileName(owner.Root) : null);
        }
        async Task<string> NotAsync(string words) => (await Assert.ThrowsAsync<ArgumentException>(() => NamedAsync(words))).Message;
        string core = isLinked ? "core (server)" : "core";
        string? of = isLinked ? "server" : null;
        Assert.Equal(("example.Extra", "execution:main", of), await NamedAsync(core + ":execution:main: example.Extra"));
        Assert.Equal(("example.Extra", "execution:main", of), await NamedAsync(core + ":execution:main: Extra"));
        Assert.Equal(("example.Extra", "execution:main", of), await NamedAsync(core + ": example.Extra"));
        Assert.Equal(("example.Main", "main", of), await NamedAsync(core + ":main: example.Main"));
        Assert.Contains("execution:gone", await NotAsync(core + ":execution:gone: example.Extra"), StringComparison.Ordinal);
        if (isLinked)
        {
            Assert.Equal(("example.Extra", "execution:main", Path.GetFileName(root)), await NamedAsync($"core ({Path.GetFileName(root)}):execution:main: example.Extra"));
            // Both builds have it: as is said of a set whose key is a plain word.
            string plain = await NotAsync("core:main: example.Main");
            Assert.Contains("cannot be told", plain, StringComparison.Ordinal);
            Assert.Equal(plain, await NotAsync("core:execution:main: example.Extra"));
        }

        alike = true;
        foreach (string folder in isLinked ? new[] { ".", "server" } : ["."]) models.Edit(In(folder));
        foreach (string folder in isLinked ? new[] { "server" } : ["."]) File.AppendAllText(In(folder, "settings.gradle"), "// again\n");
        await Window.TryImportAgainAsync();
        await Wait.UntilAsync(() => Session.Linked.Builds.Any(build => build.Snapshot.Modules.Count > 1 && (build.IsLink || !isLinked)), "the other module to be read", () => $"{string.Join(", ", Session.Linked.Builds.Select(build => build.Snapshot.Modules.Count))}");
        Assert.Contains("cannot be told: 2 modules have it", await NotAsync(core + ":execution:main: example.Extra"), StringComparison.Ordinal);
        Assert.Equal(("example.Main", "main", of), await NamedAsync(core + ":main: example.Main"));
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
