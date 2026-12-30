using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;
using Asked = WayfarerWanderer.Tests.LinkedWorkspaceTests.Asked;
using Steered = WayfarerWanderer.Tests.LinkedWorkspaceTests.Steered;

namespace WayfarerWanderer.Tests;

/// <summary>Project Structure's Linked Builds page and what it asks, driven by keys. Importers answer when the test says. No build tool runs.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LinkedBuildsPageTests : IAsyncLifetime
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30) * TestRun.TimeScale;

    private readonly string root = PathNames.Canonical(TestFolders.Create("linked-page-")), state = TestFolders.Create("linked-page-kept-");
    private readonly Steered steered = new();
    private readonly Clock clock = new();
    private readonly List<IAsyncDisposable> opened = [];
    private readonly List<IDisposable> held = [];
    private readonly List<Window> shown = [];

    /// <summary>The time the test says.</summary>
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    public ValueTask InitializeAsync()
    {
        foreach (string folder in new[] { root, In("a"), In("b") }) Pom(folder);
        WorkspaceTrust.Trust(root);
        return default;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (Window one in shown) one.Close();
        foreach (IDisposable one in held) one.Dispose();
        foreach (IAsyncDisposable one in opened) await one.DisposeAsync();
        foreach (string folder in new[] { In("a"), In("b") }) WorkspaceTrust.Forget(folder);
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string In(params string[] parts) => Path.Combine([root, .. parts]);

    private static void Pom(string folder, string text = "<project/>")
    {
        Directory.CreateDirectory(folder);
        AtomicFile.Write(Path.Combine(folder, "pom.xml"), System.Text.Encoding.UTF8.GetBytes(text));
    }

    private async Task<Asked> NextAsync(string folder)
    {
        Asked asked = await steered.NextAsync();
        Assert.Equal(folder, LinkAdmission.Folder(asked.Root), PathNames.Comparer);
        return asked;
    }

    private async Task AnswerAsync(string folder)
    {
        Asked asked = await NextAsync(folder);
        asked.Answer(LinkedWorkspaceTests.Answer(asked));
    }

    private ProjectSession Session()
    {
        BuildToolWindow build = new();
        TestToolWindow tests = new();
        DebugToolWindow debug = new();
        ProjectSession session = new(root, () => build, () => tests, () => debug, null, () => new LinkedWorkspaceTests.Asking(steered), null, Path.Combine(state, WorkspaceModelCache.FileName));
        session.Linked.Clock = clock;
        opened.Add(session);
        return session;
    }

    private async Task<(ProjectSession Session, LinkedBuildsState Links)> OpenedAsync(params string[] linked)
    {
        ProjectSession session = Session();
        Task<WorkspaceSnapshot?> opening = session.OpenAsync(Cancel);
        await AnswerAsync(root);
        await opening.WaitAsync(Soon, Cancel);
        LinkedBuildsState links = State(session);
        foreach (string link in linked)
        {
            Assert.Null(await links.LinkAsync(await links.LookAsync(In(link), Cancel), Cancel));
            await AnswerAsync(In(link));
            await TagAsync(links, link, "Up to date");
        }
        return (session, links);
    }

    private LinkedBuildsState State(ProjectSession session)
    {
        LinkedBuildsState links = new(session, () => default, _ => { }, clock);
        held.Add(links);
        return links;
    }

    private static LinkedBuildRow Row(LinkedBuildsState links, string name) => links.Builds.Single(one => one.Row.Name == name).Row;

    private static Task TagAsync(LinkedBuildsState links, string name, string tag) => Wait.UntilAsync(() => links.Builds.Any(one => one.Row.Name == name && one.Row.Tag == tag));

    private ProjectStructureDialog Page(LinkedBuildsState links)
    {
        ProjectStructureDialog dialog = new(root, null, links, ProjectStructureDialog.LinkedBuildsPage);
        return Shown(dialog);
    }

    private T Shown<T>(T dialog)
        where T : Window
    {
        shown.Add(dialog);
        dialog.Show();
        Settle(dialog);
        return dialog;
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, Key key)
    {
        PhysicalKey physical = Enum.Parse<PhysicalKey>(key switch { Key.Down => "ArrowDown", Key.Up => "ArrowUp", Key.Left => "ArrowLeft", Key.Right => "ArrowRight", Key.Enter => "Enter", _ => key.ToString() });
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, physical, null);
        if (window.IsVisible) Settle(window);
        else Dispatcher.UIThread.RunJobs();
    }

    private static string? NameOf(Control? control) => control is null ? null : AutomationProperties.GetName(control);

    private static Control? Keys(Window window) => window.FocusManager?.GetFocusedElement() as Control;

    private static ListBox List(Window window) => window.GetVisualDescendants().OfType<ListBox>().Single(list => NameOf(list) == "Builds");

    private static string[] Buttons(Window window) => [.. window.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible && NameOf(button) is not null).Select(button => NameOf(button)!)];

    private static Button ButtonOf(Window window, string name) => window.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && NameOf(button) == name);

    private static string[] Words(Window window) => [.. window.GetVisualDescendants().OfType<TextBlock>().Where(words => words.IsEffectivelyVisible && !string.IsNullOrEmpty(words.Text)).Select(words => words.Text!)];

    /// <summary>Puts the keys on a build's row, as Down does from the first.</summary>
    private static void GoTo(Window window, LinkedBuildsState links, string name)
    {
        ListBox list = List(window);
        list.ContainerFromIndex(0)!.Focus(NavigationMethod.Tab);
        for (int at = 0; links.Builds[at].Row.Name != name; at++) Press(window, Key.Down);
        Assert.Equal(name, (list.SelectedItem as LinkedBuildItem)?.Row.Name);
        Assert.StartsWith(name + ",", NameOf(Keys(window)), StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task KeysReachEachRowAndItsButtonsAndPressThem()
    {
        (_, LinkedBuildsState links) = await OpenedAsync("a", "b");
        ProjectStructureDialog dialog = Page(links);
        Assert.Equal(["Link Build", "Reload All", "Reload " + links.Builds[0].Row.Name, "Reload a", "Unlink a", "Reload b", "Unlink b"], Buttons(dialog));
        GoTo(dialog, links, "a");
        Assert.Equal("a, Maven, Up to date, Imported 12:00", NameOf(Keys(dialog)));
        List<string?> stops = [];
        for (int press = 0; press < 5; press++)
        {
            Press(dialog, Key.Tab);
            stops.Add(NameOf(Keys(dialog)));
        }
        Assert.Equal(["Reload a", "Unlink a", "b, Maven, Up to date, Imported 12:00", "Reload b", "Unlink b"], stops);
        Assert.Equal("b", (List(dialog).SelectedItem as LinkedBuildItem)?.Row.Name);

        // Right goes to a row's buttons too, and Left back.
        GoTo(dialog, links, "a");
        Press(dialog, Key.Right);
        Assert.Equal("Reload a", NameOf(Keys(dialog)));
        Press(dialog, Key.Left);
        Assert.StartsWith("a,", NameOf(Keys(dialog)), StringComparison.Ordinal);
        Press(dialog, Key.Right);
        Press(dialog, Key.Enter);
        Asked first = await NextAsync(In("a"));
        await Wait.UntilAsync(() => Row(links, "a").IsImporting);
        Settle(dialog);
        // Reload went away under the keys, which stay in the row.
        Assert.StartsWith("a, Maven, Importing", NameOf(Keys(dialog)), StringComparison.Ordinal);
        Assert.Contains("Cancel a", Buttons(dialog));
        Assert.Contains(dialog.GetVisualDescendants().OfType<ProgressBar>(), bar => bar.IsEffectivelyVisible && bar.IsIndeterminate && NameOf(bar) == "Importing a");

        // The other is imported as well, and goes on as the first is cancelled.
        Task<string?> other = links.ReloadAsync(Row(links, "b").Id);
        await Wait.UntilAsync(() => Row(links, "b").IsImporting);
        Settle(dialog);
        Press(dialog, Key.Right);
        Assert.Equal("Cancel a", NameOf(Keys(dialog)));
        // Heard on another thread, which may be after the key is up.
        using CancellationTokenRegistration heeded = first.Stopped.Register(() => first.Fail(new OperationCanceledException()));
        Press(dialog, Key.Space);
        await TagAsync(links, "a", "Up to date");
        Assert.True(Row(links, "b").IsImporting);
        await AnswerAsync(In("b"));
        Assert.Null(await other.WaitAsync(Soon, Cancel));
        await TagAsync(links, "b", "Up to date");
        ButtonOf(dialog, "Reload a").Focus();
        Button close = dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "Close");
        close.Focus();
        Press(dialog, Key.Space);
        Assert.False(dialog.IsVisible);
        Assert.False(dialog.Changed);
    }

    [AvaloniaFact]
    public async Task UnlinkAsksDeletesNothingAndGivesTheKeysToTheNextRow()
    {
        (_, LinkedBuildsState links) = await OpenedAsync("a", "b");
        Dictionary<string, string> before = Files();
        ProjectStructureDialog dialog = Page(links);
        List<string> asked = [];
        bool answer = false;
        dialog.ConfirmUnlink = row =>
        {
            asked.Add(row.Name);
            return Task.FromResult(answer);
        };
        GoTo(dialog, links, "a");
        Press(dialog, Key.Tab);
        Press(dialog, Key.Tab);
        Press(dialog, Key.Enter);
        Assert.Equal(["a"], asked);
        Assert.Equal(3, links.Builds.Count);
        Assert.StartsWith("a,", NameOf(Keys(dialog)), StringComparison.Ordinal);

        answer = true;
        Press(dialog, Key.Tab);
        Press(dialog, Key.Tab);
        Press(dialog, Key.Space);
        await Wait.UntilAsync(() => links.Builds.Count == 2);
        Settle(dialog);
        Assert.Equal(["a", "a"], asked);
        Assert.Equal("b", links.Builds[1].Row.Name);
        Assert.StartsWith("b,", NameOf(Keys(dialog)), StringComparison.Ordinal);
        Assert.Equal(before, Files());
        // The control of the files compared: one changed is seen.
        File.AppendAllText(In("a", "pom.xml"), " ");
        Assert.NotEqual(before, Files());
        Assert.False(dialog.Changed);
    }

    private Dictionary<string, string> Files() => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToDictionary(path => path, path => Convert.ToHexString(File.ReadAllBytes(path)));

    /// <summary>A button is its row's, whatever became of the list as it was drawn or as it asked.</summary>
    [AvaloniaFact]
    public async Task AButtonIsOfItsOwnRowAfterTheListChanged()
    {
        (_, LinkedBuildsState links) = await OpenedAsync("a", "b");
        ProjectStructureDialog dialog = Page(links);
        TaskCompletionSource<bool> answer = new();
        List<string> asked = [];
        dialog.ConfirmUnlink = row =>
        {
            asked.Add(row.Name);
            return answer.Task;
        };
        Button ofB = ButtonOf(dialog, "Unlink b");
        ButtonOf(dialog, "Unlink a").Focus();
        Press(dialog, Key.Enter);
        Assert.Null(await links.UnlinkAsync(Row(links, "a").Id).WaitAsync(Soon, Cancel));
        await Wait.UntilAsync(() => links.Builds.Count == 2);
        Settle(dialog);
        answer.SetResult(true);
        await Wait.UntilAsync(() => Words(dialog).Contains("The build is not linked any more."));
        Assert.Equal(2, links.Builds.Count);

        Assert.Same(ofB, ButtonOf(dialog, "Unlink b"));
        ofB.Focus();
        Press(dialog, Key.Enter);
        await Wait.UntilAsync(() => links.Builds.Count == 1);
        Assert.Equal(["a", "b"], asked);
    }

    [AvaloniaFact]
    public async Task AFailedReloadKeepsTheLastGoodTimeAndAGoodOneMendsTheRow()
    {
        (_, LinkedBuildsState links) = await OpenedAsync("a");
        ProjectStructureDialog dialog = Page(links);
        clock.Now = clock.Now.AddMinutes(5);
        ButtonOf(dialog, "Reload a").Focus();
        Press(dialog, Key.Enter);
        (await NextAsync(In("a"))).Fail(new ProjectHostFailed("It broke."));
        await TagAsync(links, "a", "Import failed");
        Settle(dialog);
        Assert.Contains("Import failed", Words(dialog));
        Assert.Contains("It broke. Using the model from 12:00", Words(dialog));
        // It is said of the chosen row, and nothing of the seconds before it.
        TextBlock said = dialog.GetVisualDescendants().OfType<TextBlock>().Single(words => AutomationProperties.GetLiveSetting(words) == AutomationLiveSetting.Polite && words.Name == "Said");
        Assert.Equal("a, Maven, Import failed, It broke. Using the model from 12:00", said.Text);

        ButtonOf(dialog, "Reload a").Focus();
        Press(dialog, Key.Enter);
        await AnswerAsync(In("a"));
        await TagAsync(links, "a", "Up to date");
        Settle(dialog);
        Assert.DoesNotContain("Import failed", Words(dialog));
        Assert.Contains("Imported 12:05", Words(dialog));
    }

    [AvaloniaFact]
    public async Task AnAnswerForAFolderThatWasClosedDoesNothing()
    {
        (ProjectSession session, LinkedBuildsState links) = await OpenedAsync("a", "b");
        WorkspaceTrust.Decline(In("b"));
        await TagAsync(links, "b", "Not trusted");
        ProjectStructureDialog dialog = Page(links);
        TaskCompletionSource<bool> unlink = new(), trust = new();
        TaskCompletionSource<LinkCandidate?> link = new();
        (dialog.ConfirmUnlink, dialog.ConfirmTrust, dialog.AskLink) = (_ => unlink.Task, _ => trust.Task, _ => link.Task);
        foreach (string name in new[] { "Unlink a", "Trust b", "Link Build" })
        {
            ButtonOf(dialog, name).Focus();
            Press(dialog, Key.Enter);
        }
        string kept = Path.Combine(state, LinkedBuildRegistry.FileName), before = File.ReadAllText(kept);
        links.Dispose();
        await session.DisposeAsync();
        unlink.SetResult(true);
        trust.SetResult(true);
        link.SetResult(new("a", JvmBuildSystem.Maven, "pom.xml", null) { Root = In("a") });
        await Wait.UntilAsync(() => Words(dialog).Contains("The folder was closed."));
        Settle(dialog);
        Assert.Equal(before, File.ReadAllText(kept));
        Assert.Contains("\"a\"", before, StringComparison.Ordinal);
        Assert.False(WorkspaceTrust.Trusts(In("b")));
        Assert.False(steered.IsAsked);
    }

    private static Control[] Parts(BuildToolWindow build) => [.. ((DockPanel)build.Content!).Children];

    /// <summary>The Build window has the strip only while there is a link: before and after it has the controls it had at 65b553f9, a filter bar and the output with its empty state.</summary>
    [AvaloniaFact]
    public async Task TheBuildWindowHasItsStripOnlyWhileThereIsALink()
    {
        (_, LinkedBuildsState links) = await OpenedAsync();
        BuildToolWindow build = new();
        Window window = Shown(new Window { Content = build, Width = 700, Height = 400 });
        string[] Seen() => [.. window.GetVisualDescendants().Where(one => one.IsEffectivelyVisible).Select(one => one.GetType().Name)];
        string[] untold = Seen();
        Control[] parts = Parts(build);
        build.Follow(links);
        Settle(window);
        Assert.Equal(untold, Seen());
        Assert.Equal(2, parts.Length);
        Assert.Contains(build.Filter, parts[0].GetVisualDescendants());
        Assert.Collection(((Panel)parts[1]).Children, output => Assert.Equal("Build output", NameOf(output)), empty => Assert.Equal("EmptyState", empty.GetType().Name));

        Assert.Null(await links.LinkAsync(await links.LookAsync(In("a"), Cancel), Cancel));
        await AnswerAsync(In("a"));
        await TagAsync(links, "a", "Up to date");
        Settle(window);
        Assert.Equal(3, Parts(build).Length);
        foreach (string words in new[] { links.Builds[0].Row.Name, "a", "Up to date", "Manage…" }) Assert.Contains(words, Words(window));
        Assert.Contains("Manage linked builds", Buttons(window));

        Assert.Null(await links.UnlinkAsync(Row(links, "a").Id).WaitAsync(Soon, Cancel));
        await Wait.UntilAsync(() => links.Builds.Count == 1);
        Settle(window);
        Assert.Equal(parts, Parts(build));
        Assert.Equal(untold, Seen());
        // Another folder, or none: nothing of the last one stays.
        Assert.Null(await links.LinkAsync(await links.LookAsync(In("b"), Cancel), Cancel));
        await AnswerAsync(In("b"));
        await TagAsync(links, "b", "Up to date");
        Assert.Equal(3, Parts(build).Length);
        build.Follow(null);
        Assert.Equal(parts, Parts(build));
    }

    [AvaloniaFact]
    public async Task CancelInTheStripIsOfItsOwnBuildAloneAndManageAsksForThePage()
    {
        (_, LinkedBuildsState links) = await OpenedAsync("a", "b");
        BuildToolWindow build = new();
        build.Follow(links);
        int managed = 0;
        build.ManageRequested += (_, _) => managed++;
        Window window = Shown(new Window { Content = build, Width = 700, Height = 400 });
        Assert.DoesNotContain(Buttons(window), name => name.StartsWith("Cancel", StringComparison.Ordinal));
        Task<string?> ofA = links.ReloadAsync(Row(links, "a").Id);
        Asked first = await NextAsync(In("a"));
        Task<string?> ofB = links.ReloadAsync(Row(links, "b").Id);
        await Wait.UntilAsync(() => Row(links, "a").IsImporting && Row(links, "b").IsImporting);
        Settle(window);
        Assert.Contains("Cancel b", Buttons(window));
        // The seconds are the page's: here nothing is drawn anew each second.
        Assert.Equal(2, Words(window).Count(words => words == "Importing"));
        ButtonOf(window, "Cancel a").Focus();
        // Heard on another thread, which may be after the key is up.
        using CancellationTokenRegistration heeded = first.Stopped.Register(() => first.Fail(new OperationCanceledException()));
        Press(window, Key.Space);
        await TagAsync(links, "a", "Up to date");
        Assert.Null(await ofA.WaitAsync(Soon, Cancel));
        Settle(window);
        Assert.True(Row(links, "b").IsImporting);
        Assert.Contains("Cancel b", Buttons(window));
        Assert.DoesNotContain("Cancel a", Buttons(window));
        // Its button went under the keys, which stay in the strip.
        Assert.Equal("Manage linked builds", NameOf(Keys(window)));
        Press(window, Key.Enter);
        Assert.Equal(1, managed);
        (await NextAsync(In("b"))).Fail(new ProjectHostFailed("It broke."));
        await ofB.WaitAsync(Soon, Cancel);
        await TagAsync(links, "b", "Import failed");
        Settle(window);
        Assert.Contains("Import failed", Words(window));
        Assert.Contains(window.GetVisualDescendants().OfType<Control>(), one => ToolTip.GetTip(one) is string tip && tip.Contains("It broke. Using the model from 12:00", StringComparison.Ordinal));
    }

    /// <summary>The strip wraps at a narrow width, and scrolls from the fourth line on: the output keeps its room.</summary>
    [AvaloniaFact]
    public async Task TheStripWrapsAndScrollsBeyondThreeLines()
    {
        string[] many = [.. Enumerable.Range(0, 6).Select(at => $"a-build-of-a-rather-long-name-{at}")];
        foreach (string one in many) Pom(In(one));
        (_, LinkedBuildsState links) = await OpenedAsync(many);
        BuildToolWindow build = new();
        build.Follow(links);
        Window window = Shown(new Window { Content = build, Width = 320, Height = 400 });
        Control strip = Parts(build)[0];
        ScrollViewer scroll = strip.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(scroll.Extent.Height > scroll.Viewport.Height, $"{scroll.Extent} in {scroll.Viewport}");
        Assert.InRange(strip.Bounds.Height, 60, 130);
        Assert.All(strip.GetVisualDescendants().OfType<TextBlock>(), words => Assert.InRange(Avalonia.VisualExtensions.TranslatePoint(words, new(words.Bounds.Width, 0), window)!.Value.X, 0, 320));
        window.Width = 2400;
        Settle(window);
        Assert.True(scroll.Extent.Height <= scroll.Viewport.Height);
        Assert.InRange(strip.Bounds.Height, 20, 60);
    }

    /// <summary>Showing a link that is not trusted, or whose folder is gone, imports nothing of it and watches none of its files; once trusted it is imported.</summary>
    [AvaloniaFact]
    public async Task AnUntrustedLinkIsInertUntilItIsTrusted()
    {
        (_, LinkedBuildsState links) = await OpenedAsync("a", "b");
        WorkspaceTrust.Decline(In("a"));
        await TagAsync(links, "a", "Not trusted");
        ProjectStructureDialog dialog = Page(links);
        Assert.Contains("Nothing of it is read or run until you trust it", Words(dialog));
        string[] buttons = Buttons(dialog);
        Assert.Contains("Trust a", buttons);
        Assert.DoesNotContain("Reload a", buttons);
        Assert.Contains("Reload b", buttons);
        // Both change: only the one trusted is heard of.
        Pom(In("a"), "<project><!-- a --></project>");
        Pom(In("b"), "<project><!-- b --></project>");
        await AnswerAsync(In("b"));
        await TagAsync(links, "b", "Up to date");
        Assert.False(steered.IsAsked);

        LinkedBuildRow? asked = null;
        bool answer = false;
        dialog.ConfirmTrust = row =>
        {
            asked = row;
            return Task.FromResult(answer);
        };
        ButtonOf(dialog, "Trust a").Focus();
        Press(dialog, Key.Enter);
        Assert.Equal(In("a"), asked!.Root, PathNames.Comparer);
        Assert.False(WorkspaceTrust.Trusts(In("a")));
        answer = true;
        ButtonOf(dialog, "Trust a").Focus();
        Press(dialog, Key.Enter);
        await AnswerAsync(In("a"));
        await TagAsync(links, "a", "Up to date");
        Assert.True(WorkspaceTrust.Trusts(In("a")));

        Directory.Delete(In("b"), recursive: true);
        Assert.Null(await links.ReloadAsync(Row(links, "b").Id).WaitAsync(Soon, Cancel));
        await TagAsync(links, "b", "Unavailable");
        Settle(dialog);
        Assert.Contains("Unavailable", Words(dialog));
        Assert.Contains("Unlink b", Buttons(dialog));
        Assert.False(steered.IsAsked);
    }

    [AvaloniaFact]
    public async Task WhereTheOpenedFolderIsNotTrustedTrustIsItsOwnPromptAndNothingIsLinked()
    {
        (_, LinkedBuildsState links) = await OpenedAsync("a");
        WorkspaceTrust.TakeBack(root);
        await TagAsync(links, "a", "Not trusted");
        ProjectStructureDialog dialog = Page(links);
        int folder = 0, alone = 0;
        dialog.TrustFolder = () =>
        {
            folder++;
            return Task.CompletedTask;
        };
        dialog.ConfirmTrust = _ => Task.FromResult(++alone > 0);
        Assert.False(ButtonOf(dialog, "Link Build").IsEffectivelyEnabled);
        Assert.Contains("The opened folder is not trusted.", Words(dialog));
        ButtonOf(dialog, "Trust a").Focus();
        Press(dialog, Key.Enter);
        Assert.Equal((1, 0), (folder, alone));
        Assert.False(WorkspaceTrust.Trusts(In("a")));
        Assert.False(steered.IsAsked);
    }

    /// <summary>With no link the page has the opened folder's own build and the way to link one; it is there before an import and in a folder with no build too.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithNoLinkThePageOffersToLinkOne(bool hasBuild)
    {
        if (!hasBuild) File.Delete(In("pom.xml"));
        LinkedBuildsState links = State(Session());
        ProjectStructureDialog dialog = Page(links);
        Assert.Equal([ProjectStructureDialog.ProjectPage, ProjectStructureDialog.ModulesPage, ProjectStructureDialog.LinkedBuildsPage, ProjectStructureDialog.JdksPage, ProjectStructureDialog.ProblemsPage], dialog.Pages);
        Assert.DoesNotContain(new ProjectStructureDialog(root, null).Pages, page => page == ProjectStructureDialog.LinkedBuildsPage);
        string[] buttons = Buttons(dialog);
        Assert.Contains("Link Build", buttons);
        Assert.DoesNotContain("Reload All", buttons);
        Assert.DoesNotContain(buttons, name => name.StartsWith("Unlink", StringComparison.Ordinal));
        LinkCandidate? chosen = null;
        dialog.AskLink = _ => Task.FromResult(chosen);
        ButtonOf(dialog, "Link Build").Focus();
        Press(dialog, Key.Enter);
        Assert.False(links.HasLinks);
        chosen = await links.LookAsync(In("a"), Cancel);
        ButtonOf(dialog, "Link Build").Focus();
        Press(dialog, Key.Enter);
        await AnswerAsync(In("a"));
        await TagAsync(links, "a", "Up to date");
        Settle(dialog);
        Assert.Contains("Reload All", Buttons(dialog));
        Assert.Equal("a", (List(dialog).SelectedItem as LinkedBuildItem)?.Row.Name);
        Assert.False(dialog.Changed);
    }

    [AvaloniaFact]
    public async Task TheLinkDialogShowsTheNewestLookAloneAndLinksOnlyWhatWasFound()
    {
        Dictionary<string, TaskCompletionSource<LinkCandidate>> looks = new(PathNames.Comparer) { [In("a")] = new(), [In("b")] = new(), [In("none")] = new() };
        List<string> looked = [];
        LinkBuildDialog dialog = new(root, (folder, _) =>
        {
            looked.Add(Path.GetFileName(folder));
            return looks[folder].Task;
        }) { Pause = TimeSpan.Zero };
        LinkCandidate? answer = null;
        dialog.Closed += (_, _) => answer = dialog.Chosen;
        Shown(dialog);
        Assert.Same(dialog.Folder, Keys(dialog));
        Assert.False(dialog.Link.IsEnabled);
        Assert.Contains($"Its build scripts run when it is imported, with the trust you gave {Path.GetFileName(root)}. Nothing in either folder is changed.", Words(dialog));
        dialog.Folder.Text = "a";
        await Wait.UntilAsync(() => looked.Count == 1);
        dialog.Folder.Text = "b";
        await Wait.UntilAsync(() => looked.Count == 2);
        looks[In("b")].SetResult(new("b", JvmBuildSystem.Maven, "pom.xml", null));
        await Wait.UntilAsync(() => dialog.Found.Text == "Maven build: b/pom.xml");
        Assert.True(dialog.Link.IsEnabled);
        // The older answer lands last.
        looks[In("a")].SetResult(new(null, null, null, "It is refused."));
        Settle(dialog);
        Assert.Equal(("Maven build: b/pom.xml", true), (dialog.Found.Text, dialog.Link.IsEnabled));
        // Another folder: what was found before is linked no more.
        dialog.Folder.Text = "none";
        Assert.False(dialog.Link.IsEnabled);
        Press(dialog, Key.Enter);
        Assert.True(dialog.IsVisible);
        looks[In("none")].SetResult(new(null, null, null, "There is no build in none."));
        await Wait.UntilAsync(() => dialog.Found.Text == "There is no build in none.");
        Assert.False(dialog.Link.IsEnabled);
        dialog.Folder.Text = "b";
        await Wait.UntilAsync(() => dialog.Link.IsEnabled);
        dialog.Folder.Focus();
        Press(dialog, Key.Enter);
        Assert.Equal(new("b", JvmBuildSystem.Maven, "pom.xml", null), answer);
    }

    /// <summary>Another build is there as Link is pressed: none is linked, and the dialog comes again with the folder and says so. Once another folder is typed it says nothing of that.</summary>
    [AvaloniaFact]
    public async Task ABuildThatChangedAsItWasLinkedIsShownAnew()
    {
        (_, LinkedBuildsState links) = await OpenedAsync();
        LinkCandidate shown = await links.LookAsync(In("a"), Cancel);
        File.Delete(In("a", "pom.xml"));
        File.WriteAllText(In("a", "build.gradle"), string.Empty);
        ProjectStructureDialog page = Page(links);
        List<LinkCandidate?> asked = [];
        page.AskLink = changed =>
        {
            asked.Add(changed);
            return Task.FromResult(asked.Count == 1 ? shown : null);
        };
        ButtonOf(page, "Link Build").Focus();
        Press(page, Key.Enter);
        await Wait.UntilAsync(() => asked.Count == 2 || links.HasLinks);
        if (links.HasLinks) (await steered.NextAsync()).Fail(new ProjectHostFailed("It broke."));
        Assert.False(links.HasLinks);
        Assert.Equal([null, shown], asked);

        LinkBuildDialog dialog = Shown(new LinkBuildDialog(root, links.LookAsync, shown));
        Assert.Equal("a", dialog.Folder.Text);
        await Wait.UntilAsync(() => dialog.Link.IsEnabled);
        Assert.Equal("The build changed since it was shown. Gradle build: a/build.gradle", dialog.Found.Text);
        dialog.Folder.Text = "b";
        Assert.False(dialog.Link.IsEnabled);
        await Wait.UntilAsync(() => dialog.Link.IsEnabled);
        Assert.Equal("Maven build: b/pom.xml", dialog.Found.Text);
    }

    /// <summary>Of several keys typed in one go one look is made, and Escape links nothing.</summary>
    [AvaloniaFact]
    public async Task TheLinkDialogWaitsForAPauseAndEscapeLinksNothing()
    {
        List<string> looked = [];
        LinkBuildDialog dialog = Shown(new LinkBuildDialog(root, (folder, _) =>
        {
            looked.Add(Path.GetFileName(folder));
            return Task.FromResult(new LinkCandidate("a", JvmBuildSystem.Gradle, "build.gradle", null));
        }) { Pause = TimeSpan.FromMilliseconds(50) });
        foreach (string typed in new[] { "x", "xy", "xyz" }) dialog.Folder.Text = typed;
        await Wait.UntilAsync(() => dialog.Link.IsEnabled);
        Assert.Equal(["xyz"], looked);
        Press(dialog, Key.Escape);
        Assert.False(dialog.IsVisible);
        Assert.Null(dialog.Chosen);
    }

    [AvaloniaFact]
    public void TheQuestionsSayWhatHappensAndTheSafeAnswerHasTheKeys()
    {
        LinkedBuildRow row = new("id", "server", "Maven", "Not trusted", string.Empty) { Root = In("a") };
        ConfirmDialog unlink = Shown(ProjectStructureDialog.UnlinkQuestion(row));
        string[] words = Words(unlink);
        foreach (string said in new[] { "Unlink 'server'?", "Its modules leave the project tree, and its run configurations wait until it is linked again. Programs that are running go on.", "No file is deleted.", "Cancel", "Unlink" }) Assert.Contains(said, words);
        Assert.Equal("Cancel", (Keys(unlink) as Button)?.Content);
        Press(unlink, Key.Enter);
        Assert.Equal((false, false), (unlink.IsVisible, unlink.Answered));

        ConfirmDialog trust = Shown(ProjectStructureDialog.TrustQuestion(row));
        words = Words(trust);
        foreach (string said in new[] { "Trust 'server'?", "Importing it runs its build scripts, which can run any code on this computer. Trust it only if you know where it came from.", In("a"), "Leave Untrusted", "Trust and Import" }) Assert.Contains(said, words);
        Assert.Equal("Leave Untrusted", (Keys(trust) as Button)?.Content);
        Press(trust, Key.Tab);
        for (int presses = 0; presses < 4 && (Keys(trust) as Button)?.Content as string != "Trust and Import"; presses++) Press(trust, Key.Left);
        Assert.Equal("Trust and Import", (Keys(trust) as Button)?.Content);
        Press(trust, Key.Space);
        Assert.Equal((false, true), (trust.IsVisible, trust.Answered));

        words = Words(Shown(EditorWindow.SetAsideQuestion()));
        foreach (string said in new[] { "Set Aside the Gradle Runs?", "The file gets another name beside its old one. The Gradle runs in it are not listed any more, and none is chosen. The next run you save or choose is kept in a new file. Those of linked builds stay.", "No file is deleted." }) Assert.Contains(said, words);
    }

    /// <summary>A long reason gives way; from when the model is, and that the run configuration uses it, stay whole.</summary>
    [AvaloniaFact]
    public async Task ALongReasonLeavesTheModelsTimeAndItsUseWhole()
    {
        (ProjectSession session, _) = await OpenedAsync("a");
        JvmOwnerKey owner = session.Linked.Links.Single().Build!.Key;
        LinkedBuildsState links = new(session, () => (true, owner), _ => { }, clock);
        held.Add(links);
        ProjectStructureDialog dialog = Page(links);
        dialog.Width = 640;
        Task<string?> reload = links.ReloadAsync(Row(links, "a").Id);
        (await NextAsync(In("a"))).Fail(new ProjectHostFailed(string.Join(' ', Enumerable.Repeat("The POM a/pom.xml does not read.", 30))));
        await reload.WaitAsync(Soon, Cancel);
        await TagAsync(links, "a", "Import failed");
        Settle(dialog);
        TextBlock[] shownWords = [.. dialog.GetVisualDescendants().OfType<TextBlock>().Where(words => words.IsEffectivelyVisible)];
        TextBlock facts = Assert.Single(shownWords, words => words.Text == "Using the model from 12:00 · Used by the selected run configuration");
        Assert.DoesNotContain(facts.TextLayout.TextLines, line => line.HasCollapsed);
        Assert.Equal(0, facts.MaxLines);
        TextBlock reason = Assert.Single(shownWords, words => words.Text?.StartsWith("The POM a/pom.xml does not read. The POM", StringComparison.Ordinal) == true);
        // The control: the reason is the one that does not fit.
        Assert.Contains(reason.TextLayout.TextLines, line => line.HasCollapsed);
        Assert.Equal(reason.Text, ToolTip.GetTip(reason));
        Assert.Equal(Row(links, "a").Detail, $"{reason.Text} Using the model from 12:00");
    }

    /// <summary>Where nothing can be imported again each build says why.</summary>
    [AvaloniaFact]
    public async Task ReloadAllSaysOfEachBuildWhyItCannotBeRead()
    {
        (_, LinkedBuildsState links) = await OpenedAsync("a");
        ProjectStructureDialog dialog = Page(links);
        Assert.Equal((null, true), (links.WhyNotReloadAll, ButtonOf(dialog, "Reload All").IsEnabled));
        WorkspaceTrust.TakeBack(root);
        await TagAsync(links, "a", "Not trusted");
        Settle(dialog);
        string causes = $"'{Path.GetFileName(root)}' is not trusted; 'a' is not trusted";
        Assert.Equal((causes, (object?)causes, false), (links.WhyNotReloadAll, ToolTip.GetTip(ButtonOf(dialog, "Reload All")), ButtonOf(dialog, "Reload All").IsEnabled));
        Assert.Equal("'a' is not trusted", links.WhyNotReloadLinks);
    }

    /// <summary>A folder chosen once Link Build was closed is not looked at; one chosen before is.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFolderPickedAfterTheDialogClosedIsNotLookedAt(bool closes)
    {
        List<string> looked = [];
        TaskCompletionSource<string?> picked = new();
        LinkBuildDialog dialog = Shown(new LinkBuildDialog(root, (folder, _) =>
        {
            looked.Add(Path.GetFileName(folder));
            return Task.FromResult(new LinkCandidate("a", JvmBuildSystem.Maven, "pom.xml", null));
        }) { Pause = TimeSpan.Zero, AskFolder = () => picked.Task });
        dialog.GetVisualDescendants().OfType<BrowseRow>().Single().Browse.Focus();
        Press(dialog, Key.Space);
        if (closes) Press(dialog, Key.Escape);
        Assert.Equal(!closes, dialog.IsVisible);
        picked.SetResult(In("a"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((closes ? string.Empty : "a", closes ? 0 : 1), (dialog.Folder.Text ?? string.Empty, looked.Count));
    }

    /// <summary>A look that is cancelled reads no more of the folder: it ends before the next read.</summary>
    [AvaloniaFact]
    public void ACancelledLookReadsNoFurther()
    {
        using CancellationTokenSource stop = new();
        List<string> reads = [];
        bool cancels = false;
        LinkScope scope = new(root, _ => true, () => [])
        {
            Stop = stop.Token,
            Refuses = folder =>
            {
                reads.Add(folder);
                if (cancels) stop.Cancel();
                return false;
            },
        };
        Assert.Equal("pom.xml", LinkAdmission.Admit(scope, In("a"), null, []).Link?.EntryFile);
        cancels = true;
        Assert.Throws<OperationCanceledException>(() => LinkAdmission.Admit(scope, In("a"), null, []));
        Assert.Equal(2, reads.Count);
    }

    /// <summary>A window that has not heard of a link another one made does not write over a damaged file of Gradle runs, and has the notice of it from then on. With no link kept it is the same.</summary>
    [AvaloniaFact]
    public async Task ADamagedFileOfRunsIsKeptThoughTheLinkIsAnotherWindows()
    {
        (ProjectSession first, _) = await OpenedAsync();
        first.GradleRuns.Save(new(Guid.NewGuid(), "Kept", "where", []));
        string file = Path.Combine(state, "gradle-runs.json"), list = Path.Combine(state, LinkedBuildRegistry.FileName);
        ProjectSession second = Session();
        Assert.Null(await second.Linked.LinkBuildAsync(In("a"), Cancel));
        await AnswerAsync(In("a"));
        Assert.True(File.Exists(list));
        Assert.False(first.Linked.HasLinks);

        File.WriteAllText(file, "{ one");
        Assert.Contains("is damaged", Assert.Throws<IOException>(() => first.GradleRuns.Select(null)).Message, StringComparison.Ordinal);
        Assert.Equal("{ one", File.ReadAllText(file));
        Assert.EndsWith("Which was chosen is not known until it is repaired or set aside.", first.GradleRuns.WhyNotOwn, StringComparison.Ordinal);

        // A list that does not read may have a link.
        string kept = File.ReadAllText(list);
        File.WriteAllText(list, "{");
        Assert.Throws<IOException>(() => first.GradleRuns.Select(null));
        Assert.Equal("{ one", File.ReadAllText(file));
        File.WriteAllText(list, kept);

        await second.DisposeAsync();
        File.Delete(list);
        Assert.Throws<IOException>(() => first.GradleRuns.Select(null));
        Assert.Equal("{ one", File.ReadAllText(file));
        first.GradleRuns.SetAside();
        Assert.Equal("{ one", File.ReadAllText(file + ".bad"));
        first.GradleRuns.Select(null);
        Assert.Null(first.GradleRuns.WhyNotOwn);
    }

    /// <summary>The menu key on a row opens the row's menu, and its entry is chosen by the keys.</summary>
    [AvaloniaFact]
    public async Task TheMenuOfARowIsReachedByKeys()
    {
        (_, LinkedBuildsState links) = await OpenedAsync("a", "b");
        ProjectStructureDialog dialog = Page(links);
        GoTo(dialog, links, "b");
        dialog.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
        dialog.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
        Settle(dialog);
        Assert.Equal("Project Structure…", (Assert.Single(dialog.GetVisualDescendants().OfType<Grid>(), grid => grid.ContextMenu?.IsOpen == true).ContextMenu!.Items.OfType<MenuItem>().Single()).Header);
        Press(dialog, Key.Down);
        Press(dialog, Key.Enter);
        Assert.Equal((false, In("b")), (dialog.IsVisible, dialog.Next));
    }

    /// <summary>The question asked of a row whose build is replaced at the same path meanwhile is not answered for the new build, which has a row and buttons of its own.</summary>
    [AvaloniaFact]
    public async Task ABuildReplacedAtItsPathHasARowOfItsOwn()
    {
        (ProjectSession session, LinkedBuildsState links) = await OpenedAsync("a", "b");
        ProjectStructureDialog dialog = Page(links);
        TaskCompletionSource<bool> answer = new();
        dialog.ConfirmUnlink = _ => answer.Task;
        Button old = ButtonOf(dialog, "Unlink a");
        old.Focus();
        Press(dialog, Key.Enter);
        Assert.Null(await links.UnlinkAsync(Row(links, "a").Id).WaitAsync(Soon, Cancel));
        File.Delete(In("a", "pom.xml"));
        File.WriteAllText(In("a", "build.gradle"), string.Empty);
        Assert.Null(await session.Linked.LinkBuildAsync(In("a"), Cancel));
        (await NextAsync(In("a"))).Fail(new ProjectHostFailed("It broke."));
        await TagAsync(links, "a", "Import failed");
        Settle(dialog);
        answer.SetResult(true);
        await Wait.UntilAsync(() => Words(dialog).Contains("The build is not linked any more."));
        Assert.Equal((3, "Gradle"), (links.Builds.Count, Row(links, "a").Tool));
        Assert.NotSame(old, ButtonOf(dialog, "Unlink a"));
    }
}
