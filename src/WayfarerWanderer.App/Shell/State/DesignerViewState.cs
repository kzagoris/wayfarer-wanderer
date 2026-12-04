using System.Text.Json.Nodes;
using Passenger.Core;

namespace WayfarerWanderer.App.Shell.State;

/// <summary>How each folder's designer files of one kind (.fxml, .form) were last shown (<c>Code</c>, <c>Split</c> or
/// <c>Design</c>), by the folder's path: a folder opened again shows them so. Kept by folder rather than as a list, so two
/// windows' choices merge folder by folder.</summary>
public sealed record DesignerViewState : IStateDocument<DesignerViewState>
{
    /// <summary>How many folders are kept; past it the choices are dropped, the rest shown as each kind shows at first.</summary>
    public const int Limit = 200;

    public Dictionary<string, string> Modes { get; init; } = [];

    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned];

    /// <summary>The mode chosen last for a folder, or null.</summary>
    public string? ModeOf(string folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return null;
        }
        string key = Normalize(folder);
        if (Modes.TryGetValue(key, out string? found) || Modes.TryGetValue(folder, out found))
        {
            return found;
        }
        foreach ((string existing, string mode) in Modes)
        {
            if (!string.IsNullOrEmpty(existing) && PathNames.Comparer.Equals(Normalize(existing), key))
            {
                return mode;
            }
        }
        return null;
    }

    /// <summary>With a folder's mode chosen.</summary>
    public DesignerViewState Chosen(string folder, string mode)
    {
        string key = Normalize(folder);
        Dictionary<string, string> next = new(PathNames.Comparer);
        foreach ((string existing, string value) in Modes)
        {
            if (!string.IsNullOrEmpty(existing) && !string.IsNullOrEmpty(value))
            {
                next[Normalize(existing)] = value;
            }
        }
        next[key] = mode;
        return this with { Modes = new Dictionary<string, string>(next, StringComparer.Ordinal) };
    }

    /// <summary>An entry without a folder or mode is left out; past the limit, none is kept.</summary>
    public DesignerViewState Clamped()
    {
        Dictionary<string, string> normalized = new(PathNames.Comparer);
        foreach ((string key, string value) in Modes ?? [])
        {
            if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(value))
            {
                normalized[Normalize(key)] = value;
            }
        }
        Dictionary<string, string> kept = new(normalized, StringComparer.Ordinal);
        return this with { Modes = kept.Count <= Limit ? kept : [] };
    }

    private static string Normalize(string folder)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        }
        catch (Exception)
        {
            return folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
