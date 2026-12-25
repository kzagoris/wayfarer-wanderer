using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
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
}
