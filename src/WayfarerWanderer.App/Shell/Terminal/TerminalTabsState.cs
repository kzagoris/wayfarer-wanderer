// After Passenger 464b9ec64 src/Passenger.App/Workspace/WorkspaceState.cs, MIT (notices/Passenger/LICENSE): its terminal names, in a file of their own.
using System.Text.Json.Nodes;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Shell.Terminal;

/// <summary>The names the person gave a folder's terminal tabs, in the tabs' order, which come back with a shell in each.</summary>
internal sealed record TerminalTabsState : IStateDocument<TerminalTabsState>
{
    public const string FileName = "terminal-tabs.json";

    /// <summary>The most tabs that come back.</summary>
    private const int MostTabs = 20;

    /// <summary>The longest a kept name is, as a file changed by hand may hold any.</summary>
    private const int LongestName = 200;

    public IReadOnlyList<string> Names { get; init; } = [];

    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned];

    public TerminalTabsState Clamped() => this with { Names = [.. (Names ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Take(MostTabs).Select(name => name.Length > LongestName ? name[..LongestName] : name)] };
}

/// <summary>The kept <see cref="TerminalTabsState"/> of an opened folder; in memory alone where it has no file.</summary>
internal sealed class TerminalNames(string? file)
{
    private readonly StateDocument<TerminalTabsState>? document = file is null ? null : new(file);
    private TerminalTabsState unkept = new();

    public IReadOnlyList<string> Names
    {
        get => (document?.Value ?? unkept).Names;
        set
        {
            TerminalTabsState now = ((document?.Value ?? unkept) with { Names = value }).Clamped();
            if (document is null)
            {
                unkept = now;
                return;
            }
            document.Set(now);
            // Given by hand, so seldom, and the folder's next window reads it.
            document.Flush();
        }
    }
}
