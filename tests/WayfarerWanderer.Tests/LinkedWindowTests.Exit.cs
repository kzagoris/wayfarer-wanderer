using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What a person does with linked builds from beginning to end, in the window, with the dialogs it opens. On real builds in <see cref="LinkedBuildsWindowTests"/>.</summary>
public sealed partial class LinkedWindowTests
{
    /// <summary>Link, reload, cancel and unlink without a pointer, from Find Action to the result. The import cancelled is one build's: the other's ends current.</summary>
    [AvaloniaFact]
    public Task KeysAloneLinkReloadCancelAndUnlink() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "desktop");
        await TaggedAsync("desktop", "Up to date");
        Build("server");
        await LinkedKeys.LinkAsync(Window, "server", "Gradle build: server/settings.gradle");
        await TaggedAsync("server", "Up to date");
        Assert.Equal(["desktop", "server"], Session.Linked.Links.Select(link => Path.GetFileName(link.Build!.Root)));

        ToEditor("server");
        int server = ReadsOf("server"), desktop = ReadsOf("desktop"), own = ReadsOf(".");
        Find("Reload Linked Build");
        await Wait.UntilAsync(() => ReadsOf("server") == server + 1, "server to be read again");
        await TaggedAsync("server", "Up to date");
        Assert.Equal((own, desktop), (ReadsOf("."), ReadsOf("desktop")));

        TaskCompletionSource let = new(TaskCreationOptions.RunContinuationsAsynchronously);
        models.Hold = _ => let.Task;
        Find("Reload All Linked Builds");
        await TaggedAsync("server", "Importing");
        await TaggedAsync("desktop", "Importing");
        ToEditor("server");
        Find("Cancel Linked Build Import");
        await TaggedAsync("server", "Up to date");
        Assert.True(RowNamed("desktop").IsImporting);
        let.SetResult();
        await TaggedAsync("desktop", "Up to date");
        Assert.Equal(desktop + 1, ReadsOf("desktop"));

        Dictionary<string, string> before = LinkedKeys.Files(In("server"));
        ToEditor("server");
        Find("Unlink Build…");
        await LinkedKeys.SafelyAsync(Window, "Cancel");
        Assert.Equal(2, Session.Linked.Links.Count);
        ToEditor("server");
        Find("Unlink Build…");
        await LinkedKeys.AnswerAsync(Window, "Unlink");
        await Wait.UntilAsync(() => Window.LinkedBuilds!.Builds.All(item => item.Row.Name != "server"), "server to be unlinked");
        Assert.Equal("desktop", Path.GetFileName(Assert.Single(Session.Linked.Links).Build!.Root));
        Assert.Equal(before, LinkedKeys.Files(In("server")));
    });

    /// <summary>Has nothing trusted, where this class trusts everything and a folder declined would be trusted all the same. <c>everything</c> puts back what was there.</summary>
    private static void TrustNothing() => typeof(WorkspaceTrust).GetField("folders", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, TrustedFolders.None);

    private static readonly PropertyInfo State = typeof(EditorApplication).GetProperty(nameof(EditorApplication.State))!;

    /// <summary>The window as the app starts: nothing is trusted but what was kept.</summary>
    private async Task<StateStore> StartAsync(TrustState? answers = null)
    {
        StateStore store = StateStore.Open(Path.Combine(state, "person"));
        if (answers is not null) store.Trust.Set(answers);
        TrustNothing();
        EditorWindow.TrustKept(store);
        State.SetValue(null, store);
        await ShowAsync();
        await TaggedAsync("server", "Up to date");
        return store;
    }

    /// <summary>The opened folder and its links in one Git repository. A refused link is refused alone, now and after a restart, and trusted again alone. An answer taken back while the links
    /// were read is not put in force; one that stands is.</summary>
    [AvaloniaFact]
    public Task InOneRepositoryEachRefusalIsOfItsLinkAlone() => ClosedAfterAsync(async () =>
    {
        Directory.CreateDirectory(In(".git"));
        await OpenAsync(own: true, "legacy", "other", "server");
        await CloseKeptAsync();
        async Task StandAsync(string legacy)
        {
            await TaggedAsync("legacy", legacy);
            await TaggedAsync("other", "Not trusted");
            Assert.Equal(("Up to date", true, true), (RowNamed("server").Tag, Session.IsTrusted, Session.Snapshot is not null));
        }
        StateStore person = StateStore.Open(Path.Combine(state, "unused"));
        async Task RestartAsync(TrustState? answers = null)
        {
            await CloseKeptAsync();
            State.SetValue(null, null);
            person.Release();
            person = await StartAsync(answers);
        }
        try
        {
            await RestartAsync(new TrustState { Trusted = [root], Untrusted = [In("legacy"), In("other")] });
            await StandAsync("Not trusted");
            await RestartAsync();
            await StandAsync("Not trusted");
            TrustState answers = person.Trust.Value;
            Window.ApplyTrust(answers, answers.With(In("legacy")));
            await StandAsync("Up to date");
            await RestartAsync();
            await StandAsync("Up to date");

            answers = person.Trust.Value;
            person.Trust.Set(answers.Declined(In("server")));
            Window.HoldingLinks = () =>
            {
                person.Trust.Set(answers);
                return Task.CompletedTask;
            };
            await Window.HoldDeclinedLinksAsync(Session);
            Assert.True(WorkspaceTrust.Trusts(In("server")));
            Window.HoldingLinks = null;
            person.Trust.Set(answers.Declined(In("server")));
            await Window.HoldDeclinedLinksAsync(Session);
            Assert.Equal((false, true), (WorkspaceTrust.Trusts(In("server")), WorkspaceTrust.Trusts(root)));
        }
        finally
        {
            State.SetValue(null, null);
            person.Release();
        }
    });

    /// <summary>The strip's Manage… opens the page in the window. One link of three is trusted there, by the keys: it alone is imported, now and after a restart, and one still declined is
    /// read at neither time.</summary>
    [AvaloniaFact]
    public Task TrustGivenToOneLinkAloneLastsOverARestart() => ClosedAfterAsync(async () =>
    {
        string[] links = ["desktop", "legacy", "server"];
        await OpenAsync(own: false, links);
        await CloseKeptAsync();
        // The model kept of it is an old one, so trusting it has it read.
        File.AppendAllText(In("desktop", "settings.gradle"), "\n");
        Build("other");

        StateStore person = await StartAsync(new TrustState { Trusted = [root], Untrusted = [In("desktop"), In("legacy"), In("other")] });
        try
        {
            await TaggedAsync("desktop", "Not trusted");
            await TaggedAsync("legacy", "Not trusted");
            int[] reads = [.. links.Select(ReadsOf)];
            // One the person said no to before is not trusted by being linked.
            await Window.LinkedBuilds!.LinkAsync(new("other", JvmBuildSystem.Gradle, "settings.gradle", null) { Root = In("other") });
            Assert.False(WorkspaceTrust.Trusts(In("other")));
            Find("Reload All Linked Builds");
            await Wait.UntilAsync(() => ReadsOf("server") == reads[2] + 1, "the trusted one to be read again");
            await TaggedAsync("server", "Up to date");
            Assert.Equal(reads[..2], links[..2].Select(ReadsOf));
            Assert.False(models.Reads.ContainsKey(PathNames.Canonical(In("other"))));

            Window.ToolDock.Show(ToolWindowIds.Build);
            Window.UpdateLayout();
            Assert.True(LinkedKeys.ButtonOf(Window.BuildTool, "Manage linked builds").Focus());
            LinkedKeys.Press(Window, Key.Enter);
            ProjectStructureDialog page = await LinkedKeys.DialogAsync<ProjectStructureDialog>(Window);
            Assert.Equal(ProjectStructureDialog.LinkedBuildsPage, page.Page);
            LinkedKeys.TabTo(page, "Trust desktop");
            await LinkedKeys.SafelyAsync(page, "Leave Untrusted");
            Assert.False(WorkspaceTrust.Trusts(In("desktop")));
            LinkedKeys.TabTo(page, "Trust desktop");
            await LinkedKeys.AnswerAsync(page, "Trust and Import");
            await TaggedAsync("desktop", "Up to date");
            Assert.Equal((reads[0] + 1, reads[1]), (ReadsOf("desktop"), ReadsOf("legacy")));
            Assert.Equal((true, false), (WorkspaceTrust.Trusts(In("desktop")), WorkspaceTrust.Trusts(In("legacy"))));
            LinkedKeys.TabTo(page, "Close");
            await CloseKeptAsync();
            State.SetValue(null, null);
            person.Release();

            person = await StartAsync();
            await TaggedAsync("desktop", "Up to date");
            await TaggedAsync("legacy", "Not trusted");
            Find("Reload All Linked Builds");
            await Wait.UntilAsync(() => ReadsOf("desktop") == reads[0] + 2, "desktop to be read again");
            Assert.Equal(reads[1], ReadsOf("legacy"));

            // Taken back in Settings, as its page has it put in force: at once, and that link's alone.
            await TaggedAsync("desktop", "Up to date");
            TrustState answers = person.Trust.Value;
            Window.ApplyTrust(answers, answers.Declined(In("desktop")));
            await TaggedAsync("desktop", "Not trusted");
            Assert.Equal("Up to date", RowNamed("server").Tag);
            // The answer forgotten there, it is trusted with the folder around it again.
            answers = person.Trust.Value;
            Window.ApplyTrust(answers, answers.Forgotten(In("desktop")));
            await TaggedAsync("desktop", "Up to date");
            Assert.Equal("Not trusted", RowNamed("legacy").Tag);
        }
        finally
        {
            State.SetValue(null, null);
            person.Release();
        }
    });

    /// <summary>The notice's own question, by its keys, and Open File.</summary>
    [AvaloniaFact]
    public Task TheNoticeOfADamagedFileOpensItAndAsksBeforeItIsSetAside() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "server");
        Window.OpenSource(Main("."));
        Session.GradleRuns.Save(new GradleRunConfiguration(Guid.NewGuid(), "Kept", "where", []) { Owner = Owner("server") });
        string file = Assert.Single(Directory.GetFiles(state, "gradle-runs.json", SearchOption.AllDirectories));
        File.WriteAllText(file, "{ one");
        Session.GradleRuns.Reload();
        Window.UpdateToolbar();
        Window.UpdateLayout();
        Assert.True(Window.OpenGradleRunsButton.Focus());
        LinkedKeys.Press(Window, Key.Space);
        await Wait.UntilAsync(() => Window.SourcePath is { } path && PathNames.Same(path, file), "the file to be opened", () => Window.SourcePath ?? "none");

        Assert.True(Window.SetGradleRunsAsideButton.Focus());
        LinkedKeys.Press(Window, Key.Space);
        await LinkedKeys.SafelyAsync(Window, "Cancel");
        Assert.Equal((true, false, true), (File.Exists(file), File.Exists(file + ".bad"), Window.GradleRunsNotice.IsVisible));
        Assert.True(Window.SetGradleRunsAsideButton.Focus());
        LinkedKeys.Press(Window, Key.Space);
        await LinkedKeys.AnswerAsync(Window, "Set Aside");
        await Wait.UntilAsync(() => !Window.GradleRunsNotice.IsVisible, "the notice to go");
        Assert.Equal((false, "{ one"), (File.Exists(file), File.ReadAllText(file + ".bad")));
    });

    /// <summary>A link that loses its trust as its JDK is chosen is given none and not read. Trusted again, the same choice is its.</summary>
    [AvaloniaFact]
    public Task ALinkThatLosesItsTrustAsItsJdkIsChosenIsGivenNone() => WithJdksAsync(async picked =>
    {
        TrustNothing();
        WorkspaceTrust.Trust(root);
        string[] links = ["desktop", "server"];
        lacking.Add(In("server"));
        await OpenAsync(own: false, links);
        await TaggedAsync("desktop", "Up to date");
        await TaggedAsync("server", "Up to date");
        await BannerAsync("The linked build server needs JDK 99 (any vendor). No installed JDK matches.");
        int[] reads = ReadsOfAll(links);
        Window.PickJdk = _ =>
        {
            WorkspaceTrust.Decline(In("server"));
            return Task.FromResult<Jdk?>(picked);
        };
        await Window.ChooseJdkAsync();
        Assert.Equal("'server' cannot be read now, so no JDK was set for it", Window.StatusText);
        await TaggedAsync("server", "Not trusted");
        Assert.Equal(reads, ReadsOfAll(links));
        Assert.Equal([None, None], ChosenFor(links));

        // Its kept model has the JDK, which is the importer's here to say: read again it lacks it.
        File.AppendAllText(In("server", "settings.gradle"), "\n");
        WorkspaceTrust.TrustAlone(In("server"));
        await TaggedAsync("server", "Up to date");
        await BannerAsync("The linked build server needs JDK 99 (any vendor). No installed JDK matches.");
        Window.PickJdk = _ => Task.FromResult<Jdk?>(picked);
        await Window.ChooseJdkAsync();
        Assert.Equal([None, "picked"], ChosenFor(links));
    });

    /// <summary>A file that cannot be shown is not opened, and it is said why; the notice stays with its other ways out.</summary>
    [AvaloniaFact]
    public Task OpenFileSaysWhyADamagedFileCannotBeShown() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "server");
        Window.OpenSource(Main("."));
        Session.GradleRuns.Save(new(Guid.NewGuid(), "Kept", "where", []));
        string file = Assert.Single(Directory.GetFiles(state, "gradle-runs.json", SearchOption.AllDirectories));
        File.WriteAllBytes(file, [(byte)'{', 0, 1, 0, 2]);
        Session.GradleRuns.Reload();
        Window.UpdateToolbar();
        foreach (string why in new[] { "Cannot open binary file", "Could not find file" })
        {
            Window.OpenGradleRunsButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.StartsWith("gradle-runs.json could not be opened: " + why, Window.StatusText, StringComparison.Ordinal);
            Assert.True(PathNames.Same(Window.SourcePath!, Main(".")));
            Assert.True(Window.GradleRunsNotice.IsVisible && Window.ReadGradleRunsButton.IsEffectivelyEnabled && Window.SetGradleRunsAsideButton.IsEffectivelyEnabled);
            File.Delete(file);
        }
    });

    /// <summary>With no link the folder is read once as it opens, as at 65b553f9, whatever is looked at of linked builds; nothing of them is written or shown in the Build window.</summary>
    [AvaloniaFact]
    public Task WithNoLinkLookingAtThePageReadsNothingAgain() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true);
        await Wait.UntilAsync(() => Session.Snapshot is not null, "the folder to be read");
        bool HasStrip() => Window.BuildTool.GetVisualDescendants().OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Manage linked builds");
        Window.ToolDock.Show(ToolWindowIds.Build);
        Window.UpdateLayout();
        Assert.False(HasStrip());
        Find("Linked Builds…");
        ProjectStructureDialog page = await LinkedKeys.DialogAsync<ProjectStructureDialog>(Window);
        Assert.Equal(ProjectStructureDialog.LinkedBuildsPage, page.Page);
        LinkedKeys.TabTo(page, "Close");
        Assert.False(page.IsVisible);
        Find("Link Build…");
        LinkBuildDialog dialog = await LinkedKeys.DialogAsync<LinkBuildDialog>(Window);
        LinkedKeys.Press(dialog, Key.Escape);
        Assert.False(dialog.IsVisible);
        Assert.Equal(1, ReadsOf("."));
        Assert.Empty(Directory.GetFiles(state, LinkedBuildRegistry.FileName, SearchOption.AllDirectories));

        // The control: with a link each of these is there.
        Build("server");
        await LinkedKeys.LinkAsync(Window, "server", "Gradle build: server/settings.gradle");
        await TaggedAsync("server", "Up to date");
        Window.UpdateLayout();
        Assert.True(HasStrip());
        Assert.Single(Directory.GetFiles(state, LinkedBuildRegistry.FileName, SearchOption.AllDirectories));
        Assert.Equal((1, 1), (ReadsOf("."), ReadsOf("server")));
    });
}
