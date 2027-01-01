using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A worktree built and asked about by the Wayfarer that answers about it, with a real wrapper: its Gradle and Kotlin
/// daemons are its own, and go with it, while the person's, at work at the same time, go on.</summary>
[Trait("Category", "JVM")]
public sealed class McpWorktreeBuildTests : IDisposable
{
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(5);
    private readonly WorktreeRig rig;

    public McpWorktreeBuildTests()
    {
        string project = WorkspaceImportTests.Copy("gradle");
        File.AppendAllText(Path.Combine(project, ".gitignore"), ".wt/\n.gradle/\nbuild/\n.kotlin/\n");
        // The JDK may be newer than the newest the fixture's Kotlin compiles for.
        File.AppendAllText(Path.Combine(project, "gradle.properties"), "\nkotlin.jvm.target.validation.mode=ignore\n");
        rig = new(project);
        rig.Commit();
    }

    public void Dispose() => rig.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ItsDaemonsAreItsOwnAndGoWithItWhileThePersonsGoOn()
    {
        // The person's build, its daemons listed apart too, so the test ends those alone.
        string persons = Path.Combine(rig.Aside, "persons daemons");
        // No server for the open folder, which would have its classes compiled for it.
        Process agents = rig.StartWith(new() { [McpNames.LanguageServerVariable] = "off" }, LaunchArguments.McpFlag, rig.Main);
        using CancellationTokenSource over = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        Task person = Task.CompletedTask;
        try
        {
            await using McpClient client = await WorktreeRig.ClientAsync(agents);
            person = BuildAsync(rig.Beside, persons, over.Token);
            JsonElement whole = McpWindowTests.Json(await McpWindowTests.CallAsync(client, McpTools.Build, new() { ["module"] = rig.Inside }, Long));
            Assert.True(whole.GetProperty("succeeded").GetBoolean(), whole.GetRawText());
            await person;
            Assert.True(Directory.Exists(Path.Combine(rig.Inside, "app", "build", "classes")), "The whole build left a module unbuilt");
            Assert.False(Directory.Exists(Path.Combine(rig.Main, "library", "build", "classes")), "The open folder was built for its worktree");

            // One module, by its folder.
            Directory.Delete(Path.Combine(rig.Inside, "library", "build"), recursive: true);
            Directory.Delete(Path.Combine(rig.Inside, "app", "build"), recursive: true);
            JsonElement one = McpWindowTests.Json(await McpWindowTests.CallAsync(client, McpTools.Build, new() { ["module"] = Path.Combine(rig.Inside, "library") }, Long));
            Assert.True(one.GetProperty("succeeded").GetBoolean(), one.GetRawText());
            Assert.True(Directory.Exists(Path.Combine(rig.Inside, "library", "build")) && !Directory.Exists(Path.Combine(rig.Inside, "app", "build")));
            string none = McpWindowTests.Text(await McpWindowTests.Refused(client, McpTools.Build, new() { ["module"] = Path.Combine(rig.Inside, "library", "src") }, Long));
            Assert.Contains("No module's folder is", none, StringComparison.Ordinal);

            int child = Assert.Single(rig.Claims()).ProcessId;
            string folder = PrivateDaemons.FolderOf(child);
            int[] its = [.. PrivateDaemons.Listed(folder)], theirs = [.. PrivateDaemons.Listed(persons)];
            Assert.NotEmpty(its);
            Assert.NotEmpty(theirs);
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(folder, "kotlin"), "*.run"));
            int[] kotlin = [.. its.SelectMany(KotlinOf)];
            if (OperatingSystem.IsLinux())
            {
                // The Kotlin daemon is in its Gradle daemon's group, whose end takes it along.
                Assert.NotEmpty(kotlin);
            }

            await WorktreeRig.EndAsync(agents);
            await Wait.UntilAsync(() => its.Concat(kotlin).All(id => !DotnetProcesses.Runs(id)), "the worktree's daemons to end", () => rig.Logs());
            Assert.False(Directory.Exists(HelperFolders.Of(child)));
            Assert.All(theirs, id => Assert.True(DotnetProcesses.Runs(id), "The person's Gradle daemon ended with the worktree's"));
        }
        finally
        {
            // Ended first where the test failed beside it, so it starts no daemon after those listed.
            await over.CancelAsync();
            await person.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            foreach (int id in PrivateDaemons.Listed(persons))
            {
                using Process daemon = Process.GetProcessById(id);
                daemon.Kill(entireProcessTree: true);
            }
        }
    }

    /// <summary>One killed outright, as a worktree removed from the disk has it, leaves its daemons to what started it.</summary>
    [Fact]
    public async Task OneThatIsKilledLeavesNoDaemon()
    {
        Process agents = rig.Start(LaunchArguments.McpFlag, rig.Main);
        await using McpClient client = await WorktreeRig.ClientAsync(agents);
        await McpWindowTests.CallAsync(client, McpTools.Build, new() { ["module"] = Path.Combine(rig.Beside, "library") }, Long);
        int child = Assert.Single(rig.Claims()).ProcessId;
        int[] its = [.. PrivateDaemons.Listed(PrivateDaemons.FolderOf(child))];
        Assert.NotEmpty(its);
        await TestGit.RunAsync(rig.Main, "worktree", "remove", "--force", rig.Beside);
        await Wait.UntilAsync(() => !DotnetProcesses.Runs(child) && its.All(id => !DotnetProcesses.Runs(id)), "all that worked in the worktree to end", () => rig.Logs());
        await Wait.UntilAsync(() => !Directory.Exists(HelperFolders.Of(child)), "its temporary folder to go");
        Assert.False(Path.Exists(rig.Beside));
        await WorktreeRig.EndAsync(agents);
    }

    /// <summary>A module of the worktree, named by its folder, is the one shown, given a library and tested, and the open folder's
    /// stays as it is.</summary>
    [Fact]
    public async Task AModulesFolderNamesItForItsStructureALibraryAndItsTests()
    {
        string library = Path.Combine(rig.Inside, "library"), openOnes = Path.Combine(rig.Main, "library", "build.gradle");
        string before = File.ReadAllText(openOnes);
        Process agents = rig.StartWith(new() { [McpNames.LanguageServerVariable] = "off" }, LaunchArguments.McpFlag, rig.Main);
        await using McpClient client = await WorktreeRig.ClientAsync(agents);
        JsonElement shown = McpWindowTests.Json(await McpWindowTests.CallAsync(client, McpTools.ProjectStructure, new() { ["module"] = library }, Long));
        Assert.Equal(rig.Inside, shown.GetProperty("root").GetString());

        McpWindowTests.Json(await McpWindowTests.CallAsync(client, McpTools.LibraryAdd,
            new() { ["coordinates"] = "junit:junit:4.13.2", ["scope"] = "TEST", ["module"] = library, ["sources"] = false }, Long));
        Assert.Contains("junit:junit:4.13.2", File.ReadAllText(Path.Combine(library, "build.gradle")), StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(openOnes));

        string tests = Path.Combine(library, "src", "test", "java", "example");
        Directory.CreateDirectory(tests);
        File.WriteAllText(Path.Combine(tests, "WorktreeTest.java"),
            "package example;\n\npublic class WorktreeTest {\n    @org.junit.Test\n    public void passes() {}\n}\n");
        JsonElement ran = McpWindowTests.Json(await McpWindowTests.CallAsync(client, McpTools.TestsRun, new() { ["module"] = library }, Long));
        Assert.True(ran.GetProperty("passed").GetInt32() == 1 && ran.GetProperty("failed").GetInt32() == 0, ran.GetRawText());
        Assert.False(Directory.Exists(Path.Combine(rig.Main, "library", "build")), "The open folder was built for its worktree");
        Assert.False(Directory.Exists(Path.Combine(rig.Inside, "app", "build")), "The whole build was tested for one module of it");
        foreach (string tool in (string[])[McpTools.TestsRun, McpTools.ProjectStructure])
        {
            string none = McpWindowTests.Text(await McpWindowTests.Refused(client, tool, new() { ["module"] = Path.Combine(library, "src") }, Long));
            Assert.Contains("No module's folder is", none, StringComparison.Ordinal);
        }

        // All of them killed outright, which leaves the daemons to nobody but the watchdog.
        int child = Assert.Single(rig.Claims()).ProcessId;
        int[] its = [.. PrivateDaemons.Listed(PrivateDaemons.FolderOf(child))];
        Assert.NotEmpty(its);
        agents.Kill();
        await Wait.UntilAsync(() => !DotnetProcesses.Runs(child) && its.All(id => !DotnetProcesses.Runs(id)), "the daemons of an agent's Wayfarer that was killed to end", () => rig.Logs());
    }

    /// <summary>A folder's problems are looked for by the language servers it needs, which nothing started before.</summary>
    [Fact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests),
        Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the language servers to ask them about a worktree.")]
    public async Task AFoldersProblemsStartTheServersItNeeds()
    {
        string broken = Path.Combine(rig.Inside, "library", "src", "main", "java", "example", "Broken.java");
        File.WriteAllText(broken, "package example;\n\nclass Broken extends Missing {}\n");
        Process agents = rig.StartWith(new() { [McpNames.ServerLimitVariable] = "240000" }, LaunchArguments.McpFlag, rig.Main);
        await using McpClient client = await WorktreeRig.ClientAsync(agents);
        CallToolResult found = await McpWindowTests.CallAsync(client, McpTools.Diagnostics, new() { ["path"] = rig.Inside, ["severity"] = "error" }, Long);
        Assert.Contains(JsonSerializer.Serialize(broken).Trim('"'), McpWindowTests.Text(found), StringComparison.Ordinal);
        await WorktreeRig.EndAsync(agents);
    }

    /// <summary>The Kotlin daemons a Gradle daemon started, on Linux; none elsewhere.</summary>
    private static int[] KotlinOf(int id) => OperatingSystem.IsLinux()
        ? [.. Directory.GetDirectories($"/proc/{id}/task").SelectMany(task => File.ReadAllText(Path.Combine(task, "children")).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Select(int.Parse)
            .Where(child => File.ReadAllText($"/proc/{child}/cmdline").Contains("KotlinCompileDaemon", StringComparison.Ordinal))] : [];

    private static async Task BuildAsync(string folder, string daemons, CancellationToken cancel)
    {
        ProcessStartInfo start = OperatingSystem.IsWindows() ? new(Path.Combine(folder, "gradlew.bat")) : new("sh", [Path.Combine(folder, "gradlew")]);
        (start.WorkingDirectory, start.RedirectStandardOutput, start.RedirectStandardError) = (folder, true, true);
        start.ArgumentList.Add("classes");
        start.Environment["GRADLE_OPTS"] = string.Join(' ', PrivateDaemons.OptionsFor(daemons));
        using Process build = Process.Start(start)!;
        Task<string> said = build.StandardOutput.ReadToEndAsync(cancel), failed = build.StandardError.ReadToEndAsync(cancel);
        try
        {
            await build.WaitForExitAsync(cancel);
        }
        finally
        {
            if (!build.HasExited)
            {
                build.Kill(entireProcessTree: true);
            }
        }
        Assert.True(build.ExitCode == 0, await said + await failed);
    }
}
