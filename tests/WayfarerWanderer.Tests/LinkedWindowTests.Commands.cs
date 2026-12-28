using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Shell.Navigation;
using WayfarerWanderer.App.Shell.State;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.Jvm;
using EditorActions = WayfarerWanderer.App.EditorActions;

namespace WayfarerWanderer.Tests;

/// <summary>The commands of linked builds, and Project Structure opened on one: each acts on the build that is meant and on no other, or says why it does nothing.</summary>
public sealed partial class LinkedWindowTests
{
    private static readonly string[] OfOneBuild = [EditorActions.ReloadLinkedBuild, EditorActions.CancelLinkedImport, EditorActions.TrustLinkedBuild, EditorActions.UnlinkBuild];

    private LinkedBuildRow RowNamed(string name) => Window.LinkedBuilds!.Builds.Single(item => item.Row.Name == name).Row;

    private Task TaggedAsync(string name, string tag) => Wait.UntilAsync(() => Window.LinkedBuilds!.Builds.Any(item => item.Row.Name == name && item.Row.Tag.StartsWith(tag, StringComparison.Ordinal)), $"{name} to be {tag}");

    /// <summary>Chooses an action in Find Action as a person does: its keys, its title, Enter.</summary>
    private void Find(string title) => LinkedKeys.Find(Window, title);

    /// <summary>Chooses a folder's row in the project tree and gives it the keys.</summary>
    private void OnRow(string folder)
    {
        Window.ToolDock.Show(ToolWindowIds.Explorer);
        string at = Tree.Root!.Path!;
        foreach (string part in folder == "." ? [] : Path.GetRelativePath(at, In(folder)).Split(Path.DirectorySeparatorChar))
        {
            ExplorerNode row = Tree.Rows.Single(row => row.Path is { } path && PathNames.Same(path, at));
            if (!row.IsExpanded) Tree.Expand(row);
            at = Path.Combine(at, part);
        }
        ExplorerNode chosen = Tree.Rows.Single(row => row.Path is { } path && PathNames.Same(path, at));
        Window.Explorer.RowList.SelectedItem = chosen;
        Window.UpdateLayout();
        Window.Explorer.RowList.ScrollIntoView(chosen);
        Window.UpdateLayout();
        Assert.True(Window.Explorer.RowList.ContainerFromItem(chosen)!.Focus());
    }

    private void ToEditor(string folder)
    {
        Window.OpenSource(Main(folder));
        Assert.True(Window.Editor.Focus());
    }

    private string[] FileMenu() => [.. Window.MainMenuNamed("File").Items.OfType<MenuItem>().Select(item => item.Tag as string).OfType<string>()];

    /// <summary>The menus list the four that need a link only while there is one; Find Action has them always, greyed with why.</summary>
    [AvaloniaFact]
    public Task TheMenusHaveTheCommandsOfLinksOnlyWhileThereIsOne() => ClosedAfterAsync(async () =>
    {
        // The File menu of the base (65b553f9, MainMenuPlaces and MainMenu's submenus) by its groups, and the two entries more.
        string[] before = [EditorActions.NewProject, EditorActions.OpenWorkspace, EditorActions.OpenSource, AppActions.CloneRepository, AppActions.CloseSolution, EditorActions.SaveSource, AppActions.SaveAll,
            AppActions.ShowSettings, EditorActions.ProjectStructure, EditorActions.LinkBuild, EditorActions.LinkedBuilds, AppActions.Exit];
        await OpenAsync(true);
        Build("server");
        Assert.Equal(before, FileMenu());
        foreach (string id in OfOneBuild.Append(EditorActions.ReloadLinkedBuilds)) Assert.Equal("No build is linked here", WhyNot(id));

        Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal?.Reason);
        await TaggedAsync("server", "Up to date");
        ToEditor("server");
        Assert.Equal([.. before[..^1], EditorActions.ReloadLinkedBuild, EditorActions.ReloadLinkedBuilds, EditorActions.CancelLinkedImport, EditorActions.TrustLinkedBuild, EditorActions.UnlinkBuild, AppActions.Exit], FileMenu());
        MenuItem[] items = [.. Window.MainMenuNamed("File").Items.OfType<MenuItem>()];
        Assert.Equal("Unlink 'server'…", items.Single(item => Equals(item.Tag, EditorActions.UnlinkBuild)).Header);
        Assert.False(items.Single(item => Equals(item.Tag, EditorActions.CancelLinkedImport)).IsEnabled);

        Assert.Null(await Window.LinkedBuilds!.UnlinkAsync(RowNamed("server").Id));
        await Wait.UntilAsync(() => !Window.LinkedBuilds!.HasLinks);
        Assert.Equal(before, FileMenu());
    });

    /// <summary>The build meant is the chosen row's of the tree while that has the keys, else the open file's, else the one the selected run configuration runs. From Find Action it alone is read.</summary>
    [AvaloniaFact]
    public Task ACommandIsOfTheRowThenTheFileThenTheRunConfiguration() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "desktop", "server");
        await MarkedAsync("server/core");
        await TaggedAsync("server", "Up to date");
        await TaggedAsync("desktop", "Up to date");
        (int Own, int Desktop, int Server) Reads() => (ReadsOf("."), ReadsOf("desktop"), ReadsOf("server"));
        (int own, int desktop, int server) = Reads();

        ToEditor("desktop");
        Assert.Equal(("Reload 'desktop'", "Unlink 'desktop'…"), (Title(EditorActions.ReloadLinkedBuild), Title(EditorActions.UnlinkBuild)));
        Find("Reload Linked Build");
        await Wait.UntilAsync(() => ReadsOf("desktop") == desktop + 1, "desktop to be read again");
        await TaggedAsync("desktop", "Up to date");
        Assert.Equal((own, desktop + 1, server), Reads());

        // The file of desktop is still in front.
        foreach (string row in new[] { "server", "server/core" })
        {
            OnRow(row);
            Assert.Equal("Reload 'server'", Title(EditorActions.ReloadLinkedBuild));
            Find("Reload Linked Build");
            server++;
            await Wait.UntilAsync(() => ReadsOf("server") == server, "server to be read again");
            await TaggedAsync("server", "Up to date");
            Assert.Equal((own, desktop + 1, server), Reads());
        }

        // A row of the opened folder's own build is no link, whatever file is in front.
        OnRow("core");
        Assert.Equal($"'{Path.GetFileName(root)}' is the opened folder's own build", WhyNot(EditorActions.ReloadLinkedBuild));
        ActionPopup greyed = Window.ShowFindAction("Reload Linked Build");
        greyed.Selected = Assert.Single(greyed.Rows, action => action.Id == EditorActions.ReloadLinkedBuild);
        greyed.Choose();
        Assert.Equal((own, desktop + 1, server), Reads());
        if (Window.SearchShown is not null) greyed.GiveUp();

        OnRow("core");
        Find("Reload All Linked Builds");
        await Wait.UntilAsync(() => ReadsOf("desktop") == desktop + 2 && ReadsOf("server") == server + 1, "both links to be read again");
        await TaggedAsync("server", "Up to date");
        await TaggedAsync("desktop", "Up to date");
        Assert.Equal((own, desktop + 2, server + 1), Reads());
    });

    /// <summary>With no file open and no row chosen it is the run configuration's build; where that is none's, no build is guessed.</summary>
    [AvaloniaFact]
    public Task WithNothingInFrontTheRunConfigurationSaysWhichBuild() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: false, "desktop", "server");
        await Wait.UntilAsync(() => Window.LinkedBuilds!.Builds.Any(item => item.Row.Used is not null), "a build to be the one used");
        string used = Window.LinkedBuilds!.Builds.Single(item => item.Row.Used is not null).Row.Name;
        Assert.Equal($"Reload '{used}'", Title(EditorActions.ReloadLinkedBuild));
        Assert.Null(WhyNot(EditorActions.ReloadLinkedBuild));

        models.As = (_, made) => made with { Modules = [.. made.Modules.Select(module => module with { MainClasses = [] })] };
        foreach (string link in new[] { "desktop", "server" }) Assert.Null(await Window.LinkedBuilds.ReloadAsync(RowNamed(link).Id));
        await Wait.UntilAsync(() => Window.LinkedBuilds!.Builds.All(item => item.Row.Used is null), "no build to be the one used");
        Assert.Equal("Which linked build is meant cannot be told: select it in the project tree, or open one of its files", WhyNot(EditorActions.ReloadLinkedBuild));
        Assert.Equal("Reload Linked Build", Title(EditorActions.ReloadLinkedBuild));
    });

    /// <summary>A file that two builds have is neither's: nothing is done until the build is chosen, though the file lies in the folder of one.</summary>
    [AvaloniaFact]
    public Task AFileOfTwoBuildsSaysThatNoBuildIsMeant() => ClosedAfterAsync(async () =>
    {
        models.As = (folder, made) => !PathNames.Same(folder, In("desktop")) ? made : made with
        {
            Modules = [.. made.Modules.Select(module => module with
            {
                SourceSets = [.. module.SourceSets.Select(set => set.IsTest ? set : set with { Roots = [.. set.Roots, set.Roots[0] with { Path = In("server", "core", "src", "main", "java") }] })],
            })],
        };
        await OpenAsync(own: true, "desktop", "server");
        await TaggedAsync("server", "Up to date");
        ToEditor("server");
        foreach (string id in OfOneBuild) Assert.Equal("Which build is meant cannot be told: Main.java (desktop), Main.java (server). Select the build's folder in the project tree", WhyNot(id));
        // Project Structure opens no build in its place: the page, on which one can be chosen, and why.
        TaskCompletionSource<(string, string?)> structure = new();
        Window.ShowStructure = dialog => { structure.TrySetResult((Path.GetFileName(dialog.Root), dialog.Page)); return Task.FromResult(false); };
        Find("Project Structure…");
        Assert.Equal((Path.GetFileName(root), ProjectStructureDialog.LinkedBuildsPage), await structure.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel));
        Assert.StartsWith("Which build is meant cannot be told: Main.java (desktop), Main.java (server).", Window.StatusText, StringComparison.Ordinal);
        OnRow("server");
        Assert.Null(WhyNot(EditorActions.UnlinkBuild));
        Assert.Equal("Unlink 'server'…", Title(EditorActions.UnlinkBuild));
    });

    /// <summary>What cannot be done says why, each cause in words of its own.</summary>
    [AvaloniaFact]
    public Task EachCauseIsSaidInWordsOfItsOwn() => ClosedAfterAsync(async () =>
    {
        shown = EditorApplication.CreateWindow(null);
        shown.Show();
        foreach (string id in OfOneBuild.Concat([EditorActions.LinkBuild, EditorActions.LinkedBuilds, EditorActions.ReloadLinkedBuilds])) Assert.Equal(Refusals.NoFolder, WhyNot(id));
        await CloseAsync();

        await OpenAsync(own: true, "desktop", "server");
        await TaggedAsync("server", "Up to date");
        await TaggedAsync("desktop", "Up to date");
        ToEditor("server");
        Assert.Null(WhyNot(EditorActions.LinkBuild));
        Assert.Null(WhyNot(EditorActions.LinkedBuilds));
        Assert.Null(WhyNot(EditorActions.ReloadLinkedBuild));
        Assert.Null(WhyNot(EditorActions.UnlinkBuild));
        Assert.Equal("'server' is not being imported", WhyNot(EditorActions.CancelLinkedImport));
        Assert.Equal("'server' is trusted already", WhyNot(EditorActions.TrustLinkedBuild));

        // One import is cancelled, and the other goes on.
        TaskCompletionSource go = new();
        models.Hold = folder => go.Task;
        Find("Reload All Linked Builds");
        await TaggedAsync("server", "Importing");
        await TaggedAsync("desktop", "Importing");
        Assert.Equal("'server' is being imported", WhyNot(EditorActions.ReloadLinkedBuild));
        Assert.Equal("Cancel Import of 'server'", Title(EditorActions.CancelLinkedImport));
        Find("Cancel Linked Build Import");
        await TaggedAsync("server", "Up to date");
        Assert.True(RowNamed("desktop").IsImporting);
        go.SetResult();
        await TaggedAsync("desktop", "Up to date");
        // The row says so as the model is accepted; the command ends once the model is kept too.
        await Wait.UntilAsync(() => WhyNot(EditorActions.ReloadLinkedBuilds) is null, "the reload of the links to end");

        ToEditor(".");
        foreach (string id in OfOneBuild) Assert.Equal($"'{Path.GetFileName(root)}' is the opened folder's own build", WhyNot(id));

        // The link's folder alone is trusted no more, and then the opened one is not.
        ToEditor("server");
        using (WorkspaceTrust.Ask(In("server")))
        {
            await TaggedAsync("server", "Not trusted");
            Assert.Equal("'server' is not trusted", WhyNot(EditorActions.ReloadLinkedBuild));
            Assert.Null(WhyNot(EditorActions.UnlinkBuild));
            Assert.Null(WhyNot(EditorActions.TrustLinkedBuild));
            Assert.Null(WhyNot(EditorActions.ReloadLinkedBuilds));
        }
        using (WorkspaceTrust.Ask(root))
        {
            await TaggedAsync("desktop", "Not trusted");
            foreach (string id in new[] { EditorActions.LinkBuild, EditorActions.ReloadLinkedBuild, EditorActions.ReloadLinkedBuilds, EditorActions.CancelLinkedImport, EditorActions.TrustLinkedBuild }) Assert.Equal(Refusals.Untrusted, WhyNot(id));
        }
    });

    /// <summary>Unlink asks by the build's name; only agreed to is it unlinked, and it alone. A second build is linked, and the page opened, from Find Action too.</summary>
    [AvaloniaFact]
    public Task UnlinkAsksAndLinkAndThePageAreFound() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "desktop", "server");
        await TaggedAsync("server", "Up to date");
        ToEditor("server");
        List<string> asked = [];
        bool agrees = false;
        Window.ConfirmUnlinkBuild = row => { asked.Add(row.Name); return Task.FromResult(agrees); };
        Find("Unlink Build…");
        await Wait.UntilAsync(() => asked.Count == 1, "the question");
        Assert.Equal(2, Session.Linked.Links.Count);
        agrees = true;
        Find("Unlink Build…");
        await Wait.UntilAsync(() => Session.Linked.Links.Count == 1, "server to be unlinked");
        Assert.Equal(["server", "server"], asked);
        Assert.Equal("desktop", Path.GetFileName(Session.Linked.Links.Single().Build!.Root));

        // Cancelled, nothing is linked.
        LinkCandidate? found = null;
        int askedLink = 0;
        Window.AskLinkBuild = (_, _) => { askedLink++; return Task.FromResult(found); };
        Find("Link Build…");
        await Wait.UntilAsync(() => askedLink == 1, "the folder to be asked for");
        Assert.Single(Session.Linked.Links);
        found = new("nothing-there", JvmBuildSystem.Gradle, "settings.gradle", null) { Root = In("nothing-there") };
        Find("Link Build…");
        await Wait.UntilAsync(() => askedLink == 2 && Window.StatusText?.Contains("nothing-there", StringComparison.Ordinal) == true, "why it is not linked", () => Window.StatusText ?? string.Empty);
        found = await Window.LinkedBuilds!.LookAsync(In("server"), Cancel);
        Find("Link Build…");
        await TaggedAsync("server", "Up to date");
        Assert.Equal(2, Session.Linked.Links.Count);

        TaskCompletionSource<string?> page = new();
        Window.ShowStructure = dialog => { page.TrySetResult(dialog.Page); return Task.FromResult(false); };
        Find("Linked Builds…");
        Assert.Equal(ProjectStructureDialog.LinkedBuildsPage, await page.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel));
    });

    /// <summary>The opened folder and its links in one Git repository, as the app starts: where nobody is asked, as in the other tests here, every folder is trusted whatever was refused.
    /// Trust Linked Build… asks first. Neither Leave Untrusted nor Escape changes anything, and Trust and Import trusts that link alone.</summary>
    [AvaloniaFact]
    public Task TrustLinkedBuildAsksFirst() => ClosedAfterAsync(async () =>
    {
        Directory.CreateDirectory(In(".git"));
        await OpenAsync(own: true, "desktop", "legacy", "server");
        await CloseAsync();
        // The model kept of it is an old one, so trusting it has it read.
        File.AppendAllText(In("desktop", "settings.gradle"), "\n");
        StateStore person = await StartAsync(new TrustState { Trusted = [root], Untrusted = [In("desktop"), In("legacy")] });
        try
        {
            await TaggedAsync("desktop", "Not trusted");
            await TaggedAsync("legacy", "Not trusted");
            ToEditor("desktop");
            Assert.Equal("Trust 'desktop'…", Title(EditorActions.TrustLinkedBuild));
            int desktop = ReadsOf("desktop"), legacy = ReadsOf("legacy");
            foreach (Key no in new[] { Key.Enter, Key.Escape })
            {
                Find("Trust Linked Build…");
                ConfirmDialog question = await LinkedKeys.DialogAsync<ConfirmDialog>(Window);
                Assert.Equal(("Trust 'desktop'?", "Leave Untrusted"), (question.Title, LinkedKeys.HasKeys(question)));
                Assert.False(WorkspaceTrust.Trusts(In("desktop")));
                LinkedKeys.Press(question, no);
                Assert.False(question.IsVisible);
                // The control: what is trusted is read again after that answer, and the two refused are not.
                int server = ReadsOf("server");
                ToEditor("desktop");
                // The build is up to date a moment before the command that read it is done, and until then it is refused.
                await Wait.UntilAsync(() => Window.LinkedBuilds!.WhyNotReloadLinks is null, "the reload before it to be done", () => $"{Window.LinkedBuilds!.WhyNotReloadLinks}");
                Find("Reload All Linked Builds");
                await Wait.UntilAsync(() => ReadsOf("server") == server + 1, "server to be read again", () => $"{server} reads, then {ReadsOf("server")}: {RowNamed("server").Tag}, {Window.StatusText}");
                await TaggedAsync("server", "Up to date");
                Assert.Equal(("Not trusted", "Not trusted", desktop, legacy), (RowNamed("desktop").Tag, RowNamed("legacy").Tag, ReadsOf("desktop"), ReadsOf("legacy")));
                Assert.Equal((false, false, true), (WorkspaceTrust.Trusts(In("desktop")), WorkspaceTrust.Trusts(In("legacy")), WorkspaceTrust.Trusts(In("server"))));
                Assert.Equal([In("desktop"), In("legacy")], person.Trust.Value.Untrusted);
            }

            ToEditor("desktop");
            Find("Trust Linked Build…");
            await LinkedKeys.AnswerAsync(Window, "Trust and Import");
            await TaggedAsync("desktop", "Up to date");
            Assert.Equal(("Not trusted", desktop + 1, legacy), (RowNamed("legacy").Tag, ReadsOf("desktop"), ReadsOf("legacy")));
            Assert.Equal((true, false), (WorkspaceTrust.Trusts(In("desktop")), WorkspaceTrust.Trusts(In("legacy"))));
            Assert.Equal([In("legacy")], person.Trust.Value.Untrusted);
            Assert.Equal([root], person.Trust.Value.Trusted);
        }
        finally
        {
            State.SetValue(null, null);
            person.Release();
        }
    });

    /// <summary>The toolbar's menu lists Current File and the saved Gradle runs, two of one name with their builds. A main class is no entry of it: Current File is the one of the file in front.</summary>
    [AvaloniaFact]
    public Task TheRunMenuTellsRunsOfOneNameApartAndCurrentFileFollowsTheFile() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "server");
        await TaggedAsync("server", "Up to date");
        MenuItem[] Rows()
        {
            Window.RunConfigWidget.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            MenuFlyoutPresenter menu = Window.GetVisualDescendants().OfType<MenuFlyoutPresenter>().Last(shown => shown.IsEffectivelyVisible);
            return [.. menu.Items.OfType<MenuItem>().SkipWhile(item => item.Header is not string said || !said.Contains("Current File", StringComparison.Ordinal)).TakeWhile(item => !Equals(item.Header, "New Gradle Configuration…"))];
        }
        string own = Path.GetFileName(root);
        ToEditor(".");
        Assert.EndsWith($"({own})", Toolbar, StringComparison.Ordinal);
        ToEditor("server");
        Assert.EndsWith("(server)", Toolbar, StringComparison.Ordinal);
        Assert.Equal(["✓ Current File"], Rows().Select(item => item.Header));
        LinkedKeys.Press(Window, Key.Escape);

        Session.GradleRuns.Save(new(Guid.NewGuid(), "start", "run", []));
        Session.GradleRuns.Save(new(Guid.NewGuid(), "start", "run", []) { Owner = Owner("server") });
        Session.GradleRuns.Save(new(Guid.NewGuid(), "alone", "run", []) { Owner = Owner("server") });
        Session.GradleRuns.Select(null);
        MenuItem[] rows = Rows();
        Assert.Equal(["✓ Current File", "alone", $"start ({own})", "start (server)"], rows.Select(item => item.Header));
        rows[3].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("start (server)", Toolbar);
        LinkedKeys.Press(Window, Key.Escape);
    });

    /// <summary>A linked module's row has Reload, Unlink… and Project Structure… in its menu, of its build; a module's of the opened folder has what it had.</summary>
    [AvaloniaFact]
    public Task TheMenuOfALinkedModulesRowHasItsCommands() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "server");
        await MarkedAsync("server/core");
        await MarkedAsync("core");
        await TaggedAsync("server", "Up to date");
        (string? Id, object? Header)[] MenuOn(string folder)
        {
            OnRow(folder);
            Assert.True(Window.Explorer.OpenMenuOn(Window.Explorer.Selected!));
            (string?, object?)[] items = [.. Window.Explorer.OpenMenu!.Items.OfType<MenuItem>().TakeWhile(item => !Equals(item.Header, "Add")).Select(item => (item.Tag as string, item.Header))];
            Window.Explorer.OpenMenu.Close();
            return items;
        }
        Assert.Equal([(AppActions.BuildSelected, "Build Module"), (AppActions.OpenModuleSettings, "Open Module Settings")], MenuOn("core"));
        Assert.Equal([(AppActions.BuildSelected, "Build Module"), (AppActions.OpenModuleSettings, "Open Module Settings"), (EditorActions.ProjectStructure, "Project Structure…"),
            (EditorActions.ReloadLinkedBuild, "Reload 'server'"), (EditorActions.UnlinkBuild, "Unlink 'server'…")], MenuOn("server/core"));
    });

    /// <summary>Project Structure is of the build of the row or of the file in front, and of the one chosen on the Linked Builds page.</summary>
    [AvaloniaFact]
    public Task ProjectStructureOpensOnTheBuildInFront() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "desktop", "server");
        await MarkedAsync("server/core");
        await TaggedAsync("server", "Up to date");
        await TaggedAsync("desktop", "Up to date");
        (int Own, int Desktop, int Server) before = (ReadsOf("."), ReadsOf("desktop"), ReadsOf("server"));
        List<(string Root, string? Page)> opened = [];
        Window.ShowStructure = dialog => { opened.Add((Path.GetFileName(dialog.Root), dialog.Page)); return Task.FromResult(false); };
        async Task OpensAsync(string name)
        {
            opened.Clear();
            Find("Project Structure…");
            await Wait.UntilAsync(() => opened.Count > 0, "Project Structure to open");
            Assert.Equal([(name, ProjectStructureDialog.ProjectPage)], opened);
        }
        string own = Path.GetFileName(root);
        ToEditor(".");
        await OpensAsync(own);
        ToEditor("server");
        await OpensAsync("server");
        OnRow("desktop/core");
        await OpensAsync("desktop");
        OnRow("core");
        await OpensAsync(own);

        // From the page, by the row's own menu.
        opened.Clear();
        Window.ShowStructure = dialog =>
        {
            opened.Add((Path.GetFileName(dialog.Root), dialog.Page));
            if (opened.Count > 1) return Task.FromResult(false);
            Task<bool> closed = dialog.ShowDialog<bool>(Window);
            dialog.UpdateLayout();
            Grid item = dialog.GetVisualDescendants().OfType<Grid>().Single(grid => grid.DataContext is LinkedBuildItem { Row.Name: "server" } && grid.ContextMenu is not null);
            item.ContextMenu!.Open(item);
            MenuItem entry = Assert.Single(item.ContextMenu.Items.OfType<MenuItem>());
            Assert.Equal(("Project Structure…", true), (entry.Header, entry.IsEnabled));
            entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            return closed;
        };
        await Window.ShowProjectStructureAsync(ProjectStructureDialog.LinkedBuildsPage);
        Assert.Equal([(own, ProjectStructureDialog.LinkedBuildsPage), ("server", ProjectStructureDialog.ProjectPage)], opened);
        Assert.Equal(before, (ReadsOf("."), ReadsOf("desktop"), ReadsOf("server")));

        // One that has no model has no structure to show: the page says how it stands.
        using (WorkspaceTrust.Ask(In("server")))
        {
            await TaggedAsync("server", "Not trusted");
            opened.Clear();
            Window.ShowStructure = dialog => { opened.Add((Path.GetFileName(dialog.Root), dialog.Page)); return Task.FromResult(false); };
            ToEditor("server");
            Find("Project Structure…");
            await Wait.UntilAsync(() => opened.Count > 0, "Project Structure to open");
            Assert.Equal([(own, ProjectStructureDialog.LinkedBuildsPage)], opened);
        }
    });

    /// <summary>A JDK renamed or removed has the builds that use it read again, and no other, whichever build Project Structure was opened on. With no link the folder is read again once, used or not.</summary>
    [AvaloniaTheory]
    [InlineData(true, ".", "server")]
    [InlineData(true, "server", "server")]
    [InlineData(true, "desktop", "server")]
    [InlineData(true, "server", ".")]
    [InlineData(false, ".", "server")]
    public Task AJdkRenamedOrRemovedHasTheBuildsThatUseItReadAgain(bool isLinked, string openedOn, string usedBy) => ClosedAfterAsync(async () =>
    {
        JdkEnvironment environment = JdkEnvironment.Current;
        try
        {
            JdkRegistry jdks = new(Path.Combine(state, "jdks.json"), () => [], state);
            JdkEnvironment.Current = new(jdks, new ProjectJdkChoices(null));
            string[] folders = [".", "desktop", "server"];
            foreach (string folder in folders)
            {
                string home = In(folder, "jdk");
                Directory.CreateDirectory(Path.Combine(home, "bin"));
                File.WriteAllText(Path.Combine(home, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), string.Empty);
                File.WriteAllText(Path.Combine(home, "release"), "JAVA_VERSION=\"24.0.1\"\nIMPLEMENTOR=\"Test\"\n");
                jdks.Add(home, "jdk of " + folder);
            }
            models.OwnJdks = true;
            if (isLinked) await OpenAsync(own: true, "desktop", "server");
            else await OpenAsync(own: true);
            if (isLinked) foreach (string link in folders[1..]) await TaggedAsync(link, "Up to date");
            int Reads(string folder) => models.Reads.GetValueOrDefault(PathNames.Canonical(In(folder)));
            int[] reads = [.. folders.Select(Reads)];
            SelectedBuild? of = openedOn == "." ? null : Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In(openedOn)));
            string name = "jdk of " + usedBy;
            foreach (bool removes in new[] { false, true })
            {
                Window.ShowStructure = dialog =>
                {
                    if (removes) dialog.RemoveJdk("renamed", false);
                    else dialog.RenameJdk(name, "renamed");
                    return Task.FromResult(dialog.Changed);
                };
                await Window.ShowProjectStructureAsync(ProjectStructureDialog.JdksPage, of: of);
                reads[isLinked ? Array.IndexOf(folders, usedBy) : 0]++;
                Assert.Equal(reads, folders.Select(Reads));
            }
        }
        finally
        {
            JdkEnvironment.Current = environment;
        }
    });
}
