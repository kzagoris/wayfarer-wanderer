using Avalonia.Controls;
using WayfarerWanderer.App.Shell;
using WayfarerWanderer.App.Shell.State;

namespace WayfarerWanderer.App.Designer;

/// <summary>A designer file's <c>Code | Split | Design</c> segments, a row of them at each split's tab strip's end
/// (<see cref="NewSegments"/>), and the one mode chosen for them all, kept for the folder (<see cref="DesignerViewState"/>): a folder opened again shows its files of that kind as they were last
/// shown, else in the kind's own first mode (FXML's code, a form's designer).</summary>
public sealed class DesignerModes<TMode>
    where TMode : struct, Enum
{
    private readonly TMode first;
    private readonly Func<StateDocument<DesignerViewState>?> kept;
    private readonly (TMode Mode, string Words, string Name, string? Tip)[] offered;
    private string? folder;
    private bool read;

    /// <param name="first">The mode shown in a folder that has chosen none.</param>
    /// <param name="kept">Where the folders' choices are kept, or null where none are (a test with no state).</param>
    /// <param name="segments">The segments: each mode, its words, its automation name and its tip (null for none).</param>
    public DesignerModes(TMode first, Func<StateDocument<DesignerViewState>?> kept, IEnumerable<(TMode Mode, string Words, string Name, string? Tip)> segments)
    {
        ArgumentNullException.ThrowIfNull(segments);
        this.first = first;
        this.kept = kept;
        Mode = first;
        offered = [.. segments];
    }

    /// <summary>A row of the segments for a tab strip's end, shown while a file of the kind shows there.</summary>
    public Segments<TMode> NewSegments()
    {
        Segments<TMode> row = new() { IsVisible = false };
        foreach ((TMode mode, string words, string name, string? tip) in offered)
        {
            Avalonia.Controls.Primitives.ToggleButton toggle = row.Add(mode, words, name);
            if (tip is not null)
            {
                ToolTip.SetTip(toggle, tip);
            }
        }
        return row;
    }

    /// <summary>The mode the folder's files of the kind show in.</summary>
    public TMode Mode { get; private set; }

    /// <summary>Reads the mode kept for a folder, where it is another folder than the one read last.</summary>
    public void Follow(string? root)
    {
        if (read && root == folder)
        {
            return;
        }
        read = true;
        folder = root;
        Mode = root is not null && kept()?.Value.ModeOf(root) is { } mode && Enum.TryParse(mode, out TMode chosen) ? chosen : first;
    }

    /// <summary>Chooses a mode, kept for the folder.</summary>
    public void Choose(string? root, TMode mode)
    {
        Mode = mode;
        if (root is not null && kept() is { } document)
        {
            document.Set(document.Value.Chosen(root, mode.ToString()));
        }
    }
}
