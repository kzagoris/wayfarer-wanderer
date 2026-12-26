using System.Collections.Concurrent;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>What the Kotlin server of a folder with linked builds is given, and when: one model of all builds, again as one comes, goes or is another, and never one of a build
/// that is gone. The servers here are made by hand and read the real file (<see cref="KotlinStandIn"/>).</summary>
[Collection(JvmTrustCollection.Name)]
public sealed partial class LinkedKotlinServerTests : IAsyncDisposable
{
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    private readonly string root = PathNames.Canonical(TestFolders.Create("linked-kotlin-server-")), state = TestFolders.Create("linked-kotlin-state-");
    private readonly Builds builds = new();
    private readonly KotlinStandIn stand = new();
    private readonly ConcurrentQueue<string> reads = [];
    private readonly ConcurrentBag<WorkspaceImportSession> sessions = [];
    private LinkedImports? imports;
    private KotlinOfSession? kotlin;
    private JvmLanguageClient? client;
    private Task following = Task.CompletedTask;

    public LinkedKotlinServerTests()
    {
        WorkspaceTrust.Trust(root);
        stand.Read = reads.Enqueue;
    }

    public async ValueTask DisposeAsync()
    {
        if (client is not null) await client.DisposeAsync();
        if (kotlin is not null) await kotlin.DisposeAsync();
        if (imports is not null) await imports.DisposeAsync();
        WorkspaceTrust.TakeBack(In("a"));
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string In(params string[] parts) => Path.GetFullPath(Path.Combine([root, .. parts.Where(part => part != ".")]));


    private string Exports => Path.Combine(state, "exports");

    private JvmLanguageSession Session => kotlin!.Session;

    private KotlinModelLifecycle Models => Session.KotlinModel;

    private KotlinModelState Now => Session.KotlinState!;

    /// <summary>The builds' answers, by folder: each with a module core whose Kotlin has one library, or with no Kotlin.</summary>
    internal sealed class Builds : IWorkspaceImporter
    {
        private const string OfIdea = "All.iml";

        /// <summary>The builds that IntelliJ makes itself, whose Kotlin nobody says anything of but where it lies.</summary>
        public ConcurrentDictionary<string, bool> OfIntelliJ { get; } = new(PathNames.Comparer);

        /// <summary>A build in a folder with a module core.</summary>
        public void Put(string folder, string? library, string file = "pom.xml", bool ofIntelliJ = false)
        {
            Directory.CreateDirectory(Path.Combine(folder, "core", "src"));
            File.WriteAllText(Path.Combine(folder, ofIntelliJ ? OfIdea : file), "<project/>");
            Libraries[LinkAdmission.Folder(folder)] = library;
            if (ofIntelliJ) OfIntelliJ[LinkAdmission.Folder(folder)] = true;
        }

        public ConcurrentDictionary<string, string?> Libraries { get; } = new(PathNames.Comparer);

        public string? Failing { get; set; }

        /// <summary>What the answer for a folder is made into.</summary>
        public Func<WorkspaceSnapshot, WorkspaceSnapshot> As { get; set; } = snapshot => snapshot;

        public string? Hanging { get; set; }

        /// <summary>Whether the reading of that one was begun.</summary>
        public bool IsHanging { get; private set; }

        public TaskCompletionSource Hung { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<WorkspaceCandidate> EvaluateAsync(string workspaceRoot, long generation, CancellationToken cancellationToken)
        {
            string folder = LinkAdmission.Folder(workspaceRoot);
            string file = OfIntelliJ.ContainsKey(folder) ? OfIdea : File.Exists(Path.Combine(folder, "settings.gradle")) ? "settings.gradle" : "pom.xml";
            if (!File.Exists(Path.Combine(folder, file)) || PathNames.Same(Failing ?? "", folder)) throw new ProjectHostFailed("The project could not be read.");
            if (PathNames.Same(Hanging ?? "", folder))
            {
                IsHanging = true;
                await Hung.Task.WaitAsync(cancellationToken);
            }
            LinkedWorkspaceTests.Asked asked = new(workspaceRoot, generation, cancellationToken);
            if (Libraries[folder] is not { } library) return LinkedWorkspaceTests.Answer(asked, file: file);
            WorkspaceCandidate answer = LinkedWorkspaceTests.KotlinAnswer(asked, library, file: file);
            if (!OfIntelliJ.ContainsKey(folder)) return new(As(answer.Snapshot), answer.Payload);
            JvmModule core = answer.Snapshot.Modules[0];
            JvmSourceSet main = core.SourceSets[0];
            return new(answer.Snapshot with { BuildSystem = JvmBuildSystem.Idea, Modules = [core with { Compilations = [], SourceSets = [main with { Roots = [.. main.Roots, new(Path.Combine(core.Root, "kotlin"), JvmSourceKind.MainKotlin)] }] }] });
        }
    }

    private void Build(string folder, string? library)
    {
        builds.Put(In(folder), library);
    }

    /// <summary>Opens the folder with these links, each with a library of its name; and with a build of its own, or none.</summary>
    private async Task OpenAsync(bool hasOwn, params string[] links)
    {
        if (hasOwn) Build(".", builds.Libraries.GetValueOrDefault(LinkAdmission.Folder(root), "own"));
        imports = new(root, () => builds, Path.Combine(state, WorkspaceModelCache.FileName), TimeSpan.FromMilliseconds(1)) { Made = sessions.Add };
        if (hasOwn) await imports.OpenAsync(Cancel);
        else await Assert.ThrowsAsync<ProjectHostFailed>(() => imports.OpenAsync(Cancel));
        foreach (string link in links)
        {
            Build(link, link);
            await LinkAsync(link);
        }
        kotlin = new(root, imports.Own, stand.Install, new(Parent: Exports) { Patience = TimeSpan.FromMilliseconds(300) }, imports);
    }

    private async Task LinkAsync(string link)
    {
        Assert.Null((await imports!.LinkAsync(In(link), null, Cancel)).Refusal?.Reason);
        await Wait.UntilAsync(() => Slice(link)?.Snapshot is not null, link + " to be read");
    }

    private async Task UnlinkAsync(string link) =>
        Assert.Null(await imports!.UnlinkAsync(imports.Links.Single(kept => PathNames.Same(kept.Build!.Root, LinkAdmission.Folder(In(link)))), Cancel));

    private WorkspaceSlice? Slice(string folder) => imports!.View.Slices.SingleOrDefault(slice => PathNames.Same(slice.Root, LinkAdmission.Folder(In(folder))));

    /// <summary>Has a link read again, with another library or in vain.</summary>
    private async Task ReloadAsync(string link, string? library)
    {
        WorkspaceSnapshot before = Slice(link)!.Snapshot!;
        if (library is null) builds.Failing = LinkAdmission.Folder(In(link));
        else Build(link, library);
        await imports!.ReloadAsync(imports.Links.Single(kept => PathNames.Same(kept.Build!.Root, LinkAdmission.Folder(In(link)))), Cancel);
        await Wait.UntilAsync(() => library is null ? Slice(link)!.Health.State != SliceState.Current : !ReferenceEquals(Slice(link)?.Snapshot, before), "the reload of " + link);
        builds.Failing = null;
    }

    private async Task StartAsync() => client = await kotlin!.StartAsync(null, Cancel).WaitAsync(Longest, Cancel);

    /// <summary>What the window does as it is told that the links are others, until the server has what there is.</summary>
    private Task FollowAsync(TimeSpan? longest = null) => Wait.UntilAsync(() =>
    {
        if (!following.IsCompleted) return false;
        if (!Session.KotlinIsBehind(client!)) return Session.KotlinState is { IsWorking: false };
        following = Session.ReloadKotlinAsync(client!, imports!.Snapshot!, Cancel);
        return false;
    }, "the server to have what there is", () => $"{Session.KotlinState}, {stand.Has}", longest ?? Longest);

    private string[] Files => Directory.Exists(Exports) ? [.. Directory.EnumerateFiles(Exports, "*.json", SearchOption.AllDirectories)] : [];

    private static bool Names(string libraries, string one) => libraries.Split(',').Contains(one);

    /// <summary>A build that comes, is another, goes and comes again is given once each, to the one server; one that only could not be read again is not.</summary>
    [Fact]
    public async Task EachChangeOfALinkIsGivenOnce()
    {
        await OpenAsync(true, "a");
        await StartAsync();
        Assert.Equal("own,a", stand.Has);
        await Wait.UntilAsync(() => Now is { IsWorking: false }, "the start");
        long asked = Now.Asked;
        async Task IsAsync(string has, int more)
        {
            await FollowAsync();
            // Whoever comes with the same again changes nothing.
            if (imports!.HasLinks) Assert.False(await Session.ReloadKotlinAsync(client!, imports.Snapshot!, Cancel));
            Assert.False(Session.KotlinIsBehind(client!));
            Assert.Equal((has, asked + more, asked + more), (stand.Has, Now.Asked, Now.InForce));
        }
        await ReloadAsync("a", null);
        Assert.False(Session.KotlinIsBehind(client!));
        await IsAsync("own,a", 0);
        await ReloadAsync("a", "newer");
        Assert.True(Session.KotlinIsBehind(client!));
        await IsAsync("own,newer", 1);
        Build("b", "b");
        await LinkAsync("b");
        await IsAsync("own,newer,b", 2);
        await UnlinkAsync("a");
        await IsAsync("own,b", 3);
        await UnlinkAsync("b");
        await IsAsync("own", 4);
        await LinkAsync("b");
        await IsAsync("own,b", 5);
        Assert.Equal((1, false), (stand.Count, client!.HasExited));
    }

    /// <summary>A build file that was written is told of, and the build is read again for it once the person's own reload was taken: that is nothing more to give where the reload read what was
    /// written, and read again where it failed, or read the file before.</summary>
    [Theory]
    [InlineData("read", 0)]
    [InlineData("failed", 1)]
    [InlineData("written meanwhile", 1)]
    public async Task AWriteAReloadHasReadIsNotReadOnceMore(string reload, int more)
    {
        TaskCompletionSource told = new(TaskCreationOptions.RunContinuationsAsynchronously), go = new(TaskCreationOptions.RunContinuationsAsynchronously), done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int held = 0, begun = 0;
        await OpenAsync(true, "a");
        await StartAsync();
        await Wait.UntilAsync(() => Now is { IsWorking: false }, "the start");
        long asked = Now.Asked;
        WorkspaceImportSession session = sessions.Single();
        session.Started += _ => Interlocked.Increment(ref begun);
        imports!.Rereading = async read =>
        {
            // Those told of after it are for nobody here.
            if (Interlocked.Increment(ref held) > 1) return;
            told.SetResult();
            await go.Task;
            await read();
            done.SetResult();
        };
        string file = Path.Combine(In("a"), "pom.xml");
        void Written(string text)
        {
            builds.Libraries[LinkAdmission.Folder(In("a"))] = "newer";
            File.WriteAllText(file, text);
        }
        KeptLink kept = imports.Links.Single();
        if (reload == "written meanwhile")
        {
            builds.Hanging = LinkAdmission.Folder(In("a"));
            Task reading = imports.ReloadAsync(kept, Cancel);
            await Wait.UntilAsync(() => builds.IsHanging, "the reload to read");
            Written("<project>1</project>");
            await told.Task.WaitAsync(Longest, Cancel);
            builds.Hanging = null;
            builds.Hung.SetResult();
            await reading;
        }
        else
        {
            Written("<project>1</project>");
            await told.Task.WaitAsync(Longest, Cancel);
            if (reload == "failed") builds.Failing = LinkAdmission.Folder(In("a"));
            await imports.ReloadAsync(kept, Cancel);
            builds.Failing = null;
        }
        Assert.Equal(1, Volatile.Read(ref begun));
        if (reload != "failed")
        {
            await FollowAsync();
            Assert.Equal(("own,newer", asked + 1), (stand.Has, Now.Asked));
        }
        go.SetResult();
        await done.Task.WaitAsync(Longest, Cancel);
        Assert.Equal(1 + more, Volatile.Read(ref begun));
        Assert.Equal(more == 1, Session.KotlinIsBehind(client!));
        await FollowAsync();
        Assert.Equal("own,newer", stand.Has);
    }

    /// <summary>With the last build that has Kotlin gone the server stays and has nothing of it, whether the folder has a build of its own or none; and takes the next.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheLastBuildToGoLeavesTheServerNoModel(bool hasOwn)
    {
        builds.Libraries[LinkAdmission.Folder(root)] = null;
        await OpenAsync(hasOwn, "a", "b");
        Assert.True(Session.KotlinRoute.IsGiven);
        await StartAsync();
        Assert.Equal("a,b", stand.Has);
        await UnlinkAsync("a");
        await FollowAsync();
        Assert.Equal("b", stand.Has);
        Assert.Single(Files, file => Path.GetFileName(file) == "workspace.json");
        await UnlinkAsync("b");
        await FollowAsync();
        Assert.Empty(Files);
        Assert.Equal((0, false, false), (Now.InForce, Now.NeedsRestart, client!.HasExited));
        Assert.Contains(hasOwn ? "no Kotlin" : "no model", Now.Reason, StringComparison.Ordinal);
        await LinkAsync("a");
        await FollowAsync();
        Assert.Equal((1, "a"), (stand.Count, stand.Has));
    }

    /// <summary>A build that hangs as it is read for the first time keeps no server from the others, and is given once it is read.</summary>
    [Fact]
    public async Task ALinkThatHangsKeepsNoServerFromTheOthers()
    {
        await OpenAsync(true, "a");
        Build("b", "b");
        builds.Hanging = LinkAdmission.Folder(In("b"));
        Assert.Null((await imports!.LinkAsync(In("b"), null, Cancel)).Refusal?.Reason);
        await StartAsync();
        Assert.Equal("own,a", stand.Has);
        builds.Hung.SetResult();
        await Wait.UntilAsync(() => Slice("b")?.Snapshot is not null, "b to be read");
        await FollowAsync();
        Assert.Equal((1, "own,a,b"), (stand.Count, stand.Has));
    }

    /// <summary>A build that goes as the model with it is in the file, or as the server reads that: the server goes on with the others.</summary>
    [Theory]
    [InlineData("stays")]
    [InlineData("written")]
    [InlineData("read")]
    public async Task ALinkUnlinkedMeanwhileIsNotInForceAfter(string when)
    {
        await OpenAsync(true, "a", "b");
        await StartAsync();
        await Wait.UntilAsync(() => Now is { IsWorking: false }, "the start");
        bool isDone = false;
        if (when == "written")
            Models.Asking = () =>
            {
                if (isDone) return;
                isDone = true;
                UnlinkAsync("a").GetAwaiter().GetResult();
            };
        if (when == "read")
            stand.Reloading = async () =>
            {
                if (isDone) return;
                isDone = true;
                await UnlinkAsync("a");
            };
        await ReloadAsync("b", "newer");
        await FollowAsync();
        Assert.Equal(when != "stays", isDone);
        Assert.Equal((1, false, when == "stays" ? "own,a,newer" : "own,newer"), (stand.Count, client!.HasExited, stand.Has));
        Assert.Equal((Now.Asked, null), (Now.InForce, client.WhyNotNewest));
    }

    /// <summary>Trust lost in a link as a model with it is about to be read: no server reads it after, nor is it in the file. Given again, the link is read again and is there.</summary>
    [Theory]
    [InlineData("kept")]
    [InlineData("lost")]
    [InlineData("given again")]
    public async Task ALinkWhoseTrustIsLostLeavesTheFileFirst(string trust)
    {
        await OpenAsync(true, "a", "b");
        await StartAsync();
        await Wait.UntilAsync(() => Now is { IsWorking: false }, "the start");
        bool isDone = false;
        Models.Asking = () =>
        {
            if (isDone) return;
            isDone = true;
            reads.Clear();
            if (trust != "kept") WorkspaceTrust.Decline(In("a"));
            if (trust == "given again") WorkspaceTrust.Trust(In("a"));
        };
        await ReloadAsync("b", "newer");
        await FollowAsync();
        Assert.True(isDone);
        if (trust == "given again")
        {
            await Wait.UntilAsync(() => Slice("a")?.Snapshot is not null, "a to be read again");
            await FollowAsync();
        }
        Assert.Equal((1, false, trust == "lost" ? "own,newer" : "own,a,newer"), (stand.Count, client!.HasExited, stand.Has));
        Assert.Equal(trust != "lost", reads.Any(read => Names(read, "a")));
        Assert.Equal(trust != "lost", (await File.ReadAllTextAsync(Assert.Single(Files, file => Path.GetFileName(file) == "workspace.json"), Cancel)).Contains("core.main@a", StringComparison.Ordinal));
        Assert.Equal((Now.Asked, null), (Now.InForce, client.WhyNotNewest));
    }

    /// <summary>A build that goes is in no file from then on, though what takes its place is long in being made.</summary>
    [Theory]
    [InlineData("stays")]
    [InlineData("untrusted")]
    [InlineData("unlinked")]
    public async Task ABuildThatGoesLeavesTheFileBeforeTheNextIsMade(string how)
    {
        await OpenAsync(true, "a", "b");
        await StartAsync();
        await Wait.UntilAsync(() => Now is { IsWorking: false }, "the start");
        TaskCompletionSource slow = new(TaskCreationOptions.RunContinuationsAsynchronously), begun = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Models.Writing = () =>
        {
            begun.TrySetResult();
            return slow.Task;
        };
        try
        {
            if (how == "untrusted") WorkspaceTrust.Decline(In("a"));
            if (how == "unlinked") await UnlinkAsync("a");
            if (how == "stays") await ReloadAsync("b", "newer");
            Task given = how == "untrusted" ? Task.CompletedTask : Models.GiveAsync(imports!.Hold(), cancel: Cancel);
            await begun.Task.WaitAsync(Longest, Cancel);
            Assert.Equal(how == "stays", Files.Any(file => File.ReadAllText(file).Contains("core.main@a", StringComparison.Ordinal)));
            Assert.Equal(how == "stays", Now.InForce != 0);
            slow.TrySetResult();
            await given;
            await FollowAsync();
            Assert.Equal((1, how == "stays" ? "own,a,newer" : "own,b"), (stand.Count, stand.Has));
            Assert.Equal((Now.Asked, null), (Now.InForce, client!.WhyNotNewest));
        }
        finally { slow.TrySetResult(); }
    }

    /// <summary>The server's word that it took a model comes after a build of it went: that is not in force, not for a moment.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AModelTakenAfterABuildOfItWentIsNotInForce(bool goes)
    {
        await OpenAsync(true, "a", "b");
        await StartAsync();
        await Wait.UntilAsync(() => Now is { IsWorking: false }, "the start");
        bool isDone = false, wasInForce = false;
        long newest = 0;
        stand.Reloading = async () =>
        {
            if (isDone) return;
            newest = Now.Asked;
            if (goes) await UnlinkAsync("a");
            isDone = true;
        };
        Models.Changed += () => wasInForce |= isDone && Models.State.InForce == newest;
        await ReloadAsync("b", "newer");
        await Models.GiveAsync(imports!.Hold(), cancel: Cancel).WaitAsync(Longest, Cancel);
        Assert.Equal((true, !goes), (isDone, wasInForce));
        Assert.Equal(!goes, Files.Any(file => File.ReadAllText(file).Contains("core.main@a", StringComparison.Ordinal)));
        await FollowAsync();
        Assert.Equal(goes ? "own,newer" : "own,a,newer", stand.Has);
    }

    /// <summary>A model the server refuses is followed by the one before, but not by one of a build that is gone.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABuildThatIsGoneIsNotPutBack(bool isGone)
    {
        stand.Refuses = has => has is "own,b" or "own,a,newer";
        await OpenAsync(true, "a", "b");
        await StartAsync();
        await Wait.UntilAsync(() => Now is { IsWorking: false }, "the start");
        reads.Clear();
        if (isGone) await UnlinkAsync("a");
        else await ReloadAsync("b", "newer");
        await FollowAsync();
        Assert.Equal(isGone ? ["own,b"] : ["own,a,newer", "own,a,b"], reads);
        Assert.Equal((isGone ? null : "own,a,b", 1), (stand.Has, stand.Count));
        Assert.Equal((isGone, !isGone), (Now.InForce == 0, Now.IsStale));
        Assert.Equal(!isGone, Files.Any(file => Path.GetFileName(file) == "workspace.json"));
    }

    /// <summary>A build goes as the server refuses a model with it, or as the model before, which has it too, is about to be given again: that is in no file a server is asked to read then, and none reads it.</summary>
    [Theory]
    [InlineData("stays")]
    [InlineData("as it is refused")]
    [InlineData("as the one before is put back")]
    public async Task ABuildThatGoesAsAModelIsRefusedIsNotPutBack(string when)
    {
        stand.Refuses = has => has == "own,a,newer";
        await OpenAsync(true, "a", "b");
        await StartAsync();
        await Wait.UntilAsync(() => Now is { IsWorking: false }, "the start");
        reads.Clear();
        int asks = 0;
        bool isGone = false;
        List<bool> hasGone = [];
        void Go()
        {
            if (isGone) return;
            isGone = true;
            UnlinkAsync("a").GetAwaiter().GetResult();
        }
        if (when == "as it is refused")
            stand.Reloading = () =>
            {
                Go();
                return Task.CompletedTask;
            };
        Models.Asking = () =>
        {
            hasGone.Add(isGone && File.ReadAllText(Assert.Single(Files, file => Path.GetFileName(file) == "workspace.json")).Contains("core.main@a", StringComparison.Ordinal));
            if (++asks == 2 && when == "as the one before is put back") Go();
        };
        await ReloadAsync("b", "newer");
        await Models.GiveAsync(imports!.Hold(), cancel: Cancel).WaitAsync(Longest, Cancel);
        Assert.Equal(when != "stays", isGone);
        Assert.Equal(when == "stays" ? ["own,a,newer", "own,a,b"] : ["own,a,newer"], reads);
        Assert.DoesNotContain(true, hasGone);
        Assert.Equal(when == "stays", Files.Any(file => Path.GetFileName(file) == "workspace.json"));
        Assert.Equal(when != "stays", Now.InForce == 0);
        await FollowAsync();
        Assert.Equal((1, when == "stays" ? "own,a,b" : "own,newer"), (stand.Count, stand.Has));
    }

    /// <summary>A server is not started with a model of a build that went before that, or meanwhile; it is with the next.</summary>
    [Theory]
    [InlineData("stays")]
    [InlineData("before")]
    [InlineData("meanwhile")]
    public async Task NoServerIsStartedWithABuildThatIsGone(string when)
    {
        await OpenAsync(true, "a", "b");
        await Models.GiveAsync(imports!.Hold(), cancel: Cancel).WaitAsync(Longest, Cancel);
        Assert.Single(Files, file => Path.GetFileName(file) == "workspace.json");
        if (when == "before") await UnlinkAsync("a");
        if (when == "meanwhile")
            Models.Asking = () =>
            {
                Models.Asking = null;
                UnlinkAsync("a").GetAwaiter().GetResult();
            };
        (KotlinServerModel? server, string? whyNot) = await Models.ConnectAsync(stand.Version, _ => Task.CompletedTask, Cancel);
        Assert.Equal((when == "stays", when == "stays"), (server is not null, whyNot is null));
        Assert.Equal(when == "stays", Files.Any(file => Path.GetFileName(file) == "workspace.json"));
        if (when == "stays") return;
        await Models.GiveAsync(imports.Hold(), cancel: Cancel).WaitAsync(Longest, Cancel);
        (server, whyNot) = await Models.ConnectAsync(stand.Version, _ => Task.CompletedTask, Cancel);
        Assert.Equal((true, null), (server is not null, whyNot));
        Assert.DoesNotContain("core.main@a", await File.ReadAllTextAsync(Files.Single(file => Path.GetFileName(file) == "workspace.json"), Cancel), StringComparison.Ordinal);
    }

    /// <summary>Two builds are others one after the other, the first's model the slower to be given: the newest is in force, and the older, come last, changes nothing.</summary>
    [Fact]
    public async Task TheNewestOfTwoOwnersModelsIsInForce()
    {
        await OpenAsync(true, "a", "b");
        await StartAsync();
        await Wait.UntilAsync(() => Now is { IsWorking: false }, "the start");
        await ReloadAsync("a", "a2");
        WorkspaceHold older = imports!.Hold()!;
        Task<KotlinModelState>? second = null;
        Models.Asking = () =>
        {
            if (second is not null) return;
            ReloadAsync("b", "b2").GetAwaiter().GetResult();
            second = Models.GiveAsync(imports.Hold(), cancel: Cancel);
        };
        await Models.GiveAsync(older, cancel: Cancel).WaitAsync(Longest, Cancel);
        KotlinModelState state = await second!.WaitAsync(Longest, Cancel);
        Assert.Equal(("own,a2,b2", state.Asked), (stand.Has, state.InForce));
        Assert.Equal(state, await Models.GiveAsync(older, cancel: Cancel).WaitAsync(Longest, Cancel));
        Assert.Equal("own,a2,b2", stand.Has);
        Assert.False(Session.KotlinIsBehind(client!));
    }

    /// <summary>The project is closed as a model of several builds is read: the file is gone at the return, and nothing is told after.</summary>
    [Fact]
    public async Task ClosingAsAModelIsReadLeavesNoFile()
    {
        await OpenAsync(true, "a");
        await StartAsync();
        await Wait.UntilAsync(() => Now is { IsWorking: false }, "the start");
        Assert.NotEmpty(Files);
        TaskCompletionSource reading = new(TaskCreationOptions.RunContinuationsAsynchronously), never = new();
        stand.Reloading = () =>
        {
            reading.TrySetResult();
            return never.Task;
        };
        await ReloadAsync("a", "newer");
        Task<bool> giving = Session.ReloadKotlinAsync(client!, imports!.Snapshot!, Cancel);
        await reading.Task.WaitAsync(Longest, Cancel);
        await Session.CloseKotlinModelAsync().AsTask().WaitAsync(Longest, Cancel);
        Assert.Empty(Files);
        await giving.WaitAsync(Longest, Cancel);
        Assert.Equal(0, Now.InForce);
    }
}
