using System.Text.Json.Nodes;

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
    public string? ModeOf(string folder) => Modes.GetValueOrDefault(folder);

    /// <summary>With a folder's mode chosen.</summary>
    public DesignerViewState Chosen(string folder, string mode) => this with { Modes = new(Modes) { [folder] = mode } };

    /// <summary>An entry without a folder or mode is left out; past the limit, none is kept.</summary>
    public DesignerViewState Clamped()
    {
        Dictionary<string, string> kept = (Modes ?? []).Where(m => !string.IsNullOrEmpty(m.Key) && !string.IsNullOrEmpty(m.Value)).ToDictionary(m => m.Key, m => m.Value);
        return this with { Modes = kept.Count <= Limit ? kept : [] };
    }
}
