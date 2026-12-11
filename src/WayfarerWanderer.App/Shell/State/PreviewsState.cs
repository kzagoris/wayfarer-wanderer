// From Passenger 914d39e52 src/Passenger.App/State/PreviewsState.cs, MIT (notices/Passenger/LICENSE): the kinds Wayfarer
// previews (Markdown, SVG, HTML), each its layout alone (no form's or XAML's), with no toggles kept before layouts
// to rename. Taken from 72f86ac48: the split turned under the editor (Stacked).
using System.Text.Json.Nodes;

namespace WayfarerWanderer.App.Shell.State;

/// <summary>What a file with a preview of its own shows: its editor and the preview beside it, its editor and the
/// preview under it, its editor alone, or the preview alone.</summary>
public enum PaneView
{
    Split,
    Stacked,
    Editor,
    Preview,
}

/// <summary>A kind of file with a preview of its own beside its editor: a Markdown file's, an SVG's picture, an HTML file's
/// page.</summary>
public enum PaneKind
{
    Markdown,
    Svg,
    Html,
}

/// <summary>What each kind of file with a preview of its own shows, in the store's previews.json, as the person left it,
/// every folder alike: a Markdown file's and an SVG's editor and preview together until another layout is chosen, an HTML
/// file's editor alone until its preview is turned on (as upstream, whose page runs its scripts).</summary>
public sealed record PreviewsState : IStateDocument<PreviewsState>
{
    public PaneView MarkdownLayout { get; init; } = PaneView.Split;

    public PaneView SvgLayout { get; init; } = PaneView.Split;

    public PaneView HtmlLayout { get; init; } = PaneView.Editor;

    /// <summary>A kind's layout: the one chosen, else the one its files open in.</summary>
    public PaneView Of(PaneKind kind) => kind switch
    {
        PaneKind.Markdown => MarkdownLayout,
        PaneKind.Svg => SvgLayout,
        _ => HtmlLayout,
    };

    /// <summary>These layouts with a kind's chosen.</summary>
    public PreviewsState With(PaneKind kind, PaneView layout) => kind switch
    {
        PaneKind.Markdown => this with { MarkdownLayout = layout },
        PaneKind.Svg => this with { SvgLayout = layout },
        _ => this with { HtmlLayout = layout },
    };

    public static IReadOnlyList<Action<JsonObject>> Upgrades { get; } = [StateStore.Unversioned];

    /// <summary>A layout this build does not have is the one its kind's files open in.</summary>
    public PreviewsState Clamped()
    {
        PreviewsState clamped = this;
        PreviewsState opened = new();
        foreach (PaneKind kind in Enum.GetValues<PaneKind>().Where(kind => !Enum.IsDefined(clamped.Of(kind))))
        {
            clamped = clamped.With(kind, opened.Of(kind));
        }
        return clamped;
    }
}
