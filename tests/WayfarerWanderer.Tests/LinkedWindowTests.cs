using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Passenger.Core;
using Passenger.Editor;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.Editors;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.App.Testing;
using WayfarerWanderer.Jvm;
using WayfarerWanderer.Jvm.Profiling;
using EditorActions = WayfarerWanderer.App.EditorActions;

namespace WayfarerWanderer.Tests;

/// <summary>What the window starts, and says of it, where builds are linked in the open folder: of the build that the file or the choice is of. The imports answer by hand; the
/// wrappers are scripts that write down the folder they ran in and what they were asked.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class LinkedWindowTests : IDisposable
{
    private readonly string root = PathNames.Canonical(TestFolders.Create("linked-window-")), state = TestFolders.Create("linked-window-state-");
    private readonly Models models = new();
    private readonly ProjectTrustTests.Everything everything = new();
    private EditorWindow? shown;

    public void Dispose()
    {
        everything.Dispose();
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    /// <summary>A test, and its window closed on the window's thread, whatever came of it.</summary>
    private async Task ClosedAfterAsync(Func<Task> test)
    {
        try
        {
            await test();
        }
        finally
        {
            await CloseAsync();
        }
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private EditorWindow Window => shown!;

    private ProjectSession Session => Window.Session!;

    private string In(params string[] parts) => Path.Combine([root, .. parts.Where(part => part != ".")]);

    /// <summary>A Gradle build with a module core, of the main classes Main and one of its own, and a test.</summary>
    private sealed class Models : IWorkspaceImporter
    {
        public string? Failing { get; set; }

        /// <summary>How often each folder was read.</summary>
        public System.Collections.Concurrent.ConcurrentDictionary<string, int> Reads { get; } = new(PathNames.Comparer);

        /// <summary>How often each folder's build was edited: it has a task more for each, so that it is read to another model.</summary>
        public System.Collections.Concurrent.ConcurrentDictionary<string, int> Edits { get; } = new(PathNames.Comparer);

        public void Edit(string folder) => Edits.AddOrUpdate(LinkAdmission.Folder(folder), 1, (_, before) => before + 1);

        /// <summary>The folder whose build has a module <c>more</c> beside its core.</summary>
        public string? More { get; set; }

        /// <summary>Whether each build's programs run on a JDK in its own folder.</summary>
        public bool OwnJdks { get; set; }

        /// <summary>What a folder's model is made into before it is taken.</summary>
        public Func<string, WorkspaceSnapshot, WorkspaceSnapshot>? As { get; set; }

        /// <summary>What a folder's reading waits for once it was counted.</summary>
        public Func<string, Task>? Hold { get; set; }

        public async Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            string folder = LinkAdmission.Folder(workspaceRoot), core = Path.Combine(folder, "core"), name = Path.GetFileName(folder);
            Reads.AddOrUpdate(folder, 1, (_, before) => before + 1);
            if (Hold is { } hold) await hold(folder).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (Failing is { } failing && PathNames.Same(failing, folder)) throw new ProjectHostFailed("The settings are wrong.");
            // One of IntelliJ's has a module file named as its folder is.
            bool isIdea = File.Exists(Path.Combine(folder, name + ".iml"));
            bool isMaven = !isIdea && File.Exists(Path.Combine(folder, "pom.xml"));
            FileInfo input = new(Path.Combine(folder, isIdea ? name + ".iml" : isMaven ? "pom.xml" : "settings.gradle"));
            if (!input.Exists) throw new ProjectHostFailed("The folder has no build.");
            string Source(string set, string type) => Path.Combine(core, "src", set, "java", "example", type + ".java");
            HostSourceSet Set(string set, bool test) => new("core:" + set, set, set, test, [new(Path.Combine(core, "src", set, "java"), test ? "testJava" : "java", false)], null, null, null);
            HostBuildTarget target = new("core", ":", "core/build.gradle", "core", core, null, null, null, [Set("main", false), Set("test", true)], ["classes", "test", .. Enumerable.Range(0, Edits.GetValueOrDefault(folder)).Select(at => "edited" + at)],
                [new("example.Main", Source("main", "Main"), null, "main"), new("example.Only" + name, Source("main", "Only" + name), null, "main")], null, null, null);
            HostBuildTarget further = new("more", ":", "more/build.gradle", "more", Path.Combine(folder, "more"), null, null, null, [], ["classes"], [], null, null, null);
            HostWorkspaceResult result = new(generation, folder, isIdea ? "idea" : isMaven ? "maven" : "gradle", input.FullName, null, [new(":", folder)], More is { } more && PathNames.Same(more, folder) ? [target, further] : [target],
                [new(input.FullName, new DateTimeOffset(input.LastWriteTimeUtc).ToUnixTimeMilliseconds(), input.Length)], null);
            HostJvm java = new("/jdk", "24", 24, null);
            WorkspaceSnapshot made = HostModel.ToSnapshot(result, java);
            if (OwnJdks) made = made with { Modules = [.. made.Modules.Select(module => module with { RuntimeToolchain = new(Path.Combine(folder, "jdk"), 24, null) })] };
            if (As is { } becomes) made = becomes(folder, made);
            return new WorkspaceCandidate(made, new(result, java, string.Empty, []));
        }
    }

    private void Build(string folder)
    {
        string name = folder == "." ? Path.GetFileName(root) : folder;
        void Write(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(In(folder, file))!);
            File.WriteAllText(In(folder, file), text);
        }
        Write("settings.gradle", "include 'core'\n");
        Write("gradlew.bat", "@echo ran^|%CD%^|%*>> \"%~dp0ran.txt\"\r\n");
        // A Unix wrapper gets the JDK table before the task. Strip that one argument before logging the task.
        Write("gradlew", $"#!/bin/sh\ncase \"$1\" in {BuildJdks.GradleArgument("*")}) shift;; esac\n" +
            "echo \"ran|$PWD|$*\" >> \"$(dirname \"$0\")/ran.txt\"\n");
        TestFolders.MakeExecutable(In(folder, "gradlew"));
        foreach (string type in new[] { "Main", "Only" + name })
            Write($"core/src/main/java/example/{type}.java", $"package example;\n\npublic class {type} {{\n    public static void main(String[] args) {{\n    }}\n}}\n");
        Write("core/src/test/java/example/MainTest.java", "package example;\n\nclass MainTest {\n    @org.junit.jupiter.api.Test\n    void works() {\n    }\n}\n");
    }

    private async Task OpenAsync(bool own, params string[] links)
    {
        if (own) Build(".");
        foreach (string link in links) Build(link);
        await ShowAsync();
        bool isTold = false, hadNoBuild = Session.WhyNoBuild is not null;
        void Told() => isTold = true;
        ProjectSession opened = Session;
        opened.SnapshotChanged += Told;
        foreach (string link in links)
        {
            Assert.Null((await Session.Linked.LinkAsync(In(link), null, Cancel)).Refusal?.Reason);
            linked?.Invoke(link);
            await ReadAsync(link);
        }
        // A folder with no build is without its servers from the first link on, which the window hears in a turn of its own: until then what a test puts in goes with them.
        if (!hadNoBuild && Session.WhyNoBuild is not null) await Wait.UntilAsync(() => isTold, "the window to have let go of the folder's own servers");
        opened.SnapshotChanged -= Told;
        // The rows of the builds follow in a turn of their own as well.
        await Wait.UntilAsync(() => links.All(link => Window.LinkedBuilds!.Builds.Any(item => PathNames.Same(item.Row.Root, In(link)))), "the rows of the links");
    }

    /// <summary>Run on the window's thread as a link was made, before its import is waited for.</summary>
    private Action<string>? linked;

    /// <summary>Closes the window once the models it shows are kept for the next one: what is still being written as a folder is closed is lost, and the build is read again.</summary>
    private async Task CloseKeptAsync()
    {
        if (shown is null) return;
        Task kept = Session.Linked.WhenWrittenAsync();
        await Wait.UntilAsync(() => kept.IsCompleted, "the models to be kept");
        await CloseAsync();
    }

    /// <summary>A folder with no build lets go of its language servers at its first link. That is told in the window's turn, so a link that is read before the window had one is no sign that
    /// it was: a stand-in put in too early goes with them, and the next question starts a real server.</summary>
    [AvaloniaFact]
    public Task AStandInPutInOnceTheLinksAreReadStays() => ClosedAfterAsync(async () =>
    {
        // The window has no turn until the link was read.
        linked = link => Assert.True(SpinWait.SpinUntil(() => Session.Linked.Builds.Any(build => PathNames.Same(build.Snapshot.Root, In(link))), TimeSpan.FromSeconds(30)));
        await OpenAsync(own: false, "server");
        Assert.NotNull(Session.WhyNoBuild);
        TestLanguageSession.Install(Window, root);
        JvmLanguageSession standIn = Window.LanguageSession;
        // What was posted before this has run by then.
        bool isTurn = false;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => isTurn = true);
        await Wait.UntilAsync(() => isTurn, "the window's turn");
        Assert.Same(standIn, Window.LanguageSession);
    });

    /// <summary>A model is shown before it is in its cache file. Closed in between, the folder's build is read once more as it is opened again; closed once it is kept, it is not.</summary>
    [AvaloniaTheory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public Task AModelShownIsNotYetKept(bool isWaitedFor, int reads) => ClosedAfterAsync(async () =>
    {
        Build(".");
        using ManualResetEventSlim write = new();
        models.Hold = _ =>
        {
            Session.Imports.Replacing = _ => write.Wait(TimeSpan.FromSeconds(30));
            return Task.CompletedTask;
        };
        Task opening = ShowAsync(), closing;
        try
        {
            await Wait.UntilAsync(() => Session.Snapshot is not null && !Session.IsImporting, "the model to be shown");
            WorkspaceImportSession.ModelHold shownModel = Session.Imports.Hold()!;
            closing = isWaitedFor ? CloseKeptAsync() : CloseAsync();
            if (!isWaitedFor) await Wait.UntilAsync(() => shownModel.End == HoldEnd.Closed, "the folder to be let go of");
            // Its window is open for as long as the model is written.
            else Assert.NotNull(shown);
        }
        finally { write.Set(); }
        await closing;
        await Wait.UntilAsync(() => opening.IsCompleted, "the opening to end");
        models.Hold = null;
        await ShowAsync();
        await Wait.UntilAsync(() => Session.Snapshot is not null && !Session.IsStale && !Session.IsImporting, "the folder to be open again");
        Assert.Equal(reads, ReadsOf("."));
    });

    private async Task ShowAsync()
    {
        shown = EditorApplication.CreateWindow(null);
        (shown.WorkspaceImporter, shown.WorkspaceCache) = (() => models, Path.Combine(state, WorkspaceModelCache.FileName));
        shown.Show();
        await shown.OpenWorkspaceAsync(root, Cancel);
    }

    private Task ReadAsync(string link) => Wait.UntilAsync(() => Session.Linked.Builds.Any(build => PathNames.Same(build.Snapshot.Root, In(link))), link + " to be read");

    private async Task CloseAsync()
    {
        if (shown is not { } window) return;
        shown = null;
        TaskCompletionSource closed = new();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, CancellationToken.None);
    }

    private string Main(string folder) => In(folder, "core", "src", "main", "java", "example", "Main.java");

    private JvmOwnerKey Owner(string folder) => Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In(folder))).Build!.Key;

    /// <summary>What a build's wrapper was asked, each with the folder it ran in, which has to be the build's.</summary>
    private string[] Ran(string folder)
    {
        string kept = In(folder, "ran.txt");
        if (!File.Exists(kept)) return [];
        using StreamReader text = new(new FileStream(kept, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        string[][] runs = [.. text.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('|', 3)).Where(run => run.Length == 3)];
        Assert.All(runs, run => Assert.True(PathNames.Same(PathNames.Canonical(run[1]), In(folder)), run[1]));
        return [.. runs.Select(run => run[2])];
    }

    private string Toolbar
    {
        get
        {
            Window.UpdateToolbar();
            return Assert.Single(((DockPanel)Window.RunConfigWidget.Content!).Children.OfType<TextBlock>()).Text!;
        }
    }

    private string? WhyNot(string action) => Window.Actions.Registry.WhyNot(action, Window.Actions.Registry.Context());

    private void Take(string action) => Assert.Null(Window.Actions.Registry.Run(action));

    private string Title(string action) => Window.Actions.Registry[action]!.TitleIn!(Window.Actions.Registry.Context());

    private void FromGutter(string header)
    {
        RunMark mark = Window.RunMarks.Marks.First(mark => header.EndsWith($" '{mark.Label}'", StringComparison.Ordinal));
        Window.RunMarks.Press(new GutterPress(new GutterClick(mark.Line, KeyModifiers.None, new Point(4, 4), Context: false), X: 0, Width: 20));
        MenuItem item = Assert.Single(Window.RunMarkMenu!.Items.OfType<MenuItem>(), item => item.Header as string == header);
        item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Window.RunMarkMenu?.Close();
    }

    private async Task RanAsync(string folder, int runs)
    {
        await Wait.UntilAsync(() => Ran(folder).Length == runs && !Session.IsRunning, $"{folder} to have run {runs} times", () => string.Join('\n', Window.BuildTool.Output));
    }

    /// <summary>In a folder with no build of its own: each core is run from the gutter in its own build, is saved as that build's, and is found again once the folder was closed.</summary>
    [AvaloniaFact]
    public Task EachCoreIsRunFromTheGutterSavedAndRunAgain() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        foreach (string folder in new[] { "desktop", "server" })
        {
            Window.OpenSource(Main(folder));
            Assert.Equal($"core · Main ({folder})", Toolbar);
            FromGutter("Run 'Main.main()'");
            await RanAsync(folder, 1);
            // A frame of example.Main in what it printed is of its own Main.
            Assert.True(PathNames.IsUnder(Window.ConsoleSourceRoots()[0], In(folder)));
        }
        Assert.All(new[] { "desktop", "server" }, folder => Assert.Contains(":core:wayfarerRun", Assert.Single(Ran(folder)), StringComparison.Ordinal));
        IReadOnlyList<JvmLaunchConfiguration> saved = await Session.Launches.ListAsync(Cancel);
        Assert.Equal(["desktop", "server"], saved.Select(one => Path.GetFileName(one.Owner!.Root)).Order(StringComparer.Ordinal));
        await CloseAsync();

        await ShowAsync();
        await ReadAsync("desktop");
        await ReadAsync("server");
        Window.OpenSource(Main("server"));
        Assert.Equal("core · Main (server)", Toolbar);
        FromGutter("Run 'Main.main()'");
        await RanAsync("server", 2);
        // The toolbar's Run takes the same one.
        Take(EditorActions.Run);
        await RanAsync("server", 3);
        Assert.Single(Ran("desktop"));
        Assert.Equal(saved.Select(one => one.Id).Order(StringComparer.Ordinal), (await Session.Launches.ListAsync(Cancel)).Select(one => one.Id).Order(StringComparer.Ordinal));

        // Rerun is of what ran, whichever file is open by then, and of nothing once its build is gone.
        Window.OpenSource(Main("desktop"));
        Take(EditorActions.Rerun);
        await RanAsync("server", 4);
        Assert.Single(Ran("desktop"));

        // A name no other build has is said alone.
        Window.OpenSource(In("server", "core", "src", "main", "java", "example", "Onlyserver.java"));
        Assert.Equal("Onlyserver", Toolbar);

        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[1], Cancel));
        Assert.Contains("The build in server is not linked now", WhyNot(EditorActions.Rerun), StringComparison.Ordinal);
        Assert.Single(Ran("desktop"));
    });

    /// <summary>Rerun ends what runs and starts it again; once its link is gone it is refused before anything is ended, also where it was asked for just before that was known.</summary>
    [AvaloniaFact]
    public Task RerunOfALinkThatWentLeavesWhatRunsAlone() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        // It runs until it is ended.
        File.AppendAllText(In("server", "gradlew.bat"), "@:on\r\n@ping -n 2 127.0.0.1 >nul\r\n@goto on\r\n");
        File.AppendAllText(In("server", "gradlew"), "while true; do sleep 1; done\n");
        Window.OpenSource(Main("server"));
        FromGutter("Run 'Main.main()'");
        await Wait.UntilAsync(() => Ran("server").Length == 1);
        // Its task lasts as long as what it starts, so it is not waited for.
        Task again = Window.RerunAsync();
        await Wait.UntilAsync(() => Ran("server").Length == 2 && Session.IsRunning, "it to be ended and started again");

        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[1], Cancel));
        Assert.Contains("The build in server is not linked now", WhyNot(EditorActions.Rerun), StringComparison.Ordinal);
        Assert.NotNull(Window.Actions.Registry.Run(EditorActions.Rerun));
        // A Gradle run may be a program: it outlives its link, and a Rerun that was under way as the link went does not end it.
        bool wasRunning = Session.IsRunning;
        await Window.RerunAsync();
        Assert.True(wasRunning && Session.IsRunning, string.Join('\n', Window.BuildTool.Output));
        Assert.Contains("The build in server is not linked now", string.Join('\n', [Window.StatusText ?? "", .. Window.BuildTool.Output]), StringComparison.Ordinal);
        Assert.Equal(2, Ran("server").Length);
        Assert.False(again.IsCompleted);
        await Session.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => again.WaitAsync(TimeSpan.FromSeconds(60) * TestRun.TimeScale, Cancel));
    });

    /// <summary>Debug and Profile of a link are offered as Run is, from the toolbar and the gutter, and a profiled method is looked for in the build that was profiled.</summary>
    [AvaloniaFact]
    public Task EachCoreIsDebuggedAndProfiledFromItsFile() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        foreach (string folder in new[] { "desktop", "server" })
        {
            Window.OpenSource(Main(folder));
            Assert.Equal((null, null, null), (WhyNot(EditorActions.Debug), WhyNot(AppActions.Profile), WhyNot(AppActions.ProfileHere)));
            Take(EditorActions.Debug);
            await RanAsync(folder, 1);
            FromGutter("Profile 'Main.main()'");
            await RanAsync(folder, 2);
            Take(AppActions.Profile);
            await RanAsync(folder, 3);
        }
        Assert.Equal((3, 3), (Ran("desktop").Length, Ran("server").Length));

        JvmExecutionLocation main = new(new JvmMethodId(0, "example.Main", "main", "([Ljava/lang/String;)V"), JvmExecutionLocation.UnknownLine, JvmExecutionLocation.UnknownBytecode, null);
        foreach (string folder in new[] { "desktop", "server" })
        {
            JvmSourceHit? own = await Window.CaptureProfileSourceResolver(Session, Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In(folder))))().ResolveAsync(main, Cancel);
            Assert.True(PathNames.Same(Assert.Single(own!.Candidates).Path, Main(folder)), own.Candidates[0].Path);
        }
        // Of a recording that is not known to be of either, it is asked.
        JvmSourceHit? either = await Window.CaptureProfileSourceResolver(Session)().ResolveAsync(main, Cancel);
        Assert.Equal((true, 2), (either!.Ambiguous, either.Candidates.Count));
    });

    /// <summary>The build that is said to be used is the selected run configuration's, and another as that changes.</summary>
    [AvaloniaFact]
    public Task TheBuildUsedFollowsTheSelectedRunConfiguration() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "server");
        string own = Path.GetFileName(root);
        string? Used() => Window.LinkedBuilds!.Builds.SingleOrDefault(item => item.Row.Used is not null)?.Row.Name;
        foreach (string folder in new[] { "server", ".", "server" })
        {
            Window.OpenSource(Main(folder));
            Window.UpdateToolbar();
            await Wait.UntilAsync(() => Used() == (folder == "." ? own : folder), folder + " to be the one used");
        }
    });

    /// <summary>One build is read again: the project tree keeps the rows of the others, open and chosen as they were, and none but that build is read. Where its model stays what it was the tree
    /// is not marked again at all.</summary>
    [AvaloniaFact]
    public Task ReadingOneBuildAgainLeavesTheRowsOfTheOthers() => ClosedAfterAsync(async () =>
    {
        Directory.CreateDirectory(In("a", "more"));
        await OpenAsync(own: true, "a", "b");
        ExplorerNode At(params string[] parts) => Window.Explorer.Tree.Rows.Single(row => row.Path is { } path && PathNames.Same(path, In(parts)));
        string TagOf(string name) => Window.LinkedBuilds!.Builds.Single(item => item.Row.Name == name).Row.Tag;
        foreach (string folder in new[] { "a", "b" })
        {
            Window.Explorer.Tree.Expand(At(folder));
            await Wait.UntilAsync(() => Window.Explorer.Tree.Rows.Any(row => row.Path is { } path && PathNames.Same(path, In(folder, "core"))));
        }
        await Wait.UntilAsync(() => At("b", "core").JvmFolder == JvmFolder.Module && TagOf("a") == "Up to date" && TagOf("b") == "Up to date");
        ExplorerNode[] ofB = [At("b"), At("b", "core")];
        Window.Explorer.RowList.SelectedItem = ofB[1];
        int readB = models.Reads[In("b")], readOwn = models.Reads[root], updates = Window.Explorer.Updates, told = 0;
        Session.Linked.LinksChanged += () => UiThread.Post(() => told++);

        // It begins, fails, and keeps the model it had.
        TaskCompletionSource go = new();
        models.Hold = folder => PathNames.Same(folder, In("a")) ? go.Task : Task.CompletedTask;
        models.Failing = In("a");
        Task reading = Window.LinkedBuilds!.ReloadAsync(Window.LinkedBuilds.Builds.Single(item => item.Row.Name == "a").Row.Id);
        await Wait.UntilAsync(() => told > 0 && TagOf("a").StartsWith("Importing", StringComparison.Ordinal));
        int begun = told;
        go.SetResult();
        await reading;
        await Wait.UntilAsync(() => told > begun && TagOf("a") == "Import failed");
        Assert.Equal(updates, Window.Explorer.Updates);

        // The control: another model of it is marked, and the rows of the other build are the very same.
        (models.Failing, models.More) = (null, In("a"));
        Assert.Equal(JvmFolder.None, At("a", "more").JvmFolder);
        await Window.LinkedBuilds!.ReloadAsync(Window.LinkedBuilds.Builds.Single(item => item.Row.Name == "a").Row.Id);
        await Wait.UntilAsync(() => At("a", "more").JvmFolder == JvmFolder.Module);
        Assert.True(Window.Explorer.Updates > updates);
        Assert.Equal(ofB, [At("b"), At("b", "core")]);
        Assert.True(ofB[0].IsExpanded);
        Assert.Same(ofB[1], Window.Explorer.Selected);
        Assert.Equal((readB, readOwn), (models.Reads[In("b")], models.Reads[root]));

        // One that goes takes its marks along, and nothing of the other's.
        Assert.Null(await Window.LinkedBuilds.UnlinkAsync(Window.LinkedBuilds.Builds.Single(item => item.Row.Name == "a").Row.Id));
        await Wait.UntilAsync(() => At("a", "more").JvmFolder == JvmFolder.None);
        Assert.Equal(ofB, [At("b"), At("b", "core")]);
        Assert.Same(ofB[1], Window.Explorer.Selected);
        Assert.Equal((readB, readOwn), (models.Reads[In("b")], models.Reads[root]));
    });

    /// <summary>Trust taken back, or its folder come to be the opened folder's own build's, takes a link's rows and state away though its model is the same; given back, the same model is shown
    /// again. The build beside it keeps its very rows.</summary>
    [AvaloniaTheory]
    [InlineData("trust")]
    [InlineData("conflict")]
    public Task WhatIsShownOfALinkGoesWithItsTrustOrItsFolder(string how) => ClosedAfterAsync(async () =>
    {
        // Trust by folder, as a person gives it: what is trusted whatever it is cannot be taken back.
        everything.Dispose();
        WorkspaceTrust.Trust(root);
        await OpenAsync(own: true, "a", "b");
        ExplorerNode At(params string[] parts) => Window.Explorer.Tree.Rows.Single(row => row.Path is { } path && PathNames.Same(path, In(parts)));
        string TagOf(string name) => Window.LinkedBuilds!.Builds.Single(item => item.Row.Name == name).Row.Tag;
        foreach (string folder in new[] { "a", "b" })
        {
            Window.Explorer.Tree.Expand(At(folder));
            await Wait.UntilAsync(() => Window.Explorer.Tree.Rows.Any(row => row.Path is { } path && PathNames.Same(path, In(folder, "core"))));
        }
        await Wait.UntilAsync(() => new[] { "a", "b" }.All(folder => At(folder, "core").JvmFolder == JvmFolder.Module && TagOf(folder) == "Up to date"));
        ExplorerNode[] ofB = [At("b"), At("b", "core")];
        int readB = models.Reads[In("b")];
        string had = string.Join('\n', EffectiveContexts.Of(Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In("a"))).Snapshot));

        async Task TurnAsync(bool isTaken)
        {
            if (how == "trust")
            {
                if (isTaken) WorkspaceTrust.Decline(In("a"));
                else WorkspaceTrust.Trust(In("a"));
                return;
            }
            models.As = (folder, made) => isTaken && PathNames.Same(folder, root) ? made with { Builds = [.. made.Builds, made.Builds[0] with { Key = made.Builds[0].Key with { Root = In("a") } }] } : made;
            await Session.ReimportAsync();
        }
        await TurnAsync(isTaken: true);
        await Wait.UntilAsync(() => At("a", "core").JvmFolder == JvmFolder.None && TagOf("a") != "Up to date", "the rows of a to go", () => $"{At("a", "core").JvmFolder} {TagOf("a")}");
        Assert.DoesNotContain(Session.Linked.Builds, build => PathNames.Same(build.Snapshot.Root, In("a")));
        Assert.Equal((JvmFolder.Module, "Up to date"), (At("b", "core").JvmFolder, TagOf("b")));
        Assert.Equal(ofB, [At("b"), At("b", "core")]);

        await TurnAsync(isTaken: false);
        await Wait.UntilAsync(() => At("a", "core").JvmFolder == JvmFolder.Module && TagOf("a") == "Up to date", "the rows of a to come back", () => $"{At("a", "core").JvmFolder} {TagOf("a")}");
        Assert.Equal(had, string.Join('\n', EffectiveContexts.Of(Session.Linked.Builds.Single(build => PathNames.Same(build.Snapshot.Root, In("a"))).Snapshot)));
        Assert.Equal(ofB, [At("b"), At("b", "core")]);
        Assert.Equal(readB, models.Reads[In("b")]);
    });

    /// <summary>A file of Gradle runs that does not read keeps Run from starting anything where builds are linked. A notice says so and, once asked, gives the file another name: nothing is
    /// deleted, nor put over what was set aside before.</summary>
    [AvaloniaFact]
    public Task ADamagedFileOfGradleRunsIsSetAsideOnceAsked() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(own: true, "server");
        Window.OpenSource(Main("."));
        GradleRunConfiguration ofLink = new(Guid.NewGuid(), "Kept", "where", []) { Owner = Owner("server") };
        Session.GradleRuns.Save(ofLink);
        string file = Assert.Single(Directory.GetFiles(state, "gradle-runs.json", SearchOption.AllDirectories));
        Window.UpdateToolbar();
        Assert.False(Window.GradleRunsNotice.IsVisible);
        void Damage(string text)
        {
            File.WriteAllText(file, text);
            Session.GradleRuns.Reload();
            Window.UpdateToolbar();
        }
        void Press(Button button) => button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        int asked = 0;
        bool answer = false;
        Window.ConfirmSetAside = () =>
        {
            asked++;
            return Task.FromResult(answer);
        };

        Damage("{ one");
        Assert.Contains("is damaged", WhyNot(EditorActions.Run), StringComparison.Ordinal);
        Assert.True(Window.GradleRunsNotice.IsVisible);
        Assert.Contains(file, Window.GradleRunsNoticeText.Text, StringComparison.OrdinalIgnoreCase);
        Press(Window.SetGradleRunsAsideButton);
        Assert.Equal((1, "{ one"), (asked, File.ReadAllText(file)));
        Assert.True(Window.GradleRunsNotice.IsVisible);
        answer = true;
        Press(Window.SetGradleRunsAsideButton);
        await Wait.UntilAsync(() => !Window.GradleRunsNotice.IsVisible);
        Assert.False(File.Exists(file));
        Assert.Equal("{ one", File.ReadAllText(file + ".bad"));
        Assert.Null(WhyNot(EditorActions.Run));
        Assert.Equal(["Kept"], Session.GradleRuns.Read().Configurations.Select(run => run.Name));

        Damage("{ two");
        Press(Window.SetGradleRunsAsideButton);
        await Wait.UntilAsync(() => !Window.GradleRunsNotice.IsVisible);
        Assert.Equal(("{ one", "{ two"), (File.ReadAllText(file + ".bad"), File.ReadAllText(file + ".2.bad")));

        // Mended by hand and read again: left where it is, also when it was mended as the question stood.
        Damage("{ three");
        File.WriteAllText(file, "{ \"configurations\": [] }");
        Press(Window.SetGradleRunsAsideButton);
        await Wait.UntilAsync(() => !Window.GradleRunsNotice.IsVisible);
        Assert.Equal("{ \"configurations\": [] }", File.ReadAllText(file));
        Assert.False(File.Exists(file + ".3.bad"));
        Damage("{ four");
        File.WriteAllText(file, "{ \"configurations\": [] }");
        Press(Window.ReadGradleRunsButton);
        Assert.False(Window.GradleRunsNotice.IsVisible);
    });

    /// <summary>With no link such a file is kept and told of too.</summary>
    [AvaloniaFact]
    public Task WithNoLinkADamagedFileOfGradleRunsHasTheNotice() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true);
        Window.OpenSource(Main("."));
        Session.GradleRuns.Save(new(Guid.NewGuid(), "Kept", "where", []));
        string file = Assert.Single(Directory.GetFiles(state, "gradle-runs.json", SearchOption.AllDirectories));
        File.WriteAllText(file, "{");
        Assert.NotNull(Session.GradleRuns.Reload().OwnProblem);
        Window.UpdateToolbar();
        Assert.Contains("is damaged", WhyNot(EditorActions.Run), StringComparison.Ordinal);
        Assert.True(Window.GradleRunsNotice.IsVisible);
        Assert.Throws<IOException>(() => Session.GradleRuns.Save(new(Guid.NewGuid(), "Other", "where", [])));
        Assert.Equal("{", File.ReadAllText(file));
    });

    /// <summary>The exceptions offered for a breakpoint are those of the JDK that the open file's build runs on.</summary>
    [AvaloniaFact]
    public Task TheExceptionsOfferedAreOfTheOpenFilesJdk() => ClosedAfterAsync(async () =>
    {
        models.OwnJdks = true;
        foreach (string folder in new[] { "desktop", "server" })
        {
            Directory.CreateDirectory(In(folder, "jdk", "lib"));
            using System.IO.Compression.ZipArchive sources = System.IO.Compression.ZipFile.Open(In(folder, "jdk", "lib", "src.zip"), System.IO.Compression.ZipArchiveMode.Create);
            sources.CreateEntry($"java.base/java/lang/Of{folder}Exception.java");
        }
        await OpenAsync(false, "desktop", "server");
        foreach (string folder in new[] { "desktop", "server", "desktop" })
        {
            Window.OpenSource(Main(folder));
            Assert.Equal([$"java.lang.Of{folder}Exception"], (await Window.ExceptionNamesAsync("", Cancel)).Cast<string>().Where(name => name.Contains(".Of", StringComparison.Ordinal)));
        }
    });

    /// <summary>A program started elsewhere is attached to with the open file's build for its sources; where no file says which, nothing is attached to.</summary>
    [AvaloniaFact]
    public Task AnAttachFromTheWindowIsOfTheOpenFilesBuild() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        int asked = 0;
        Window.AttachPrompt = () =>
        {
            asked++;
            return Task.FromResult<JdwpAttachTarget?>(new("127.0.0.1", 1));
        };
        Take(EditorActions.DebugAttach);
        await Wait.UntilAsync(() => Window.DebugTool.Status?.Contains("Several builds are linked here: desktop, server.", StringComparison.Ordinal) == true, "the refusal", () => Window.DebugTool.Status ?? "");
        Assert.Equal((1, null), (asked, Session.LastAttachTarget));
        foreach (string folder in new[] { "server", "desktop" })
        {
            Window.OpenSource(Main(folder));
            Take(EditorActions.DebugAttach);
            await Wait.UntilAsync(() => SelectionOwners.Same(Owner(folder), Session.LastAttachOwner) && !Session.IsRunning, "an attach to be over", () => Window.DebugTool.Status ?? "");
            Assert.Contains($"Sources are looked for in {folder}.", Window.DebugTool.Console.Text, StringComparison.Ordinal);
            Assert.Equal(("127.0.0.1", 1), Session.LastAttachTarget);
        }
        Assert.Equal(3, asked);
    });

    /// <summary>A file's previews are built for in its own build, by its wrapper.</summary>
    [AvaloniaFact]
    public Task PreviewsAreBuiltInTheirFilesBuild() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        foreach (string folder in new[] { "server", "desktop" })
        {
            string file = In(folder, "core", "src", "main", "java", "example", "Shown.kt");
            File.WriteAllText(file, "package example\n\nfun shown() = 1\n");
            Window.OpenSource(file);
            Window.BuildComposeSoon(file);
            await RanAsync(folder, 1);
            Assert.Contains(":core:classes", Assert.Single(Ran(folder)), StringComparison.Ordinal);
            if (folder == "server") Assert.Empty(Ran("desktop"));
        }
        Assert.Single(Ran("server"));
    });

    /// <summary>Tests, the Build menu and generated answers take the open file's build too, with links alone.</summary>
    [AvaloniaFact]
    public Task TestsAndTheBuildMenuAreOfTheOpenFilesBuild() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        Assert.Contains("Several builds are linked here: desktop, server.", WhyNot(EditorActions.Build), StringComparison.Ordinal);
        Assert.Null(WhyNot(EditorActions.RunTests));
        Window.OpenSource(In("server", "core", "src", "test", "java", "example", "MainTest.java"));
        TestCaretTarget target = Window.ResolveCaretTarget()!;
        Assert.True(SelectionOwners.Same(Owner("server"), target.Owner) && SelectionOwners.Same(Owner("server"), target.Selector!.Owner));
        Assert.Equal("Build Module 'core (server)'", Title(EditorActions.BuildModule));
        Assert.Null(WhyNot(EditorActions.Build));
        Take(EditorActions.BuildModule);
        await RanAsync("server", 1);
        Take(EditorActions.Build);
        await RanAsync("server", 2);
        FromGutter("Run 'MainTest'");
        await RanAsync("server", 3);
        Assert.Contains(":core:test", Ran("server")[2], StringComparison.Ordinal);
        Assert.Empty(Ran("desktop"));
        Assert.True(SelectionOwners.Same(Owner("server"), Session.LastTestSelector!.Owner));
        Take(EditorActions.RerunTests);
        await RanAsync("server", 4);
        Assert.Contains(":core:test", Ran("server")[3], StringComparison.Ordinal);
        // Its build gone, the tip says what a rerun is told, and none of the other core's tests run for it.
        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[1], Cancel));
        string tip = WhyNot(EditorActions.RerunTests)!;
        Assert.Contains("The build in server is not linked now", tip, StringComparison.Ordinal);
        Assert.Equal(tip, Assert.Single((await Session.BuildAsync("core", cancellationToken: Cancel, owner: Session.LastTestSelector!.Owner)).Output).Line);
        Assert.Equal(1, (await Session.RunTestsAsync(Session.LastTestSelector!, cancellationToken: Cancel)).ExitCode);
        Assert.Contains(tip, string.Join('\n', Window.BuildTool.Output), StringComparison.Ordinal);
        Assert.Empty(Ran("desktop"));
        Assert.Equal(4, Ran("server").Length);
    });

    /// <summary>A build that cannot be run greys Run with the very words the refusal has, and nothing else runs in its place; the other goes on.</summary>
    [AvaloniaTheory]
    [InlineData("failed", "could not be imported")]
    [InlineData("untrusted", "is not trusted")]
    [InlineData("unlinked", "is in no module")]
    public Task RunSaysWhyItsBuildCannotBeRun(string why, string words) => ClosedAfterAsync(async () =>
    {
        if (why == "failed") models.Failing = In("server");
        Build("server");
        await OpenAsync(true, "desktop");
        Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal?.Reason);
        await Wait.UntilAsync(() => Session.Linked.View.Slices.Count == 3);
        Window.OpenSource(Main("server"));
        using IDisposable? asking = why == "untrusted" ? WorkspaceTrust.Ask(In("server")) : null;
        if (why == "unlinked") Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[1], Cancel));
        if (why == "unlinked")
        {
            // Its folder is a folder like another: its file is in no build, and the first main class is offered as ever.
            Assert.Contains(words, Window.ResolveCaretTarget()!.WhyNot, StringComparison.Ordinal);
            return;
        }
        await Wait.UntilAsync(() => WhyNot(EditorActions.Run) is not null, "Run to say why not");
        string tip = WhyNot(EditorActions.Run)!;
        Assert.Contains(words, tip, StringComparison.Ordinal);
        Assert.All(new[] { Window.ResolveCaretTarget()!.WhyNot, WhyNot(EditorActions.RunTests), WhyNot(EditorActions.Debug) }, said => Assert.Equal(tip, said));
        Assert.All(new[] { WhyNot(AppActions.Profile), WhyNot(AppActions.ProfileHere) }, said => Assert.Equal(tip.TrimEnd('.'), said));
        await Window.RunCurrentAsync();
        Assert.EndsWith(tip, Window.BuildTool.Output[^1], StringComparison.Ordinal);
        Assert.All(new[] { ".", "desktop", "server" }, folder => Assert.Empty(Ran(folder)));
        Window.OpenSource(Main("desktop"));
        Assert.Null(WhyNot(EditorActions.Run));
        await Window.RunCurrentAsync();
        await RanAsync("desktop", 1);
    });

    /// <summary>With no build of its own and none linked that could be read there is nothing to work on, and each action says so.</summary>
    [AvaloniaFact]
    public Task WithNoModelAtAllTheFolderSaysItHasNoBuild() => ClosedAfterAsync(async () =>
    {
        models.Failing = In("server");
        Build("server");
        await OpenAsync(false);
        Assert.Null((await Session.Linked.LinkAsync(In("server"), null, Cancel)).Refusal?.Reason);
        await Wait.UntilAsync(() => Session.WhyNoBuild is not null && Session.Linked.View.Slices.Count == 1);
        foreach (string action in new[] { EditorActions.Build, EditorActions.RunTests, EditorActions.RunAllTests })
            Assert.Equal("The folder has no build of its own, only builds linked in it", WhyNot(action));
        models.Failing = null;
        await Session.Linked.ReloadAsync(Session.Linked.Links[0], Cancel);
        await ReadAsync("server");
        foreach (string action in new[] { EditorActions.Build, EditorActions.RunTests, EditorActions.RunAllTests }) Assert.Null(WhyNot(action));
        // The only build there is, with no file open.
        Take(EditorActions.Build);
        await RanAsync("server", 1);
    });

    /// <summary>A Gradle run is of the build it was made for, whatever file is open and whatever the opened folder's build is; once that is gone Run says so, and runs no other's.</summary>
    [AvaloniaFact]
    public Task AGradleRunIsOfTheBuildItWasMadeFor() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, "desktop", "server");
        GradleRunConfiguration run = new(Guid.NewGuid(), "Where", "where", []) { Owner = Owner("server") };
        Session.GradleRuns.Save(run);
        Session.GradleRuns.Select(run.Id);
        Window.OpenSource(Main("desktop"));
        Assert.Equal("Where", Toolbar);
        Take(EditorActions.Run);
        await RanAsync("server", 1);
        Assert.StartsWith("where", Ran("server")[0].Split(' ').First(word => word.Contains("where", StringComparison.Ordinal)).TrimStart(':'), StringComparison.Ordinal);
        Assert.Empty(Ran("desktop"));

        Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links[1], Cancel));
        Assert.Equal("Where", Toolbar);
        Assert.Contains("The build in server is not linked now", WhyNot(EditorActions.Run), StringComparison.Ordinal);
        Session.GradleRuns.Select(null);
        Assert.Equal("Main", Toolbar);
        Take(EditorActions.Run);
        await RanAsync("desktop", 1);
        Assert.Single(Ran("server"));
    });

    /// <summary>The dialog of a Gradle run asks which build only where there are several, and states the one chosen.</summary>
    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(2)]
    public Task TheGradleRunDialogAsksWhichBuildWhereThereAreSeveral(int builds) => ClosedAfterAsync(async () =>
    {
        await OpenAsync(false, [.. new[] { "desktop", "server" }.Take(builds)]);
        using CancellationTokenSource closed = new();
        GradleRunDialog dialog = new(Session, Session.Linked.Builds, null, closed.Token);
        dialog.Show();
        try
        {
            ComboBox[] choices = [.. dialog.GetVisualDescendants().OfType<ComboBox>()];
            Assert.Equal(builds == 1 ? [] : ["desktop", "server"], choices.SelectMany(choice => choice.Items.OfType<string>()));
            await Wait.UntilAsync(() => Ran("desktop").Length == 1, "desktop to be asked for its tasks");
            if (builds == 1) return;
            choices[0].SelectedIndex = 1;
            await Wait.UntilAsync(() => Ran("server").Length == 1, "server to be asked for its tasks");
        }
        finally
        {
            closed.Cancel();
            dialog.Close();
        }
    });

    /// <summary>With nothing linked the window reads, runs and keeps what it did: the class's name alone, Run never greyed for a build's sake, and a file that names no owner.</summary>
    [AvaloniaFact]
    public Task WithNoLinkTheWindowIsAsItWas() => ClosedAfterAsync(async () =>
    {
        await OpenAsync(true);
        Window.OpenSource(Main("."));
        Assert.Equal("Main", Toolbar);
        Assert.Null(WhyNot(EditorActions.Run));
        Assert.Equal("Build Module 'core'", Title(EditorActions.BuildModule));
        FromGutter("Run 'Main.main()'");
        await RanAsync(".", 1);
        JvmLaunchConfiguration saved = Assert.Single(await Session.Launches.ListAsync(Cancel));
        Assert.Null(saved.Owner);
        string file = Assert.Single(Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories), path => File.ReadAllText(path).Contains(saved.Id, StringComparison.Ordinal));
        using JsonDocument kept = JsonDocument.Parse(File.ReadAllText(file));
        Assert.DoesNotContain("owner", kept.RootElement.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"core\"", kept.RootElement.GetRawText(), StringComparison.Ordinal);
    });

    [AvaloniaFact]
    public Task LinkedBuildsPicture() => ClosedAfterAsync(async () =>
    {
        if (Environment.GetEnvironmentVariable("WAYFARER_RELEASE_PICTURES") is null)
        {
            return;
        }
        await OpenAsync(own: false, "app", "api");
        Window.Width = 1360;
        Window.Height = 800;
        Window.ToolDock.Show(ToolWindowIds.Build);
        await Wait.UntilAsync(() => Window.LinkedBuilds!.Builds.Count == 2 && Window.LinkedBuilds.Builds.All(b => b.Row.Tag == "Up to date"), "linked builds to show");
        Window.BuildTool.Reset();
        Window.BuildTool.Append("Imported app (Gradle): 2 modules");
        Window.BuildTool.Append("Imported api (Maven): 1 module");
        await ReleasePictures.CaptureAsync("linked-builds", Window, Window.BuildTool);
    });

    /// <summary>A folder with no build of its own: the Java server starts for the first linked, has each that comes, and goes with the last.</summary>
    [AvaloniaFact(SkipUnless = nameof(KotlinClassBridgeTests.RunLanguageAcceptance), SkipType = typeof(KotlinClassBridgeTests), Skip = "Set WAYFARER_LANGUAGE_ACCEPTANCE=1 and install the language servers.")]
    public Task TheJavaServerFollowsTheLinksOfAFolderWithNoBuild() => ClosedAfterAsync(async () =>
    {
        bool servers = EditorWindow.StartsLanguageServersOnOpen;
        EditorWindow.StartsLanguageServersOnOpen = true;
        try
        {
            string[] Names() => [.. (Window.JavaLanguageClient?.ModelApplied?.Projects ?? []).Select(project => project.Name).Order(StringComparer.Ordinal)];
            Task HasAsync(params string[] names) => Wait.UntilAsync(() => Names().SequenceEqual(names), "the projects to be " + string.Join(", ", names), () => string.Join(", ", Names().Concat(Window.JavaLanguageClient?.JavaImportProblems.Select(problem => problem.Details) ?? ["no server"])), TimeSpan.FromMinutes(1));
            await OpenAsync(own: false, "a");
            Assert.Null(Session.Snapshot);
            await HasAsync("core.main@a", "core.test@a");
            JvmLanguageClient first = Window.JavaLanguageClient!;
            Build("b");
            Assert.Null((await Session.Linked.LinkAsync(In("b"), null, Cancel)).Refusal?.Reason);
            await HasAsync("core.main@a", "core.main@b", "core.test@a", "core.test@b");
            // Those made are counted as changed too: the first link's are as they were.
            Assert.Equal((2, 2, 0), (first.ModelApplied!.Created, first.ModelApplied.Changed, first.ModelApplied.Removed));
            await UnlinkAsync("a");
            await HasAsync("core.main@b", "core.test@b");
            Assert.Same(first, Window.JavaLanguageClient);
            await UnlinkAsync("b");
            await Wait.UntilAsync(() => Window.JavaLanguageClient is null && first.HasExited, "the server to go");
        }
        finally { EditorWindow.StartsLanguageServersOnOpen = servers; }

        async Task UnlinkAsync(string folder) => Assert.Null(await Session.Linked.UnlinkAsync(Session.Linked.Links.Single(link => PathNames.Same(link.Build!.Root, In(folder))), Cancel));
    });
}
