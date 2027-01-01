using Passenger.Core;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Mcp;

/// <summary>What Wayfarer's Model Context Protocol server is called where Passenger's says Passenger, in one place for the
/// copies of Passenger's <c>Mcp/</c> files to name: the server as an agent sees it, the variables that tune and start it,
/// and the folder the windows' sockets are in. The tools keep Passenger's names, so agents and skills written for
/// Passenger work against Wayfarer as they are.</summary>
internal static class McpNames
{
    /// <summary>The server's name, as <c>claude mcp add wayfarer</c> and the agent's tool names (<c>mcp__wayfarer__…</c>) say it.</summary>
    public const string Server = "wayfarer";

    /// <summary>The server's title, as an agent shows it.</summary>
    public const string Title = Program.Name;

    /// <summary><c>headless</c> has a call with no window start this build headless, as its own child, in the state
    /// <see cref="StateStore.Variable"/> names, never the person's installed Wayfarer (Passenger's <c>PASSENGER_START</c>).</summary>
    public const string StartVariable = "WAYFARER_START";

    /// <summary>What <c>--mcp-attach</c> tells a Wayfarer it starts for an agent, which takes it out of its own environment
    /// as it starts, so nothing it runs inherits it (Passenger's <c>PASSENGER_STARTED_FOR</c>): <c>agent</c>, or
    /// <c>worktree</c> for one with no window that answers about another worktree beside a person.</summary>
    public const string StartedForVariable = "WAYFARER_STARTED_FOR";

    /// <summary>The top of the worktree a Wayfarer is started to answer about, a full path: it trusts that alone, and opens
    /// nothing outside it (Passenger's <c>PASSENGER_WORKTREE</c>). Taken out of its environment as it starts.</summary>
    public const string WorktreeVariable = "WAYFARER_WORKTREE";

    /// <summary>How often, in milliseconds, a tool call tells its agent it is still working (Passenger's
    /// <c>PASSENGER_MCP_PROGRESS_MS</c>).</summary>
    public const string ProgressVariable = "WAYFARER_MCP_PROGRESS_MS";

    /// <summary>How long, in milliseconds, a code tool waits for JDT LS or <c>kotlin-lsp</c> and the import before it
    /// refuses (Passenger's <c>PASSENGER_MCP_SERVER_WAIT_MS</c>).</summary>
    public const string ServerLimitVariable = "WAYFARER_MCP_SERVER_WAIT_MS";

    /// <summary>Set to <c>off</c>, has a standalone <c>--mcp</c> Wayfarer start no language server on open
    /// (Passenger's <c>PASSENGER_MCP_LANGUAGE_SERVER</c>).</summary>
    public const string LanguageServerVariable = "WAYFARER_MCP_LANGUAGE_SERVER";

    /// <summary>The session file a relay hands the updated app's relay when following an in-place update on Linux or
    /// macOS (Passenger's <c>PASSENGER_RELAY_SESSION</c>).</summary>
    public const string RelaySessionVariable = "WAYFARER_RELAY_SESSION";

    /// <summary>How long, in milliseconds, a Wayfarer that answers agents about another worktree stays with no call
    /// (Passenger's <c>PASSENGER_WORKTREE_IDLE_MS</c>).</summary>
    public const string WorktreeIdleVariable = "WAYFARER_WORKTREE_IDLE_MS";

    /// <summary>How long, in milliseconds, one not called makes no room for another (Passenger's
    /// <c>PASSENGER_WORKTREE_RESTING_MS</c>).</summary>
    public const string WorktreeRestingVariable = "WAYFARER_WORKTREE_RESTING_MS";

    /// <summary>The meta key under which an answer says which worktree a call goes on to, and that marks a call sent there.</summary>
    public const string WorktreeMeta = "wayfarer-wanderer/worktree";

    /// <summary>The notification by which a window tells an agent's relay that a worktree it sent calls to is trusted no longer.</summary>
    public const string TrustTakenBack = "notifications/wayfarer-wanderer/trustTakenBack";

    /// <summary>The call by which whoever started a Wayfarer to answer about a worktree asks whether it may end: no tool an
    /// agent is shown, and answered by such a Wayfarer alone.</summary>
    public const string MayEnd = "wayfarer-wanderer/mayEnd";

    /// <summary>The folder each window's agent socket is in: the state folder's socket folder, the user's alone, which Git's
    /// askpass socket shares (<see cref="Shell.Vcs.GitAskers"/>). Read after <see cref="StateStore.NameWhole"/>, so a
    /// <see cref="StateStore.Variable"/> given by a relative path names the same folder in every process.</summary>
    public static string SocketFolder => SocketFolders.For(StateStore.DefaultRoot);
}
