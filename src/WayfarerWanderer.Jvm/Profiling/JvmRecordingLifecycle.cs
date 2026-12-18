namespace WayfarerWanderer.Jvm.Profiling;

/// <summary>Who owns the JVM a recording is attached to. It decides which ending actions are legal.</summary>
public enum JvmRecordingOwnership
{
    /// <summary>Wayfarer launched the program. Stopping the program is legal; detach is not.</summary>
    Launched,

    /// <summary>Wayfarer attached to a JVM it did not launch. Detach is legal; stopping the program is not.</summary>
    Attached,
}

/// <summary>Where a recording is in its life. Snapshot and stop actions move through a busy state, and a second
/// action is refused until that one finishes, except <see cref="JvmRecordingAction.StopProgram"/> during a snapshot.
/// <see cref="Stopped"/>, <see cref="ProgramStopped"/>, <see cref="Detached"/> and <see cref="ProgramExited"/> are the
/// end: nothing further is accepted.</summary>
public enum JvmRecordingState
{
    /// <summary>Recording, and accepting an action.</summary>
    Recording,

    /// <summary>A snapshot is being written. The recording continues once it finishes.</summary>
    Snapshotting,

    /// <summary>Profiling is being stopped. The program keeps running once it finishes.</summary>
    StoppingProfiling,

    /// <summary>The launched program is being stopped, after its recording is finalized.</summary>
    StoppingProgram,

    /// <summary>An attached recording is being released. The other process keeps running.</summary>
    Detaching,

    /// <summary>Profiling stopped. The program is still running. Terminal.</summary>
    Stopped,

    /// <summary>The launched program was stopped. Terminal.</summary>
    ProgramStopped,

    /// <summary>Detached from a JVM Wayfarer did not launch. Terminal.</summary>
    Detached,

    /// <summary>The program's process ended. Terminal, including when it ended during a snapshot or a stop.</summary>
    ProgramExited,
}

/// <summary>What the person (or a session finishing its work) asks of a recording.</summary>
public enum JvmRecordingAction
{
    /// <summary>Write a snapshot and keep recording (<c>JFR.dump</c>).</summary>
    GetSnapshot,

    /// <summary>Write a snapshot and stop the recording (<c>JFR.dump</c> then <c>JFR.stop</c>). The program keeps running.</summary>
    StopProfiling,

    /// <summary>Finalize the recording, then stop the program Wayfarer launched.</summary>
    StopProgram,

    /// <summary>Stop the recording and release it, without stopping a JVM Wayfarer only attached to.</summary>
    Detach,
}

/// <summary>Whether the snapshot or stop that <see cref="JvmRecordingLifecycle.Finish"/> is closing completed.</summary>
public enum JvmRecordingOutcome
{
    /// <summary>The snapshot or stop completed.</summary>
    Succeeded,

    /// <summary>The snapshot or stop did not complete. A snapshot, a stop and a detach then return to
    /// <see cref="JvmRecordingState.Recording"/> rather than a terminal state the action did not reach.</summary>
    Failed,
}

/// <summary>The result of asking a recording to move. The state is unchanged when <see cref="Accepted"/> is false.</summary>
/// <param name="State">The state after the action, or the state it was already in when the action was refused.</param>
/// <param name="Accepted">Whether the action is legal from that state and ownership.</param>
/// <param name="WhyNot">Why it was refused, or null when it was accepted.</param>
public readonly record struct JvmRecordingTransition(JvmRecordingState State, bool Accepted, string? WhyNot)
{
    public static JvmRecordingTransition Accept(JvmRecordingState state) => new(state, true, null);

    public static JvmRecordingTransition Refuse(JvmRecordingState state, string why) => new(state, false, why);
}

/// <summary>The recording's name and its legal moves. This is a pure transition model: the same state, ownership and
/// action always decide the same next state, and nothing here is stored. Callers serialize every transition under one
/// lock. <see cref="Finish"/> names the action that is closing so an abandoned snapshot finishing after
/// <see cref="JvmRecordingAction.StopProgram"/> preempted it is refused rather than closing the stop.</summary>
public static class JvmRecordingLifecycle
{
    /// <summary>The name of a recording Wayfarer starts, <c>wayfarer-&lt;id&gt;</c>, so a later <c>jcmd</c> can name it.</summary>
    public static string Name(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return IsId(id) ? Prefix + id : throw new ArgumentException("A recording id is ASCII letters, digits, '-' and '_' only.", nameof(id));
    }

    /// <summary>Whether a name is one <see cref="Name"/> makes.</summary>
    public static bool IsName(string? name) =>
        name is not null && name.StartsWith(Prefix, StringComparison.Ordinal) && IsId(name.AsSpan(Prefix.Length));

    private const string Prefix = "wayfarer-";

    private static bool IsId(ReadOnlySpan<char> id)
    {
        foreach (char c in id)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
            {
                return false;
            }
        }
        return id.Length > 0;
    }

    /// <summary>Whether the recording accepts no further action.</summary>
    public static bool IsTerminal(JvmRecordingState state) =>
        Defined(state) && state is JvmRecordingState.Stopped or JvmRecordingState.ProgramStopped
            or JvmRecordingState.Detached or JvmRecordingState.ProgramExited;

    /// <summary>Whether a snapshot or a stop is in progress. <see cref="JvmRecordingAction.StopProgram"/> may still
    /// preempt a snapshot; every other action waits.</summary>
    public static bool IsBusy(JvmRecordingState state) =>
        Defined(state) && state is JvmRecordingState.Snapshotting or JvmRecordingState.StoppingProfiling
            or JvmRecordingState.StoppingProgram or JvmRecordingState.Detaching;

    /// <summary>The move <paramref name="action"/> makes from <paramref name="state"/> for a JVM owned as
    /// <paramref name="ownership"/>. Refused actions leave the state as it was. Stop program, for a JVM Wayfarer
    /// launched, is also legal during <see cref="JvmRecordingState.Snapshotting"/>: the snapshot is abandoned and the
    /// state becomes <see cref="JvmRecordingState.StoppingProgram"/>, so a snapshot that does not return cannot block
    /// stopping the program.</summary>
    public static JvmRecordingTransition Apply(JvmRecordingState state, JvmRecordingOwnership ownership, JvmRecordingAction action)
    {
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }
        if (!Enum.IsDefined(ownership))
        {
            throw new ArgumentOutOfRangeException(nameof(ownership));
        }
        if (!Enum.IsDefined(action))
        {
            throw new ArgumentOutOfRangeException(nameof(action));
        }
        if (IsTerminal(state))
        {
            return JvmRecordingTransition.Refuse(state, "The recording has already ended.");
        }
        if (state == JvmRecordingState.Snapshotting && action == JvmRecordingAction.StopProgram)
        {
            return ownership == JvmRecordingOwnership.Launched
                ? JvmRecordingTransition.Accept(JvmRecordingState.StoppingProgram)
                : JvmRecordingTransition.Refuse(state, "Stop program only ends a program Wayfarer launched.");
        }
        if (IsBusy(state))
        {
            return JvmRecordingTransition.Refuse(state, "A snapshot or stop is already in progress.");
        }
        return action switch
        {
            JvmRecordingAction.GetSnapshot => JvmRecordingTransition.Accept(JvmRecordingState.Snapshotting),
            JvmRecordingAction.StopProfiling => JvmRecordingTransition.Accept(JvmRecordingState.StoppingProfiling),
            JvmRecordingAction.StopProgram when ownership == JvmRecordingOwnership.Launched =>
                JvmRecordingTransition.Accept(JvmRecordingState.StoppingProgram),
            JvmRecordingAction.StopProgram =>
                JvmRecordingTransition.Refuse(state, "Stop program only ends a program Wayfarer launched."),
            JvmRecordingAction.Detach when ownership == JvmRecordingOwnership.Attached =>
                JvmRecordingTransition.Accept(JvmRecordingState.Detaching),
            JvmRecordingAction.Detach =>
                JvmRecordingTransition.Refuse(state, "Detach only releases a JVM Wayfarer attached to."),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
    }

    /// <summary>The program's process ended. Legal from every state that is not already terminal, including a snapshot
    /// or a stop that has not finished, and it ends in <see cref="JvmRecordingState.ProgramExited"/>.</summary>
    public static JvmRecordingTransition ProgramExited(JvmRecordingState state)
    {
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }
        if (IsTerminal(state))
        {
            return JvmRecordingTransition.Refuse(state, "The recording has already ended.");
        }
        return JvmRecordingTransition.Accept(JvmRecordingState.ProgramExited);
    }

    /// <summary>The state once the in-progress <paramref name="action"/> has finished. Refused when
    /// <paramref name="action"/> does not match <paramref name="state"/> (for example, an abandoned snapshot returning
    /// after <see cref="JvmRecordingAction.StopProgram"/> already moved to
    /// <see cref="JvmRecordingState.StoppingProgram"/>). A snapshot returns to
    /// <see cref="JvmRecordingState.Recording"/> whether or not it was written. A failed stop or detach returns to
    /// <see cref="JvmRecordingState.Recording"/> (if the process itself ended, pass <paramref name="programExited"/>).
    /// When <paramref name="programExited"/> is set, the process ended during the work and the finish ends in
    /// <see cref="JvmRecordingState.ProgramExited"/>.</summary>
    public static JvmRecordingTransition Finish(
        JvmRecordingState state,
        JvmRecordingAction action,
        JvmRecordingOutcome outcome,
        bool programExited = false)
    {
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state));
        }
        if (!Enum.IsDefined(action))
        {
            throw new ArgumentOutOfRangeException(nameof(action));
        }
        if (!Enum.IsDefined(outcome))
        {
            throw new ArgumentOutOfRangeException(nameof(outcome));
        }
        if (programExited)
        {
            return ProgramExited(state);
        }
        if (IsTerminal(state))
        {
            return JvmRecordingTransition.Refuse(state, "The recording has already ended.");
        }
        if (!IsBusy(state))
        {
            return JvmRecordingTransition.Refuse(state, "Nothing is in progress to finish.");
        }
        if (!MatchesBusyState(state, action))
        {
            return JvmRecordingTransition.Refuse(state, "A different action is now in progress.");
        }
        return state switch
        {
            JvmRecordingState.Snapshotting => JvmRecordingTransition.Accept(JvmRecordingState.Recording),
            JvmRecordingState.StoppingProfiling when outcome == JvmRecordingOutcome.Succeeded =>
                JvmRecordingTransition.Accept(JvmRecordingState.Stopped),
            JvmRecordingState.StoppingProgram when outcome == JvmRecordingOutcome.Succeeded =>
                JvmRecordingTransition.Accept(JvmRecordingState.ProgramStopped),
            JvmRecordingState.Detaching when outcome == JvmRecordingOutcome.Succeeded =>
                JvmRecordingTransition.Accept(JvmRecordingState.Detached),
            _ => JvmRecordingTransition.Accept(JvmRecordingState.Recording),
        };
    }

    private static bool MatchesBusyState(JvmRecordingState state, JvmRecordingAction action) => (state, action) switch
    {
        (JvmRecordingState.Snapshotting, JvmRecordingAction.GetSnapshot) => true,
        (JvmRecordingState.StoppingProfiling, JvmRecordingAction.StopProfiling) => true,
        (JvmRecordingState.StoppingProgram, JvmRecordingAction.StopProgram) => true,
        (JvmRecordingState.Detaching, JvmRecordingAction.Detach) => true,
        _ => false,
    };

    private static bool Defined(JvmRecordingState state) => Enum.IsDefined(state);
}
