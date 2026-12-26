using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>A run that was chosen and is not there, or cannot be read: it is refused, and nothing else is started for it.</summary>
public sealed partial class LinkedWindowTests
{
    /// <summary>In a Maven folder with a linked Gradle build, a chosen Gradle run whose build or file is gone: a person and an agent are told why, and the main class at hand is not run in its place.</summary>
    [AvaloniaTheory]
    [InlineData("unlinked", "The build in server is not linked now")]
    [InlineData("damaged", "is damaged")]
    [InlineData("newer", "was written by another version of Wayfarer")]
    [InlineData("entry", "cannot be read")]
    public Task AChosenRunThatIsNotThereIsNotReplaced(string how, string why) => ClosedAfterAsync(async () =>
    {
        Build(".");
        File.Delete(In("settings.gradle"));
        await File.WriteAllTextAsync(In("pom.xml"), "<project/>", Cancel);
        Build("server");
        await ShowAsync();
        Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal?.Reason);
        await ReadAsync("server");
        // A main class of the opened folder has the run's name.
        string named = "Only" + Path.GetFileName(root);
        GradleRunConfiguration run = new(Guid.NewGuid(), named, "where", []) { Owner = Owner("server") };
        Session.GradleRuns.Save(run);
        Window.OpenSource(Main("."));
        Assert.Equal(named, Toolbar);
        Assert.Null(WhyNot(EditorActions.Run));

        string file = Assert.Single(Directory.GetFiles(state, GradleRunConfigurations.LinkedFileName, SearchOption.AllDirectories));
        if (how == "unlinked") Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[0], Cancel));
        else
        {
            await File.WriteAllTextAsync(file, how switch { "damaged" => "{", "newer" => "{ \"version\": 2 }", _ => $"{{ \"version\": 1, \"configurations\": [ {{ \"id\": \"{run.Id}\", \"task\": 5 }} ] }}" }, Cancel);
            Session.GradleRuns.Reload();
        }
        string kept = await File.ReadAllTextAsync(file, Cancel);
        Assert.Contains(why, WhyNot(EditorActions.Run), StringComparison.Ordinal);
        Assert.NotNull(WhyNot(EditorActions.Debug));
        Assert.DoesNotContain("Main", Toolbar, StringComparison.Ordinal);

        await using McpClient agent = await AgentAsync();
        Assert.DoesNotContain(Texts((await ToldAsync(agent, McpTools.Workspace)).GetProperty("runConfigurations")), listed => listed.Contains(AMain, StringComparison.Ordinal) && listed.EndsWith("(chosen)", StringComparison.Ordinal));
        Assert.Contains(why, await RefusedAsync(agent, McpTools.Run), StringComparison.Ordinal);
        Assert.Contains(how == "unlinked" ? "is a Gradle task configuration" : why, await RefusedAsync(agent, McpTools.DebugStart), StringComparison.Ordinal);
        if (how != "entry") Assert.Contains(why, await RefusedAsync(agent, McpTools.Run, ("configuration", named)), StringComparison.Ordinal);
        Assert.Empty(Ran("server"));
        Assert.False(Session.IsRunning);

        // Until another is chosen; what does not read stays.
        Session.GradleRuns.Select(null);
        Assert.Null(WhyNot(EditorActions.Run));
        string own = Path.GetFileName(root);
        Assert.Equal(how == "unlinked" ? "Main" : $"core · Main ({own})", Toolbar);
        Assert.Contains(how == "unlinked" ? $"core: {AMain} (chosen)" : $"core ({own}): {AMain} (chosen)", Texts((await ToldAsync(agent, McpTools.Workspace)).GetProperty("runConfigurations")));
        Assert.Equal(kept, await File.ReadAllTextAsync(file, Cancel));
    });

    /// <summary>A run that states the opened folder's own build still does once it was edited with no link left; a new one states none, and one of the gone link is not taken for the opened folder's.</summary>
    [AvaloniaFact]
    public Task AnEditedRunKeepsItsBuildOnceNothingIsLinked() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "server");
        JvmOwnerKey own = Session.Linked.Builds.Single(build => !build.IsLink).Owner!, server = Owner("server");
        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[0], Cancel));
        Assert.Null(Assert.Single(Session.Linked.Builds).Owner);
        GradleRunConfiguration run = new(Guid.NewGuid(), "Where", ":core:where", []);
        JvmOwnerKey? Kept(GradleRunConfiguration? edited) => new GradleRunDialog(Session, Session.Linked.Builds, edited, Cancel).Stated;
        Assert.True(SelectionOwners.Same(own, Kept(run with { Owner = own })), Kept(run with { Owner = own })?.ToString());
        Assert.Null(Kept(run with { Owner = server }));
        Assert.Null(Kept(run));
        Assert.Null(Kept(null));
    });

    /// <summary>What the window makes of a build's main file and of its test: the run and its module, main class and build, why nothing is run, the marks beside the lines, and the tests meant.</summary>
    private async Task<string[]> TargetsAsync(string of)
    {
        List<string> lines = [];
        foreach (string file in new[] { Main(of), In(of, "core", "src", "test", "java", "example", "MainTest.java") })
        {
            Window.OpenSource(file);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Window.UpdateToolbar();
            Window.RunMarks.Rescan();
            object? current = typeof(EditorWindow).GetMethod("CurrentRun", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(Window, null);
            JvmLaunchConfiguration? launch = ((ValueTuple<SelectedBuild, JvmLaunchConfiguration>?)current)?.Item2;
            string name = Path.GetFileName(file);
            lines.Add($"{name} run: {launch?.Module} {launch?.MainClass} {launch?.Owner?.Root}");
            lines.Add($"{name} toolbar: {Toolbar}");
            lines.Add($"{name} why not: {WhyNot(EditorActions.Run)} | {WhyNot(EditorActions.Debug)}");
            lines.Add($"{name} marks: {string.Join(" ", Enumerable.Range(0, 9).Select(line => Window.RunMarks.AtCaret(line) is { } mark ? $"{line}={mark}" : ""))}");
            lines.Add($"{name} tests: {await Window.ResolveCaretTargetAsync(Cancel)}");
        }
        // A run that was made of the build as it was at first.
        WorkspaceSnapshot now = Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In(of))).Snapshot;
        lines.Add($"kept run: {JvmTarget.ForLaunch(now, new JvmLaunchConfiguration { Name = "Main", Module = "core", MainClass = "example.Main" }).WhyNot}");
        lines.Add($"kept test: {JvmTarget.ForTests(now, new(JvmBuildSystem.Gradle, "core", "example.MainTest")).WhyNot}");
        return [.. lines];
    }

    /// <summary>After each kind of change the runs, main classes and tests are those of a window opened anew on the same builds, and what is gone is refused.</summary>
    [AvaloniaTheory]
    [InlineData("the same", ".")]
    [InlineData("a task more", ".")]
    [InlineData("a label", ".")]
    [InlineData("a module renamed", ".")]
    [InlineData("no main class", ".")]
    [InlineData("no tests", ".")]
    [InlineData("the same", "server")]
    [InlineData("a task more", "server")]
    [InlineData("a label", "server")]
    [InlineData("a module renamed", "server")]
    [InlineData("no main class", "server")]
    [InlineData("no tests", "server")]
    public Task RunTargetsAreThoseOfAWindowOpenedAnew(string change, string of) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "server");
        string[] before = await TargetsAsync(of);
        Assert.Contains(before, line => line.StartsWith("Main.java run: core example.Main", StringComparison.Ordinal));
        Assert.Equal(["kept run: ", "kept test: "], before[^2..]);
        string other = of == "." ? "server" : ".";
        string[] beside = await TargetsAsync(other);
        if (change == "a task more") models.Edit(In(of));
        models.As = (folder, made) => !PathNames.Same(folder, In(of)) ? made : made with
        {
            Modules = [.. made.Modules.Select(module => change switch
            {
                "a label" => module with { Name = "Core, called otherwise" },
                "a module renamed" => module with { Id = "kernel", Name = "kernel" },
                "no main class" => module with { MainClasses = [] },
                "no tests" => module with { SourceSets = [.. module.SourceSets.Where(set => !set.IsTest)] },
                _ => module,
            })],
        };
        WorkspaceSnapshot had = Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In(of))).Snapshot;
        if (of == ".") await Session.ReimportAsync();
        else await Session.Linked.ReloadAsync(Session.Linked.Links.Single(), Cancel);
        await Session.Linked.SettleAsync(Cancel);
        Assert.Equal(change == "the same", ReferenceEquals(had, Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In(of))).Snapshot));
        string[] after = await TargetsAsync(of);
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join('\n', after));
        if (change is "the same" or "a task more") Assert.Equal(before, after);
        else Assert.NotEqual(before, after);
        // The toolbar names a build only beside another with such a main class: of the build that did not change, that alone may be another.
        string[] besideAfter = await TargetsAsync(other);
        static string[] WithoutToolbar(string[] lines) => [.. lines.Where(line => !line.Contains(" toolbar: ", StringComparison.Ordinal))];
        Assert.Equal(WithoutToolbar(beside), WithoutToolbar(besideAfter));
        if (change is "the same" or "a task more") Assert.Equal(beside, besideAfter);
        string? refused = change switch
        {
            "a module renamed" => "kept run: Module 'core' is not in this project.",
            "no main class" => $"Main.java why not: {(of == "." ? Path.GetFileName(root) : of)} has no main class.",
            _ => null,
        };
        if (refused is not null) Assert.Contains(after, line => line.StartsWith(refused, StringComparison.Ordinal));

        await CloseKeptAsync();
        // Read anew, as what is kept is what the importer said before it was changed by hand.
        await File.AppendAllTextAsync(In(of, "settings.gradle"), "// read again\n", Cancel);
        await ShowAsync();
        await Wait.UntilAsync(() => Session.Linked.View.Slices.Count == 2 && Session.Linked.View.Slices.All(slice => slice.Health.State == SliceState.Current), "both builds to be read");
        await Session.Linked.SettleAsync(Cancel);
        Assert.Equal(await TargetsAsync(of), after);
        Assert.Equal(await TargetsAsync(other), besideAfter);
    });
}
