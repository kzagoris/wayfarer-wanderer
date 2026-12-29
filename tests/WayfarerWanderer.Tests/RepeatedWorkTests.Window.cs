using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Passenger.Core;
using WayfarerWanderer.App;
using WayfarerWanderer.App.Previews;
using WayfarerWanderer.App.Shell.Explorer;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the window itself does as a build is read again and found the same.</summary>
public sealed partial class RepeatedWorkTests
{
    /// <summary>A previewer that runs, answers nothing and tells when it is let go of.</summary>
    private sealed class Preview(Action ended) : IPreviewTransport<FxmlPreviewRequest>
    {
        public event EventHandler<PreviewReply>? Replied { add { } remove { } }

        public event EventHandler<string>? Ended { add { } remove { } }

        public void Send(FxmlPreviewRequest request) { }

        public void Dispose() => ended();
    }

    private void FollowBanner(EditorWindow window)
    {
        window.JdkBanner.PropertyChanged += (_, change) => { if (change.Property == Avalonia.Visual.IsVisibleProperty) banner++; };
        window.JdkBannerText.PropertyChanged += (_, change) => { if (change.Property == TextBlock.TextProperty) banner++; };
    }

    /// <summary>The rows down to each module's folders, as they are shown.</summary>
    private static (string? Path, JvmFolder Kind, string? Detail)[] RowsOf(ExplorerView view)
    {
        for (int at = 0; at < view.Tree.Rows.Count; at++)
        {
            ExplorerNode row = view.Tree.Rows[at];
            if (row is { HasChildren: true, IsExpanded: false } && row.Name is "core" or "link") view.Tree.Expand(row);
        }
        return [.. view.Tree.Rows.Select(row => (row.Path, row.JvmFolder, (string?)row.Detail))];
    }

    /// <summary>The banner of a missing JDK is looked at as the same model is found again, in the opened folder or in a link, and stays as it is. The control: the JDK was installed meanwhile, so the build
    /// is read with it, and the banner goes.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheBannerOfAMissingJdkIsDrawnAgainOnlyWhereItsWordsChange(bool isLink)
    {
        string name = "repeated-work-" + Guid.NewGuid().ToString("N")[..8];
        int absent = JdkEnvironment.Current.All().Select(jdk => jdk.Feature).DefaultIfEmpty(0).Max() + 40;
        string jdk = TestFolders.Create("repeated-work-jdk-");
        Directory.CreateDirectory(Path.Combine(jdk, "bin"));
        File.WriteAllText(Path.Combine(jdk, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"), "");
        File.WriteAllText(Path.Combine(jdk, "release"), $"JAVA_VERSION=\"{absent}.0.1\"\nIMPLEMENTOR=\"Eclipse Adoptium\"\n");
        Write(root);
        if (isLink) Write(Link);
        builds.As[LinkAdmission.Folder(isLink ? Link : root)] = snapshot => OfModule(snapshot, module => module with
        {
            CompileToolchain = new(JdkEnvironment.Current.Registry.Named(name)?.Home, absent, null) { Requirement = new(name, absent, null, JdkRequirement.Idea) },
        });
        EditorWindow window = EditorApplication.CreateWindow(null);
        try
        {
            (window.WorkspaceImporter, window.WorkspaceCache) = (() => builds, Path.Combine(state, WorkspaceModelCache.FileName));
            window.Show();
            await window.OpenWorkspaceAsync(root, Cancel);
            ProjectSession session = window.Session!;
            if (isLink) Assert.Null((await session.Linked.LinkAsync(Link, null, Cancel)).Refusal?.Reason);
            await Wait.UntilAsync(() => window.JdkBanner.IsVisible, "the banner of the missing JDK", () => window.JdkBannerText.Text ?? "");
            FollowBanner(window);
            WorkspaceSnapshot Model() => isLink ? session.Linked.Builds.Single(build => build.IsLink).Snapshot : session.Snapshot!;
            WorkspaceSnapshot had = Model();
            async Task AgainAsync()
            {
                int looks = window.JdkLooks;
                if (isLink) await session.Linked.ReloadAsync(session.Linked.Links.Single(), Cancel);
                else await session.ReimportAsync();
                await Wait.UntilAsync(() => window.JdkLooks > looks, "the banner to be looked at");
            }

            await AgainAsync();
            Assert.Same(had, Model());
            Assert.Equal((true, 0), (window.JdkBanner.IsVisible, banner));

            JdkEnvironment.Current.ChooseMissing(isLink ? Link : root, window.MissingJdkList[0], new("installed", jdk, $"{absent}.0.1", absent, "Eclipse Adoptium", JdkOrigin.Detected));
            Assert.True(window.JdkBanner.IsVisible);
            await AgainAsync();
            await Wait.UntilAsync(() => !window.JdkBanner.IsVisible, "the banner to go", () => window.JdkBannerText.Text ?? "");
            Assert.NotSame(had, Model());
            // Its words, and that it shows.
            Assert.Equal(2, banner);
        }
        finally
        {
            TaskCompletionSource closed = new();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Close();
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, CancellationToken.None);
            JdkEnvironment.Current.Registry.Remove(name);
            TestFolders.Delete(jdk);
        }
    }

    /// <summary>What a previewer is held to later was read before it started: classes a build outside made as it did are others than those it may have loaded.</summary>
    [AvaloniaFact]
    public async Task ClassesMadeAsAPreviewerStartsAreOthers()
    {
        Write(root);
        JvmModule core = (await builds.EvaluateAsync(root, 1, Cancel)).Snapshot.Modules[0];
        using ManualResetEventSlim started = new();
        List<string> order = [];
        using PreviewHost<FxmlPreviewRequest> host = new(Previewer.Fxml, "hung")
        {
            // A start that does not wait for the look comes first, as that is held for it.
            Looking = () =>
            {
                started.Wait(TimeSpan.FromSeconds(1), Cancel);
                lock (order) order.Add("looked");
            },
            Connect = _ =>
            {
                lock (order) order.Add("started");
                File.WriteAllText(Path.Combine(root, "core", "target", "classes", "New.class"), "made by a build outside");
                started.Set();
                return (new Preview(() => previews++), null);
            },
        };
        Assert.Null(host.Send(new(Path.Combine(root, "View.fxml"), root, core, core.SourceSets[0]), new() { Sequence = 1, Path = "View.fxml", Xaml = "<VBox/>" }));
        Assert.True(host.IsRunning);
        await Wait.UntilAsync(() => host.Started == 1, "the previewer to start");
        Assert.True(await host.IsBehindAsync(_ => true));
        Assert.Equal(["looked", "started", "looked"], order);
    }

    /// <summary>A previewer let go of while its files are looked at is not started; one that cannot start says so.</summary>
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APreviewerThatWaitsToStartIsLetGoOrSaysWhyItCannot(bool isLetGo)
    {
        Write(root);
        JvmModule core = (await builds.EvaluateAsync(root, 1, Cancel)).Snapshot.Modules[0];
        List<string> said = [];
        int asked = 0;
        using PreviewHost<FxmlPreviewRequest> host = new(Previewer.Fxml, "hung") { Connect = _ => { asked++; return (null, "No JDK"); } };
        host.Stopped += (_, why) => said.Add(why);
        host.Send(new(Path.Combine(root, "View.fxml"), root, core, core.SourceSets[0]), new() { Sequence = 1, Path = "View.fxml", Xaml = "<VBox/>" });
        if (isLetGo)
        {
            host.Restart();
            await Wait.ForAsync(TimeSpan.FromMilliseconds(300), "for a start that nobody waits for", Cancel);
        }
        else await Wait.UntilAsync(() => said.Count > 0, "the reason");
        Assert.Equal((isLetGo ? 0 : 1, isLetGo ? "" : "No JDK", false), (asked, string.Concat(said), host.IsRunning));
    }

    /// <summary>One whose folder lost its trust while its files were looked at is not started at all, though it be trusted again.</summary>
    [AvaloniaFact]
    public async Task APreviewerWhoseTrustWentWhileItWaitedIsNotStarted()
    {
        Write(root);
        // Tests trust every folder but one that is asked about.
        using IDisposable answered = WorkspaceTrust.Ask(root);
        WorkspaceTrust.Trust(root);
        JvmModule core = (await builds.EvaluateAsync(root, 1, Cancel)).Snapshot.Modules[0];
        List<string> said = [];
        int asked = 0;
        using ManualResetEventSlim sent = new();
        using PreviewHost<FxmlPreviewRequest> host = new(Previewer.Fxml, "hung")
        {
            Looking = () =>
            {
                sent.Wait(TimeSpan.FromSeconds(30), Cancel);
                WorkspaceTrust.TakeBack(root);
                WorkspaceTrust.Trust(root);
            },
            Connect = _ => { asked++; return (new Preview(() => previews++), null); },
        };
        host.Stopped += (_, why) => said.Add(why);
        Assert.Null(host.Send(new(Path.Combine(root, "View.fxml"), root, core, core.SourceSets[0]) { Trusted = [root] }, new() { Sequence = 1, Path = "View.fxml", Xaml = "<VBox/>" }));
        sent.Set();
        await Wait.UntilAsync(() => said.Count > 0, "the reason");
        Assert.Equal((0, 1, false), (asked, said.Count, host.IsRunning));
    }

    /// <summary>A previewer is kept only while its module is one of the models there are and its classes are as they were when it started: with none running, the one shown is drawn again,
    /// as what kept it from starting may be gone.</summary>
    [AvaloniaFact]
    public async Task APreviewerIsBehindByItsModelOrItsClasses()
    {
        Write(root);
        WorkspaceSnapshot snapshot = (await builds.EvaluateAsync(root, 1, Cancel)).Snapshot;
        JvmModule core = snapshot.Modules[0];
        using PreviewHost<FxmlPreviewRequest> host = new(Previewer.Fxml, "hung") { Connect = _ => (new Preview(() => previews++), null) };
        Assert.True(await host.IsBehindAsync(_ => true));
        void Send() => Assert.Null(host.Send(new(Path.Combine(root, "View.fxml"), root, core, core.SourceSets[0]), new() { Sequence = 1, Path = "View.fxml", Xaml = "<VBox/>" }));
        Send();
        // The disk snapshot can be ready before the queued start has connected the transport.
        await Wait.UntilAsync(() => host.Started == 1);
        Assert.False(await host.IsBehindAsync(module => ReferenceEquals(module, core)));
        Assert.True(await host.IsBehindAsync(_ => false));
        File.WriteAllText(Path.Combine(root, "core", "target", "classes", "New.class"), "made by a build outside");
        Assert.True(await host.IsBehindAsync(_ => true));
        // Let go of while it is looked at: whoever did so sees to the next.
        Send();
        TaskCompletionSource looking = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ManualResetEventSlim resume = new();
        host.Looking = () =>
        {
            looking.SetResult();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel));
        };
        Task<bool> looked = host.IsBehindAsync(_ => true);
        try
        {
            await looking.Task.WaitAsync(TimeSpan.FromSeconds(30) * TestRun.TimeScale, Cancel);
            host.Restart();
        }
        finally
        {
            host.Looking = null;
            resume.Set();
        }
        Assert.False(await looked);
        Assert.Equal(1, previews);
        Send();
        await Wait.UntilAsync(() => host.Started == 2);
        Assert.False(await host.IsBehindAsync(_ => true));
    }
}
