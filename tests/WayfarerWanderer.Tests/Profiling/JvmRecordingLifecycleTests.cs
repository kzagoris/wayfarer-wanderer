using WayfarerWanderer.Jvm.Profiling;

namespace WayfarerWanderer.Tests.Profiling;

public sealed class JvmRecordingLifecycleTests
{
    [Theory]
    [InlineData("7", "wayfarer-7")]
    [InlineData("run_1-a", "wayfarer-run_1-a")]
    public void ARecordingIsNamedWayfarerAndItsId(string id, string name)
    {
        Assert.Equal(name, JvmRecordingLifecycle.Name(id));
        Assert.Equal(name, JvmRecordingLifecycle.Name(id));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a b")]
    [InlineData("a,b")]
    [InlineData("a=b")]
    public void ARecordingIdIsOneToken(string id)
    {
        Assert.Throws<ArgumentException>(() => JvmRecordingLifecycle.Name(id));
    }

    [Fact]
    public void SnapshotAndStopAreSerializedAndOwnershipDecidesTheEnding()
    {
        AssertTransition(JvmRecordingState.Recording, JvmRecordingOwnership.Launched, JvmRecordingAction.GetSnapshot, JvmRecordingState.Snapshotting);
        AssertTransition(JvmRecordingState.Recording, JvmRecordingOwnership.Attached, JvmRecordingAction.GetSnapshot, JvmRecordingState.Snapshotting);
        AssertTransition(JvmRecordingState.Recording, JvmRecordingOwnership.Launched, JvmRecordingAction.StopProfiling, JvmRecordingState.StoppingProfiling);
        AssertTransition(JvmRecordingState.Recording, JvmRecordingOwnership.Attached, JvmRecordingAction.StopProfiling, JvmRecordingState.StoppingProfiling);
        AssertTransition(JvmRecordingState.Recording, JvmRecordingOwnership.Launched, JvmRecordingAction.StopProgram, JvmRecordingState.StoppingProgram);
        AssertTransition(JvmRecordingState.Recording, JvmRecordingOwnership.Attached, JvmRecordingAction.Detach, JvmRecordingState.Detaching);

        JvmRecordingTransition stopAttached = JvmRecordingLifecycle.Apply(JvmRecordingState.Recording, JvmRecordingOwnership.Attached, JvmRecordingAction.StopProgram);
        Assert.False(stopAttached.Accepted);
        Assert.Equal(JvmRecordingState.Recording, stopAttached.State);
        Assert.Equal("Stop program only ends a program Wayfarer launched.", stopAttached.WhyNot);

        JvmRecordingTransition detachLaunched = JvmRecordingLifecycle.Apply(JvmRecordingState.Recording, JvmRecordingOwnership.Launched, JvmRecordingAction.Detach);
        Assert.False(detachLaunched.Accepted);
        Assert.Equal("Detach only releases a JVM Wayfarer attached to.", detachLaunched.WhyNot);

        AssertTransition(JvmRecordingState.Snapshotting, JvmRecordingOwnership.Launched, JvmRecordingAction.StopProgram, JvmRecordingState.StoppingProgram);
        JvmRecordingTransition stopWhileSnapshotting = JvmRecordingLifecycle.Apply(JvmRecordingState.Snapshotting, JvmRecordingOwnership.Attached, JvmRecordingAction.StopProgram);
        Assert.False(stopWhileSnapshotting.Accepted);
        Assert.Equal("Stop program only ends a program Wayfarer launched.", stopWhileSnapshotting.WhyNot);

        foreach (JvmRecordingState busy in new[] { JvmRecordingState.Snapshotting, JvmRecordingState.StoppingProfiling, JvmRecordingState.StoppingProgram, JvmRecordingState.Detaching })
        {
            Assert.True(JvmRecordingLifecycle.IsBusy(busy));
            foreach (JvmRecordingOwnership ownership in Enum.GetValues<JvmRecordingOwnership>())
            {
                foreach (JvmRecordingAction action in Enum.GetValues<JvmRecordingAction>())
                {
                    if (busy == JvmRecordingState.Snapshotting && action == JvmRecordingAction.StopProgram)
                    {
                        continue;
                    }
                    JvmRecordingTransition refused = JvmRecordingLifecycle.Apply(busy, ownership, action);
                    Assert.False(refused.Accepted);
                    Assert.Equal(busy, refused.State);
                    Assert.Equal("A snapshot or stop is already in progress.", refused.WhyNot);
                }
            }
        }
    }

    [Fact]
    public void FinishingASnapshotReturnsToRecordingAndAStopEnds()
    {
        Assert.Equal(JvmRecordingState.Recording, JvmRecordingLifecycle.Finish(JvmRecordingState.Snapshotting, JvmRecordingAction.GetSnapshot, JvmRecordingOutcome.Succeeded).State);
        Assert.Equal(JvmRecordingState.Recording, JvmRecordingLifecycle.Finish(JvmRecordingState.Snapshotting, JvmRecordingAction.GetSnapshot, JvmRecordingOutcome.Failed).State);
        Assert.Equal(JvmRecordingState.Stopped, JvmRecordingLifecycle.Finish(JvmRecordingState.StoppingProfiling, JvmRecordingAction.StopProfiling, JvmRecordingOutcome.Succeeded).State);
        Assert.Equal(JvmRecordingState.Recording, JvmRecordingLifecycle.Finish(JvmRecordingState.StoppingProfiling, JvmRecordingAction.StopProfiling, JvmRecordingOutcome.Failed).State);
        Assert.Equal(JvmRecordingState.ProgramStopped, JvmRecordingLifecycle.Finish(JvmRecordingState.StoppingProgram, JvmRecordingAction.StopProgram, JvmRecordingOutcome.Succeeded).State);
        Assert.Equal(JvmRecordingState.Recording, JvmRecordingLifecycle.Finish(JvmRecordingState.StoppingProgram, JvmRecordingAction.StopProgram, JvmRecordingOutcome.Failed).State);
        Assert.Equal(JvmRecordingState.Detached, JvmRecordingLifecycle.Finish(JvmRecordingState.Detaching, JvmRecordingAction.Detach, JvmRecordingOutcome.Succeeded).State);
        Assert.Equal(JvmRecordingState.Recording, JvmRecordingLifecycle.Finish(JvmRecordingState.Detaching, JvmRecordingAction.Detach, JvmRecordingOutcome.Failed).State);

        JvmRecordingTransition idle = JvmRecordingLifecycle.Finish(JvmRecordingState.Recording, JvmRecordingAction.GetSnapshot, JvmRecordingOutcome.Succeeded);
        Assert.False(idle.Accepted);
        Assert.Equal("Nothing is in progress to finish.", idle.WhyNot);

        foreach (JvmRecordingState ended in new[] { JvmRecordingState.Stopped, JvmRecordingState.ProgramStopped, JvmRecordingState.Detached, JvmRecordingState.ProgramExited })
        {
            Assert.True(JvmRecordingLifecycle.IsTerminal(ended));
            Assert.False(JvmRecordingLifecycle.Finish(ended, JvmRecordingAction.GetSnapshot, JvmRecordingOutcome.Succeeded).Accepted);
            Assert.Equal("The recording has already ended.", JvmRecordingLifecycle.Finish(ended, JvmRecordingAction.StopProfiling, JvmRecordingOutcome.Failed).WhyNot);
            foreach (JvmRecordingOwnership ownership in Enum.GetValues<JvmRecordingOwnership>())
            {
                foreach (JvmRecordingAction action in Enum.GetValues<JvmRecordingAction>())
                {
                    JvmRecordingTransition refused = JvmRecordingLifecycle.Apply(ended, ownership, action);
                    Assert.False(refused.Accepted);
                    Assert.Equal(ended, refused.State);
                    Assert.Equal("The recording has already ended.", refused.WhyNot);
                }
            }
        }
    }

    [Fact]
    public void ALateAbandonedSnapshotCannotFinishStopProgram()
    {
        JvmRecordingTransition snapshotting = JvmRecordingLifecycle.Apply(JvmRecordingState.Recording, JvmRecordingOwnership.Launched, JvmRecordingAction.GetSnapshot);
        Assert.Equal(JvmRecordingState.Snapshotting, snapshotting.State);
        JvmRecordingTransition stopping = JvmRecordingLifecycle.Apply(snapshotting.State, JvmRecordingOwnership.Launched, JvmRecordingAction.StopProgram);
        Assert.True(stopping.Accepted);
        Assert.Equal(JvmRecordingState.StoppingProgram, stopping.State);

        JvmRecordingTransition lateSucceeded = JvmRecordingLifecycle.Finish(stopping.State, JvmRecordingAction.GetSnapshot, JvmRecordingOutcome.Succeeded);
        Assert.False(lateSucceeded.Accepted);
        Assert.Equal(JvmRecordingState.StoppingProgram, lateSucceeded.State);
        Assert.Equal("A different action is now in progress.", lateSucceeded.WhyNot);

        JvmRecordingTransition lateFailed = JvmRecordingLifecycle.Finish(stopping.State, JvmRecordingAction.GetSnapshot, JvmRecordingOutcome.Failed);
        Assert.False(lateFailed.Accepted);
        Assert.Equal(JvmRecordingState.StoppingProgram, lateFailed.State);
        Assert.Equal("A different action is now in progress.", lateFailed.WhyNot);

        JvmRecordingTransition stopped = JvmRecordingLifecycle.Finish(stopping.State, JvmRecordingAction.StopProgram, JvmRecordingOutcome.Succeeded);
        Assert.True(stopped.Accepted);
        Assert.Equal(JvmRecordingState.ProgramStopped, stopped.State);
    }

    [Fact]
    public void TheSameActionDecidesTheSameMove()
    {
        JvmRecordingTransition first = JvmRecordingLifecycle.Apply(JvmRecordingState.Recording, JvmRecordingOwnership.Launched, JvmRecordingAction.GetSnapshot);
        JvmRecordingTransition second = JvmRecordingLifecycle.Apply(JvmRecordingState.Recording, JvmRecordingOwnership.Launched, JvmRecordingAction.GetSnapshot);
        Assert.Equal(first, second);
        Assert.True(first.Accepted);
        Assert.Null(first.WhyNot);
    }

    [Fact]
    public void TheProgramExitingEndsASnapshotAndAStop()
    {
        foreach (JvmRecordingState live in new[]
        {
            JvmRecordingState.Recording, JvmRecordingState.Snapshotting, JvmRecordingState.StoppingProfiling,
            JvmRecordingState.StoppingProgram, JvmRecordingState.Detaching,
        })
        {
            JvmRecordingTransition exited = JvmRecordingLifecycle.ProgramExited(live);
            Assert.True(exited.Accepted);
            Assert.Equal(JvmRecordingState.ProgramExited, exited.State);
            Assert.Equal(JvmRecordingState.ProgramExited, JvmRecordingLifecycle.Finish(live, JvmRecordingAction.GetSnapshot, JvmRecordingOutcome.Failed, programExited: true).State);
            Assert.Equal(JvmRecordingState.ProgramExited, JvmRecordingLifecycle.Finish(live, JvmRecordingAction.StopProfiling, JvmRecordingOutcome.Succeeded, programExited: true).State);
        }

        JvmRecordingTransition again = JvmRecordingLifecycle.ProgramExited(JvmRecordingState.ProgramExited);
        Assert.False(again.Accepted);
        Assert.Equal("The recording has already ended.", again.WhyNot);
        Assert.False(JvmRecordingLifecycle.Finish(JvmRecordingState.ProgramExited, JvmRecordingAction.GetSnapshot, JvmRecordingOutcome.Succeeded, programExited: true).Accepted);
    }

    private static void AssertTransition(JvmRecordingState from, JvmRecordingOwnership ownership, JvmRecordingAction action, JvmRecordingState to)
    {
        JvmRecordingTransition step = JvmRecordingLifecycle.Apply(from, ownership, action);
        Assert.True(step.Accepted);
        Assert.Equal(to, step.State);
        Assert.Null(step.WhyNot);
    }
}
