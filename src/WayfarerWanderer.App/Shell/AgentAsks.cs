// From Passenger fe0437b18 src/Passenger.App/AgentAsks.cs, MIT (notices/Passenger/LICENSE): minimal scope tracking
// for attached agent calls so nothing an agent starts takes the person's keys, hides the window holding them, or moves
// their caret in the editor or terminal they are typing in.

namespace WayfarerWanderer.App.Shell;

/// <summary>Marks an async flow as belonging to an attached agent working beside the person so tool windows, terminals,
/// debugger stops, and editor navigation leave the person's typing focus and caret alone.</summary>
public static class AgentAsks
{
    private static readonly AsyncLocal<bool> beside = new();
    private static readonly AsyncLocal<ActionRefusal?> acting = new();

    /// <summary>Whether the current async flow is an attached agent's call (or a stop of a program it last set going).</summary>
    public static bool Beside => beside.Value;

    /// <summary>Marks the rest of the current async flow as an attached agent's or the person's, restoring the previous
    /// value when disposed.</summary>
    public static Scope Begin(bool agents)
    {
        bool previous = beside.Value;
        beside.Value = agents;
        return new Scope(previous);
    }

    /// <summary>Marks the rest of the current async flow as an attached agent's or the person's (for handlers that hear
    /// events later in the flow of whoever started the work).</summary>
    public static void Go(bool agents) => beside.Value = agents;

    /// <summary>Records any refusal raised while an agent's <c>ide_action</c> runs (such as trying to hide the window
    /// holding the person's keys).</summary>
    internal static ActionScope Act()
    {
        ActionRefusal next = new();
        ActionRefusal? previous = acting.Value;
        acting.Value = next;
        return new ActionScope(previous, next);
    }

    /// <summary>Returns true when this flow is an attached agent's and <paramref name="held"/> is true, leaving what has
    /// the person's keys as it stands and recording the refusal when an agent's action is running.</summary>
    public static bool LeavesKeys(bool held)
    {
        if (!beside.Value || !held)
        {
            return false;
        }
        if (acting.Value is { } act)
        {
            act.Refused ??= Refusals.PersonsKeys;
        }
        return true;
    }

    public readonly struct Scope(bool previous) : IDisposable
    {
        public void Dispose() => beside.Value = previous;
    }

    internal sealed class ActionRefusal
    {
        public string? Refused { get; set; }
    }

    internal readonly struct ActionScope(ActionRefusal? previous, ActionRefusal current) : IDisposable
    {
        public string? Refused => current.Refused;

        public void Dispose() => acting.Value = previous;
    }
}
