using System.Text.Json;
using Avalonia.Headless.XUnit;
using ModelContextProtocol.Client;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Mcp;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The project tree and the edits of build files where builds are linked: each of the build that has the folder or the module.</summary>
public sealed partial class LinkedWindowTests
{
    private const string PlainGradle = "plugins { id 'java' }\n\ndependencies {\n}\n", PlainIml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<module type=\"JAVA_MODULE\" version=\"4\">\n  <component name=\"NewModuleRootManager\">\n    <content url=\"file://$MODULE_DIR$\" />\n    <orderEntry type=\"inheritedJdk\" />\n    <orderEntry type=\"sourceFolder\" forTests=\"false\" />\n  </component>\n</module>\n";

    private ExplorerTree Tree => Window.Explorer.Tree;

    private Task MarkedAsync(string folder, bool isModule = true) => Wait.UntilAsync(() => Tree.ModuleAt(Path.GetFullPath(In(folder))) is not null == isModule, $"{folder} to be marked: {isModule}", () => string.Join('\n', Tree.Marks.Folders.Keys));

    private int ReadsOf(string folder) => models.Reads[PathNames.Canonical(In(folder))];

    private string Gradle(string folder) => In(folder, "core", "build.gradle");

    private string Iml(string folder) => In(folder, "core", "core.iml");

    /// <summary>Two builds of IntelliJ's beside a Gradle build in the opened folder, each with a module core.</summary>
    private async Task OpenIdeaAsync()
    {
        foreach (string folder in new[] { "desktop", "server" })
        {
            Directory.CreateDirectory(In(folder, "core", "src"));
            File.WriteAllText(In(folder, folder + ".iml"), PlainIml);
            File.WriteAllText(Iml(folder), PlainIml);
        }
        Build(".");
        await ShowAsync();
        foreach (string folder in new[] { "desktop", "server" })
        {
            Assert.Null((await Session.Linked.LinkAsync(In(folder), null, Cancel)).Refusal?.Reason);
            await ReadAsync(folder);
        }
        Assert.Equal([JvmBuildSystem.Gradle, JvmBuildSystem.Idea, JvmBuildSystem.Idea], Session.Linked.Builds.Select(build => build.Snapshot.BuildSystem));
    }

    /// <summary>The row of a folder chosen in the tree, and an action taken on it.</summary>
    private string? TakeOnRow(string folder, string action)
    {
        string at = Tree.Root!.Path!;
        foreach (string part in Path.GetRelativePath(at, In(folder)).Split(Path.DirectorySeparatorChar))
        {
            ExplorerNode row = Tree.Rows.Single(row => row.Path is { } path && PathNames.Same(path, at));
            if (!row.IsExpanded) Tree.Expand(row);
            at = Path.Combine(at, part);
        }
        Window.Explorer.RowList.SelectedItem = Tree.Rows.Single(row => row.Path is { } path && PathNames.Same(path, at));
        return Window.Actions.Registry.Run(action, Window.Actions.Registry.Context().In(Window.ToolDock[ToolWindowIds.Explorer]));
    }

    /// <summary>Each build marks its own folders; a build read again or unlinked changes its marks and no other's.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task TheTreeMarksWhatEachBuildHas(bool own) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own, "desktop", "server");
        foreach (string folder in new[] { "desktop", "server" })
        {
            await MarkedAsync(folder + "/core");
            Assert.Equal(Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In(folder))).Snapshot.Modules[0].Key, Tree.ModuleAt(In(folder, "core")));
            Assert.Equal((JvmFolder.SourceRoot, "sources"), (Tree.Marks.Folders[In(folder, "core", "src", "main", "java")].Kind, Tree.Marks.Folders[In(folder, "core", "src", "main", "java")].Detail));
            Assert.Equal("tests", Tree.Marks.Folders[In(folder, "core", "src", "test", "java")].Detail);
            Assert.True(Tree.IsOutput(In(folder, "core", "build", "classes")));
            Assert.False(Tree.IsOutput(In(folder, "core", "src")));
        }
        Assert.Equal(own, Tree.ModuleAt(In("core")) is not null);

        models.More = In("server");
        await Session.Linked.ReloadAsync(Owner("server"), Cancel);
        await MarkedAsync("server/more");
        Assert.Null(Tree.ModuleAt(In("desktop", "more")));

        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In("server"))), Cancel));
        await MarkedAsync("server/core", isModule: false);
        Assert.DoesNotContain(Tree.Marks.Folders.Keys, marked => PathNames.Within(marked, In("server")));
        Assert.False(Tree.IsOutput(In("server", "core", "build")));
        Assert.NotNull(Tree.ModuleAt(In("desktop", "core")));
        Assert.Equal(own, Tree.ModuleAt(In("core")) is not null);
    });

    /// <summary>A module's row builds and shows the module of its own build.</summary>
    [AvaloniaFact]
    public Task AModulesRowIsOfItsOwnBuild() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "desktop", "server");
        await MarkedAsync("server/core");
        Assert.Null(TakeOnRow("server/core", AppActions.BuildSelected));
        await RanAsync("server", 1);
        Assert.StartsWith(":core:classes", Ran("server")[0], StringComparison.Ordinal);
        Assert.Equal((0, 0), (Ran(".").Length, Ran("desktop").Length));

        (int Own, int Desktop, int Server) before = (ReadsOf("."), ReadsOf("desktop"), ReadsOf("server"));
        TaskCompletionSource<ProjectStructureDialog> asked = new();
        Window.ShowStructure = dialog => { asked.TrySetResult(dialog); return Task.FromResult(true); };
        Assert.Null(TakeOnRow("server/core", AppActions.OpenModuleSettings));
        ProjectStructureDialog shownOf = await asked.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        Assert.Equal((ProjectStructureDialog.ModulesPage, "core"), (shownOf.Page, shownOf.SelectedModule));
        await Wait.UntilAsync(() => ReadsOf("server") == before.Server + 1, "server to be read again");
        Assert.Equal((before.Own, before.Desktop), (ReadsOf("."), ReadsOf("desktop")));
    });

    /// <summary>Something happens between what is to be written and the write: nothing is written then, of any build. With nothing happening it is.</summary>
    [AvaloniaTheory]
    [InlineData("nothing", null)]
    [InlineData("file", "changed on disk")]
    [InlineData("reload", "read again meanwhile")]
    [InlineData("stale", "last import of the linked build server failed")]
    [InlineData("link", "server")]
    [InlineData("trust", "trust")]
    [InlineData("folder", "leads elsewhere now")]
    [InlineData("module", "outside the folder of the linked build server")]
    [InlineData("retained", "earlier import")]
    [InlineData("retargeted", "leads elsewhere now")]
    public Task ABuildFileIsLookedAtAgainJustBeforeItIsWritten(string happens, string? words) => ClosedAfterAsync(async () =>
    {
        string outside = PathNames.Canonical(TestFolders.Create("linked-window-outside-"));
        string? joined = null;
        IDisposable? asking = null;
        try
        {
            await OpenAsync(true, "desktop", "server");
            foreach (string folder in new[] { ".", "desktop", "server" }) File.WriteAllText(Gradle(folder), PlainGradle);
            await using McpClient agent = await AgentAsync();
            (int Own, int Desktop, int Server) before = (ReadsOf("."), ReadsOf("desktop"), ReadsOf("server"));
            string expected = PlainGradle, written = Gradle("server");
            bool looked = false;
            Window.BuildFileEditing = async () =>
            {
                looked = true;
                switch (happens)
                {
                    case "file":
                        File.WriteAllText(Gradle("server"), expected = PlainGradle + "// another's\n");
                        break;
                    case "reload":
                        models.Edit(In("server"));
                        await Session.Linked.ReloadAsync(Owner("server"), Cancel);
                        break;
                    case "stale":
                        models.Failing = In("server");
                        await Session.Linked.ReloadAsync(Owner("server"), Cancel);
                        break;
                    case "link":
                        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In("server"))), Cancel));
                        break;
                    case "trust":
                        asking = WorkspaceTrust.Ask(In("server"));
                        break;
                    case "folder":
                        Directory.Move(In("server"), Path.Combine(outside, "server"));
                        ModelWindow.LinkFolder(joined = In("server"), Path.Combine(outside, "server"));
                        written = Path.Combine(outside, "server", "core", "build.gradle");
                        break;
                    case "retained":
                        models.As = (_, made) => made with { Modules = [.. made.Modules.Select(module => module with { SourceSets = [], Problem = "It is wrong." })] };
                        await Session.Linked.ReloadAsync(Owner("server"), Cancel);
                        break;
                    case "retargeted":
                        // Another module of the same build is where the file's folder leads now: it is in the build's folder, and reads alike.
                        Directory.Move(In("server", "core"), In("server", "kept"));
                        Directory.CreateDirectory(In("server", "other"));
                        File.Copy(In("server", "kept", "build.gradle"), In("server", "other", "build.gradle"));
                        ModelWindow.LinkFolder(joined = In("server", "core"), In("server", "other"));
                        written = In("server", "other", "build.gradle");
                        break;
                    case "module":
                        Directory.Move(In("server", "core"), Path.Combine(outside, "core"));
                        ModelWindow.LinkFolder(joined = In("server", "core"), In("desktop", "core"));
                        written = Path.Combine(outside, "core", "build.gradle");
                        break;
                }
            };
            (string, object?)[] asked = [("coordinates", "org.example:lib:1.0"), ("module", "core (server)")];
            if (words is null)
            {
                await ToldAsync(agent, McpTools.LibraryAdd, asked);
                Assert.Contains("org.example:lib:1.0", File.ReadAllText(written), StringComparison.Ordinal);
                Assert.Equal((before.Own, before.Desktop, before.Server + 1), (ReadsOf("."), ReadsOf("desktop"), ReadsOf("server")));
            }
            else
            {
                Assert.Contains(words, await RefusedAsync(agent, McpTools.LibraryAdd, asked), StringComparison.OrdinalIgnoreCase);
                Assert.Equal(expected, File.ReadAllText(written));
            }
            Assert.True(looked);
            Assert.Equal((PlainGradle, PlainGradle), (File.ReadAllText(Gradle(".")), File.ReadAllText(Gradle("desktop"))));
        }
        finally
        {
            await CloseAsync();
            asking?.Dispose();
            if (joined is not null && Directory.Exists(joined)) Directory.Delete(joined);
            TestFolders.Delete(outside);
        }
    });

    /// <summary>Beside links the opened folder's own build file is not written over either, once another program changed it.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TheOwnBuildFileIsNotWrittenOverBesideLinks(bool isChanged) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true, "server");
        foreach (string folder in new[] { ".", "server" }) File.WriteAllText(Gradle(folder), PlainGradle);
        await using McpClient agent = await AgentAsync();
        int own = ReadsOf("."), server = ReadsOf("server");
        string expected = PlainGradle + "// another's\n", module = $"core ({Path.GetFileName(root)})";
        Window.BuildFileEditing = () =>
        {
            if (isChanged) File.WriteAllText(Gradle("."), expected);
            return Task.CompletedTask;
        };
        (string, object?)[] asked = [("coordinates", "org.example:lib:1.0"), ("module", module)];
        if (isChanged)
        {
            Assert.Contains("changed on disk", await RefusedAsync(agent, McpTools.LibraryAdd, asked), StringComparison.Ordinal);
            Assert.Equal(expected, File.ReadAllText(Gradle(".")));
        }
        else
        {
            await ToldAsync(agent, McpTools.LibraryAdd, asked);
            Assert.Contains("org.example:lib:1.0", File.ReadAllText(Gradle(".")), StringComparison.Ordinal);
            Assert.Equal((own + 1, server), (ReadsOf("."), ReadsOf("server")));
        }
        Assert.Equal(PlainGradle, File.ReadAllText(Gradle("server")));
    });

    /// <summary>A build linked by another name of its folder is edited where it lies.</summary>
    [AvaloniaFact]
    public Task ABuildLinkedByAnotherNameOfItsFolderIsEditedWhereItLies() => ClosedAfterAsync(async () =>
    {
        Build(".");
        Build("server");
        File.WriteAllText(Gradle("."), PlainGradle);
        File.WriteAllText(Gradle("server"), PlainGradle);
        ModelWindow.LinkFolder(In("alias"), In("server"));
        try
        {
            await ShowAsync();
            Assert.Null((await Session.Linked.LinkAsync(In("alias"), null, Cancel)).Refusal?.Reason);
            await ReadAsync("server");
            await MarkedAsync("server/core");
            await using McpClient agent = await AgentAsync();
            JsonElement added = await ToldAsync(agent, McpTools.LibraryAdd, ("coordinates", "org.example:lib:1.0"), ("module", "core (server)"));
            Assert.Equal([Path.Combine("server", "core", "build.gradle")], Texts(added.GetProperty("files")));
            Assert.Contains("org.example:lib:1.0", File.ReadAllText(Gradle("server")), StringComparison.Ordinal);
            Assert.Equal(PlainGradle, File.ReadAllText(Gradle(".")));
        }
        finally
        {
            await CloseAsync();
            Directory.Delete(In("alias"));
        }
    });

    /// <summary>An agent's library and its other edits go into the files of the IntelliJ project that is named, which alone is read again.</summary>
    [AvaloniaFact]
    public Task AnAgentEditsTheIntelliJProjectItNames() => ClosedAfterAsync(async () =>
    {
        await OpenIdeaAsync();
        await using McpClient agent = await AgentAsync();
        (int Own, int Desktop, int Server) before = (ReadsOf("."), ReadsOf("desktop"), ReadsOf("server"));
        JsonElement added = await ToldAsync(agent, McpTools.LibraryAdd, ("coordinates", "org.example:lib:1.0"), ("module", "core (server)"), ("sources", false));
        Assert.Equal(["core (server)"], Texts(added.GetProperty("modules")));
        Assert.Contains("org.example:lib:1.0", File.ReadAllText(Iml("server")), StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(In("server", ".idea", "libraries")));
        Assert.Equal((before.Own, before.Desktop, before.Server + 1), (ReadsOf("."), ReadsOf("desktop"), ReadsOf("server")));

        await ToldAsync(agent, McpTools.ProjectStructure, ("action", "mark_folder"), ("module", "core (server)"), ("path", "server/core/src"), ("kind", "Sources"));
        Assert.Contains("$MODULE_DIR$/src", File.ReadAllText(Iml("server")), StringComparison.Ordinal);
        Assert.Equal((before.Own, before.Desktop, before.Server + 2), (ReadsOf("."), ReadsOf("desktop"), ReadsOf("server")));

        string kept = File.ReadAllText(Iml("server"));
        models.Failing = In("server");
        await Session.Linked.ReloadAsync(Owner("server"), Cancel);
        (string, object?)[] unmark = [("action", "mark_folder"), ("module", "core (server)"), ("path", "server/core/src")];
        Assert.Contains("last import of the linked build server failed", await RefusedAsync(agent, McpTools.ProjectStructure, unmark), StringComparison.Ordinal);
        Assert.Equal((kept, PlainIml), (File.ReadAllText(Iml("server")), File.ReadAllText(Iml("desktop"))));
        Assert.False(Directory.Exists(In(".idea")) || Directory.Exists(In("desktop", ".idea")));
    });

    /// <summary>Project Structure opened at a linked module edits that build's files, for as long as it may be edited, and that build alone is read again.</summary>
    [AvaloniaTheory]
    [InlineData("nothing")]
    [InlineData("link")]
    [InlineData("stale")]
    [InlineData("modules")]
    public Task ProjectStructureOfALinkedModuleEditsItsBuild(string happens) => ClosedAfterAsync(async () =>
    {
        await OpenIdeaAsync();
        await MarkedAsync("server/core");
        (int Own, int Desktop, int Server) before = (ReadsOf("."), ReadsOf("desktop"), ReadsOf("server"));
        TaskCompletionSource<string?> edited = new();
        Window.ShowStructure = async dialog =>
        {
            if (happens == "link") await Session.Linked.UnlinkAsync(Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In("server"))), Cancel);
            if (happens == "stale")
            {
                models.Failing = In("server");
                await Session.Linked.ReloadAsync(Owner("server"), Cancel);
            }
            if (happens == "modules")
            {
                models.More = In("server");
                await Session.Linked.ReloadAsync(Owner("server"), Cancel);
            }
            string? refused = null;
            try
            {
                Assert.Equal([Iml("server")], dialog.ModuleFiles());
                dialog.AddMavenLibrary(Iml("server"), "org.example:lib:1.0", true, "COMPILE");
                dialog.MarkFolder(Iml("server"), In("server", "core", "src"), "Sources");
            }
            catch (InvalidDataException why)
            {
                refused = why.Message;
            }
            edited.TrySetResult(refused);
            return dialog.Changed;
        };
        Assert.Null(TakeOnRow("server/core", AppActions.OpenModuleSettings));
        string? whyNot = await edited.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        if (happens == "nothing")
        {
            Assert.Null(whyNot);
            string iml = File.ReadAllText(Iml("server"));
            Assert.Contains("org.example:lib:1.0", iml, StringComparison.Ordinal);
            Assert.Contains("$MODULE_DIR$/src", iml, StringComparison.Ordinal);
            await Wait.UntilAsync(() => ReadsOf("server") == before.Server + 1, "server to be read again");
        }
        else
        {
            Assert.Contains("server", whyNot, StringComparison.Ordinal);
            Assert.Equal(PlainIml, File.ReadAllText(Iml("server")));
            Assert.False(Directory.Exists(In("server", ".idea")));
        }
        Assert.Equal((before.Own, before.Desktop), (ReadsOf("."), ReadsOf("desktop")));
        Assert.Equal(PlainIml, File.ReadAllText(Iml("desktop")));
        Assert.False(Directory.Exists(In(".idea")));
    });
}
