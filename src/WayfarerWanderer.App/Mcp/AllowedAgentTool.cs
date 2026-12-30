using Passenger.Core;
using WayfarerWanderer.App.Shell.Settings;

namespace WayfarerWanderer.App.Mcp;

/// <summary>A tool the person allowed any agent to use in a folder for good (Allow Always, in the tool's question): the
/// folder, canonical, and the key the question was asked under, every tool at once (request_full_access) among them; until
/// the person takes it back in Settings' Agents page. Input to Wayfarer's own windows is never kept so.</summary>
public sealed record AllowedAgentTool(string Folder, string Tool)
{
    /// <summary>Whether the tool keyed so is allowed for good in a folder (a canonical path), and in no other, one under it neither.</summary>
    public static bool Allows(AppSettings kept, string folder, string tool) =>
        kept.AgentTools.Any(a => a.Tool == tool && PathNames.Same(a.Folder, folder));

    /// <summary>The settings with a tool allowed for good in a folder.</summary>
    public static AppSettings With(AppSettings kept, string folder, string tool) =>
        Allows(kept, folder, tool) ? kept : kept with { AgentTools = [.. kept.AgentTools, new(folder, tool)] };

    /// <summary>Those of a file that say a whole folder and a tool, each once.</summary>
    public static IReadOnlyList<AllowedAgentTool> Readable(IReadOnlyList<AllowedAgentTool>? read)
    {
        List<AllowedAgentTool> kept = [];
        foreach (AllowedAgentTool? tool in read ?? [])
        {
            if (tool is { Folder: { } folder, Tool: { } key } && !string.IsNullOrWhiteSpace(key) && Path.IsPathFullyQualified(folder)
                && !kept.Any(k => k.Tool == key && PathNames.Same(k.Folder, folder)))
            {
                kept.Add(tool);
            }
        }
        return kept;
    }
}
