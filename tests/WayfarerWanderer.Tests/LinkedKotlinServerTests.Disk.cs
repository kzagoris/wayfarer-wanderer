using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// When the Kotlin server is left alone: it has the very workspace, took it, and would read nothing else on the disk.
public sealed partial class LinkedKotlinServerTests
{
    private int looked, made, put;

    /// <summary>How often it was looked at the disk, a workspace was made, one was put before a server, and a running one was asked to read it.</summary>
    private (int Looked, int Made, int Put, int Asked) Done => (looked, made, put, stand.Asked("intellij/reloadWorkspace"));

    /// <summary>One build, or with a link: the module core of the last of them has a library, a compiler plugin and a folder that is generated. Answers its folder.</summary>
    private async Task<string> OpenOnDiskAsync(bool hasLink)
    {
        string of = hasLink ? "a" : ".";
        Directory.CreateDirectory(In(of));
        foreach (string jar in new[] { hasLink ? "a.jar" : "own.jar", "plugin.jar" }) File.WriteAllText(In(of, jar), "a jar");
        builds.As = snapshot =>
        {
            JvmModule core = snapshot.Modules[0];
            JvmSourceSet main = core.SourceSets[0];
            return snapshot with { Modules = [core with { SourceSets = [main with { Roots = [.. main.Roots, new(Path.Combine(core.Root, "generated"), JvmSourceKind.Generated)] }],
                Compilations = [core.Compilations[0] with { Kotlin = core.Compilations[0].Kotlin! with { PluginClasspath = [Path.Combine(snapshot.Root, "plugin.jar")] } }] }] };
        };
        await OpenAsync(true, hasLink ? ["a"] : []);
        File.WriteAllText(In(of, "core", "src", "Main.kt"), "class Main\n");
        (Models.Looked, Models.Projected, Models.Asking) = (() => Interlocked.Increment(ref looked), () => Interlocked.Increment(ref made), () => Interlocked.Increment(ref put));
        return of;
    }

    private async Task ImportAgainAsync(string of)
    {
        ImportsTaken before = imports!.Taken;
        if (of == ".") await imports.ImportAsync(Cancel);
        else await imports.ReloadAsync(imports.Links.Single(kept => PathNames.Same(kept.Build!.Root, LinkAdmission.Folder(In(of)))), Cancel);
        await Wait.UntilAsync(() => !imports.Taken.IsSame(before) && imports.View.Slices.All(slice => slice.Snapshot is not null), "the build to be read again");
    }

    private async Task GiveAsync()
    {
        Assert.False(await Session.ReloadKotlinAsync(client!, imports!.Snapshot!, Cancel).WaitAsync(Longest, Cancel));
        await SettledAsync();
        Assert.False(Session.KotlinIsBehind(client!));
    }

    /// <summary>A model that was given as the server was asked something is not given once more by whoever comes to give it; the next reading of the build is another matter, though it finds the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatWasCaughtUpWithIsNoWordOnTheNextReading(bool hasLink)
    {
        string of = await CatchUpAsync(hasLink, null);
        Assert.Equal((2, 2, 2, 1), Done);
        await GiveAsync();
        Assert.Equal((2, 2, 2, 1), Done);
        WorkspaceSnapshot had = Slice(of)!.Snapshot!;
        File.WriteAllText(In(of, "plugin.jar"), "a longer jar");
        await ImportAgainAsync(of);
        Assert.Same(had, Slice(of)!.Snapshot);
        await GiveAsync();
        Assert.Equal((3, 3, 3, 2), Done);
    }

    /// <summary>One that could not be given as the server was asked is given by whoever comes to, before that is known or after.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhatCouldNotBeCaughtUpWithIsGivenByTheNext(bool isKnownByThen)
    {
        TaskCompletionSource fail = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (isKnownByThen) fail.SetException(new IOException("The disk is full."));
        await CatchUpAsync(false, fail.Task);
        if (!isKnownByThen) Assert.True(Now.IsWorking);
        else await SettledAsync();
        Task<bool> giving = Session.ReloadKotlinAsync(client!, imports!.Snapshot!, Cancel);
        if (!isKnownByThen)
        {
            await Wait.ForAsync(TimeSpan.FromMilliseconds(200), "for the second to wait for the first", Cancel);
            Models.Writing = null;
            fail.SetException(new IOException("The disk is full."));
        }
        await giving.WaitAsync(Longest, Cancel);
        await SettledAsync();
        Assert.Equal(("newer", 1, Now.Asked), (stand.Has, Done.Asked, Now.InForce));
    }

    /// <summary>A running server is behind by a library, and has what is newest given as it is asked something. Answers the folder of the build.</summary>
    /// <param name="hasLink">Whether that is a linked one.</param>
    /// <param name="fails">What the writing waits for, once.</param>
    private async Task<string> CatchUpAsync(bool hasLink, Task? fails)
    {
        string of = await OpenOnDiskAsync(hasLink);
        await StartAsync();
        await SettledAsync();
        Assert.Equal((1, 1, 1, 0), Done);
        builds.Libraries[LinkAdmission.Folder(In(of))] = "newer";
        await ImportAgainAsync(of);
        Assert.True(Models.IsBehind);
        TaskCompletionSource begun = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (fails is not null)
            Models.Writing = async () =>
            {
                Models.Writing = null;
                begun.TrySetResult();
                await fails;
            };
        Task asked = client!.WaitForModelAsync(Cancel);
        if (fails is null) await asked.WaitAsync(Longest, Cancel);
        else
        {
            UnawaitedWork.Observe(asked);
            await begun.Task.WaitAsync(Longest, Cancel);
        }
        return of;
    }

    /// <summary>With nothing linked too, no server is asked to read a model whose folder lost its trust, or that was given up, while the disk was looked at.</summary>
    [Theory]
    [InlineData("kept", 1)]
    [InlineData("untrusted", 0)]
    [InlineData("untrusted for a moment", 0)]
    [InlineData("cancelled", 0)]
    public async Task OneBuildIsGivenOnlyWhileItStands(string then, int times)
    {
        string of = await OpenOnDiskAsync(false);
        await StartAsync();
        await SettledAsync();
        builds.Libraries[LinkAdmission.Folder(In(of))] = "newer";
        await ImportAgainAsync(of);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        int held = 0;
        Models.Looked = () =>
        {
            if (Interlocked.Increment(ref held) > 1) return;
            if (then == "cancelled") stop.Cancel();
            if (then.StartsWith("untrusted", StringComparison.Ordinal)) WorkspaceTrust.TakeBack(root);
            if (then == "untrusted for a moment") WorkspaceTrust.Trust(root);
        };
        Exception? ended = await Record.ExceptionAsync(() => Session.ReloadKotlinAsync(client!, imports!.Snapshot!, stop.Token));
        await SettledAsync();
        Assert.Equal((1, then == "cancelled"), (held, ended is OperationCanceledException));
        Assert.Equal((times, times), (Done.Asked, (int)Models.Requests - 1));
    }

    private Task SettledAsync() => Wait.UntilAsync(() => Now is { IsWorking: false }, "the server to be left", () => Now.ToString());

    public static TheoryData<string, bool> OnDisk
    {
        get
        {
            TheoryData<string, bool> rows = [];
            foreach (string what in new[] { "jar length", "jar time", "plugin", "generated", "source added", "source gone" })
                foreach (bool hasLink in new[] { false, true }) rows.Add(what, hasLink);
            return rows;
        }
    }

    /// <summary>A build that is found the same has the disk looked at, and is given again, once, only where that is another.</summary>
    [Theory]
    [MemberData(nameof(OnDisk))]
    public async Task TheSameModelIsGivenAgainOnlyWhereTheDiskIsAnother(string what, bool hasLink)
    {
        string of = await OpenOnDiskAsync(hasLink), jar = In(of, hasLink ? "a.jar" : "own.jar"), plugin = In(of, "plugin.jar");
        await StartAsync();
        await SettledAsync();
        Assert.Equal((1, 1, 1, 0), Done);
        WorkspaceSnapshot had = Slice(of)!.Snapshot!;
        await ImportAgainAsync(of);
        Assert.Same(had, Slice(of)!.Snapshot);
        await GiveAsync();
        Assert.Equal((2, 1, 1, 0), Done);
        Assert.Equal(Now.Asked, Now.InForce);

        DateTime time = File.GetLastWriteTimeUtc(jar);
        if (what == "jar length")
        {
            File.WriteAllText(jar, "a longer jar");
            File.SetLastWriteTimeUtc(jar, time);
        }
        else if (what == "jar time") File.SetLastWriteTimeUtc(jar, time.AddSeconds(1));
        else if (what == "plugin") File.WriteAllText(plugin, "a longer jar");
        else if (what == "generated") Directory.CreateDirectory(In(of, "core", "generated"));
        else if (what == "source added") File.WriteAllText(In(of, "core", "src", "Behind.kt"), "class Behind\n");
        else File.Delete(In(of, "core", "src", "Main.kt"));
        await ImportAgainAsync(of);
        Assert.Same(had, Slice(of)!.Snapshot);
        await GiveAsync();
        Assert.Equal((3, 2, 2, 1), Done);
        await ImportAgainAsync(of);
        await GiveAsync();
        Assert.Equal((4, 2, 2, 1), Done);
        Assert.Equal((Now.Asked, null), (Now.InForce, Now.Reason));
    }

    /// <summary>What cannot be read may be another: the server is given its model each time, and is left alone once it was given it with all of the disk known.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFolderThatCannotBeReadLeavesNothingOut(bool hasLink)
    {
        string of = await OpenOnDiskAsync(hasLink);
        Directory.CreateDirectory(In(of, "core", "src", "p"));
        await StartAsync();
        async Task AgainAsync(int asked)
        {
            await ImportAgainAsync(of);
            await GiveAsync();
            Assert.Equal(asked, Done.Asked);
        }
        await AgainAsync(0);
        using (new HiddenFromAll(In(of, "core", "src", "p")))
        {
            await AgainAsync(1);
            await AgainAsync(2);
        }
        await AgainAsync(3);
        await AgainAsync(3);
    }

    /// <summary>A file written as the workspace is made is one the server may not have read.</summary>
    [Fact]
    public async Task WhatIsWrittenAsTheWorkspaceIsMadeIsAnotherDiskTheNextTime()
    {
        string of = await OpenOnDiskAsync(hasLink: true);
        Models.Projected = () => File.WriteAllText(In(of, "core", "src", "Meanwhile.kt"), "class Meanwhile\n");
        await StartAsync();
        Models.Projected = null;
        foreach (int asked in new[] { 1, 1 })
        {
            await ImportAgainAsync(of);
            await GiveAsync();
            Assert.Equal(asked, Done.Asked);
        }
    }

    /// <summary>A model the server refused is given to it again though it is the same, and once it took it no more.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AServerThatRefusedTheModelIsAskedAgain(bool hasLink)
    {
        string of = await OpenOnDiskAsync(hasLink), good = hasLink ? "own,a" : "own", bad = hasLink ? "own,bad" : "bad";
        await StartAsync();
        stand.Refuses = has => has == bad;
        builds.Libraries[LinkAdmission.Folder(In(of))] = "bad";
        await ImportAgainAsync(of);
        await GiveAsync();
        // The one before is put back each time.
        Assert.Equal([good, bad, good], reads);
        await ImportAgainAsync(of);
        await GiveAsync();
        Assert.Equal([good, bad, good, bad, good], reads);
        stand.Refuses = _ => false;
        await ImportAgainAsync(of);
        await GiveAsync();
        await ImportAgainAsync(of);
        await GiveAsync();
        Assert.Equal([good, bad, good, bad, good, bad], reads);
        Assert.Equal((bad, Now.Asked), (stand.Has, Now.InForce));
    }

    /// <summary>Trust that was taken back and given again between two equal models has the server given the model anew, each time.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrustTakenBackAndGivenAgainHasTheModelGivenAnew(bool hasLink)
    {
        string of = await OpenOnDiskAsync(hasLink);
        await StartAsync();
        await ImportAgainAsync(of);
        await GiveAsync();
        Assert.Single(reads);
        for (int time = 0; time < 2; time++)
        {
            int before = reads.Count;
            if (hasLink)
            {
                WorkspaceTrust.Decline(In("a"));
                await Wait.UntilAsync(() => Slice("a")?.Snapshot is null, "the link to go");
                await FollowAsync();
                Assert.Equal((before + 1, "own"), (reads.Count, stand.Has));
                WorkspaceTrust.Forget(In("a"));
                await Wait.UntilAsync(() => Slice("a")?.Snapshot is not null, "the link to be read again");
                await FollowAsync();
                Assert.Equal((before + 2, "own,a"), (reads.Count, stand.Has));
            }
            else
            {
                WorkspaceTrust.TakeBack(root);
                WorkspaceTrust.Trust(root);
                await imports!.ImportAsync(Cancel);
                // Its server had the project of a folder that was not trusted: only a new one is given it.
                Assert.True(await Session.ReloadKotlinAsync(client!, imports!.Snapshot!, Cancel).WaitAsync(Longest, Cancel));
                await client!.DisposeAsync();
                int hadMade = made;
                await StartAsync();
                await SettledAsync();
                Assert.Equal((before + 1, "own"), (reads.Count, stand.Has));
                Assert.True(File.Exists(Files.Single(file => Path.GetFileName(file) == KotlinWorkspaceExport.FileName)));
                Assert.InRange(made, 1, hadMade + 1);
            }
            before = reads.Count;
            await ImportAgainAsync(of);
            await GiveAsync();
            Assert.Equal(before, reads.Count);
        }
    }

    /// <summary>A server started anew reads the file, though nothing of the project is another.</summary>
    [Fact]
    public async Task ANewServerIsGivenWhatTheOneBeforeHad()
    {
        string of = await OpenOnDiskAsync(hasLink: true);
        await StartAsync();
        await ImportAgainAsync(of);
        await GiveAsync();
        Assert.Equal(["own,a"], reads);
        await client!.DisposeAsync();
        await StartAsync();
        await SettledAsync();
        Assert.Equal((2, "own,a", Now.Asked), (stand.Count, stand.Has, Now.InForce));
        Assert.Equal(["own,a", "own,a"], reads);
    }

    /// <summary>A build found the same while the server starts has the disk looked at once more after that; with none read meanwhile there is nothing to do.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AnImportDuringAStartIsLookedAtAfterIt(bool hasLink, bool isRead)
    {
        string of = await OpenOnDiskAsync(hasLink);
        TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously), go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        stand.Starting = () =>
        {
            reached.TrySetResult();
            return go.Task;
        };
        Task starting = StartAsync();
        await reached.Task.WaitAsync(Longest, Cancel);
        if (isRead) await ImportAgainAsync(of);
        go.SetResult();
        await starting;
        await SettledAsync();
        Assert.Equal(isRead, Session.KotlinIsBehind(client!));
        int before = looked;
        await FollowAsync();
        Assert.Equal((before + (isRead ? 1 : 0), 1), (looked, made));
        Assert.False(Session.KotlinIsBehind(client!));
    }

    /// <summary>A start that failed for want of a model is worth another once a build was read again, though it was found the same: what is on disk may be another. Not before.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedStartIsTriedAgainOnceABuildWasReadAgain(bool hasLink)
    {
        builds.Libraries[LinkAdmission.Folder(root)] = null;
        await OpenAsync(true);
        if (hasLink)
        {
            Build("a", null);
            await LinkAsync("a");
        }
        KotlinAnswerNotCurrentException none = await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(StartAsync);
        Assert.False(Session.KotlinHasNewerSince(none));
        await ImportAgainAsync(hasLink ? "a" : ".");
        Assert.True(Session.KotlinHasNewerSince(none));
        none = await Assert.ThrowsAsync<KotlinAnswerNotCurrentException>(StartAsync);
        Assert.False(Session.KotlinHasNewerSince(none));
        Assert.Equal(0, stand.Count);
    }

    /// <summary>A generated folder that is waited for is given once a build made it. A build that made nothing new costs not even a look, and what it writes there later is seen as the build is read again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AGeneratedFolderIsGivenOnceABuildMadeIt(bool hasLink)
    {
        string of = await OpenOnDiskAsync(hasLink), generated = In(of, "core", "generated"), file = Path.Combine(generated, "Made.kt");
        await StartAsync();
        await SettledAsync();
        async Task BuiltAsync((int, int, int, int) costs)
        {
            Assert.False(await Session.TakeBuiltAsync(Cancel));
            await SettledAsync();
            Assert.Equal(costs, Done);
        }
        async Task ReadAsync((int, int, int, int) costs)
        {
            await ImportAgainAsync(of);
            await GiveAsync();
            Assert.Equal(costs, Done);
        }
        await BuiltAsync((1, 1, 1, 0));
        Directory.CreateDirectory(generated);
        File.WriteAllText(file, "class Made\n");
        await BuiltAsync((2, 2, 2, 1));
        await BuiltAsync((2, 2, 2, 1));
        await ReadAsync((3, 2, 2, 1));
        File.WriteAllText(file, "class Made { val more = 1 }\n");
        await BuiltAsync((3, 2, 2, 1));
        await ReadAsync((4, 3, 3, 2));
        Directory.Delete(generated, true);
        await ReadAsync((5, 4, 4, 3));
        await ReadAsync((6, 4, 4, 3));
        Assert.Equal((Now.Asked, null), (Now.InForce, Now.Reason));
    }

    /// <summary>What is written while the server is asked to read its workspace is given to it the next time, once; the twin with no such write is left alone.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OfTwoWritesTheLastIsGiven(bool hasLink, bool isWrittenAgain)
    {
        string of = await OpenOnDiskAsync(hasLink), source = In(of, "core", "src", "Main.kt");
        await StartAsync();
        await SettledAsync();
        File.WriteAllText(source, "class Main { val first = 1 }\n");
        bool isAsked = false;
        Models.Asking = () =>
        {
            if (isAsked) return;
            isAsked = true;
            if (isWrittenAgain) File.WriteAllText(source, "class Main { val first = 1; val last = 2 }\n");
        };
        await ImportAgainAsync(of);
        await GiveAsync();
        Assert.Equal((true, 1), (isAsked, Done.Asked));
        for (int time = 0; time < 2; time++)
        {
            await ImportAgainAsync(of);
            await GiveAsync();
            Assert.Equal(isWrittenAgain ? 2 : 1, Done.Asked);
        }
    }
}
