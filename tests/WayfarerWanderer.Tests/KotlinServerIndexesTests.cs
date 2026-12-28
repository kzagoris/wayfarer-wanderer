using System.Text.Json;
using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>Where the Kotlin server's index of a project is kept, and which of those kept are cleared.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class KotlinServerIndexesTests
{
    private static readonly DateTime Now = new(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    /// <summary>A project's state under <paramref name="all"/> with an index of <paramref name="root"/>, a server last started for it so many days ago.</summary>
    private static string Kept(string all, string name, string? root, int days = 0)
    {
        string state = Path.Combine(all, name, "lsp", "kotlin");
        Directory.CreateDirectory(Path.Combine(state, "index", "rocks"));
        File.WriteAllText(Path.Combine(state, "index", "rocks", "1.sst"), "index");
        File.WriteAllText(Path.Combine(state, ".lock"), "");
        if (root is null) return state;
        KotlinServerIndexes.Note(state, root);
        File.SetLastWriteTimeUtc(Path.Combine(state, KotlinServerIndexes.OwnerFile), Now.AddDays(-days));
        return state;
    }

    private static string[] Left(string all) =>
        [.. Directory.GetDirectories(all).Where(project => Directory.Exists(Path.Combine(project, "lsp", "kotlin", "index"))).Select(project => Path.GetFileName(project)!).Order(StringComparer.Ordinal)];

    [Fact]
    public void AnIndexGoesWithItsProjectsFolderOrOnceItIsLongUnused()
    {
        string all = TestFolders.Create("wayfarer-indexes-"), project = TestFolders.Create("wayfarer-project-");
        string gone = Kept(all, "gone", Path.Combine(project, "deleted"));
        Kept(all, "unused", project, days: 31);
        Kept(all, "used", project, days: 29);
        Kept(all, "unnamed", null);
        Directory.CreateDirectory(Path.Combine(all, "without"));
        string beside = Path.Combine(gone, "system");
        Directory.CreateDirectory(beside);

        Assert.Equal(2, KotlinServerIndexes.ClearUnused(all, Now, Cancel));
        Assert.Equal(["unnamed", "used"], Left(all));
        Assert.True(Directory.Exists(beside), "Only the index is cleared.");
        Assert.False(Directory.Exists(Path.Combine(gone, KotlinServerIndexes.Cleared)));
        Assert.Equal(0, KotlinServerIndexes.ClearUnused(all, Now, Cancel));
    }

    [Fact]
    public void AnIndexThatAWindowHoldsIsLeftUntilItIsLetGo()
    {
        string all = TestFolders.Create("wayfarer-indexes-"), project = TestFolders.Create("wayfarer-project-");
        string state = Kept(all, "held", project, days: 31);
        using (new FileStream(Path.Combine(state, ".lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(0, KotlinServerIndexes.ClearUnused(all, Now, Cancel));
            Assert.Equal(["held"], Left(all));
        }
        Assert.Equal(1, KotlinServerIndexes.ClearUnused(all, Now, Cancel));
        Assert.Empty(Left(all));
    }

    [Fact]
    public void WhatAClearingLeftHalfDoneIsFinishedAndTheProjectsNewIndexStays()
    {
        string all = TestFolders.Create("wayfarer-indexes-"), project = TestFolders.Create("wayfarer-project-");
        string state = Kept(all, "used", project), half = Path.Combine(state, KotlinServerIndexes.Cleared);
        Directory.CreateDirectory(half);
        File.WriteAllText(Path.Combine(half, "2.sst"), "half");

        Assert.Equal(0, KotlinServerIndexes.ClearUnused(all, Now, Cancel));
        Assert.False(Directory.Exists(half));
        Assert.Equal(["used"], Left(all));
    }

    [Fact]
    public void NothingIsClearedOnceTheWindowCloses()
    {
        string all = TestFolders.Create("wayfarer-indexes-");
        Kept(all, "unused", TestFolders.Create("wayfarer-project-"), days: 31);
        Assert.Equal(0, KotlinServerIndexes.ClearUnused(all, Now, new CancellationToken(true)));
        Assert.Equal(["unused"], Left(all));
    }

    [Fact]
    public void OnlyAFolderOfProjectsStatesIsLookedThrough()
    {
        string root = TestFolders.Create("wayfarer-state-"), all = Path.Combine(root, "workspaces");
        Assert.Equal(all, KotlinServerIndexes.AllOf(Path.Combine(all, "project-1")));
        Assert.Null(KotlinServerIndexes.AllOf(Path.Combine(root, "elsewhere", "project-1")));
        Assert.Null(KotlinServerIndexes.AllOf(null));
    }

    [Fact]
    public Task AServerIsToldToKeepItsIndexInTheProjectsStateAndClearsThoseUnused() => TrustedAsync(async root =>
    {
        string all = Path.Combine(TestFolders.Create("wayfarer-state-"), "workspaces");
        Kept(all, "gone", Path.Combine(root, "deleted"));
        string cache = Path.Combine(all, "project-1"), state = Path.Combine(cache, "lsp", "kotlin");
        KotlinStandIn stand = new();
        KotlinStart start = new(stand.Install(), KotlinModelRoute.NoBuild, null);
        await using (JvmLanguageClient client = await JvmLanguageClient.StartAsync(root, "kotlin", start, Cancel, cacheRoot: cache))
        {
            Assert.Equal(Path.Combine(state, "index"), IndexIn(stand.Options(0)[0]));
            Assert.Equal(root, File.ReadAllText(Path.Combine(state, KotlinServerIndexes.OwnerFile)));
            await Wait.UntilAsync(() => Left(all).Length == 0, "the unused index to be cleared", cancel: Cancel);
            // A second window's server has a state of its own, which goes with it.
            string own;
            await using (await JvmLanguageClient.StartAsync(root, "kotlin", start, Cancel, cacheRoot: cache))
            {
                own = IndexIn(stand.Options(1)[0]);
                Assert.NotEqual(Path.Combine(state, "index"), own);
                Directory.CreateDirectory(own);
            }
            Assert.False(Directory.Exists(own));
        }
    });

    private static async Task TrustedAsync(Func<string, Task> test)
    {
        string root = TestFolders.Create("wayfarer-project-");
        WorkspaceTrust.Trust(root);
        try { await test(root); }
        finally { WorkspaceTrust.TakeBack(root); }
    }

    private static string IndexIn(string options) => JsonDocument.Parse(options).RootElement.GetProperty("indexDir").GetString()!;

    /// <summary>The installed server does as it is told: its index is in the state.</summary>
    [Fact(SkipUnless = nameof(KotlinInstalled), Skip = "kotlin-lsp is not installed.")]
    public Task TheInstalledServerKeepsItsIndexThere() => TrustedAsync(async root =>
    {
        string all = Path.Combine(TestFolders.Create("wayfarer-state-"), "workspaces");
        await File.WriteAllTextAsync(Path.Combine(root, "A.kt"), "fun greet() = 1\n", Cancel);
        string cache = Path.Combine(all, "project-1"), index = KotlinServerIndexes.Folder(Path.Combine(cache, "lsp", "kotlin"));
        await using (await JvmLanguageClient.StartAsync(root, "kotlin", new(KotlinServerInstall.Find(), KotlinModelRoute.NoBuild, null), Cancel, cacheRoot: cache))
        {
            await Wait.UntilAsync(() => Directory.Exists(index) && Directory.EnumerateFiles(index, "*", SearchOption.AllDirectories).Any(), "the server's index", cancel: Cancel, limit: TimeSpan.FromMinutes(1));
        }
    });

    public static bool KotlinInstalled => JvmLanguageServers.IsInstalled("kotlin");
}
