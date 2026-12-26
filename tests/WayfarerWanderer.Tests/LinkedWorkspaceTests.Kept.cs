using Passenger.Core;
using WayfarerWanderer.Jvm;

namespace WayfarerWanderer.Tests;

/// <summary>An import of one owner that finds the model it has: the workspace is the very one it was, and when it was imported is told all the same.</summary>
public sealed partial class LinkedWorkspaceTests
{
    private sealed class Hours : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 25, 14, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData("the link")]
    [InlineData("the opened folder")]
    public async Task AModelFoundAgainLeavesTheWorkspaceAndTellsWhen(string of)
    {
        Hours hours = new();
        LinkedImports imports = Imports();
        imports.Clock = hours;
        await OpenAsync(imports);
        await LinkAsync(imports, In("a"));
        string folder = of == "the link" ? In("a") : root;
        DateTimeOffset? When() => imports.Statuses.Single(build => build.IsOwn != (of == "the link")).ImportedAt;
        await UntilAsync(() => When() == hours.Now);
        await imports.SettleAsync(Cancel);
        DateTimeOffset? heard = null;
        int changed = 0;
        imports.Changed += _ => Interlocked.Increment(ref changed);
        imports.LinksChanged += () => heard = When();
        // Once more, so that whatever was still to be told of the opening is.
        hours.Now = hours.Now.AddMinutes(2);
        await ReloadAsync(imports, folder, asked => asked.Answer(Answer(asked)));
        await UntilAsync(() => heard == hours.Now);
        LinkedWorkspace before = imports.View;
        changed = 0;

        hours.Now = hours.Now.AddMinutes(2);
        await ReloadAsync(imports, folder, asked => asked.Answer(Answer(asked)));
        await UntilAsync(() => heard == hours.Now);
        Assert.Same(before, imports.View);
        Assert.Equal(0, changed);

        // One that finds another says so, and when.
        hours.Now = hours.Now.AddMinutes(2);
        await ReloadAsync(imports, folder, asked => asked.Answer(Answer(asked, "two")));
        await UntilAsync(() => heard == hours.Now && Volatile.Read(ref changed) == 1);
        Assert.Equal(before.Revision + 1, imports.View.Revision);
        Assert.Equal(imports.View.Revision, Slice(imports, folder)!.Health.LastSuccess);
    }

    /// <summary>A failure and the end of it are the owner's health alone: the model is the very one, and so is the revision it came in with.</summary>
    [Fact]
    public async Task AModelFoundAgainAfterAFailureIsCurrentAsItWas()
    {
        Hours hours = new();
        LinkedImports imports = Imports();
        imports.Clock = hours;
        await OpenAsync(imports);
        await LinkAsync(imports, In("a"));
        WorkspaceSlice had = Slice(imports, In("a"))!;
        await ReloadAsync(imports, In("a"), asked => asked.Fail(new InvalidDataException("no")));
        await UntilAsync(() => Slice(imports, In("a"))!.Health.State == SliceState.Stale);
        long failed = imports.View.Revision;
        DateTimeOffset last = hours.Now;
        DateTimeOffset? When() => imports.Statuses.Single(build => !build.IsOwn).ImportedAt;
        Assert.Equal(last, When());
        hours.Now = last.AddMinutes(2);
        await ReloadAsync(imports, In("a"), asked => asked.Answer(Answer(asked)));
        await UntilAsync(() => Slice(imports, In("a"))!.Health.State == SliceState.Current);
        Assert.Equal(failed + 1, imports.View.Revision);
        Assert.Same(had.Snapshot, Slice(imports, In("a"))!.Snapshot);
        Assert.Equal(had.Health, Slice(imports, In("a"))!.Health);
        // The end of the failure is a success of its own, by when it was.
        await UntilAsync(() => When() == hours.Now);
    }

    /// <summary>A model kept from an earlier run and older than its build files had no import of this run; the first that finds it is one.</summary>
    [Fact]
    public void AStaleModelThatIsFoundAgainHasItsFirstSuccessThen()
    {
        WorkspaceSnapshot model = Answer(new(root, 1, Cancel)).Snapshot;
        LinkedWorkspace stale = LinkedWorkspace.Of(root).With(new(0, null, model, new(SliceState.Stale, "old"), root: root));
        Assert.Null(stale.Slices[0].Health.LastSuccess);
        LinkedWorkspace found = stale.With(new(0, null, model, new(SliceState.Current), root: root));
        Assert.Equal((2L, 2L), (found.Revision, found.Slices[0].Health.LastSuccess));
        Assert.Same(found, found.With(new(0, null, model, new(SliceState.Current), root: root)));
    }
}
