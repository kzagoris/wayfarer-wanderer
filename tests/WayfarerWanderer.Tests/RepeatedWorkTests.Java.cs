using System.Reflection;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>The Java server as the window starts it itself, with a stand-in for the installed one.</summary>
public sealed partial class RepeatedWorkTests
{
    /// <summary>A Java server that took no model is started again as the build is read again, though that finds the same model. The twin that took it is left alone.</summary>
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task AFailedJavaServerIsStartedAgainThoughTheModelIsTheSame(bool isLink, bool hasFailed) => WithJavaAsync(isLink, async (window, servers, clients) =>
    {
        LinkedJavaServerTests.Server first = new(root) { Refuses = hasFailed };
        servers.Enqueue(first);
        await GiveAsync(first, window);
        clients["java"] = first.Client;
        Assert.Equal(hasFailed, first.Client.JavaImportProblems.Any(problem => problem.ModuleRoot is null));
        WorkspaceSnapshot had = ModelOf(window, isLink);
        await ReadAgainAsync(window, isLink);
        Assert.Same(had, ModelOf(window, isLink));
        if (hasFailed)
        {
            await Wait.UntilAsync(() => clients.TryGetValue("java", out JvmLanguageClient? now) && now != first.Client, "another server");
            Assert.Empty(clients["java"].JavaImportProblems);
        }
        else
        {
            await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "for a start that nobody asked for", Cancel);
            Assert.Same(first.Client, clients["java"]);
            Assert.Equal(1, first.Times);
        }
        Assert.Equal(hasFailed ? 1 : 0, javaPut);
    });

    /// <summary>A build read again while the server starts, to the same model: what is on the disk may be another, so the server is given it once it stands. Not read again, it is not looked at.</summary>
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task AJavaServerLooksAgainAtWhatWasReadWhileItStarted(bool isLink, bool isReadAgain) => WithJavaAsync(isLink, async (window, servers, clients) =>
    {
        LinkedJavaServerTests.Server first = new(root) { Refuses = true };
        servers.Enqueue(first);
        await GiveAsync(first, window);
        clients["java"] = first.Client;
        TaskCompletionSource go = new();
        javaStarts = go.Task;
        await ReadAgainAsync(window, isLink);
        await Wait.UntilAsync(() => javaPut == 1, "the start");
        LinkedJavaServerTests.Server second = servers.Last();
        Assert.Equal(1, second.Times);
        await File.WriteAllTextAsync(Path.Combine(isLink ? Link : root, "core", "src", "p", "Of.java"), "package p;\n\nclass Of { int more; }\n", Cancel);
        WorkspaceSnapshot had = ModelOf(window, isLink);
        if (isReadAgain) await ReadAgainAsync(window, isLink);
        Assert.Same(had, ModelOf(window, isLink));
        go.SetResult();
        await Wait.UntilAsync(() => clients.TryGetValue("java", out JvmLanguageClient? now) && now == second.Client, "the server to stand");
        if (isReadAgain) await Wait.UntilAsync(() => second.Times == 2, "the second look");
        await Wait.ForAsync(TimeSpan.FromMilliseconds(500), "for a look that nobody asked for", Cancel);
        Assert.Equal((isReadAgain ? 2 : 1, 1), (second.Times, javaPut));
    });

    /// <summary>A link unlinked within the wait after its build files were written is not read any more, nor is the opened folder for it. The control: one that stays is, once.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ABurstEndsWithTheLinkItIsOf(bool isUnlinked) => WithJavaAsync(true, async (window, _, _) =>
    {
        LinkedImports linked = window.Session!.Linked;
        string own = LinkAdmission.Folder(root), link = LinkAdmission.Folder(Link);
        (int ofOwn, int ofLink) = (builds.Reads[own], builds.Reads[link]);
        foreach (string file in Inputs(Link)) File.WriteAllText(file, "<project><!-- another --></project>");
        if (isUnlinked) Assert.Null(await linked.UnlinkAsync(linked.Statuses.Single(build => PathNames.Same(LinkAdmission.Folder(build.Root), link)), Cancel));
        else await Wait.UntilAsync(() => builds.Reads[link] > ofLink, "the link to be read again");
        await Wait.ForAsync(TimeSpan.FromSeconds(1.5), "an import would begin once the files were quiet", Cancel);
        Assert.Equal((ofOwn, ofLink + (isUnlinked ? 0 : 1), isUnlinked ? 0 : 1), (builds.Reads[own], builds.Reads[link], linked.Builds.Count(build => build.IsLink)));
    });

    /// <summary>A link whose classes a build outside made anew, read again to the same model: the window has Java given those. Read again with nothing made, it has nothing compiled.</summary>
    [AvaloniaFact]
    public Task ClassesOfALinkBuiltOutsideReachJavaByTheWindow() => WithJavaAsync(true, async (window, servers, clients) =>
    {
        string both = Path.Combine(Link, "core", "target", "classes", "Both.class");
        RecordedRuns runs = new()
        {
            Answer = (_, _) =>
            {
                if (!File.Exists(both)) File.WriteAllText(both, "Lkotlin/Metadata;");
                return Task.FromResult(new ProcessResult(0, [], TimeSpan.Zero));
            },
        };
        Directory.CreateDirectory(Path.Combine(Link, "core", "kt"));
        File.WriteAllText(Path.Combine(Link, "core", "kt", "Both.kt"), "class Both\n");
        foreach (string wrapper in new[] { "mvnw", "mvnw.cmd" }) File.WriteAllText(Path.Combine(Link, wrapper), "");
        TestFolders.MakeExecutable(Path.Combine(Link, "mvnw"));
        builds.As[LinkAdmission.Folder(Link)] = snapshot => OfSet(snapshot, set => set with { Roots = [.. set.Roots, new(Path.Combine(snapshot.Root, "core", "kt"), JvmSourceKind.MainKotlin)] });
        await ReadAgainAsync(window, true);
        LinkedJavaServerTests.Server server = new(root);
        servers.Enqueue(server);
        await GiveAsync(server, window);
        clients["java"] = server.Client;
        JvmLanguageSession session = new(root, "", Path.Combine(state, "classes"), (_, _) => Task.FromResult(server.Client), language => language == "java" ? server.Client : null, _ => null) { ClassBuilds = () => new JvmBuild(runs) };
        window.LanguageSession = session;
        string[] Copied() => [.. Directory.EnumerateFiles(Path.Combine(state, "classes"), "Both.class", SearchOption.AllDirectories).Select(File.ReadAllText)];
        session.RefreshLanguageClasses(window.Session!.Linked.JavaModels!, server.Client, false, false, Cancel);
        await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        Assert.Equal((1, "Lkotlin/Metadata;"), (runs.Starts.Count, Assert.Single(Copied())));

        await ReadAgainAsync(window, true);
        await Wait.ForAsync(TimeSpan.FromMilliseconds(300), "for a compile that nobody asked for", Cancel);
        await session.KotlinRefresh.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
        Assert.Single(runs.Starts);

        File.WriteAllText(both, "Lkotlin/Metadata; of outside");
        await ReadAgainAsync(window, true);
        await Wait.UntilAsync(() => session.KotlinRefresh.IsCompleted && Copied() is ["Lkotlin/Metadata; of outside"], "the classes to be given");
        Assert.Equal(2, runs.Starts.Count);
    });

    /// <summary>What a start of the stand-in waits for once it has its model.</summary>
    private Task javaStarts = Task.CompletedTask;

    private static WorkspaceSnapshot ModelOf(EditorWindow window, bool isLink) => isLink ? window.Session!.Linked.Builds.Single(build => build.IsLink).Snapshot : window.Session!.Snapshot!;

    private static Task GiveAsync(LinkedJavaServerTests.Server server, EditorWindow window) =>
        window.Session!.Linked.JavaModels is { } all ? server.Client.ReloadModelAsync(all, Cancel) : server.Client.ReloadModelAsync(window.Session.Snapshot!, Cancel);

    private static async Task ReadAgainAsync(EditorWindow window, bool isLink)
    {
        ImportsTaken before = window.Session!.Linked.Taken;
        if (isLink) await window.Session.Linked.ReloadAsync(window.Session.Linked.Links.Single(), Cancel);
        else await window.Session.ReimportAsync();
        await Wait.UntilAsync(() => !window.Session.Linked.Taken.IsSame(before), "the build to be read again");
        await window.Session.Linked.SettleAsync(Cancel);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A window with the project open, and a link where that is asked for, whose starts of the Java server are counted in <see cref="javaPut"/>.</summary>
    private async Task WithJavaAsync(bool isLink, Func<EditorWindow, Queue<LinkedJavaServerTests.Server>, Dictionary<string, JvmLanguageClient>, Task> test)
    {
        Write(root);
        if (isLink) Write(Link);
        Queue<LinkedJavaServerTests.Server> servers = new();
        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            (window.WorkspaceImporter, window.WorkspaceCache) = (() => builds, Path.Combine(state, WorkspaceModelCache.FileName));
            window.Show();
            await window.OpenWorkspaceAsync(root, Cancel);
            if (isLink)
            {
                Assert.Null((await window.Session!.Linked.LinkAsync(Link, null, Cancel)).Refusal?.Reason);
                await Wait.UntilAsync(() => window.Session.Linked.Builds.Any(build => build.IsLink), "the link to be read");
            }
            await window.Session!.Linked.SettleAsync(Cancel);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            window.JavaServer = async (_, _) =>
            {
                LinkedJavaServerTests.Server server = new(root);
                servers.Enqueue(server);
                await GiveAsync(server, window);
                javaPut++;
                await javaStarts;
                return server.Client;
            };
            await test(window, servers, (Dictionary<string, JvmLanguageClient>)typeof(EditorWindow).GetField("languageClients", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!);
        }
        finally
        {
            TaskCompletionSource closed = new();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, CancellationToken.None);
            // The window let their clients go.
            foreach (LinkedJavaServerTests.Server server in servers) server.Forget();
        }
    }
}
