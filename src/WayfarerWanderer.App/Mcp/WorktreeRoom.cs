// From Passenger 92c0fbf23 src/Passenger.App/Mcp/WorktreeRoom.cs, MIT (notices/Passenger/LICENSE): its
// variables are Wayfarer's (McpNames), and what one takes is measured on Java and Kotlin projects.
using Passenger.Core;

namespace WayfarerWanderer.App.Mcp;

/// <summary>How many Wayfarers answer agents about other worktrees at once on a machine, how
/// long each stays, and which makes room for another. Pure, but for the variables.</summary>
public static class WorktreeRoom
{
    /// <summary>The variable that gives <see cref="Idle"/> in milliseconds.</summary>
    public const string IdleVariable = McpNames.WorktreeIdleVariable;

    /// <summary>The variable that gives <see cref="Resting"/> in milliseconds.</summary>
    public const string RestingVariable = McpNames.WorktreeRestingVariable;

    /// <summary>How long one stays with no call: longer than a build or a test run an agent waits on between two, as a large
    /// project's import and index cost it more than the memory does; a value in <see cref="IdleVariable"/> that is no whole number of
    /// milliseconds above 0 is fatal.</summary>
    public static TimeSpan Idle => EnvironmentValues.Milliseconds(IdleVariable, TimeSpan.FromMinutes(20));

    /// <summary>How long one not called may still be its agent's, thinking between two calls, and makes no room for another,
    /// whoever asks for it; a value in <see cref="RestingVariable"/> is read as <see cref="Idle"/>'s is.</summary>
    public static TimeSpan Resting => EnvironmentValues.Milliseconds(RestingVariable, TimeSpan.FromMinutes(2));

    /// <summary>What one takes of a large project with Java and Kotlin in it once it has answered about its code and built it:
    /// its two language servers, its Gradle and Kotlin daemons and its own (measured: 7 to 9 GB with Kotlin, 3 GB of Java alone).</summary>
    private const long Each = 8L * 1024 * 1024 * 1024;

    /// <summary>How many run at once on a machine with this much memory, whichever agents' they are: as many as a quarter of
    /// it holds (<see cref="Each"/>), at least two, as two agents on one connection are the least there are, and at most
    /// four.</summary>
    public static int Most(long machine) => (int)Math.Clamp(machine / 4 / Each, 2, 4);

    /// <summary>Which of those that run makes room for another, whichever agents' they are, by how long each has gone with no
    /// call, null for one being called: the one unused longest, where it has rested (<see cref="Resting"/>); -1 where none
    /// has.</summary>
    public static int MakingRoom(IReadOnlyList<TimeSpan?> unused)
    {
        TimeSpan resting = Resting;
        return Enumerable.Range(0, unused.Count).Where(i => unused[i] >= resting).OrderByDescending(i => unused[i]).FirstOrDefault(-1);
    }
}
