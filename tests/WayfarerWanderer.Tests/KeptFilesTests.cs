using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The files that Wayfarer keeps and a person may edit: one that does not read is never written over and is told of, and what two
/// windows save of one file is all there.</summary>
public sealed class KeptFilesTests : IDisposable
{
    private readonly string root = TestFolders.Create("wayfarer-kept-files-");

    public KeptFilesTests() => EditorWindow.HearOfKeptFiles();

    public void Dispose() => TestFolders.Delete(root);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string At(params string[] parts) => Path.Combine([root, .. parts]);

    private string Write(string relative, string text)
    {
        string file = At(relative.Split('/'));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    private string[] News() => [.. StateFile.TakeUnsaid(root).Select(news => news.Said)];

    private static JsonNode Json(string file) => JsonNode.Parse(File.ReadAllText(file))!;

    private static JvmLaunchConfiguration Launch(string id, params string[] arguments) =>
        new() { Id = id, Name = id, Module = "app", MainClass = "demo.App", Arguments = arguments };

    public static TheoryData<string> Damaged => ["", "{ \"choices\": {", "[]", "{ \"choices\": { \"a\": 1 }, \"jdks\": 5 }", "too long"];

    [Theory]
    [MemberData(nameof(Damaged))]
    public void ATableThatDoesNotReadIsLeftUntilAChangeAndThenSetAside(string text)
    {
        if (text == "too long") text = new string(' ', KeptFiles.Longest) + "{}";
        string choices = Write("project-jdks.json", text), jdks = Write("jdks.json", text);
        ProjectJdkChoices kept = new(choices);
        JdkRegistry registry = new(jdks, () => [], At("no-intellij"));
        Assert.Equal((text, text), (File.ReadAllText(choices), File.ReadAllText(jdks)));
        Assert.Collection(News(), said => Assert.StartsWith("project-jdks.json does not read", said, StringComparison.Ordinal),
            said => Assert.StartsWith("jdks.json does not read", said, StringComparison.Ordinal));

        kept.Choose(At("project"), "work");
        registry.ToolingName = "work";
        Assert.Equal((text, text), (File.ReadAllText(choices + ".bad"), File.ReadAllText(jdks + ".bad")));
        Assert.Equal("work", new ProjectJdkChoices(choices).Chosen(At("project")));
        Assert.Equal("work", new JdkRegistry(jdks, () => [], At("no-intellij")).ToolingName);
        Assert.All(News(), said => Assert.Contains(".bad", said, StringComparison.Ordinal));

        // The next one goes beside it, not over it.
        File.WriteAllText(choices, "{ two");
        kept.Choose(At("other"), "home");
        Assert.Equal((text, "{ two"), (File.ReadAllText(choices + ".bad"), File.ReadAllText(choices + ".2.bad")));
        Assert.Equal("work", new ProjectJdkChoices(choices).Chosen(At("project")));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{ \"a\": \"kept in another way\" }")]
    public void ATableOfANewerWayfarerIsNotWrittenAsAnOlderOne(string kept)
    {
        string text = $$"""{ "schema": 99, "choices": {{kept}}, "new": true }""";
        string file = Write("project-jdks.json", text);
        ProjectJdkChoices choices = new(file);
        choices.Choose(At("other"), "mine");
        Assert.Equal("mine", choices.Chosen(At("other")));
        choices.Choose(At("third"), "mine too");
        Assert.Equal(("mine", "mine too"), (choices.Chosen(At("other")), choices.Chosen(At("third"))));
        Assert.Equal(text, File.ReadAllText(file));
        Assert.Contains("newer Wayfarer", Assert.Single(News()), StringComparison.Ordinal);
    }

    [Fact]
    public void WhatTwoWindowsChangeInATableIsAllThere()
    {
        string file = At("project-jdks.json");
        ProjectJdkChoices first = new(file), second = new(file);
        first.Choose(At("a"), "one");
        second.Choose(At("b"), "two");
        Assert.Equal(("one", "two"), (second.Chosen(At("a")), second.Chosen(At("b"))));
        Parallel.For(0, 40, n => (n % 2 == 0 ? first : second).Choose(At("p" + n), "jdk" + n));
        ProjectJdkChoices read = new(file);
        Assert.All(Enumerable.Range(0, 40), n => Assert.Equal("jdk" + n, read.Chosen(At("p" + n))));
        Assert.Equal("one", read.Chosen(At("a")));
        Assert.Equal([file], Directory.GetFiles(root));
        Assert.Empty(News());
    }

    [Fact]
    public void AProjectFileThatDoesNotReadIsSetAsideAndANewerOneRefused()
    {
        string file = Write(".wayfarer/project.json", "{ \"schema\": 2, \"mine\"");
        ProjectJdk.Write(root, new JdkRequirement(null, 21, null));
        Assert.Equal("{ \"schema\": 2, \"mine\"", File.ReadAllText(file + ".bad"));
        Assert.Equal(21, ProjectJdk.Requirement(root, new JdkRegistry(null, () => [], At("no-intellij")))?.Feature);
        Assert.Contains("project.json did not read", Assert.Single(News()), StringComparison.Ordinal);

        const string Newer = """{ "schema": 3, "jdk": { "feature": 30 } }""";
        File.WriteAllText(file, Newer);
        Assert.Throws<IOException>(() => ProjectJdk.WriteMavenProfiles(root, ["x"]));
        Assert.Throws<IOException>(() => ProjectJdk.Write(root, new JdkRequirement(null, 21, null)));
        Assert.Equal(Newer, File.ReadAllText(file));
    }

    [Fact]
    public async Task ABadLaunchFileHidesNoOtherAndIsSetAsideBySavingIt()
    {
        LaunchConfigurationStore store = new(At(".wayfarer", "launches"));
        await store.SaveAsync(Launch("good"), Cancel);
        string bad = Write(".wayfarer/launches/bad.json", "{ \"id\": \"bad\","), empty = Write(".wayfarer/launches/empty.json", "{}"),
            large = Write(".wayfarer/launches/large.json", new string(' ', KeptFiles.Longest) + "{}");
        Assert.Equal(["good"], (await store.ListAsync(Cancel)).Select(item => item.Id));
        Assert.Equal(["good"], store.Kept().Select(item => item.Id));
        // Said once a file, however often they are listed.
        Assert.Equal(3, News().Length);

        await store.SaveAsync(Launch("bad", "new"), Cancel);
        Assert.Equal("{ \"id\": \"bad\",", File.ReadAllText(bad + ".bad"));
        Assert.Equal(["bad", "good"], (await store.ListAsync(Cancel)).Select(item => item.Id));
        Assert.Equal("{}", File.ReadAllText(empty));
        Assert.Contains("bad.json did not read", Assert.Single(News()), StringComparison.Ordinal);
        Assert.True(File.Exists(large));
    }

    [Fact]
    public async Task ASaveLeavesWhatAnotherWindowSavedOfTheConfiguration()
    {
        LaunchConfigurationStore first = new(At(".wayfarer", "launches")), second = new(At(".wayfarer", "launches"));
        await first.SaveAsync(Launch("app", "before"), Cancel);
        string file = At(".wayfarer", "launches", "app.json");
        JvmLaunchConfiguration mine = (await first.LoadAsync("app", Cancel))!, theirs = (await second.LoadAsync("app", Cancel))!;
        await second.SaveAsync(theirs with { Arguments = ["theirs"] }, Cancel);
        JsonNode newer = Json(file);
        newer["fromNewer"] = "stays";
        File.WriteAllText(file, newer.ToJsonString());
        await first.SaveAsync(mine with { Name = "Mine" }, Cancel);

        JvmLaunchConfiguration read = (await first.LoadAsync("app", Cancel))!;
        Assert.Equal(("Mine", "theirs"), (read.Name, Assert.Single(read.Arguments)));
        Assert.Equal("stays", (string?)Json(file)["fromNewer"]);

        // Many at a time share no unfinished file.
        await Task.WhenAll(Enumerable.Range(0, 20).Select(n => (n % 2 == 0 ? first : second).SaveAsync(Launch("app", "n" + n), Cancel)));
        Assert.StartsWith("n", Assert.Single((await first.LoadAsync("app", Cancel))!.Arguments), StringComparison.Ordinal);
        Assert.Equal([file], Directory.GetFiles(At(".wayfarer", "launches")));
    }

    [AvaloniaFact]
    public async Task TheWindowSaysWhichFileDidNotReadUntilItIsPutAway()
    {
        string state = At("state"), project = Directory.CreateDirectory(At("project")).FullName;
        string file = Write("state/project-jdks.json", "{ damaged");
        EditorWindow window = EditorApplication.CreateWindow(null);
        window.KeptStateRoot = state;
        ProjectJdkChoices choices = new(file);
        try
        {
            window.Show();
            await Wait.UntilAsync(() => window.KeptFilesNotice.IsVisible);
            Assert.StartsWith("project-jdks.json does not read", window.KeptFilesNoticeText.Text, StringComparison.Ordinal);
            choices.Choose(project, "work");
            await Wait.UntilAsync(() => window.KeptFilesNoticeText.Text!.Contains("1 more", StringComparison.Ordinal));
            Press(window.DismissKeptFileButton);
            Assert.Contains(".bad", window.KeptFilesNoticeText.Text, StringComparison.Ordinal);
            window.Notices.Close(window.KeptFilesNotice);
            File.WriteAllText(file, "{ again");
            choices.Choose(project, "home");
            await Wait.UntilAsync(() => window.Notices.Shows(window.KeptFilesNotice));
            Press(window.DismissKeptFileButton);
            while (window.KeptFilesNotice.IsVisible) Press(window.DismissKeptFileButton);
            Assert.Null(window.KeptFilesNoticeText.Text);
        }
        finally
        {
            window.Close();
        }

        static void Press(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }
}
