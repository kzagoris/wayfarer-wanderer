using System.Text.Json;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Refresh Problems where builds are linked: each whose files changed is read again and no other, and what could not be read is said by its name.</summary>
public sealed partial class LinkedWindowTests
{
    private readonly HashSet<string> older = new(PathNames.Comparer);
    private readonly List<(bool Succeeded, string Said)> came = [];

    /// <summary>Has a build's model say other of its build file than the disk does, as after an edit. Its file is not written, so no watcher reads the build by itself.</summary>
    private async Task EditedAsync(params string[] folders)
    {
        models.As ??= (folder, made) => older.Contains(folder) ? made with { BuildInputs = [.. made.BuildInputs.Select(input => input with { Length = input.Length + 1000 })] } : made;
        foreach (string folder in folders)
        {
            older.Add(In(folder));
            if (folder == ".") await Window.TryImportAgainAsync();
            else Assert.Null(await Window.LinkedBuilds!.ReloadAsync(RowNamed(folder).Id));
            older.Remove(In(folder));
        }
    }

    private async Task OpenForRefreshAsync(bool own, params string[] links)
    {
        await OpenAsync(own, links);
        foreach (string link in links) await TaggedAsync(link, "Up to date");
        TestLanguageSession.Install(Window, root, "java", (_, _, _) => Task.FromResult<JsonElement?>(TestLanguageSession.Json("1")));
        Window.Actions.Registry.Work.Told += (_, told) => came.Add(told);
    }

    [AvaloniaTheory]
    [InlineData("server")]
    [InlineData("desktop")]
    [InlineData(".")]
    [InlineData(".", "server")]
    [InlineData("desktop", "server")]
    public Task RefreshReadsTheBuildsWhoseFilesChangedAndNoOther(params string[] changed) => ClosedAfterAsync(async () =>
    {
        string[] all = [".", "desktop", "server"];
        await OpenForRefreshAsync(own: true, "desktop", "server");
        int[] reads = ReadsOfAll(all);
        Find("Refresh Problems");
        await Wait.UntilAsync(() => came.Count == 1, "the refresh to end");
        Assert.Equal(reads, ReadsOfAll(all));

        await EditedAsync(changed);
        reads = ReadsOfAll(all);
        came.Clear();
        await Window.RefreshProblemsAsync();
        Assert.Equal([.. all.Select((folder, at) => reads[at] + (changed.Contains(folder) ? 1 : 0))], ReadsOfAll(all));
        Assert.Contains(came, told => told.Succeeded && told.Said.StartsWith("Problems refreshed: ", StringComparison.Ordinal));

        await Window.RefreshProblemsAsync();
        Assert.Equal([.. all.Select((folder, at) => reads[at] + (changed.Contains(folder) ? 1 : 0))], ReadsOfAll(all));
    });

    /// <summary>One that fails is named, the opened folder's own too, and the next is read all the same.</summary>
    [AvaloniaTheory]
    [InlineData("desktop")]
    [InlineData(".")]
    public Task ABuildThatFailsIsNamedAndTheOthersAreRead(string failing) => ClosedAfterAsync(async () =>
    {
        string[] all = [".", "desktop", "server"];
        await OpenForRefreshAsync(own: true, "desktop", "server");
        await EditedAsync(failing, "server");
        models.Failing = In(failing);
        int[] reads = ReadsOfAll(all);
        came.Clear();
        await Window.RefreshProblemsAsync();
        Assert.Equal([.. all.Select((folder, at) => reads[at] + (folder == failing || folder == "server" ? 1 : 0))], ReadsOfAll(all));
        string name = failing == "." ? Path.GetFileName(root) : failing;
        Assert.Contains(came, told => !told.Succeeded && told.Said.StartsWith($"Could not reload '{name}'. Problems of the other builds refreshed: ", StringComparison.Ordinal));
        Assert.Contains($"Could not reload '{name}': The settings are wrong.", Window.BuildTool.Output);
        Assert.DoesNotContain(Window.BuildTool.Output, line => line.StartsWith("Could not reload 'server'", StringComparison.Ordinal));
    });

    /// <summary>One that is not trusted and one whose folder is gone are passed over, each with a line that says so, and the next is read.</summary>
    [AvaloniaFact]
    public Task LinksThatCannotBeReadArePassedOver() => ClosedAfterAsync(async () =>
    {
        string[] all = ["desktop", "gone", "server"];
        await OpenForRefreshAsync(own: true, all);
        await EditedAsync("desktop", "server");
        Directory.Move(In("gone"), In("moved"));
        await Window.LinkedBuilds!.ReloadAsync(RowNamed("gone").Id);
        await TaggedAsync("gone", "Unavailable");
        using (WorkspaceTrust.Ask(In("desktop")))
        {
            await TaggedAsync("desktop", "Not trusted");
            int[] reads = ReadsOfAll(all);
            came.Clear();
            await Window.RefreshProblemsAsync();
            Assert.Equal([reads[0], reads[1], reads[2] + 1], ReadsOfAll(all));
            Assert.Contains("Refresh Problems passed over 'desktop': it is not trusted.", Window.BuildTool.Output);
            Assert.Contains(Window.BuildTool.Output, line => line.StartsWith("Refresh Problems passed over 'gone': ", StringComparison.Ordinal));
            Assert.Contains(came, told => told.Succeeded && told.Said.StartsWith("Problems refreshed: ", StringComparison.Ordinal));
        }
    });

    /// <summary>Stopped while one build is read, it ends that, and the next is not begun.</summary>
    [AvaloniaFact]
    public Task StoppingTheRefreshStopsAllOfIt() => ClosedAfterAsync(async () =>
    {
        string[] all = [".", "desktop", "server"];
        await OpenForRefreshAsync(own: true, "desktop", "server");
        await EditedAsync("desktop", "server");
        int[] reads = ReadsOfAll(all);
        TaskCompletionSource never = new();
        models.Hold = _ => never.Task;
        came.Clear();
        Task refresh = Window.RefreshProblemsAsync();
        await Wait.UntilAsync(() => ReadsOfAll(all)[1] == reads[1] + 1, "desktop to be read");
        Assert.True(Window.Actions.TryExecute(AppActions.StopWork));
        await Wait.ForTaskAsync(refresh, TimeSpan.FromSeconds(20));
        await Wait.UntilAsync(() => !RowNamed("desktop").IsImporting, "the import to end");
        Assert.Equal([reads[0], reads[1] + 1, reads[2]], ReadsOfAll(all));
        Assert.Contains((false, "Refresh Problems stopped"), came);
    });

    /// <summary>The Kotlin server is asked about the closed files of every build, but of none that is not trusted, and not about a file its build leaves out.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ClosedKotlinFilesOfEveryBuildAreAskedAbout(bool own) => ClosedAfterAsync(async () =>
    {
        models.As = (folder, made) => made with
        {
            Modules = [HandModels.Module("core", Path.Combine(folder, "core"),
                [HandModels.Set("core", "main", false, new JvmSourceRoot(Path.Combine(folder, "core", "src", "main", "kotlin"), JvmSourceKind.MainKotlin))], _ => new() { Excludes = ["gen/**"] })],
        };
        string[] folders = own ? [".", "desktop", "server"] : ["desktop", "server"];
        string Closed(string folder, params string[] name) => In([folder, "core", "src", "main", "kotlin", .. name]);
        foreach (string folder in folders)
        {
            Put("fun a() = 1\n", folder, "core", "src", "main", "kotlin", "gen", "Made.kt");
            Put("fun b() = 1\n", folder, "core", "src", "main", "kotlin", "Closed.kt");
        }
        await OpenAsync(own, "desktop", "server");
        List<string> pulled = [];
        TestLanguageSession.Install(Window, root, "kotlin", (method, request, _) =>
        {
            if (method != "textDocument/diagnostic") return Task.FromResult<JsonElement?>(null);
            pulled.Add(PathNames.Canonical(new Uri(request.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString()!).LocalPath));
            return Task.FromResult<JsonElement?>(TestLanguageSession.Json("""{ "kind": "full", "items": [] }"""));
        }, hasDocumentDiagnostics: true);
        await Window.RefreshProblemsAsync();
        Assert.Equal(folders.Select(folder => Closed(folder, "Closed.kt")).Order(StringComparer.Ordinal), pulled.Order(StringComparer.Ordinal));

        using (WorkspaceTrust.Ask(In("desktop")))
        {
            await TaggedAsync("desktop", "Not trusted");
            pulled.Clear();
            await Window.RefreshProblemsAsync();
            Assert.Equal(folders.Where(folder => folder != "desktop").Select(folder => Closed(folder, "Closed.kt")).Order(StringComparer.Ordinal), pulled.Order(StringComparer.Ordinal));
        }
    });

    /// <summary>A build whose folder was gone as it was read last keeps its model, but the Kotlin server is asked nothing of it until it is read again, though its files are back.</summary>
    [AvaloniaFact]
    public Task NoClosedFileOfAnUnavailableBuildIsAskedAbout() => ClosedAfterAsync(async () =>
    {
        models.As = (folder, made) => made with
        {
            Modules = [HandModels.Module("core", Path.Combine(folder, "core"),
                [HandModels.Set("core", "main", false, new JvmSourceRoot(Path.Combine(folder, "core", "src", "main", "kotlin"), JvmSourceKind.MainKotlin))])],
        };
        string Closed(string folder) => In(folder, "core", "src", "main", "kotlin", "Closed.kt");
        string[] all = [".", "desktop", "gone"];
        foreach (string folder in all) Put("fun b() = 1\n", folder, "core", "src", "main", "kotlin", "Closed.kt");
        await OpenAsync(own: true, "desktop", "gone");
        List<string> pulled = [];
        TestLanguageSession.Install(Window, root, "kotlin", (method, request, _) =>
        {
            if (method != "textDocument/diagnostic") return Task.FromResult<JsonElement?>(null);
            pulled.Add(PathNames.Canonical(new Uri(request.GetProperty("params").GetProperty("textDocument").GetProperty("uri").GetString()!).LocalPath));
            return Task.FromResult<JsonElement?>(TestLanguageSession.Json("""{ "kind": "full", "items": [] }"""));
        }, hasDocumentDiagnostics: true);
        await Window.RefreshProblemsAsync();
        Assert.Equal(all.Select(Closed).Order(StringComparer.Ordinal), pulled.Order(StringComparer.Ordinal));

        Directory.Move(In("gone"), In("moved"));
        await Window.LinkedBuilds!.ReloadAsync(RowNamed("gone").Id);
        await TaggedAsync("gone", "Unavailable");
        Directory.Move(In("moved"), In("gone"));
        Assert.True(RowNamed("gone").HasModel);
        pulled.Clear();
        await Window.RefreshProblemsAsync();
        Assert.Equal("Unavailable", RowNamed("gone").Tag);
        Assert.Equal(new[] { ".", "desktop" }.Select(Closed).Order(StringComparer.Ordinal), pulled.Order(StringComparer.Ordinal));
    });

    /// <summary>A build whose reload is cancelled from its row meanwhile was not read, and is not said to be; the next is.</summary>
    [AvaloniaFact]
    public Task AReloadCancelledDuringTheRefreshIsNotToldAsRead() => ClosedAfterAsync(async () =>
    {
        string[] all = [".", "desktop", "server"];
        await OpenForRefreshAsync(own: true, "desktop", "server");
        await EditedAsync("desktop", "server");
        int[] reads = ReadsOfAll(all);
        TaskCompletionSource never = new();
        models.Hold = folder => PathNames.Same(folder, In("desktop")) ? never.Task : Task.CompletedTask;
        came.Clear();
        Task refresh = Window.RefreshProblemsAsync();
        await Wait.UntilAsync(() => ReadsOfAll(all)[1] == reads[1] + 1 && RowNamed("desktop").IsImporting, "desktop to be read");
        Assert.Null(await Window.LinkedBuilds!.CancelAsync(RowNamed("desktop").Id));
        await Wait.ForTaskAsync(refresh, TimeSpan.FromSeconds(20));
        Assert.Equal([reads[0], reads[1] + 1, reads[2] + 1], ReadsOfAll(all));
        Assert.Contains(came, told => !told.Succeeded && told.Said.StartsWith("Could not reload 'desktop'. Problems of the other builds refreshed: ", StringComparison.Ordinal));
        Assert.Contains("Could not reload 'desktop': Its import was cancelled.", Window.BuildTool.Output);
    });

    /// <summary>Retry Java Import gives way to an import that a build file's edit started, and that is over before the window hears of it. It found the very model there was: the Java server is
    /// started again all the same. With no import accepted meanwhile the retry was stopped, and starts none.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task RetryJavaImportGoesOnWhereANewerImportFoundTheSameModel(bool isReadAgain) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true);
        WorkspaceSnapshot model = Session.Snapshot!;
        // A start under way that is the test's own: the one asked for is that, so no server is started, and the retry hears what becomes of it.
        TaskCompletionSource<JvmLanguageClient> start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ((Dictionary<string, Task<JvmLanguageClient>>)typeof(EditorWindow).GetField("startingClients", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Window)!)["java"] = start.Task;
        TaskCompletionSource never = new();
        int held = 0, reads = models.Reads[root];
        models.Hold = _ => Interlocked.Increment(ref held) == 1 ? never.Task : Task.CompletedTask;
        try
        {
            Task retry = Window.RetryJavaImportAsync(Session);
            await Wait.UntilAsync(() => Volatile.Read(ref held) == 1, "the retry's import to be under way");
            if (isReadAgain) ReadAgain();
            else await Session.CancelAsync();
            await Wait.ForTaskAsync(retry, TimeSpan.FromSeconds(20));
            Assert.Same(model, Session.Snapshot);
            Assert.Equal(reads + (isReadAgain ? 2 : 1), models.Reads[root]);
            start.SetException(new InvalidOperationException("the start asked for"));
            const string retried = "Could not retry the Java import. See Build for details.";
            if (isReadAgain) await Wait.UntilAsync(() => Window.StatusText == retried, "the retry to hear of the start", () => Window.StatusText ?? "");
            else
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.NotEqual(retried, Window.StatusText);
            }
        }
        // However it ends, the window does not wait for that start as it closes.
        finally { start.TrySetCanceled(Cancel); }

        // The window's thread waits, so that the retry hears that it gave way only once the newer import is over.
        void ReadAgain() => Assert.Same(model, Task.Run(() => Session.Imports.RefreshAsync(root, Cancel), Cancel).WaitAsync(TimeSpan.FromSeconds(20) * TestRun.TimeScale, Cancel).GetAwaiter().GetResult());
    });

    /// <summary>The opened folder's own reload cancelled during a refresh is said, and the linked builds are read all the same.</summary>
    [AvaloniaFact]
    public Task TheOpenedBuildsReloadCancelledDuringTheRefreshIsSaidAndLinksAreRead() => ClosedAfterAsync(async () =>
    {
        string[] all = [".", "desktop", "server"];
        await OpenForRefreshAsync(own: true, "desktop", "server");
        await EditedAsync(".", "server");
        int[] reads = ReadsOfAll(all);
        string own = Path.GetFileName(root);
        TaskCompletionSource never = new();
        models.Hold = folder => PathNames.Same(folder, root) ? never.Task : Task.CompletedTask;
        came.Clear();
        Task refresh = Window.RefreshProblemsAsync();
        await Wait.UntilAsync(() => ReadsOfAll(all)[0] == reads[0] + 1 && RowNamed(own).IsImporting, "the opened folder to be read");
        Assert.Null(await Window.LinkedBuilds!.CancelAsync(RowNamed(own).Id));
        await Wait.ForTaskAsync(refresh, TimeSpan.FromSeconds(20));
        Assert.Equal([reads[0] + 1, reads[1], reads[2] + 1], ReadsOfAll(all));
        Assert.Contains($"Could not reload '{own}': Its import was cancelled.", Window.BuildTool.Output);
        Assert.Contains(came, told => !told.Succeeded && told.Said.StartsWith($"Could not reload '{own}'. Problems of the other builds refreshed: ", StringComparison.Ordinal));
    });

    /// <summary>Where the opened folder's own build is gone by then, the linked builds are looked at all the same.</summary>
    [AvaloniaFact]
    public Task LinksAreReadThoughTheOpenedBuildIsGone() => ClosedAfterAsync(async () =>
    {
        string[] all = [".", "desktop", "server"];
        await OpenForRefreshAsync(own: true, "desktop", "server");
        await EditedAsync("server");
        int[] reads = ReadsOfAll(all);
        came.Clear();
        File.Delete(In("settings.gradle"));
        await Wait.ForTaskAsync(Window.RefreshProblemsAsync(), TimeSpan.FromSeconds(20));
        Assert.NotNull(Session.WhyNoBuild);
        Assert.Equal([reads[0], reads[1], reads[2] + 1], ReadsOfAll(all));
        Assert.Contains("Refresh Problems: The folder has no build of its own, only builds linked in it.", Window.BuildTool.Output);
        Assert.Single(came);
    });

    /// <summary>Reload in the opened folder's row is the window's own reload: one reading, and the project tree has the model that came of it.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReloadOfTheOpenedFoldersRowIsTheWindows(bool isLinked) => ClosedAfterAsync(async () =>
    {
        string[] links = isLinked ? ["server"] : [], all = [".", .. links];
        await OpenAsync(own: true, links);
        int[] reads = ReadsOfAll(all);
        models.More = root;
        int updates = Window.Explorer.Updates;
        Assert.Null(await Window.LinkedBuilds!.ReloadAsync("own"));
        Assert.Contains(Session.Snapshot!.Modules, module => module.Name == "more");
        Assert.True(Window.Explorer.IsMarkedBy(Session.Snapshot, [.. Session.Linked.Builds.Where(build => build.IsLink).Select(build => build.Snapshot)]));
        Assert.True(Window.Explorer.Updates > updates);
        Assert.Equal([reads[0] + 1, .. reads[1..]], ReadsOfAll(all));

        models.Failing = root;
        Assert.Null(await Window.LinkedBuilds!.ReloadAsync("own"));
        await Wait.UntilAsync(() => Window.ImportBanner.IsVisible, "the banner of the failed import");
        models.Failing = null;
        Assert.Null(await Window.LinkedBuilds!.ReloadAsync("own"));
        Assert.False(Window.ImportBanner.IsVisible);
        Assert.Equal([reads[0] + 3, .. reads[1..]], ReadsOfAll(all));
    });
}
