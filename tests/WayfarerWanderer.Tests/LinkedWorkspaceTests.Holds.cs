using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

// The hold of several owners (WorkspaceHold): before, same, replaced and ended.
public sealed partial class LinkedWorkspaceTests
{
    private async Task ReloadAsync(LinkedImports imports, string folder, Action<Asked> answer)
    {
        Task reloading = PathNames.Same(LinkAdmission.Folder(folder), LinkAdmission.Folder(root)) ? imports.ImportAsync(Cancel) : imports.ReloadAsync(Kept(imports, folder), Cancel);
        answer(await NextAsync(folder));
        try
        {
            await reloading.WaitAsync(Soon, Cancel);
        }
        catch (InvalidDataException)
        {
            // The answer the test gave.
        }
    }

    private static string[] Of(WorkspaceHold? hold) => [.. hold!.Owners.Select(owner => owner.Name.Folder ?? ".")];

    private static HoldEnd Put(WorkspaceHold hold, ref int puts)
    {
        int done = 0;
        HoldEnd end = hold.Put(() => done++);
        puts += done;
        return end;
    }

    [Fact]
    public async Task WithNoLinkAHoldIsTheOpenedSessionsAlone()
    {
        LinkedImports imports = Imports();
        Assert.Null(imports.Hold());
        await OpenAsync(imports);
        WorkspaceImportSession.ModelHold own = imports.Own.Hold()!;
        WorkspaceHold first = imports.Hold()!;
        int puts = 0;
        Assert.True(Assert.Single(first.Owners).Hold.IsSame(own));
        Assert.Null(first.Owners[0].Name.Folder);
        Assert.True(first.IsSame(imports.Hold()!));
        Assert.Equal((own.End, own.IsReplaced, own.IsStale), (first.End, first.IsReplaced, first.IsStale));
        Assert.Equal(HoldEnd.None, Put(first, ref puts));

        // From the moment the session accepts another it is replaced, whether or not that is merged, and the next is no other than the merged one.
        WorkspaceHold? between = null;
        imports.Merging = _ => between ??= imports.Hold();
        await ReloadAsync(imports, root, asked => asked.Answer(Answer(asked, "two")));
        WorkspaceHold second = imports.Hold()!;
        Assert.Equal((HoldEnd.Replaced, true), (first.End, first.IsReplaced));
        Assert.Equal(HoldEnd.Replaced, Put(first, ref puts));
        Assert.Equal((true, false), (first.IsBefore(second), second.IsBefore(first)));
        Assert.False(first.IsSame(second));
        Assert.True(between!.IsSame(second));
        Assert.Equal(HoldEnd.None, Put(between, ref puts));
        Assert.Equal(2, puts);

        WorkspaceTrust.TakeBack(root);
        Assert.Equal(HoldEnd.Untrusted, second.End);
        Assert.Null(imports.Hold());
    }

    [Fact]
    public async Task AHoldIsReplacedByAnyOwnersNextModelAndTheOthersAreTheSame()
    {
        LinkedImports imports = await LinkedAsync();
        WorkspaceHold first = imports.Hold()!;
        int puts = 0;
        Assert.Equal([".", "a", "b"], Of(first));
        Assert.True(first.IsSame(imports.Hold()!));
        Assert.Equal((HoldEnd.None, false), (first.End, first.IsReplaced));
        Assert.Equal(HoldEnd.None, Put(first, ref puts));

        await ReloadAsync(imports, In("b"), asked => asked.Answer(Answer(asked, "two")));
        WorkspaceHold second = imports.Hold()!;
        Assert.Equal((HoldEnd.Replaced, true), (first.End, first.IsReplaced));
        Assert.Equal(HoldEnd.Replaced, Put(first, ref puts));
        Assert.Equal(1, puts);
        Assert.Equal((true, false, false), (first.IsBefore(second), second.IsBefore(first), second.IsSame(first)));
        Assert.Equal([true, true, false], first.Owners.Zip(second.Owners, (one, other) => one.Hold.IsSame(other.Hold)));
        Assert.Equal("two", Assert.Single(second.Owners[2].Snapshot.Modules).Tasks[0]);
        Assert.Equal(HoldEnd.None, Put(second, ref puts));
        Assert.Equal(2, puts);
    }

    /// <summary>Trust taken back and given again, and then an import: what ends late of the time before says nothing of it. Late is the import that was under way as trust went,
    /// the word of the loss itself, which each change of any folder's trust carries on a thread of its own, or such a word that was heard only after the model was let go of.</summary>
    [Theory]
    [InlineData("import")]
    [InlineData("word")]
    [InlineData("word of another folder")]
    public async Task WhatIsLateOfALossOfTrustSaysNothingOfTheNextImport(string late)
    {
        LinkedImports imports = Imports();
        await OpenAsync(imports);
        using ManualResetEventSlim go = new();
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        limit.CancelAfter(Soon);
        int times = 0;
        void Hold() { if (Interlocked.Increment(ref times) == 1) go.Wait(limit.Token); }
        Task first;
        if (late == "import")
        {
            BuildInputWatcher.Looking.Value = Hold;
            first = imports.ImportAsync(Cancel);
            await UntilAsync(() => Volatile.Read(ref times) == 1);
            WorkspaceTrust.TakeBack(root);
        }
        else if (late == "word of another folder")
        {
            first = Task.Run(() =>
            {
                WorkspaceTrust.TakeBack(root);
                int own = Environment.CurrentManagedThreadId;
                imports.Own.Losing = () => { if (Environment.CurrentManagedThreadId == own) Hold(); };
                WorkspaceTrust.Trust(state);
                WorkspaceTrust.TakeBack(state);
            }, Cancel);
            await UntilAsync(() => Volatile.Read(ref times) == 1);
        }
        else
        {
            // Held on this thread alone: tests that run beside this one change trust too, and each such change is heard of here.
            first = Task.Run(() =>
            {
                int own = Environment.CurrentManagedThreadId;
                imports.Own.Losing = () => { if (Environment.CurrentManagedThreadId == own) Hold(); };
                WorkspaceTrust.TakeBack(root);
            }, Cancel);
            await UntilAsync(() => Volatile.Read(ref times) == 1);
            // Another folder's trust changes meanwhile: the loss is heard of by that too.
            WorkspaceTrust.Trust(state);
            WorkspaceTrust.TakeBack(state);
        }
        await UntilAsync(() => Slice(imports, root)?.Health.State == SliceState.Untrusted);
        WorkspaceTrust.Trust(root);
        Task<WorkspaceSnapshot?> second = imports.ImportAsync(Cancel);
        // Evaluated while what is late is held still.
        Asked asked = await NextAsync(root);
        Assert.False(first.IsCompleted);
        go.Set();
        await first.WaitAsync(Soon, Cancel);
        asked.Answer(Answer(asked, "two"));
        Assert.NotNull(await second.WaitAsync(Soon, Cancel));
        await imports.SettleAsync(Cancel);
        WorkspaceSlice slice = Slice(imports, root)!;
        Assert.Equal((SliceState.Current, null, "two"), (slice.Health.State, slice.Health.Reason, slice.Snapshot?.Modules[0].Tasks[0]));
        Assert.Equal(HoldEnd.None, imports.Hold()!.End);
        // One that comes in time ends what is under way.
        Task<WorkspaceSnapshot?> third = imports.ImportAsync(Cancel);
        Asked ended = await NextAsync(root);
        WorkspaceTrust.TakeBack(root);
        ended.Answer(Answer(ended, "three"));
        Assert.Null(await third.WaitAsync(Soon, Cancel));
        Assert.Equal((SliceState.Untrusted, null), (Slice(imports, root)!.Health.State, imports.Hold()));
    }

    /// <summary>A failed reload changes what is known of the model and not the model: another revision, and the same hold.</summary>
    [Fact]
    public async Task AChangeOfHealthAloneIsTheSameHold()
    {
        LinkedImports imports = await LinkedAsync();
        WorkspaceHold first = imports.Hold()!;
        long revision = imports.View.Revision;
        await ReloadAsync(imports, In("b"), asked => asked.Fail(new InvalidDataException("no")));
        await UntilAsync(() => Slice(imports, In("b"))!.Health.State == SliceState.Stale);
        Assert.NotEqual(revision, imports.View.Revision);
        WorkspaceHold again = imports.Hold()!;
        int puts = 0;
        Assert.Equal((true, true), (first.IsSame(again), again.IsSame(first)));
        Assert.Equal((false, false), (first.IsBefore(again), again.IsBefore(first)));
        Assert.Equal((HoldEnd.None, false), (first.End, first.IsReplaced));
        Assert.True(again.IsStale);
        Assert.Equal(HoldEnd.None, Put(first, ref puts));
        Assert.Equal(1, puts);
    }

    [Fact]
    public async Task AnOwnerThatGoesLeavesTheOthersTheNextHold()
    {
        LinkedImports imports = await LinkedAsync();
        WorkspaceHold first = imports.Hold()!;
        int puts = 0;
        Assert.Null(await imports.UnlinkAsync(Kept(imports, In("a")), Cancel));
        WorkspaceHold second = imports.Hold()!;
        Assert.Equal([".", "b"], Of(second));
        // Its session is closed, and the folder is not.
        Assert.Equal((HoldEnd.Replaced, HoldEnd.Replaced, 0), (first.End, Put(first, ref puts), puts));
        Assert.True(first.IsReplaced);
        Assert.Equal((HoldEnd.None, true), (second.End, first.IsBefore(second)));

        // In conflict its session goes on, with the very model it had: the set of those shown alone tells.
        await ReloadAsync(imports, root, asked => asked.Answer(Answer(asked, "one", [LinkAdmission.Folder(In("b"))])));
        await UntilAsync(() => Slice(imports, In("b"))!.Health.State == SliceState.Conflict);
        WorkspaceHold third = imports.Hold()!;
        Assert.Equal(["."], Of(third));
        Assert.Equal((HoldEnd.Replaced, true, true), (second.End, second.IsReplaced, second.IsBefore(third)));
        Assert.True(second.Owners[1].Hold is { End: HoldEnd.None, IsReplaced: false });

        await ReloadAsync(imports, root, asked => asked.Answer(Answer(asked)));
        await UntilAsync(() => Slice(imports, In("b"))!.Snapshot is not null);
        WorkspaceHold fourth = imports.Hold()!;
        Assert.Equal([".", "b"], Of(fourth));
        Assert.Null(await imports.UnlinkAsync(Kept(imports, In("b")), Cancel));
        WorkspaceHold last = imports.Hold()!;
        Assert.Equal(["."], Of(last));
        Assert.Equal((true, HoldEnd.None), (fourth.IsBefore(last), last.End));
        Assert.Equal(HoldEnd.None, Put(last, ref puts));
        Assert.Equal(1, puts);
    }

    /// <summary>What a session accepted and the workspace has not judged yet, as it may be in conflict, is put nowhere.</summary>
    [Fact]
    public async Task AModelThatIsNotMergedYetIsPutNowhere()
    {
        LinkedImports imports = await LinkedAsync();
        WorkspaceHold first = imports.Hold()!;
        WorkspaceHold? between = null;
        HoldEnd? put = null;
        int puts = 0;
        imports.Merging = place =>
        {
            if (between is not null || place != 1) return;
            between = imports.Hold();
            put = Put(between!, ref puts);
        };
        await ReloadAsync(imports, In("a"), asked => asked.Answer(Answer(asked, "two")));
        WorkspaceHold merged = imports.Hold()!;
        Assert.Equal((HoldEnd.Replaced, 0), (put, puts));
        Assert.Equal((true, false, false), (first.IsBefore(between!), between!.IsBefore(first), between.IsSame(merged)));
        Assert.Equal((true, HoldEnd.None), (between.IsBefore(merged), Put(merged, ref puts)));
        Assert.Equal(1, puts);
    }

    [Theory]
    [InlineData("link")]
    [InlineData("opened")]
    [InlineData("close")]
    public async Task AHoldEndsWithTheTrustOfAnyOwnerAndTheFolder(string how)
    {
        LinkedImports imports = await LinkedAsync();
        WorkspaceHold hold = imports.Hold()!;
        int puts = 0;
        Assert.Equal((HoldEnd.None, HoldEnd.None), (hold.End, Put(hold, ref puts)));
        if (how == "link") WorkspaceTrust.Decline(In("a"));
        else if (how == "opened") WorkspaceTrust.TakeBack(root);
        else await imports.DisposeAsync();
        HoldEnd ended = how == "close" ? HoldEnd.Closed : HoldEnd.Untrusted;
        Assert.Equal((ended, ended, 1), (hold.End, Put(hold, ref puts), puts));
        if (how == "link")
        {
            await UntilAsync(() => Slice(imports, In("a"))!.Health.State == SliceState.Untrusted);
            WorkspaceHold next = imports.Hold()!;
            Assert.Equal([".", "b"], Of(next));
            Assert.Equal(HoldEnd.None, next.End);
        }
        else Assert.Null(imports.Hold());
    }
}
