using System.Collections.Concurrent;
using Passenger.Core;
using WayfarerWanderer.Jvm;
using static WayfarerWanderer.Tests.LinkedWorkspaceTests;

namespace WayfarerWanderer.Tests;

/// <summary>The list of linked builds as the one word on what is linked: two windows on one folder, a list that changes or breaks while the folder is
/// open, and a close as it is changed. No build tool runs.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class LinkedListTests : IAsyncLifetime
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30) * TestRun.TimeScale;

    private readonly string root = TestFolders.Create("linked-list-"), state = TestFolders.Create("linked-list-state-");
    private readonly List<Window> windows = [];

    /// <summary>One window's imports of the folder.</summary>
    private sealed class Window
    {
        public Steered Steered { get; } = new();

        public ConcurrentQueue<WorkspaceImportSession> Sessions { get; } = [];

        public ConcurrentQueue<BuildInputWatcher> Watched { get; } = [];

        public ConcurrentQueue<string> Said { get; } = [];

        public LinkedImports Imports { get; }

        public int Watchers => Watched.Count(watcher => !watcher.IsDisposed);

        /// <param name="root">The folder.</param>
        /// <param name="state">Where its models and the list are kept.</param>
        /// <param name="debounce">How long after the last change of a build file it imports by itself.</param>
        public Window(string root, string state, TimeSpan debounce)
        {
            Imports = new(root, () => new Asking(Steered), Path.Combine(state, WorkspaceModelCache.FileName), debounce)
            {
                Made = session => { session.Watching = Watched.Enqueue; Sessions.Enqueue(session); },
            };
            Imports.Said += Said.Enqueue;
        }

        public WorkspaceSlice? At(string folder) => Imports.View.Slices.SingleOrDefault(slice => PathNames.Same(slice.Root, LinkAdmission.Folder(folder)));

        public KeptLink Kept(string folder) => Imports.Links.Single(link => PathNames.Same(link.Build!.Root, LinkAdmission.Folder(folder)));

        /// <summary>Answers the next evaluation, which must be of that folder.</summary>
        public async Task AnswerAsync(string folder, string task = "one", string[]? builds = null, string file = "pom.xml")
        {
            Asked asked = await Steered.NextAsync();
            Assert.Equal(LinkAdmission.Folder(folder), LinkAdmission.Folder(asked.Root), PathNames.Comparer);
            asked.Answer(Answer(asked, task, builds, file));
        }
    }

    public ValueTask InitializeAsync()
    {
        foreach (string folder in new[] { root, In("a"), In("b"), In("shared") })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "pom.xml"), "<project/>");
        }
        WorkspaceTrust.Trust(root);
        return default;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (Window window in windows) await window.Imports.DisposeAsync();
        WorkspaceTrust.TakeBack(root);
        TestFolders.Delete(root);
        TestFolders.Delete(state);
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private string In(string folder) => Path.Combine(root, folder);

    private string List => Path.Combine(state, LinkedBuildRegistry.FileName);

    private string[] Caches => [.. Directory.EnumerateFiles(state, LinkedImports.CachePrefix + "*.json")];

    private Window New(TimeSpan? debounce = null)
    {
        windows.Add(new(root, state, debounce ?? TimeSpan.FromMilliseconds(1)));
        return windows[^1];
    }

    /// <summary>A window with the folder open and both builds linked, each with its model and that kept.</summary>
    private async Task<Window> LinkedAsync(string[]? builds = null)
    {
        Window window = New();
        Task<WorkspaceSnapshot?> opening = window.Imports.OpenAsync(Cancel);
        await window.AnswerAsync(root);
        Assert.NotNull(await opening.WaitAsync(Soon, Cancel));
        foreach (string folder in new[] { In("a"), In("b") })
        {
            Assert.Null((await window.Imports.LinkAsync(folder, null, Cancel)).Refusal);
            await window.AnswerAsync(folder, builds: builds);
            await Wait.UntilAsync(() => window.At(folder) is not null);
        }
        await Wait.UntilAsync(() => Caches.Length == 2 && window.Watchers == 2);
        return window;
    }

    /// <summary>Another window on the folder, with what the first one kept.</summary>
    private async Task<Window> AnotherAsync(TimeSpan? debounce = null)
    {
        Window window = New(debounce);
        Assert.NotNull(await window.Imports.OpenAsync(Cancel).WaitAsync(Soon, Cancel));
        await Wait.UntilAsync(() => window.Watchers == 2 && window.At(In("a")) is not null && window.At(In("b")) is not null);
        Assert.False(window.Steered.IsAsked);
        return window;
    }

    [Theory]
    [InlineData("import")]
    [InlineData("reload")]
    [InlineData("answer")]
    [InlineData("keep")]
    public async Task WhatOneWindowUnlinksComesBackFromNoOther(string when)
    {
        Window one = await LinkedAsync(), two = await AnotherAsync();
        WorkspaceSlice own = two.At(root)!, stays = two.At(In("b"))!;
        using ManualResetEventSlim keeping = new(), keep = new();
        if (when == "keep") two.Sessions.Single(session => PathNames.Same(session.State.Current!.Root, LinkAdmission.Folder(In("a")))).Replacing = _ => { keeping.Set(); Assert.True(keep.Wait(Soon)); };
        Task refresh = Task.CompletedTask;
        if (when is "answer" or "keep") refresh = two.Imports.ReloadAsync(two.Kept(In("a")), Cancel);
        if (when == "keep")
        {
            await two.AnswerAsync(In("a"), "two");
            await Wait.UntilAsync(() => keeping.IsSet);
        }
        Asked? asked = when == "answer" ? await two.Steered.NextAsync() : null;

        Assert.Null(await one.Imports.UnlinkAsync(one.Kept(In("a")), Cancel));
        Assert.Single(Caches);
        switch (when)
        {
            case "import":
                Task<WorkspaceSnapshot?> import = two.Imports.ImportAsync(Cancel);
                await two.AnswerAsync(root);
                await import.WaitAsync(Soon, Cancel);
                own = two.At(root)!;
                break;
            case "reload":
                refresh = two.Imports.ReloadAsync(two.Kept(In("a")), Cancel);
                break;
            case "answer":
                asked!.Answer(Answer(asked, "two"));
                break;
            case "keep":
                keep.Set();
                break;
        }
        await refresh.WaitAsync(Soon, Cancel);
        if (when == "keep") await two.Imports.ReloadAsync(two.Kept(In("a")), Cancel).WaitAsync(Soon, Cancel);
        await Wait.UntilAsync(() => two.Watchers == 1);
        Assert.False(two.Steered.IsAsked);
        Assert.Equal("b", Assert.Single(two.Imports.Links).Name);
        Assert.Null(two.At(In("a")));
        Assert.Same(own, two.At(root));
        Assert.Same(stays, two.At(In("b")));
        Assert.Single(Caches);

        // What stays linked is imported and kept as before.
        string before = File.ReadAllText(Caches[0]);
        Task again = two.Imports.ReloadAsync(two.Kept(In("b")), Cancel);
        await two.AnswerAsync(In("b"), "three");
        await again.WaitAsync(Soon, Cancel);
        await Wait.UntilAsync(() => two.At(In("b"))!.Snapshot!.Modules[0].Tasks.Contains("three") && Wait.TextOf(Caches[0]) is { } text && text != before);
    }

    /// <summary>Of two links with a build in common the first in the list has it. Linked in the other order by one window, it is the other's in both.</summary>
    [Fact]
    public async Task TheOrderOfTheListIsEachWindows()
    {
        Window one = await LinkedAsync([LinkAdmission.Folder(In("shared"))]), two = await AnotherAsync();
        Assert.Equal(["a", "b"], two.Imports.Links.Select(link => link.Name));
        Assert.Equal((SliceState.Current, SliceState.Conflict), (two.At(In("a"))!.Health.State, two.At(In("b"))!.Health.State));
        WorkspaceSnapshot had = two.At(In("a"))!.Snapshot!;

        Assert.Null(await one.Imports.UnlinkAsync(one.Kept(In("a")), Cancel));
        Assert.Null((await one.Imports.LinkAsync(In("a"), null, Cancel)).Refusal);
        Task<WorkspaceSnapshot?> import = two.Imports.ImportAsync(Cancel);
        await two.AnswerAsync(root);
        await import.WaitAsync(Soon, Cancel);
        Assert.Equal(["b", "a"], two.Imports.Links.Select(link => link.Name));
        Assert.Equal((SliceState.Conflict, SliceState.Current), (two.At(In("a"))!.Health.State, two.At(In("b"))!.Health.State));
        Assert.Same(had, two.At(In("a"))!.Own.Snapshot);
        Assert.Equal([root, In("b"), In("a")], two.Imports.View.Slices.Select(slice => slice.Root), (x, y) => PathNames.Same(LinkAdmission.Folder(x!), LinkAdmission.Folder(y!)));
        Assert.Equal(2, two.Watchers);
        Assert.False(two.Steered.IsAsked);
    }

    /// <summary>A folder linked as another build than it was is another link: the one before goes with its session and the new one is imported. The
    /// other window hears of it as it imports, which then finds the model the first one kept, or as a build file of the link changes, which may be
    /// before there is one: then it evaluates the new link itself. Its own watcher tells of nothing here, as when that does is not the test's to say.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEntryThatChangedIsAnotherLink(bool changed)
    {
        Window one = await LinkedAsync(), two = await AnotherAsync(TimeSpan.FromHours(1));
        Assert.Null(await one.Imports.UnlinkAsync(one.Kept(In("a")), Cancel));
        File.Delete(Path.Combine(In("a"), "pom.xml"));
        File.WriteAllText(Path.Combine(In("a"), "settings.gradle"), "");
        Assert.Null((await one.Imports.LinkAsync(In("a"), null, Cancel)).Refusal);
        if (changed)
        {
            // What a change of the link's build file has the window do.
            await two.Imports.ReloadAsync(two.Kept(In("a")), Cancel).WaitAsync(Soon, Cancel);
            await two.AnswerAsync(In("a"), file: "settings.gradle");
        }
        await one.AnswerAsync(In("a"), file: "settings.gradle");
        await Wait.UntilAsync(() => Caches.Length == 2);
        Task<WorkspaceSnapshot?> import = two.Imports.ImportAsync(Cancel);
        await two.AnswerAsync(root);
        await import.WaitAsync(Soon, Cancel);
        await Wait.UntilAsync(() => two.At(In("a")) is { Key.System: JvmBuildSystem.Gradle, Health.State: SliceState.Current } && two.Watchers == 2);
        Assert.Equal(JvmBuildSystem.Gradle, two.Kept(In("a")).Build!.System);
        Assert.Equal(3, two.Sessions.Count);
        Assert.False(two.Steered.IsAsked);
    }

    [Theory]
    [InlineData("{", "is damaged")]
    [InlineData("""{"version":99,"links":[]}""", "another version")]
    public async Task AListThatBreaksWhileTheFolderIsOpenLinksNothingUntilItIsRepaired(string text, string why)
    {
        Window window = await LinkedAsync();
        WorkspaceSnapshot own = window.Imports.Snapshot!;
        string good = File.ReadAllText(List);
        string[] caches = Caches;
        File.WriteAllText(List, text);
        await window.Imports.ReloadAsync(window.Kept(In("a")), Cancel).WaitAsync(Soon, Cancel);
        Assert.Empty(window.Imports.Links);
        Assert.Contains(why, window.Imports.View.ListProblem, StringComparison.Ordinal);
        WorkspaceSlice left = Assert.Single(window.Imports.View.Slices);
        Assert.Equal((own, SliceState.Current), (left.Snapshot, left.Health.State));
        Assert.Same(own, window.Imports.Snapshot);
        await Wait.UntilAsync(() => window.Watchers == 0 && window.Said.Any(line => line.Contains(why, StringComparison.Ordinal)));
        Assert.Equal(text, File.ReadAllText(List));
        Assert.Equal(caches, Caches);

        File.WriteAllText(List, good);
        Task<WorkspaceSnapshot?> import = window.Imports.ImportAsync(Cancel);
        await window.AnswerAsync(root);
        await import.WaitAsync(Soon, Cancel);
        await Wait.UntilAsync(() => window.At(In("a"))?.Snapshot is not null && window.At(In("b"))?.Snapshot is not null);
        Assert.Null(window.Imports.View.ListProblem);
        Assert.False(window.Steered.IsAsked);
    }

    /// <summary>A list that is held for a moment, as one is that another window writes anew, takes no link away.</summary>
    [Fact]
    public async Task AListThatIsHeldForAMomentKeepsItsLinks()
    {
        Window window = await LinkedAsync();
        FileStream held = new(List, FileMode.Open, FileAccess.Read, FileShare.None);
        using Timer freed = new(_ => held.Dispose(), null, 50, Timeout.Infinite);
        Task<WorkspaceSnapshot?> import = window.Imports.ImportAsync(Cancel);
        await window.AnswerAsync(root);
        await import.WaitAsync(Soon, Cancel);
        Assert.Equal(["a", "b"], window.Imports.Links.Select(link => link.Name));
        Assert.Null(window.Imports.View.ListProblem);
    }

    /// <summary>A close waits for what lets go of a link, though the link is in no list any more.</summary>
    [Theory]
    [InlineData("unlink")]
    [InlineData("trust")]
    public async Task ACloseWaitsForASessionThatWasLetGo(string how)
    {
        Window window = await LinkedAsync();
        using ManualResetEventSlim keeping = new(), keep = new();
        window.Sessions.First().Replacing = _ => { keeping.Set(); Assert.True(keep.Wait(Soon)); };
        Task reload = window.Imports.ReloadAsync(window.Kept(In("a")), Cancel), ending = Task.CompletedTask;
        await window.AnswerAsync(In("a"), "two");
        await Wait.UntilAsync(() => keeping.IsSet);
        string kept = string.Concat(Caches.Order(StringComparer.Ordinal).Select(File.ReadAllText));
        if (how == "unlink") ending = window.Imports.UnlinkAsync(window.Kept(In("a")), Cancel);
        else WorkspaceTrust.TakeBack(root);
        await Wait.UntilAsync(() => how == "trust" ? window.At(In("a"))!.Health.State == SliceState.Untrusted : window.Imports.Links.Count == 1);
        Task closing = window.Imports.DisposeAsync().AsTask();
        // Of the one whose model is being kept the watcher before goes after that.
        await Wait.UntilAsync(() => window.Watchers == 1);
        Assert.False(SpinWait.SpinUntil(() => closing.IsCompleted, TimeSpan.FromMilliseconds(300)));
        keep.Set();
        await Task.WhenAll(closing, ending, reload).WaitAsync(Soon, Cancel);
        if (how == "trust") Assert.Equal(kept, string.Concat(Caches.Order(StringComparer.Ordinal).Select(File.ReadAllText)));
        else Assert.Single(Caches);
    }

    /// <summary>A change of the list under way as the folder closes is waited for, and writes nothing any more; one that does not end is waited for no longer than the limit.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ACloseWaitsForAChangeOfTheList(bool ends)
    {
        Window window = await LinkedAsync();
        File.Copy(List, List + ".before");
        Directory.CreateDirectory(In("c"));
        File.WriteAllText(Path.Combine(In("c"), "pom.xml"), "<project/>");
        using ManualResetEventSlim writing = new(), write = new();
        window.Imports.Registry!.Writing = () => { writing.Set(); Assert.True(write.Wait(Soon * 3)); };
        if (!ends) window.Imports.ClosesWithin = TimeSpan.FromMilliseconds(200);
        Task<LinkDecision> linking = window.Imports.LinkAsync(In("c"), null, Cancel);
        await Wait.UntilAsync(() => writing.IsSet);
        Task closing = window.Imports.DisposeAsync().AsTask();
        await Wait.UntilAsync(() => window.Watchers == 0);
        if (ends) Assert.False(SpinWait.SpinUntil(() => closing.IsCompleted, TimeSpan.FromMilliseconds(300)));
        else await closing.WaitAsync(Soon, Cancel);
        write.Set();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => linking.WaitAsync(Soon, Cancel));
        await closing.WaitAsync(Soon, Cancel);
        Assert.Equal(File.ReadAllText(List + ".before"), File.ReadAllText(List));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => window.Imports.UnlinkAsync(new LinkedBuildRegistry(List).Read().Links[0], Cancel));
    }

    [Fact]
    public async Task FilesOfNoLinkGoHoweverManyThereAre()
    {
        Window window = await LinkedAsync();
        string[] kept = Caches;
        await window.Imports.DisposeAsync();
        for (int at = 0; at < 3 * LinkedImports.SweptAtOnce + 1; at++) File.WriteAllText(Path.Combine(state, $"{LinkedImports.CachePrefix}{at:x32}.json"), "{}");
        await AnotherAsync();
        Assert.Equal(kept.Order(StringComparer.Ordinal), Caches.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("mvn -Dpassword=hunter2 -DskipTests", "mvn -Dpassword=(withheld) -DskipTests")]
    [InlineData("from https://me:hunter2@repo.example/m2?sig=hunter2 (repo)", "from https://repo.example/m2 (repo)")]
    [InlineData("curl --auth-token hunter2 -v", "curl --auth-token (withheld) -v")]
    [InlineData("Authorization: Bearer hunter2", "Authorization: (withheld)")]
    [InlineData("Authorization: Bearer (withheld)", "Authorization: Bearer (withheld)")]
    [InlineData("--token password=hunter2 -v", "--token password=(withheld) -v")]
    [InlineData("bad ghp_hunter2ABCDEFGH01234 given", "bad (withheld) given")]
    [InlineData("jwt eyJhbGciOiJI.eyJzdWIiOiIx.c2ln!", "jwt (withheld)!")]
    [InlineData("Could not resolve commons-io:commons-io:2.16.1 in https://repo.example/m2 (12:30)", "Could not resolve commons-io:commons-io:2.16.1 in https://repo.example/m2 (12:30)")]
    [InlineData("Unexpected token ';' at line 3; --token-file is missing", "Unexpected token ';' at line 3; --token-file is missing")]
    [InlineData("HEAD is 4b825dc642cb6eb9a060e54bf8d69288fbee4904", "HEAD is 4b825dc642cb6eb9a060e54bf8d69288fbee4904")]
    public void WhatABuildToolSaysLosesItsSecretsAlone(string said, string left)
    {
        Assert.Equal(left, Secrets.Withheld(said));
        Assert.Equal(left, Secrets.Withheld(left));
    }

    /// <summary>What a build prints may be one word of any length: it is looked through once, not once for each letter, or each name or address in it.</summary>
    [Theory]
    [InlineData("x")]
    [InlineData("key")]
    [InlineData("-token")]
    [InlineData("--password-")]
    [InlineData("a://")]
    [InlineData("://a:")]
    [InlineData("-P.")]
    [InlineData("a?token")]
    [InlineData("eyJabcdefgh-")]
    public void ALongWordIsLookedThroughOnce(string part)
    {
        string word = string.Concat(Enumerable.Repeat(part, 200_000 / part.Length));
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.EndsWith(" password=(withheld)", Secrets.Withheld(word + " password=hunter2"), StringComparison.Ordinal);
        Assert.EndsWith(" password=(withheld)", Secrets.WithoutSure(word + " password=hunter2"), StringComparison.Ordinal);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 5);
    }

    [Fact]
    public void ALinksWordsLoseEveryToken() =>
        Assert.Equal("bad (withheld) for D:\\work\\customer360integrationservice2026", Secrets.WithoutTokens("bad 4b825dc642cb6eb9a060e54bf8d69288fbee4904 for D:\\work\\customer360integrationservice2026"));
}
