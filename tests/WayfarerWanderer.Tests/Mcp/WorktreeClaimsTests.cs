using System.Diagnostics;
using Passenger.Core;
using WayfarerWanderer.App.Mcp;

namespace WayfarerWanderer.Tests;

/// <summary>The files by which every Wayfarer on the machine knows which answer agents about other worktrees: as many as there is
/// room for, one asked to make room, and those on a worktree the person removes ended.</summary>
[Collection(JvmTrustCollection.Name)]
public sealed class WorktreeClaimsTests
{
    private readonly string worktree = Path.Combine(Path.GetTempPath(), $"claimed-{Guid.NewGuid():N}");

    [Fact]
    public void NoMoreAreClaimedThanThereIsRoomForAndOneLetGoMakesRoom()
    {
        (WorktreeClaims? first, IReadOnlyList<WorktreeClaims.Claimed> before) = WorktreeClaims.Take(worktree, 2);
        using WorktreeClaims? second = WorktreeClaims.Take(worktree + "-2", 2).Taken;
        Assert.True(first is not null && second is not null && before.Count == 0);
        (WorktreeClaims? none, IReadOnlyList<WorktreeClaims.Claimed> running) = WorktreeClaims.Take(worktree + "-3", 2);
        Assert.Null(none);
        Assert.Equal([worktree, worktree + "-2"], running.OrderBy(each => each.At).Select(each => each.Worktree));
        Assert.Equal(2, WorktreeClaims.All().Count);

        // Under way it has gone no time unused; at rest it has, and it may be asked for its room.
        Assert.All(running, each => Assert.Null(each.Unused));
        first.Used(Stopwatch.GetTimestamp());
        WorktreeClaims.Claimed rests = Assert.Single(WorktreeClaims.All(), each => each.Unused is not null);
        WorktreeClaims.Ask(rests);
        Assert.True(first.Asked && WorktreeClaims.IsAsked(rests) && !second.Asked);
        WorktreeClaims.Keep(first.FilePath);
        Assert.False(first.Asked);

        first.Dispose();
        first.Used(0);
        Assert.False(File.Exists(first.FilePath), "A claim let go was written again");
        using WorktreeClaims? third = WorktreeClaims.Take(worktree + "-3", 2).Taken;
        Assert.NotNull(third);
    }

    /// <summary>However many ask at once, no more have room than there is.</summary>
    [Fact]
    public async Task OfManyThatClaimAtOnceNoMoreThanThereIsRoomForHaveIt()
    {
        using Barrier together = new(8);
        WorktreeClaims?[] taken = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Factory.StartNew(() =>
        {
            together.SignalAndWait(TestContext.Current.CancellationToken);
            return WorktreeClaims.Take($"{worktree}-{i}", 2).Taken;
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
        try
        {
            Assert.Equal(2, taken.Count(claim => claim is not null));
            Assert.Equal(2, WorktreeClaims.All().Count);
        }
        finally
        {
            Array.ForEach(taken, claim => claim?.Dispose());
        }
    }

    /// <summary>Removing a worktree ends what answers about it, and no program given the id of one that did; nothing starts on it
    /// meanwhile.</summary>
    [Fact]
    public async Task AWorktreeRemovedEndsWhatAnswersAboutItAlone()
    {
        using Process answering = Sleeping();
        using Process other = Sleeping();
        using WorktreeClaims claim = WorktreeClaims.Take(worktree, 4).Taken!;
        using WorktreeClaims elsewhere = WorktreeClaims.Take(worktree + "-2", 4).Taken!;
        claim.Started(answering);
        elsewhere.Started(other);
        // Another program given the id one had: a claim names it, but it began at another time.
        string stranger = Path.Combine(McpHost.OwnSocketFolder(), $"{Environment.ProcessId}-stranger.worktree");
        File.WriteAllText(stranger, $"1\n{other.Id}\n{other.StartTime.ToUniversalTime().AddMinutes(-1).Ticks}\n0\n{worktree}");
        try
        {
            Assert.True(WorktreeClaims.Holds(answering.Id));
            using (await WorktreeClaims.RemovingAsync(worktree))
            {
                Assert.True(WorktreeClaims.IsRemoving(worktree) && !WorktreeClaims.IsRemoving(worktree + "-2"));
                Assert.True(answering.HasExited, "What answered about the worktree removed runs on");
                Assert.False(other.HasExited, "Removing a worktree ended another program");
            }
            Assert.False(WorktreeClaims.IsRemoving(worktree));
            Assert.False(WorktreeClaims.Holds(answering.Id));
        }
        finally
        {
            File.Delete(stranger);
            other.Kill();
            answering.Kill();
        }
    }

    /// <summary>A worktree on which one may still start is not removed, and is let go again.</summary>
    [Fact]
    public async Task AWorktreeOnWhichOneMayStillStartIsNotRemoved()
    {
        using WorktreeClaims claim = WorktreeClaims.Take(worktree, 4).Taken!;
        await Assert.ThrowsAsync<IOException>(() => WorktreeClaims.RemovingAsync(worktree));
        Assert.False(WorktreeClaims.IsRemoving(worktree));
    }

    /// <summary>A file of a process that has ended, or that says nothing a claim says, claims nothing, and goes with what is stale.</summary>
    [Fact]
    public void AClaimWhoseProcessEndedIsNone()
    {
        using Process ended = Sleeping();
        ended.Kill();
        ended.WaitForExit();
        string sockets = McpHost.OwnSocketFolder();
        string[] left = [.. ((string[])[".worktree", ".removing", ".asked"]).Select(extension => Path.Combine(sockets, $"{ended.Id}-1{extension}"))];
        string garbled = Path.Combine(sockets, $"{Environment.ProcessId}-garbled.worktree");
        foreach (string file in left)
        {
            File.WriteAllText(file, file.EndsWith(".worktree", StringComparison.Ordinal) ? $"1\n0\n0\n0\n{worktree}" : worktree);
        }
        File.WriteAllText(garbled, "junk");
        try
        {
            Assert.Empty(WorktreeClaims.All());
            Assert.False(WorktreeClaims.IsRemoving(worktree));
            McpHost.RemoveStale();
            Assert.DoesNotContain(left, File.Exists);
            Assert.True(File.Exists(garbled));
        }
        finally
        {
            File.Delete(garbled);
        }
    }

    private static Process Sleeping() => OperatingSystem.IsWindows()
        ? Process.Start(new ProcessStartInfo("ping", ["-n", "120", "127.0.0.1"]) { RedirectStandardOutput = true })!
        : Process.Start("sleep", "120");
}
